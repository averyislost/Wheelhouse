using System.ComponentModel;
using System.Globalization;
using Wheelhouse.Cd;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One song of the player page's list. Its <see cref="Track"/> is what the queue and Now Playing use.</summary>
public sealed class CdPlayerSongViewModel(int number, string time, Track track) : ObservableObject
{
    private Track _track = track;
    private bool _isNowPlaying;

    public int Number => number;
    public string Time => time;

    /// <summary>Replaced by a new one (same id) when a name changes, so nobody sees one half changed.</summary>
    public Track Track
    {
        get => _track;
        internal set
        {
            _track = value;
            foreach (var name in new[] { nameof(Track), nameof(Title), nameof(Artist), nameof(Genre), nameof(Year) }) OnPropertyChanged(name);
        }
    }

    public string Title => _track.Title;
    public string Artist => _track.Artist;
    public string Genre => _track.Genre;
    public string Year => _track.Year > 0 ? _track.Year.ToString(CultureInfo.InvariantCulture) : "";
    public bool IsNowPlaying { get => _isNowPlaying; internal set => Set(ref _isNowPlaying, value); }
}

/// <summary>
/// The page that plays an audio CD without importing it. The names, the cover, Look Up Cover and Eject are the import page's
/// (<see cref="Page"/>), so nothing is looked up or kept twice; this adds the songs as the player knows them. Runs on the UI
/// thread and never touches the drive itself: <see cref="Presentation.Cd.CdPlaybackDrives"/> does, for the player.
/// </summary>
public sealed class CdPlayerViewModel : ObservableObject, IDisposable
{
    public const string Importing = "This CD is being imported.";
    public const string Ejecting = "The CD is being ejected.";
    public const string SeveralReleases = "Several releases match this CD.";

    private readonly MainViewModel _main;
    private readonly CdPlaybackDrive _drive;
    private readonly Dictionary<long, CdPlayerSongViewModel> _byId;
    private readonly Random _random = new();
    private IReadOnlyList<CdPlayerSongViewModel> _selected = [];
    private bool _rebuildPosted;
    private bool _disposed;

    internal CdPlayerViewModel(CdPageViewModel page, MainViewModel main)
    {
        (Page, _main) = (page, main);
        Songs = page.Songs.Select(s => new CdPlayerSongViewModel(s.Number, s.Time, MakeTrack(s, CdTracks.NewId()))).ToList();
        _byId = Songs.ToDictionary(s => s.Track.Id);
        TrackIds = _byId.Keys.ToHashSet();
        PlayCommand = new RelayCommand(() => PlayFrom(0), () => CanPlay);
        ShuffleCommand = new RelayCommand(Shuffle, () => CanPlay);
        ImportCommand = new RelayCommand(() => _main.ShowCdImport(this));
        PlaySelectedCommand = new RelayCommand(PlaySelected, () => CanPlay);
        PlayNextCommand = new RelayCommand(() => Queue(next: true), () => CanPlay && _selected.Count > 0);
        AddToUpNextCommand = new RelayCommand(() => Queue(next: false), () => CanPlay && _selected.Count > 0);

        _drive = page.Services.Playback.Add(page.Drive, page.Toc, () => page.Services.OpenDrive(page.Drive));
        _drive.PartUnreadable += OnPartUnreadable;
        page.PropertyChanged += OnPageChanged;
        foreach (var song in page.Songs) song.PropertyChanged += OnPageSongChanged;
    }

    /// <summary>The import page: the names, the cover and Eject.</summary>
    public CdPageViewModel Page { get; }
    public IReadOnlyList<CdPlayerSongViewModel> Songs { get; }
    /// <summary>The ids of this CD's songs; they stay the same while the CD is in.</summary>
    internal IReadOnlySet<long> TrackIds { get; }

    public RelayCommand PlayCommand { get; }
    public RelayCommand ShuffleCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand PlaySelectedCommand { get; }
    public RelayCommand PlayNextCommand { get; }
    public RelayCommand AddToUpNextCommand { get; }

    /// <summary>Asks the view to scroll to a song and select it.</summary>
    public event EventHandler<CdPlayerSongViewModel>? FocusRequested;

    // ---------- What the page shows ----------

    public string Title => Page.Name;

    /// <summary>The album's artist; empty while it isn't known.</summary>
    public string Artist => Page.IsLookingUp || Page.AlbumArtist.Trim() == CdPageViewModel.UnknownArtist ? "" : Page.AlbumArtist.Trim();

    /// <summary>"1998 · Electronic"</summary>
    public string YearAndGenre => string.Join(" · ", new[] { Page.Year > 0 ? Page.Year.ToString(CultureInfo.InvariantCulture) : "", Page.Genre.Trim() }.Where(s => s.Length > 0));

    /// <summary>What the empty cover says while something is being looked up.</summary>
    public string? CoverNote => Page.Cover is not null ? null : Page.IsLookingUp ? CdPageViewModel.LookingUp : Page.IsGettingCover ? CdPageViewModel.GettingCover : null;

    /// <summary>Songs can be played: the disc is in and nothing else needs the drive.</summary>
    public bool CanPlay => !_disposed && !Page.IsImporting && !Page.IsEjecting && !Page.IsDiscOut;

    /// <summary>Why not, or why Eject failed; else null.</summary>
    public string? Note => Page.IsImporting ? Importing : Page.IsEjecting ? Ejecting : Page.IsDiscOut ? CdPageViewModel.DiscOut : Page.EjectProblem;

    /// <summary>The names may be another release's; the import page has the choice (the CD's own names are never in doubt).</summary>
    public string? ReleaseNote => Page.ShowReleases && Page.SelectedRelease is not { FromCd: true } && !Page.IsImporting ? SeveralReleases : null;

    private Track MakeTrack(CdSongRowViewModel song, long id)
    {
        var sectors = Page.Toc.LengthSectors(song.Number);
        return new Track
        {
            Id = id,
            Path = CdTracks.PathFor(Page.Drive, song.Number),
            Title = song.Title.Trim() is { Length: > 0 } title ? title : song.DefaultTitle,
            Artist = song.Artist.Trim(),
            AlbumArtist = Page.AlbumArtist.Trim(),
            Album = Page.Album.Trim(),
            Genre = Page.Genre.Trim(),
            Year = Page.Year,
            Compilation = Page.Compilation,
            TrackNumber = song.Number,
            TrackCount = Page.Songs.Count,
            DiscNumber = Page.SelectedRelease?.DiscNumber ?? 0,
            DiscCount = Page.SelectedRelease?.DiscCount ?? 0,
            DurationMs = sectors * 1000L / 75,
            Format = AudioFormat.Wav,   // for "16-bit · 44.1 kHz"
            SampleRate = 44100,
            BitsPerSample = 16,
            Channels = 2,
        };
    }

    private void OnPageSongChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CdSongRowViewModel.Title) or nameof(CdSongRowViewModel.Artist)) NamesChanged();
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CdPageViewModel.Name):
                OnPropertyChanged(nameof(Title));
                break;
            case nameof(CdPageViewModel.Album) or nameof(CdPageViewModel.Compilation):
                NamesChanged();
                break;
            case nameof(CdPageViewModel.AlbumArtist):
                OnPropertyChanged(nameof(Artist));
                NamesChanged();
                break;
            case nameof(CdPageViewModel.YearText) or nameof(CdPageViewModel.Genre):
                OnPropertyChanged(nameof(YearAndGenre));
                NamesChanged();
                break;
            case nameof(CdPageViewModel.Cover):
                OnPropertyChanged(nameof(CoverNote));
                _main.OnCdCoverChanged(this);
                break;
            case nameof(CdPageViewModel.IsLookingUp) or nameof(CdPageViewModel.IsGettingCover):
                OnPropertyChanged(nameof(Artist));
                OnPropertyChanged(nameof(CoverNote));
                break;
            case nameof(CdPageViewModel.SelectedRelease) or nameof(CdPageViewModel.ShowReleases):
                OnPropertyChanged(nameof(ReleaseNote));
                NamesChanged();   // the disc number
                break;
            case nameof(CdPageViewModel.EjectProblem):
                OnPropertyChanged(nameof(Note));
                break;
            case nameof(CdPageViewModel.IsImporting) or nameof(CdPageViewModel.IsEjecting) or nameof(CdPageViewModel.IsDiscOut):
                OnPropertyChanged(nameof(Note));
                OnPropertyChanged(nameof(ReleaseNote));
                OnPropertyChanged(nameof(CanPlay));
                foreach (var command in new[] { PlayCommand, ShuffleCommand, PlaySelectedCommand, PlayNextCommand, AddToUpNextCommand }) command.RaiseCanExecuteChanged();
                _main.OnCdCanPlayChanged();
                break;
        }
    }

    /// <summary>A look-up fills in many names at once: the songs are made again once, after the last.</summary>
    private void NamesChanged()
    {
        if (_rebuildPosted) return;
        _rebuildPosted = true;
        Page.Services.Ui.Post(() =>
        {
            _rebuildPosted = false;
            if (_disposed) return;
            for (var i = 0; i < Songs.Count; i++) Songs[i].Track = MakeTrack(Page.Songs[i], Songs[i].Track.Id);
            _main.OnCdNamesChanged(this);
        });
    }

    internal Track? Find(long id) => _byId.GetValueOrDefault(id)?.Track;

    internal void ShowNowPlaying(long id)
    {
        foreach (var song in Songs) song.IsNowPlaying = song.Track.Id == id;
    }

    internal void Focus(long id)
    {
        if (_byId.TryGetValue(id, out var song)) FocusRequested?.Invoke(this, song);
    }

    // ---------- Playing ----------

    /// <summary>Set by the view; kept in the CD's order.</summary>
    public IReadOnlyList<CdPlayerSongViewModel> SelectedSongs
    {
        get => _selected;
        set
        {
            _selected = value.OrderBy(s => s.Number).ToList();
            PlayNextCommand.RaiseCanExecuteChanged();
            AddToUpNextCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Double-click: from this song to the end of the CD.</summary>
    public void PlaySong(CdPlayerSongViewModel? song)
    {
        if (song is not null && CanPlay) PlayFrom(Songs.ToList().IndexOf(song));
    }

    /// <summary>From the (first) selected song, or the first one, to the end.</summary>
    internal void PlaySelected() => PlaySong(_selected.Count > 0 ? _selected[0] : Songs.FirstOrDefault());

    private void Shuffle()
    {
        _main.Shuffle = true;
        PlayFrom(_random.Next(Songs.Count));
    }

    private void PlayFrom(int index)
    {
        if (index >= 0 && Songs.Count > 0) _main.PlayFrom(Songs.Select(s => s.Track).ToList(), index, Page.Name);
    }

    private void Queue(bool next) => _main.QueueTracks(_selected.Select(s => s.Track).ToList(), next);

    /// <summary>On the drive's reading thread.</summary>
    private void OnPartUnreadable(int number) => Page.Services.Ui.Post(() =>
    {
        if (!_disposed && Songs.FirstOrDefault(s => s.Number == number) is { } song) _main.OnCdPartUnreadable(song.Title);
    });

    /// <summary>The CD has gone: the drive is let go of, in the background.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Page.PropertyChanged -= OnPageChanged;
        foreach (var song in Page.Songs) song.PropertyChanged -= OnPageSongChanged;
        _drive.PartUnreadable -= OnPartUnreadable;
        Page.Services.Playback.Remove(Page.Drive, _drive);
    }
}
