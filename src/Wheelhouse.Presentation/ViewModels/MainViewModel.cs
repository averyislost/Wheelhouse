using System.Collections;
using System.Collections.ObjectModel;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly MusicLibrary _library;
    private readonly LibraryScanner _scanner;
    private readonly TagEditor _editor;
    private readonly IAudioPlayer _player;
    private readonly IUiServices _ui;
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly PlaybackQueue _queue = new();
    private readonly SleepTimer _sleep = new();
    private readonly Dictionary<long, TrackRowViewModel> _rows = new();
    private readonly Timer _searchTimer;
    private readonly Timer _libraryRefreshTimer;

    private SourceItem? _selectedSource;
    private string _searchText = "";
    private IReadOnlyList<TrackRowViewModel> _tracks = Array.Empty<TrackRowViewModel>();
    private IReadOnlyList<AlbumViewModel> _albums = Array.Empty<AlbumViewModel>();
    private int _coverFlowIndex;
    private IReadOnlyList<BrowserItem> _genres = Array.Empty<BrowserItem>();
    private IReadOnlyList<BrowserItem> _artists = Array.Empty<BrowserItem>();
    private IReadOnlyList<BrowserItem> _albumItems = Array.Empty<BrowserItem>();
    private BrowserItem? _selectedGenre, _selectedArtist, _selectedAlbumItem;
    private bool _suppressBrowserRefresh;
    private int _refreshVersion;
    private bool _viewModeUnannounced;   // the view was switched, but the window still shows the old one
    private bool _openingView;   // Cover Flow or the browser was chosen: its list, once there, starts at the playing song
    private string _statusText = "";
    private string? _activity;
    private bool _isScanning;
    private IList _selectedRows = new List<object>();

    public MainViewModel(MusicLibrary library, LibraryScanner scanner, TagEditor editor, IAudioPlayer player, IUiServices ui, AppSettings settings, SettingsStore settingsStore)
    {
        _library = library;
        _scanner = scanner;
        _editor = editor;
        _player = player;
        _ui = ui;
        _settings = settings;
        _settingsStore = settingsStore;

        _queue.NotInShuffle = id => _library.Get(id) is { IsMusic: false };
        _queue.Shuffle = settings.Shuffle;
        _queue.Repeat = settings.Repeat;
        _player.Volume = (float)settings.Volume;
        _player.Options = settings.ToPlaybackOptions();
        _player.OutputDeviceId = settings.OutputDeviceId;
        _searchTimer = new Timer(_ => _ui.Post(() => Refresh()), null, Timeout.Infinite, Timeout.Infinite);
        _libraryRefreshTimer = new Timer(_ => _ui.Post(() => Refresh()), null, Timeout.Infinite, Timeout.Infinite);

        MusicSource = new SourceItem(SourceKind.Music, "Music");
        LibrarySources = new ObservableCollection<SourceItem> { MusicSource, new(SourceKind.Artists, "Artists"),
            new(SourceKind.Albums, "Albums"), new(SourceKind.Genres, "Genres"), new(SourceKind.RecentlyAdded, "Recently Added"),
            new(SourceKind.Audiobooks, "Audiobooks"), new(SourceKind.Podcasts, "Podcasts") };
        Playlists = new ObservableCollection<SourceItem>();
        UpNext = new ObservableCollection<QueueItemViewModel>();
        InitDevices();
        InitTilePages();

        CreateCommands();
        CreateSleepTimerCommands();
        RebuildPlaylists();
        _selectedSource = MusicSource;

        _library.Changed += OnLibraryChanged;
        _library.SaveFailed += (_, ex) => _ui.Post(() => Activity = $"Couldn't save the library: {ex.Message}");
        _editor.UndoStateChanged += (_, _) => _ui.Post(() => { OnPropertyChanged(nameof(CanUndo)); OnPropertyChanged(nameof(UndoLabel)); UndoCommand.RaiseCanExecuteChanged(); });
        _player.TrackStarted += (_, e) => _ui.Post(() => OnTrackStarted(e));
        _player.QueueEnded += (_, id) => _ui.Post(() => OnQueueEnded(id));
        _player.Error += (_, e) => _ui.Post(() => OnPlaybackError(e));
        _queue.Changed += (_, _) => { RebuildUpNext(); PreloadNext(); };

        ApplyEqualizer();
        Refresh();
    }

    // ================= Sidebar =================

    public SourceItem MusicSource { get; }
    public ObservableCollection<SourceItem> LibrarySources { get; }
    public ObservableCollection<SourceItem> Playlists { get; }

    public SourceItem? SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (value is null || !Set(ref _selectedSource, value)) return;
            ClosePorthole();
            OnPropertyChanged(nameof(IsMusicSource));
            OnPropertyChanged(nameof(IsPlaylistSource));
            OnPropertyChanged(nameof(ShowCoverFlow));
            OnPropertyChanged(nameof(ShowBrowser));
            OnPropertyChanged(nameof(SourceTitle));
            OnSelectedSourceChangedForDevices(value);
            OnSelectedSourceChangedForViews();
            Refresh();
        }
    }

    public bool IsMusicSource => _selectedSource?.Kind == SourceKind.Music;
    public bool IsPlaylistSource => _selectedSource?.IsPlaylist == true;
    public string SourceTitle => _selectedSource?.Name ?? "";

    private void RebuildPlaylists()
    {
        var selectedId = _selectedSource?.PlaylistId ?? 0;
        Playlists.Clear();
        foreach (var p in _library.Playlists.OrderBy(p => p.IsSmart ? 1 : 0).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            Playlists.Add(new SourceItem(p.IsSmart ? SourceKind.SmartPlaylist : SourceKind.Playlist, p.Name, p.Id));
        if (selectedId != 0)
        {
            var again = Playlists.FirstOrDefault(p => p.PlaylistId == selectedId);
            _selectedSource = again ?? MusicSource;
            OnPropertyChanged(nameof(SelectedSource));
            if (again is null)
            {
                OnSelectedSourceChangedForViews();
                Refresh();
            }
        }
    }

    // ================= View mode =================

    public bool IsCoverFlowMode => _settings.ViewMode == LibraryViewMode.CoverFlow;
    public bool IsBrowserMode => _settings.ViewMode == LibraryViewMode.Browser;
    public bool ShowCoverFlow => IsMusicSource && IsCoverFlowMode;
    public bool ShowBrowser => IsMusicSource && IsBrowserMode;

    private void SetViewMode(LibraryViewMode mode)
    {
        ClosePorthole();
        var switching = IsMusicSource;   // from the one view to the other, not from a playlist or page
        if (!switching) SelectedSource = MusicSource;
        if (_settings.ViewMode == mode) return;
        _settings.ViewMode = mode;
        // The window keeps the old view until the new one's songs are ready, so it changes once instead of first showing
        // the new view with the old view's songs.
        _viewModeUnannounced = true;
        if (!switching) AnnounceViewMode();
        Refresh();
    }

    /// <summary>Tells the window of a view switch, if it hasn't been told yet.</summary>
    private void AnnounceViewMode()
    {
        if (!_viewModeUnannounced) return;
        _viewModeUnannounced = false;
        OnPropertyChanged(nameof(IsCoverFlowMode));
        OnPropertyChanged(nameof(IsBrowserMode));
        OnPropertyChanged(nameof(ShowCoverFlow));
        OnPropertyChanged(nameof(ShowBrowser));
    }

    // ================= Search =================

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value ?? "")) return;
            if (_searchText.Length > 0) ClosePorthole();   // to see what was found
            _searchTimer.Change(TimeSpan.FromMilliseconds(180), Timeout.InfiniteTimeSpan);
        }
    }

    // ================= Column browser =================

    public IReadOnlyList<BrowserItem> GenreColumn { get => _genres; private set => Set(ref _genres, value); }
    public IReadOnlyList<BrowserItem> ArtistColumn { get => _artists; private set => Set(ref _artists, value); }
    public IReadOnlyList<BrowserItem> AlbumColumn { get => _albumItems; private set => Set(ref _albumItems, value); }

    public BrowserItem? SelectedGenre
    {
        get => _selectedGenre;
        set
        {
            if (!Set(ref _selectedGenre, value) || _suppressBrowserRefresh) return;
            _selectedArtist = null;
            _selectedAlbumItem = null;
            Refresh();
        }
    }

    public BrowserItem? SelectedArtist
    {
        get => _selectedArtist;
        set
        {
            if (!Set(ref _selectedArtist, value) || _suppressBrowserRefresh) return;
            _selectedAlbumItem = null;
            Refresh();
        }
    }

    public BrowserItem? SelectedAlbumItem
    {
        get => _selectedAlbumItem;
        set
        {
            if (!Set(ref _selectedAlbumItem, value) || _suppressBrowserRefresh) return;
            Refresh();
        }
    }

    // ================= Cover Flow =================

    public IReadOnlyList<AlbumViewModel> Albums { get => _albums; private set => Set(ref _albums, value); }

    public int CoverFlowIndex
    {
        get => _coverFlowIndex;
        set
        {
            if (_albums.Count == 0) value = 0;
            else value = Math.Clamp(value, 0, _albums.Count - 1);
            var stepped = _coverFlowIndex >= 0;   // -1 = a refresh is putting it back (see RefreshCore)
            if (!Set(ref _coverFlowIndex, value)) return;
            OnPropertyChanged(nameof(CenterAlbum));
            if (!ShowCoverFlow) return;
            ShowCenterAlbumTracks();
            if (stepped) RaiseListOpened();
        }
    }

    public AlbumViewModel? CenterAlbum => _albums.Count > 0 && _coverFlowIndex < _albums.Count ? _albums[_coverFlowIndex] : null;

    public int MaxCoverFlowIndex => Math.Max(0, _albums.Count - 1);

    /// <summary>The list just shown starts at the playing song if it has it, else at its top (not where the last list was).</summary>
    private void RaiseListOpened() =>
        ListOpened?.Invoke(this, _nowPlaying is { } playing && _tracks.Any(r => r.Id == playing.Id) ? playing.Id : null);

    private void ShowCenterAlbumTracks()
    {
        var album = CenterAlbum;
        _tracksSortedByColumn = false;   // an album's songs are in album order, whatever the sort column
        _tracksSortColumn = TrackSortColumn.None;   // so typing finds a song by name
        _tracksSortAscending = true;
        Tracks = album is null ? Array.Empty<TrackRowViewModel>() : album.Group.Tracks.Select(Row).ToList();
        UpdateStatus();
    }

    // ================= Track list =================

    public IReadOnlyList<TrackRowViewModel> Tracks
    {
        get => _tracks;
        private set
        {
            if (Set(ref _tracks, value)) OnPropertyChanged(nameof(IsListEmpty));
        }
    }

    public bool IsListEmpty => _tracks.Count == 0;

    public bool IsLibraryEmpty => _library.Count == 0;

    /// <summary>Announces everything that depends on whether the library is empty: the start page and, with nothing
    /// playing, the Now Playing panel's line.</summary>
    private void RaiseLibraryEmptyChanged()
    {
        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(NowSubtitle));
        OnPropertyChanged(nameof(ShowWelcome));
    }

    /// <summary>The view keeps this in sync with the list's selection.</summary>
    public IList SelectedRows
    {
        get => _selectedRows;
        set
        {
            _selectedRows = value ?? new List<object>();
            GetInfoCommand.RaiseCanExecuteChanged();
            RemoveFromLibraryCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(CanEditSelection));
            OnPropertyChanged(nameof(SelectionStars));
        }
    }

    public bool HasSelection => SelectedTrackList().Count > 0;

    /// <summary>Songs are selected and their list is on screen, so Get Info and Rating may change them.</summary>
    public bool CanEditSelection => ShowsSongs && HasSelection;

    public int SelectionStars
    {
        get
        {
            var sel = SelectedTrackList();
            return sel.Count > 0 && sel.All(t => t.Stars == sel[0].Stars) ? sel[0].Stars : 0;
        }
    }

    public TrackSortColumn SortColumn => IsRecentSource ? _recentSort : _settings.SortColumn;
    public bool SortAscending => IsRecentSource ? _recentAscending : _settings.SortAscending;

    public void SortBy(TrackSortColumn column)
    {
        var ascending = SortColumn == column
            ? !SortAscending
            : column is not (TrackSortColumn.Rating or TrackSortColumn.Plays or TrackSortColumn.DateAdded or TrackSortColumn.LastPlayed or TrackSortColumn.Skips);
        SetSort(column, ascending);
        if (ShowCoverFlow) SetViewMode(LibraryViewMode.Browser); // Cover Flow always lists the album in order
        else Refresh();
    }

    private void SetSort(TrackSortColumn column, bool ascending)
    {
        if (IsRecentSource) (_recentSort, _recentAscending) = (column, ascending);
        else (_settings.SortColumn, _settings.SortAscending) = (column, ascending);
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortAscending));
    }

    /// <summary>
    /// A column was hidden: if the list is sorted by it, the list goes back to its own order (a sort by a column that
    /// isn't shown would be invisible). True when the sort was cleared.
    /// </summary>
    public bool ClearSortIfBy(TrackSortColumn column)
    {
        if (column == TrackSortColumn.None) return false;
        var shown = SortColumn == column;
        if (_recentSort == column) (_recentSort, _recentAscending) = (TrackSortColumn.None, true);
        var saved = _settings.SortColumn == column;
        if (saved) (_settings.SortColumn, _settings.SortAscending) = (TrackSortColumn.None, true);
        if (!shown) return saved;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortAscending));
        if (!ShowCoverFlow) Refresh();
        return true;
    }

    private TrackRowViewModel Row(Track t)
    {
        if (!_rows.TryGetValue(t.Id, out var row))
        {
            row = new TrackRowViewModel(t);
            _rows[t.Id] = row;
        }
        row.IsNowPlaying = t.Id == NowPlayingId;
        return row;
    }

    private List<Track> SelectedTrackList() =>
        _selectedRows.OfType<TrackRowViewModel>().Select(r => r.Track).ToList();

    // ================= Refresh pipeline =================

    private sealed record RefreshResult(
        IReadOnlyList<Track> Tracks,
        IReadOnlyList<LibraryQuery.AlbumGroup>? Albums,
        LibraryQuery.BrowserColumns? Columns);

    private TaskCompletionSource _refreshDone = CompletedSource();

    /// <summary>Completes when the most recent refresh has been applied (used by tests).</summary>
    internal Task WhenRefreshed => _refreshDone.Task;

    private static TaskCompletionSource CompletedSource()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }

    /// <summary>Recomputes what's shown, on a background thread, keeping only the latest result.</summary>
    public async void Refresh()
    {
        var version = ++_refreshVersion;
        if (_refreshDone.Task.IsCompleted) _refreshDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = _refreshDone;
        try
        {
            await RefreshCore(version);
        }
        finally
        {
            if (version == _refreshVersion)
            {
                AnnounceViewMode();   // normally done with the songs; here if there was nothing to list or it failed
                done.TrySetResult();
            }
        }
    }

    private async Task RefreshCore(int version)
    {
        var source = _selectedSource ?? MusicSource;
        if (source.Kind == SourceKind.Podcasts)
        {
            Podcasts?.Refresh(_searchText);
            UpdateStatus();
            return;
        }
        if (source.IsDevice)
        {
            // An iPod's or CD's page does its own work and the song list isn't shown for it, but the status line still
            // counts the library (a CD may be filling it).
            var totals = await Task.Run(() => ListTotals.Of(_library.Snapshot()));
            if (version != _refreshVersion) return;
            _libraryTotals = totals;
            RaiseLibraryEmptyChanged();
            UpdateStatus();
            return;
        }
        if (CurrentTilePage is { } page) { await RefreshTilePage(page, version); return; }
        var search = _searchText;
        var mode = _settings.ViewMode;
        var sortColumn = SortColumn;
        var ascending = SortAscending;
        var genre = _selectedGenre?.Value;
        var artist = _selectedArtist?.Value;
        var album = _selectedAlbumItem?.Value;
        var previousAlbumKey = CenterAlbum?.Key;

        RefreshResult result;
        try
        {
            result = await Task.Run(() =>
            {
                IReadOnlyList<Track> baseList = source.Kind switch
                {
                    SourceKind.Music => LibraryQuery.OfKind(_library.Snapshot(), MediaKind.Music),
                    SourceKind.RecentlyAdded => LibraryQuery.RecentlyAdded(LibraryQuery.OfKind(_library.Snapshot(), MediaKind.Music)),
                    _ => _library.GetPlaylistTracks(source.PlaylistId),
                };
                var filtered = LibraryQuery.Search(baseList, search);

                if (source.Kind != SourceKind.Music)
                {
                    var list = sortColumn == TrackSortColumn.None ? filtered : LibraryQuery.Sort(filtered, sortColumn, ascending);
                    return new RefreshResult(list, null, null);
                }
                if (mode == LibraryViewMode.CoverFlow)
                    return new RefreshResult(filtered, LibraryQuery.Albums(filtered), null);

                var cols = LibraryQuery.Browse(filtered, genre, artist, album);
                var sorted = LibraryQuery.Sort(cols.Tracks, sortColumn, ascending);
                return new RefreshResult(sorted, null, cols);
            });
        }
        catch (Exception ex)
        {
            Activity = "Something went wrong updating the list: " + ex.Message;
            return;
        }

        if (version != _refreshVersion) return; // a newer refresh is on its way

        var opening = _openingView;
        _openingView = false;
        RaiseLibraryEmptyChanged();
        if (result.Albums is not null)
        {
            Albums = result.Albums.Select(a => new AlbumViewModel(a)).ToList();
            OnPropertyChanged(nameof(MaxCoverFlowIndex));
            // Cover Flow opens on the playing album; a refresh keeps the album that is in the middle.
            int Find(string? key) => key is null ? -1 : _albums.ToList().FindIndex(a => a.Key == key);
            var (first, second) = opening ? (NowPlayingTrack?.AlbumKey, previousAlbumKey) : (previousAlbumKey, NowPlayingTrack?.AlbumKey);
            var idx = Find(first);
            if (idx < 0) idx = Find(second);
            _coverFlowIndex = -1; // force change notification
            CoverFlowIndex = idx >= 0 ? idx : 0;
            ShowCenterAlbumTracks();
            AnnounceViewMode();
            if (opening) RaiseListOpened();
        }
        else
        {
            if (result.Columns is { } cols)
            {
                _suppressBrowserRefresh = true;
                GenreColumn = WithAll(cols.Genres, "Genres");
                ArtistColumn = WithAll(cols.Artists, "Artists");
                AlbumColumn = WithAll(cols.Albums, "Albums");
                SelectedGenre = Match(GenreColumn, genre);
                SelectedArtist = Match(ArtistColumn, artist);
                SelectedAlbumItem = Match(AlbumColumn, album);
                _suppressBrowserRefresh = false;
            }
            // Sorted by the column and direction read at the start (kept with the list, so a sort change still in
            // flight can't make type-to-jump search this list the wrong way), unless a playlist is in its own order.
            _tracksSortedByColumn = source.Kind == SourceKind.Music || sortColumn != TrackSortColumn.None;
            _tracksSortColumn = sortColumn;
            _tracksSortAscending = ascending;
            Tracks = result.Tracks.Select(Row).ToList();
            UpdateStatus();
            AnnounceViewMode();
            if (opening && result.Columns is not null) RaiseListOpened();
        }
    }

    private static IReadOnlyList<BrowserItem> WithAll(IReadOnlyList<string> values, string noun)
    {
        var list = new List<BrowserItem>(values.Count + 1) { new($"All ({values.Count:N0} {noun})", null) };
        list.AddRange(values.Select(v => new BrowserItem(v, v)));
        return list;
    }

    private static BrowserItem? Match(IReadOnlyList<BrowserItem> items, string? value) =>
        items.FirstOrDefault(i => string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        _ui.Post(() =>
        {
            switch (e.Kind)
            {
                case LibraryChangeKind.PlaylistsChanged:
                    RebuildPlaylists();
                    if (IsPlaylistSource) ScheduleRefresh(TimeSpan.FromMilliseconds(100));
                    break;
                case LibraryChangeKind.StatsUpdated:
                    foreach (var id in e.TrackIds)
                        if (_rows.TryGetValue(id, out var r)) r.Refresh();
                    OnPropertyChanged(nameof(SelectionStars));
                    if (_selectedSource?.IsSmart == true) ScheduleRefresh(TimeSpan.FromSeconds(2));
                    break;
                case LibraryChangeKind.TracksRemoved:
                    foreach (var id in e.TrackIds) _rows.Remove(id);
                    _queue.RemoveTracks(e.TrackIds.ToHashSet());
                    ScheduleRefresh(TimeSpan.FromMilliseconds(400));
                    break;
                case LibraryChangeKind.TracksUpdated:
                    foreach (var id in e.TrackIds)
                        if (_rows.TryGetValue(id, out var r)) r.Refresh();
                    if (NowPlayingTrack is not null && e.TrackIds.Contains(NowPlayingTrack.Id)) UpdateNowPlaying();
                    ApplyEqualizer();   // the playing or next song's own preset may have changed (an edit, its undo, a deleted preset)
                    ScheduleRefresh(TimeSpan.FromMilliseconds(600));
                    break;
                case LibraryChangeKind.TracksAdded:
                case LibraryChangeKind.Reloaded:
                    ScheduleRefresh(_isScanning ? TimeSpan.FromSeconds(1.5) : TimeSpan.FromMilliseconds(400));
                    break;
                case LibraryChangeKind.WatchFoldersChanged:
                    CurrentCdPage?.RefreshSettings();   // CDs are imported into the first one unless another folder was chosen
                    break;
            }
        });
    }

    private void ScheduleRefresh(TimeSpan delay) => _libraryRefreshTimer.Change(delay, Timeout.InfiniteTimeSpan);

    // ================= Status bar =================

    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    /// <summary>A temporary message (import progress, errors) shown instead of the totals.</summary>
    public string? Activity
    {
        get => _activity;
        set
        {
            if (Set(ref _activity, value)) UpdateStatus();
        }
    }

    private string _statusBase = "";
    private string? _sleepNote;

    private void UpdateStatus()
    {
        _statusBase = BaseStatus();
        ComposeStatus();
    }

    private string BaseStatus()
    {
        if (_activity is not null) return _activity;
        if (CurrentTilePage is { } page && _library.Count > 0) return page.StatusText;
        if (IsPodcastsSource) return Podcasts?.StatusText ?? "";
        var totals = _selectedSource?.IsDevice == true && _libraryTotals is { } library ? library : ListTotals.Of(_tracks.Select(r => r.Track));
        if (totals.Songs == 0)
            return _library.Count == 0 ? "Your library is empty. Choose Add Music Folder to get started." : "No songs";
        var prefix = ShowCoverFlow && CenterAlbum is { } a ? $"{a.Title} · " : "";
        return $"{prefix}{TimeFormat.Count(totals.Songs, "song", "songs")}, {TimeFormat.Total(TimeSpan.FromMilliseconds(totals.Ms))} total, {TimeFormat.Size(totals.Bytes)}"
               + (ShowCoverFlow ? $"   ·   {TimeFormat.Count(_library.Count, "song", "songs")} in library" : "");
    }

    private readonly record struct ListTotals(int Songs, double Ms, long Bytes)
    {
        public static ListTotals Of(IEnumerable<Track> tracks)
        {
            var (songs, ms, bytes) = (0, 0.0, 0L);
            foreach (var t in tracks)
            {
                songs++;
                ms += t.DurationMs;
                bytes += t.FileSize;
            }
            return new ListTotals(songs, ms, bytes);
        }
    }

    /// <summary>The whole library's totals, for the status line while a device's page is showing (null = not counted yet).</summary>
    private ListTotals? _libraryTotals;

    /// <summary>The status line: the totals (or a temporary message), plus the sleep timer's note while it is set.</summary>
    private void ComposeStatus()
    {
        _sleepNote = _sleep.Note;
        StatusText = _sleepNote is null ? _statusBase : $"{_statusBase}   ·   {_sleepNote}";
    }

    public void Dispose()
    {
        DisposeDevices();
        FlushEqualizerSave();   // all settings, equalizer changes made a moment ago included
        _searchTimer.Dispose();
        _libraryRefreshTimer.Dispose();
    }

    public void SaveSettings() => _settingsStore.Save(_settings);

    public AppSettings Settings => _settings;
}
