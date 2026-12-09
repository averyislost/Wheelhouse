using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    private Track? _nowPlaying;
    private bool _isPlaying;
    private double _positionSeconds;
    private double _durationSeconds;
    private bool _isSeeking;
    private bool _currentFinishedCounted;

    public IAudioPlayer Player => _player;

    public Track? NowPlayingTrack => _nowPlaying;
    public long NowPlayingId => _nowPlaying?.Id ?? 0;
    public bool HasNowPlaying => _nowPlaying is not null;
    public string NowTitle => _nowPlaying?.DisplayTitle ?? "Wheelhouse";
    public string NowSubtitle => _nowPlaying is null
        ? (_library.Count == 0 ? "Add your music to get started" : "Double-click a song to play it")
        : string.Join(" — ", new[] { _nowPlaying.Artist, _nowPlaying.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string? NowArtworkPath => _nowPlaying?.Path;

    /// <summary>Format shown in place of the visualizer, e.g. "FLAC".</summary>
    public string NowFormatName => _nowPlaying is null ? "" : Core.Formats.FormatInfo.ShortName(_nowPlaying.Format);

    /// <summary>e.g. "24-bit · 44.1 kHz" for lossless, "256 kbps" for lossy.</summary>
    public string NowFormatDetail => _nowPlaying is null ? "" : FormatDetail(_nowPlaying);

    public static string FormatDetail(Track t)
    {
        var khz = t.SampleRate > 0 ? (t.SampleRate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " kHz" : "";
        if (Core.Formats.FormatInfo.IsLossless(t.Format))
        {
            var bits = t.BitsPerSample > 0 ? t.BitsPerSample : 16;
            return khz.Length > 0 ? $"{bits}-bit · {khz}" : $"{bits}-bit";
        }
        return t.Bitrate > 0 ? $"{t.Bitrate} kbps" : khz;
    }

    /// <summary>Visualizer or audio-format readout in the Now Playing display (click toggles).</summary>
    public bool ShowVisualizer
    {
        get => _settings.ShowVisualizer;
        set
        {
            if (_settings.ShowVisualizer == value) return;
            _settings.ShowVisualizer = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (Set(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayPauseLabel));
        }
    }

    public string PlayPauseLabel => _isPlaying ? "Pause" : "Play";

    /// <summary>Bound to the progress slider. The view sets IsSeeking while the person drags it.</summary>
    public double PositionSeconds
    {
        get => _positionSeconds;
        set
        {
            if (!Set(ref _positionSeconds, value)) return;
            OnPropertyChanged(nameof(ElapsedText));
            OnPropertyChanged(nameof(RemainingText));
        }
    }

    public double DurationSeconds { get => _durationSeconds; private set => Set(ref _durationSeconds, value); }

    public string ElapsedText => TimeFormat.Clock(TimeSpan.FromSeconds(_positionSeconds));
    public string RemainingText => "-" + TimeFormat.Clock(TimeSpan.FromSeconds(Math.Max(0, _durationSeconds - _positionSeconds)));

    public bool IsSeeking
    {
        get => _isSeeking;
        set
        {
            if (_isSeeking == value) return;
            _isSeeking = value;
            if (!value && _nowPlaying is not null) SeekPlayer(_positionSeconds);
        }
    }

    public double Volume
    {
        get => _settings.Volume;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(_settings.Volume - value) < 0.0001) return;
            _settings.Volume = value;
            _player.Volume = (float)value;
            OnPropertyChanged();
        }
    }

    public bool Shuffle
    {
        get => _queue.Shuffle;
        set
        {
            if (_queue.Shuffle == value) return;
            _queue.Shuffle = value;
            _settings.Shuffle = value;
            OnPropertyChanged();
        }
    }

    public RepeatMode Repeat
    {
        get => _queue.Repeat;
        set
        {
            if (_queue.Repeat == value) return;
            _queue.Repeat = value;
            _settings.Repeat = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRepeatOn));
            OnPropertyChanged(nameof(IsRepeatOne));
            OnPropertyChanged(nameof(RepeatLabel));
            PreloadNext();
        }
    }

    public bool IsRepeatOn => Repeat != RepeatMode.Off;
    public bool IsRepeatOne => Repeat == RepeatMode.One;
    public string RepeatLabel => Repeat switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat one", _ => "Repeat off" };

    /// <summary>Called by the view about four times a second.</summary>
    public void Tick()
    {
        if (_nowPlaying is null) return;
        IsPlaying = _player.State == PlayerState.Playing;
        var duration = _player.Duration.TotalSeconds;
        if (duration <= 0) duration = _nowPlaying.Duration.TotalSeconds;
        DurationSeconds = duration;
        if (_isSeeking) return;
        var position = _player.Position.TotalSeconds;
        if (_seekTarget >= 0)
        {
            // Just seeked: the player jumps a moment later (after its short fade). Keep the bar on the target
            // until it gets there, so it doesn't flick back to the old spot and forward again.
            if (Math.Abs(position - _seekTarget) > 1.0 && DateTime.UtcNow < _seekHoldUntil) return;
            _seekTarget = -1;
        }
        PositionSeconds = Math.Min(position, duration);
    }

    private double _seekTarget = -1;
    private DateTime _seekHoldUntil;

    private void SeekPlayer(double seconds)
    {
        _seekTarget = seconds;
        _seekHoldUntil = DateTime.UtcNow.AddMilliseconds(1500);
        _player.Seek(TimeSpan.FromSeconds(seconds));
    }

    // ---------- Starting playback ----------

    /// <summary>Plays a row from the current list, then continues through the rest of the list.</summary>
    public void PlayRow(TrackRowViewModel? row)
    {
        if (row is null) return;
        var list = _tracks.Select(r => r.Track).ToList();
        var index = list.FindIndex(t => t.Id == row.Id);
        if (index < 0) return;
        PlayFrom(list, index, ShowCoverFlow && CenterAlbum is { } a ? a.Title : SourceTitle);
    }

    public void PlayAlbum(AlbumViewModel? album)
    {
        if (album is null) return;
        PlayFrom(album.Group.Tracks, 0, album.Title);
    }

    public void PlayFrom(IReadOnlyList<Track> list, int index, string contextName)
    {
        if (list.Count == 0) return;
        CountCurrentListen(finished: false);
        _queue.Start(list.Select(t => t.Id).ToList(), index, contextName);
        StartQueueCurrent();
    }

    private void StartQueueCurrent()
    {
        // Skip over songs whose files can't be found.
        for (var attempts = 0; attempts < 50; attempts++)
        {
            var id = _queue.Current;
            if (id == 0) break;
            var track = _library.Get(id);
            if (track is not null && File.Exists(track.Path))
            {
                _currentFinishedCounted = false;
                _player.Play(track.Path, track.Id);
                return;
            }
            if (_queue.MoveNext(userInitiated: true) == 0) break;
        }
        StopPlayback();
        Activity = "Couldn't find the song's file. It may have been moved, or its drive unplugged.";
        ClearActivityLater();
    }

    public void PlayPause()
    {
        switch (_player.State)
        {
            case PlayerState.Playing:
                _player.Pause();
                IsPlaying = false;
                break;
            case PlayerState.Paused:
                _player.Resume();
                IsPlaying = true;
                break;
            default:
                if (_queue.Current != 0) StartQueueCurrent();
                else if (SelectedTrackList().FirstOrDefault() is { } sel) PlayRow(_tracks.FirstOrDefault(r => r.Id == sel.Id));
                else if (ShowCoverFlow && CenterAlbum is { } album) PlayAlbum(album);
                else if (_tracks.Count > 0) PlayRow(_tracks[0]);
                break;
        }
    }

    public void Next()
    {
        if (_queue.Current == 0) return;
        CountCurrentListen(finished: false);
        if (_queue.MoveNext(userInitiated: true) == 0)
        {
            StopPlayback();
            return;
        }
        StartQueueCurrent();
    }

    public void Previous()
    {
        if (_queue.Current == 0) return;
        if (_player.Position > TimeSpan.FromSeconds(3) || _queue.MovePrevious() == 0)
        {
            PositionSeconds = 0;
            SeekPlayer(0);
            return;
        }
        CountCurrentListen(finished: false);
        StartQueueCurrent();
    }

    public void StopPlayback()
    {
        CountCurrentListen(finished: false);
        _player.Stop();
        _queue.Stop();
        SetNowPlaying(null);
    }

    public void SeekTo(double seconds)
    {
        PositionSeconds = seconds;
        SeekPlayer(seconds);
    }

    // ---------- Player events ----------

    private void OnTrackStarted(TrackStartedEventArgs e)
    {
        if (e.PreviousFinished && e.PreviousTrackId != 0)
        {
            _library.RecordPlay(e.PreviousTrackId);
            _queue.SyncTo(e.TrackId); // the player moved on by itself (gapless)
        }
        _currentFinishedCounted = false;
        SetNowPlaying(_library.Get(e.TrackId));
        IsPlaying = true;
        PreloadNext();
    }

    private void OnQueueEnded(long finishedId)
    {
        if (finishedId != 0 && !_currentFinishedCounted) _library.RecordPlay(finishedId);
        _currentFinishedCounted = true;
        IsPlaying = false;
        _queue.Stop();
        SetNowPlaying(null);
    }

    private void OnPlaybackError(PlaybackErrorEventArgs e)
    {
        var name = _library.Get(e.TrackId)?.DisplayTitle;
        Activity = (name is null ? "" : $"“{name}”: ") + e.Message;
        ClearActivityLater(8);
        if (_player.State == PlayerState.Stopped && _queue.Current == e.TrackId)
        {
            // Try the next song rather than stopping everything.
            if (_queue.MoveNext(userInitiated: true) != 0) StartQueueCurrent();
            else SetNowPlaying(null);
        }
    }

    private void CountCurrentListen(bool finished)
    {
        if (_nowPlaying is null || _currentFinishedCounted) return;
        var outcome = ListenCounter.Classify(_player.Position, _player.Duration > TimeSpan.Zero ? _player.Duration : _nowPlaying.Duration, finished);
        if (outcome == ListenOutcome.Play) _library.RecordPlay(_nowPlaying.Id);
        else if (outcome == ListenOutcome.Skip) _library.RecordSkip(_nowPlaying.Id);
        _currentFinishedCounted = true;
    }

    private void PreloadNext()
    {
        if (_nowPlaying is null) return;
        var nextId = _queue.PeekNext();
        var next = nextId == 0 ? null : _library.Get(nextId);
        if (next is not null && File.Exists(next.Path)) _player.SetNext(next.Path, next.Id, _settings.KeepAlbumsGapless && IsAlbumContinuation(_nowPlaying, next));
        else _player.SetNext(null, 0);
    }

    /// <summary>True when <paramref name="next"/> is the following track of the same album (same disc, next number).</summary>
    public static bool IsAlbumContinuation(Track current, Track next) =>
        current.AlbumKey == next.AlbumKey && current.Album.Trim().Length > 0 &&
        Math.Max(current.DiscNumber, 1) == Math.Max(next.DiscNumber, 1) &&
        current.TrackNumber > 0 && next.TrackNumber == current.TrackNumber + 1;

    /// <summary>Opens the Playback settings window; changes apply immediately and are saved when it closes.</summary>
    private void OpenPlaybackSettings()
    {
        var vm = new PlaybackSettingsViewModel(_settings, _player);
        _ui.ShowPlaybackSettings(vm);
        SaveSettings();
        PreloadNext(); // "Keep albums gapless" may have changed
    }

    private void SetNowPlaying(Track? track)
    {
        if (_nowPlaying is not null && _rows.TryGetValue(_nowPlaying.Id, out var oldRow)) oldRow.IsNowPlaying = false;
        _nowPlaying = track;
        _ = _editor.RetryPendingRatingWritesAsync();   // a rating that couldn't be written while the old song played
        _seekTarget = -1;
        if (track is not null && _rows.TryGetValue(track.Id, out var newRow)) newRow.IsNowPlaying = true;
        if (track is null)
        {
            IsPlaying = false;
            PositionSeconds = 0;
            DurationSeconds = 0;
        }
        else
        {
            DurationSeconds = track.Duration.TotalSeconds;
            PositionSeconds = 0;
        }
        UpdateNowPlaying();
        RebuildUpNext();
    }

    private void UpdateNowPlaying()
    {
        OnPropertyChanged(nameof(NowPlayingTrack));
        OnPropertyChanged(nameof(NowPlayingId));
        OnPropertyChanged(nameof(HasNowPlaying));
        OnPropertyChanged(nameof(NowTitle));
        OnPropertyChanged(nameof(NowSubtitle));
        OnPropertyChanged(nameof(NowFormatName));
        OnPropertyChanged(nameof(NowFormatDetail));
        OnPropertyChanged(nameof(NowArtworkPath));
    }

    private void ClearActivityLater(int seconds = 5)
    {
        var message = _activity;
        _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => _ui.Post(() =>
        {
            if (_activity == message) Activity = null;
        }));
    }
}
