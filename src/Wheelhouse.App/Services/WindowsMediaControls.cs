using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media;
using Windows.Storage.Streams;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Services;

/// <summary>
/// Windows' own media controls (System Media Transport Controls): the song, its cover and the buttons in the volume pop-up /
/// quick settings and on the lock screen. Windows also sends the media keys here, to whichever app it sees as the current
/// player. This class only passes things on; what they mean is MainViewModel.MediaControls. Used on the UI thread.
/// </summary>
internal sealed class WindowsMediaControls : IDisposable
{
    private const int CoverSize = 400;
    /// <summary>How long the song's texts wait for its cover, so both normally appear together.</summary>
    private static readonly TimeSpan CoverWait = TimeSpan.FromMilliseconds(300);

    private readonly MainViewModel _vm;
    private readonly Window _window;
    private readonly SystemMediaTransportControls _controls;
    private readonly MediaPositionPacer _timeline = new();
    private MediaSong? _shown;
    private string? _coverPath;
    private byte[]? _coverPicture;
    private int _songVersion;
    private InMemoryRandomAccessStream? _cover;   // kept while Windows may read it
    private bool _failed, _disposed;

    private WindowsMediaControls(Window window, MainViewModel vm)
    {
        _vm = vm;
        _window = window;
        _controls = SystemMediaTransportControlsInterop.GetForWindow(new WindowInteropHelper(window).Handle);
        _controls.IsEnabled = false;   // until there is a song
        _controls.IsPlayEnabled = _controls.IsPauseEnabled = _controls.IsStopEnabled = true;
        _controls.IsNextEnabled = _controls.IsPreviousEnabled = true;
        _controls.ButtonPressed += OnButtonPressed;
        _controls.PlaybackPositionChangeRequested += OnSeekRequested;
        _controls.ShuffleEnabledChangeRequested += OnShuffleRequested;
        _controls.AutoRepeatModeChangeRequested += OnRepeatRequested;
        _vm.PropertyChanged += OnViewModelChanged;
        ArtworkCache.Forgotten += OnCoverForgotten;
        ShowModes();
        ShowSong();
    }

    /// <summary>Null when Windows doesn't offer the controls (then the media keys are taken the old way). The window must have its handle.</summary>
    public static WindowsMediaControls? TryCreate(Window window, MainViewModel vm)
    {
        try { return new WindowsMediaControls(window, vm); }
        catch (Exception ex)
        {
            Log.Error("Windows media controls aren't available", ex);
            return null;
        }
    }

    // ---------- Wheelhouse → Windows ----------

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // The last one announced for a new or edited song (UpdateNowPlaying); a CD's cover arriving announces only this.
            case nameof(MainViewModel.NowArtworkPicture): ShowSong(); break;
            case nameof(MainViewModel.IsPlaying): ShowStatus(); break;
            case nameof(MainViewModel.Shuffle) or nameof(MainViewModel.Repeat): ShowModes(); break;
        }
    }

    /// <summary>Called about four times a second, after the view model's own tick.</summary>
    public void Tick() => ShowPosition();

    private void ShowSong()
    {
        var song = _vm.MediaSong;
        var path = _vm.NowArtworkPath;
        var picture = _vm.NowArtworkPicture;
        if (song == _shown && path == _coverPath && ReferenceEquals(picture, _coverPicture)) return;
        (_shown, _coverPath, _coverPicture) = (song, path, picture);
        _songVersion++;
        if (song is null)
        {
            Try(() =>
            {
                _controls.PlaybackStatus = MediaPlaybackStatus.Closed;
                _controls.DisplayUpdater.ClearAll();
                _controls.DisplayUpdater.Update();
                _controls.IsEnabled = false;
            });
            _timeline.Reset();
            return;
        }
        ShowSongWithCover(song, path, picture, _songVersion);
        ShowStatus();
    }

    private async void ShowSongWithCover(MediaSong song, string? path, byte[]? picture, int version)
    {
        try
        {
            var loading = LoadCoverAsync(path, picture);
            if (await Task.WhenAny(loading, Task.Delay(CoverWait)) != loading && version == _songVersion && !_disposed)
                ShowTexts(song, null);   // a slow drive: the texts first
            var cover = await loading;
            if (version == _songVersion && !_disposed) ShowTexts(song, cover);   // else another song plays by now
        }
        catch (Exception ex) { Failed(ex); }
    }

    private void ShowTexts(MediaSong song, InMemoryRandomAccessStream? cover) => Try(() =>
    {
        var display = _controls.DisplayUpdater;
        display.ClearAll();
        display.Type = MediaPlaybackType.Music;
        display.MusicProperties.Title = song.Title;
        display.MusicProperties.Artist = song.Artist;
        display.MusicProperties.AlbumTitle = song.Album;
        display.MusicProperties.AlbumArtist = song.AlbumArtist;
        display.MusicProperties.TrackNumber = (uint)song.TrackNumber;
        display.Thumbnail = cover is null ? null : RandomAccessStreamReference.CreateFromStream(cover);
        display.Update();
        _cover = cover;
    });

    /// <summary>The song's cover as a JPEG for Windows, made in the background; null if it has none.</summary>
    private static async Task<InMemoryRandomAccessStream?> LoadCoverAsync(string? path, byte[]? picture)
    {
        var image = picture is { Length: > 0 } ? await ArtworkCache.DecodeAsync(picture, CoverSize)
            : string.IsNullOrEmpty(path) ? null : await ArtworkCache.GetAsync(path, CoverSize);
        if (image is not BitmapSource bitmap) return null;
        return await Task.Run(async () =>
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var bytes = new MemoryStream();
            encoder.Save(bytes);
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.ToArray().AsBuffer());
            stream.Seek(0);
            return stream;
        });
    }

    private void ShowStatus()
    {
        if (_shown is null) return;
        Try(() =>
        {
            _controls.IsEnabled = true;
            _controls.PlaybackStatus = _vm.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        });
        ShowPosition();
    }

    private void ShowPosition()
    {
        if (_shown is null || _vm.IsSeeking) return;
        var (position, duration) = (_vm.PositionSeconds, _vm.DurationSeconds);
        if (duration <= 0 || !_timeline.ShouldSend(_shown.Id, position, duration, _vm.IsPlaying, DateTime.UtcNow)) return;
        Try(() =>
        {
            var end = TimeSpan.FromSeconds(duration);
            _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, EndTime = end, MaxSeekTime = end,
                Position = TimeSpan.FromSeconds(Math.Clamp(position, 0, duration)),
            });
        });
    }

    private void ShowModes() => Try(() =>
    {
        _controls.ShuffleEnabled = _vm.Shuffle;
        _controls.AutoRepeatMode = _vm.Repeat switch
        {
            RepeatMode.One => MediaPlaybackAutoRepeatMode.Track,
            RepeatMode.All => MediaPlaybackAutoRepeatMode.List,
            _ => MediaPlaybackAutoRepeatMode.None,
        };
    });

    /// <summary>The playing song got another cover (on any thread): show it.</summary>
    private void OnCoverForgotten(string path) => _window.Dispatcher.BeginInvoke(() =>
    {
        if (_disposed || _shown is not { } song || !string.Equals(path, _coverPath, StringComparison.OrdinalIgnoreCase)) return;
        ShowSongWithCover(song, _coverPath, _coverPicture, ++_songVersion);
    });

    // ---------- Windows → Wheelhouse (these come on Windows' own threads) ----------

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        MediaButton? button = e.Button switch
        {
            SystemMediaTransportControlsButton.Play => MediaButton.Play,
            SystemMediaTransportControlsButton.Pause => MediaButton.Pause,
            SystemMediaTransportControlsButton.Stop => MediaButton.Stop,
            SystemMediaTransportControlsButton.Next => MediaButton.Next,
            SystemMediaTransportControlsButton.Previous => MediaButton.Previous,
            _ => null,
        };
        if (button is { } pressed) OnUi(() => _vm.OnMediaButton(pressed));
    }

    private void OnSeekRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs e)
    {
        var position = e.RequestedPlaybackPosition;
        OnUi(() =>
        {
            _vm.OnMediaSeek(position);
            _timeline.Reset();   // always answered, so Windows' seek bar doesn't jump back
            ShowPosition();
        });
    }

    private void OnShuffleRequested(SystemMediaTransportControls sender, ShuffleEnabledChangeRequestedEventArgs e)
    {
        var on = e.RequestedShuffleEnabled;
        OnUi(() => _vm.Shuffle = on);
    }

    private void OnRepeatRequested(SystemMediaTransportControls sender, AutoRepeatModeChangeRequestedEventArgs e)
    {
        var mode = e.RequestedAutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.Track => RepeatMode.One,
            MediaPlaybackAutoRepeatMode.List => RepeatMode.All,
            _ => RepeatMode.Off,
        };
        OnUi(() => _vm.Repeat = mode);
    }

    private void OnUi(Action action) => _window.Dispatcher.BeginInvoke(() => { if (!_disposed) action(); });

    // ---------- Failures and the end ----------

    /// <summary>The controls are an extra: if Windows refuses something, the music goes on and the log says so once.</summary>
    private void Try(Action action)
    {
        if (_disposed) return;
        try { action(); }
        catch (Exception ex) { Failed(ex); }
    }

    private void Failed(Exception ex)
    {
        if (!_failed) Log.Error("Windows media controls", ex);
        _failed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _vm.PropertyChanged -= OnViewModelChanged;
        ArtworkCache.Forgotten -= OnCoverForgotten;
        Try(() =>
        {
            _controls.ButtonPressed -= OnButtonPressed;
            _controls.PlaybackPositionChangeRequested -= OnSeekRequested;
            _controls.ShuffleEnabledChangeRequested -= OnShuffleRequested;
            _controls.AutoRepeatModeChangeRequested -= OnRepeatRequested;
            _controls.DisplayUpdater.ClearAll();
            _controls.IsEnabled = false;
        });
        _disposed = true;
        _cover = null;
    }
}
