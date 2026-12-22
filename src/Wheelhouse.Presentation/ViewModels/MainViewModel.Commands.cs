using System.Collections.ObjectModel;
using System.Globalization;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    // ================= Up Next =================

    public ObservableCollection<QueueItemViewModel> UpNext { get; }

    public bool ShowUpNext
    {
        get => _settings.ShowUpNext;
        set
        {
            if (_settings.ShowUpNext == value) return;
            _settings.ShowUpNext = value;
            OnPropertyChanged();
        }
    }

    public string UpNextHeader => _queue.Shuffle && !_queue.InOrder ? "SHUFFLING" : (string.IsNullOrEmpty(_queue.ContextName) ? "NEXT" : "NEXT FROM " + _queue.ContextName.ToUpperInvariant());

    public bool HasUpNext => UpNext.Count > 0;

    private void RebuildUpNext()
    {
        UpNext.Clear();
        var i = 0;
        foreach (var (id, queued) in _queue.Upcoming(200))
        {
            var t = FindTrack(id);
            if (t is not null) UpNext.Add(new QueueItemViewModel(i, t, queued));
            i++;
        }
        OnPropertyChanged(nameof(UpNextHeader));
        OnPropertyChanged(nameof(HasUpNext));
    }

    /// <summary>Called by the view when a song is dragged to a new place in Up Next.</summary>
    public void MoveUpNext(int from, int to) => _queue.MoveUpcoming(from, to);

    // ================= Undo =================

    public bool CanUndo => _editor.CanUndo;
    public string UndoLabel => _editor.UndoDescription is { } d ? "Undo " + d : "Undo";

    // ================= Theme =================

    public bool IsDarkTheme
    {
        get => _settings.Theme == AppTheme.Dark;
        set
        {
            var theme = value ? AppTheme.Dark : AppTheme.Light;
            if (_settings.Theme == theme) return;
            _settings.Theme = theme;
            OnPropertyChanged();
            ThemeChanged?.Invoke(this, theme);
        }
    }

    public event EventHandler<AppTheme>? ThemeChanged;

    // ================= What the menu bar can do right now =================

    /// <summary>Play/Pause would do something: a song is loaded, or there is one to start (the selection, the list,
    /// Cover Flow's centre album, the CD on screen). Mirrors <see cref="PlayPause"/>.</summary>
    public bool CanPlayPause =>
        HasNowPlaying || _queue.Current != 0 || (IsCdPlayerShown ? CurrentCdPlayer!.CanPlay : CurrentTilePage is { IsEmpty: false } || HasSelection || _tracks.Count > 0 || (ShowCoverFlow && CenterAlbum is not null));

    /// <summary>Show in File Explorer has a song to show: the selected one, else the one playing (a CD's song has no file).</summary>
    public bool CanShowInExplorer => HasSelection || (HasNowPlaying && !CdTracks.IsCd(NowPlayingId));

    /// <summary>Keeps <see cref="CanPlayPause"/> and <see cref="CanShowInExplorer"/> up to date (called once, from the constructor).</summary>
    private void TrackMenuState() => PropertyChanged += (_, e) =>
    {
        if (e.PropertyName is nameof(HasNowPlaying) or nameof(NowPlayingId) or nameof(HasSelection) or nameof(IsListEmpty) or nameof(CenterAlbum) or nameof(ShowCoverFlow)
            or nameof(CurrentTilePage) or nameof(StatusText))
        {
            OnPropertyChanged(nameof(CanPlayPause));
            OnPropertyChanged(nameof(CanShowInExplorer));
        }
    };

    // ================= Commands =================

    public RelayCommand PlayPauseCommand { get; private set; } = null!;
    public RelayCommand PlaybackSettingsCommand { get; private set; } = null!;
    public RelayCommand ToggleVisualizerCommand { get; private set; } = null!;
    public RelayCommand ToggleSmoothScrollingCommand { get; private set; } = null!;
    public RelayCommand NewSmartPlaylistCommand { get; private set; } = null!;
    public RelayCommand EditSmartPlaylistCommand { get; private set; } = null!;
    public RelayCommand NextCommand { get; private set; } = null!;
    public RelayCommand PreviousCommand { get; private set; } = null!;
    public RelayCommand ToggleShuffleCommand { get; private set; } = null!;
    public RelayCommand CycleRepeatCommand { get; private set; } = null!;
    public RelayCommand ToggleUpNextCommand { get; private set; } = null!;
    public RelayCommand ShowCoverFlowCommand { get; private set; } = null!;
    public RelayCommand ShowBrowserCommand { get; private set; } = null!;
    public RelayCommand PlayRowCommand { get; private set; } = null!;
    public RelayCommand PlayAlbumCommand { get; private set; } = null!;
    public RelayCommand PlaySelectedCommand { get; private set; } = null!;
    public RelayCommand PlayNextCommand { get; private set; } = null!;
    public RelayCommand AddToUpNextCommand { get; private set; } = null!;
    public RelayCommand PlayFromUpNextCommand { get; private set; } = null!;
    public RelayCommand RemoveFromUpNextCommand { get; private set; } = null!;
    public RelayCommand ClearUpNextCommand { get; private set; } = null!;
    public RelayCommand GetInfoCommand { get; private set; } = null!;
    public RelayCommand SetRatingCommand { get; private set; } = null!;
    public RelayCommand UndoCommand { get; private set; } = null!;
    public RelayCommand ShowInExplorerCommand { get; private set; } = null!;
    public RelayCommand AddMusicFolderCommand { get; private set; } = null!;
    public RelayCommand RescanCommand { get; private set; } = null!;
    public RelayCommand NewPlaylistCommand { get; private set; } = null!;
    public RelayCommand NewPlaylistFromSelectionCommand { get; private set; } = null!;
    public RelayCommand AddToPlaylistCommand { get; private set; } = null!;
    public RelayCommand RemoveFromPlaylistCommand { get; private set; } = null!;
    public RelayCommand RenamePlaylistCommand { get; private set; } = null!;
    public RelayCommand DeletePlaylistCommand { get; private set; } = null!;
    public RelayCommand ToggleThemeCommand { get; private set; } = null!;
    public RelayCommand CoverFlowStepCommand { get; private set; } = null!;
    public RelayCommand FocusNowPlayingCommand { get; private set; } = null!;

    private void CreateCommands()
    {
        PlayPauseCommand = new RelayCommand(PlayPause);
        PlaybackSettingsCommand = new RelayCommand(OpenPlaybackSettings);
        ToggleVisualizerCommand = new RelayCommand(() => ShowVisualizer = !ShowVisualizer);
        ToggleSmoothScrollingCommand = new RelayCommand(() => SmoothScrolling = !SmoothScrolling);
        NextCommand = new RelayCommand(Next);
        PreviousCommand = new RelayCommand(Previous);
        ToggleShuffleCommand = new RelayCommand(() => Shuffle = !Shuffle);
        CycleRepeatCommand = new RelayCommand(() => Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off });
        ToggleUpNextCommand = new RelayCommand(() => ShowUpNext = !ShowUpNext);
        ShowCoverFlowCommand = new RelayCommand(() =>
        {
            if (!ShowCoverFlow) _openingView = true;
            SetViewMode(LibraryViewMode.CoverFlow);
        });
        ShowBrowserCommand = new RelayCommand(() =>
        {
            if (!ShowBrowser) _openingView = true;
            SetViewMode(LibraryViewMode.Browser);
        });
        PlayRowCommand = new RelayCommand(p => PlayRow(p as TrackRowViewModel));
        PlayAlbumCommand = new RelayCommand(p => PlayAlbum(p as AlbumViewModel ?? CenterAlbum));
        PlaySelectedCommand = new RelayCommand(() =>
        {
            if (CurrentTilePage is { } page) page.PlayWhatIsHere();
            else PlayRow(_selectedRows.OfType<TrackRowViewModel>().FirstOrDefault());
        });
        PlayNextCommand = new RelayCommand(() => QueueSelection(next: true));
        AddToUpNextCommand = new RelayCommand(() => QueueSelection(next: false));
        PlayFromUpNextCommand = new RelayCommand(p =>
        {
            if (p is not QueueItemViewModel item) return;
            _queue.MoveUpcoming(item.Index, 0);
            Next();
        });
        RemoveFromUpNextCommand = new RelayCommand(p =>
        {
            if (p is QueueItemViewModel item) _queue.RemoveUpcomingAt(item.Index);
        });
        ClearUpNextCommand = new RelayCommand(() => _queue.ClearUpcoming());
        GetInfoCommand = new RelayCommand(GetInfo, () => CanEditSelection);
        SetRatingCommand = new RelayCommand(p => _ = SetRatingAsync(Convert.ToInt32(p, CultureInfo.InvariantCulture)));
        UndoCommand = new RelayCommand(() => _ = UndoAsync(), () => CanUndo);
        ShowInExplorerCommand = new RelayCommand(() =>
        {
            var t = SelectedTrackList().FirstOrDefault() ?? _nowPlaying;
            if (t is not null && !CdTracks.IsCd(t.Id)) _ui.RevealInExplorer(t.Path);
        });
        AddMusicFolderCommand = new RelayCommand(() => _ = AddMusicFolderAsync());
        RescanCommand = new RelayCommand(() => _ = ScanAsync(_library.WatchFolders, "Checking your music folders"), () => !_isScanning);
        NewPlaylistCommand = new RelayCommand(() => NewPlaylist("Untitled Playlist", []));
        NewPlaylistFromSelectionCommand = new RelayCommand(() => NewPlaylist("Untitled Playlist", SelectedTrackList().Select(t => t.Id).ToList()));
        NewSmartPlaylistCommand = new RelayCommand(NewSmartPlaylist);
        EditSmartPlaylistCommand = new RelayCommand(p => EditSmartPlaylist(p as SourceItem ?? _selectedSource));
        AddToPlaylistCommand = new RelayCommand(p =>
        {
            if (p is not SourceItem { CanAcceptSongs: true } target) return;
            AddToPlaylist(target, SelectedTrackList().Select(t => t.Id).ToList());
        });
        RemoveFromPlaylistCommand = new RelayCommand(() =>
        {
            if (_selectedSource is not { Kind: SourceKind.Playlist } source) return;
            var ids = SelectedTrackList().Select(t => t.Id).ToList();
            if (ids.Count > 0) _library.RemoveFromPlaylist(source.PlaylistId, ids);
        });
        RenamePlaylistCommand = new RelayCommand(p =>
        {
            if ((p as SourceItem ?? _selectedSource) is not { IsPlaylist: true } item) return;
            var name = _ui.Prompt("Rename Playlist", "New name:", item.Name);
            if (!string.IsNullOrWhiteSpace(name)) _library.RenamePlaylist(item.PlaylistId, name);
        });
        DeletePlaylistCommand = new RelayCommand(p =>
        {
            if ((p as SourceItem ?? _selectedSource) is not { IsPlaylist: true } item) return;
            if (_ui.Confirm("Delete Playlist", $"Delete the playlist “{item.Name}”? The songs stay in your library.")) _library.DeletePlaylist(item.PlaylistId);
        });
        ToggleThemeCommand = new RelayCommand(() => IsDarkTheme = !IsDarkTheme);
        CoverFlowStepCommand = new RelayCommand(p => CoverFlowIndex += Convert.ToInt32(p, CultureInfo.InvariantCulture));
        FocusNowPlayingCommand = new RelayCommand(() =>
        {
            if (_nowPlaying is null) return;
            if (CdOf(_nowPlaying.Id) is { } cd)
            {
                // Its page shows it, unless the CD is being imported (and then it isn't playing).
                Show(cd.Player, import: false);
                cd.Player.Focus(_nowPlaying.Id);
                return;
            }
            if (!IsMusicSource) SelectedSource = MusicSource;
            if (ShowCoverFlow)
            {
                var idx = _albums.ToList().FindIndex(a => a.Key == _nowPlaying.AlbumKey);
                if (idx >= 0) CoverFlowIndex = idx;
            }
            NowPlayingFocusRequested?.Invoke(this, _nowPlaying.Id);
        });
        CreateLibraryCommands();
        CreateAccentCommands();
        CreateDisplayCommands();
        CreateEqualizerCommands();
        CreateMiniPlayerCommands();
        TrackMenuState();
    }

    /// <summary>Asks the view to scroll the list to a song.</summary>
    public event EventHandler<long>? NowPlayingFocusRequested;

    /// <summary>Another list was just opened (Cover Flow, one of its albums, or the browser) and is in <see cref="Tracks"/>:
    /// the view goes to this song, or to the top if null, at once, before the list is painted.</summary>
    public event EventHandler<long?>? ListOpened;

    private void QueueSelection(bool next) => QueueTracks(SelectedTrackList(), next);

    /// <summary>Play Next / Add to Up Next, also for a CD's songs.</summary>
    internal void QueueTracks(IReadOnlyList<Track> tracks, bool next)
    {
        var ids = tracks.Select(t => t.Id).ToList();
        if (ids.Count == 0) return;
        if (_queue.Current == 0)
        {
            // Nothing playing: just play them.
            PlayFrom(tracks, 0, "Up Next");
            return;
        }
        if (next) _queue.PlayNext(ids);
        else _queue.AddToUpNext(ids);
        ShowUpNext = true;
    }

    private async void GetInfo()
    {
        if (CanEditSelection) await GetInfoAsync(SelectedTrackList());
    }

    private async Task GetInfoAsync(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        var vm = new GetInfoViewModel(tracks, Equalizer.PresetNames);
        if (!_ui.ShowGetInfo(vm)) return;
        var edit = vm.BuildEdit();
        if (edit.IsEmpty) return;
        await SaveEditAsync(tracks.Select(t => t.Id).ToList(), edit);
    }

    private Task SaveEditAsync(IReadOnlyList<long> ids, TagEdit edit) =>
        SaveAsync(edit.ChangesTags ? $"Saving changes to {TimeFormat.Count(ids.Count, "song", "songs")}…" : null, () => _editor.ApplyAsync(ids, edit));

    /// <summary>Runs an edit with a note while it saves and a message if it fails. Null = nothing was saved.</summary>
    private async Task<TagEditResult?> SaveAsync(string? activity, Func<Task<TagEditResult>> save)
    {
        Activity = activity;
        TagEditResult result;
        try
        {
            result = await save();
        }
        catch (Exception ex)
        {
            Activity = null;
            _ui.ShowError("Couldn't save changes", ex.Message);
            return null;
        }
        Activity = null;
        ReportFailures(result, "Some files couldn't be updated");
        UndoCommand.RaiseCanExecuteChanged();
        return result;
    }

    private async Task SetRatingAsync(int stars)
    {
        // The list keeps its selection while an iPod's or CD's page is in front: songs nobody sees aren't changed.
        var ids = CanEditSelection ? SelectedTrackList().Select(t => t.Id).ToList() : [];
        if (ids.Count == 0 && _nowPlaying is not null && !CdTracks.IsCd(_nowPlaying.Id)) ids.Add(_nowPlaying.Id);
        await RateAsync(ids, stars);   // the same edit as clicking the stars in a row
    }

    private async Task UndoAsync()
    {
        if (!_editor.CanUndo) return;
        Activity = "Undoing…";
        var result = await _editor.UndoAsync();
        Activity = null;
        if (result is not null) ReportFailures(result, "Some files couldn't be restored");
    }

    private void ReportFailures(TagEditResult result, string title)
    {
        if (result.Failures.Count == 0) return;
        var lines = result.Failures.Take(8).Select(f => $"• {Path.GetFileName(f.path)}: {f.error}");
        var more = result.Failures.Count > 8 ? $"\n…and {result.Failures.Count - 8} more." : "";
        _ui.ShowError(title, "These files may be read-only or open in another program. The library still shows your changes.\n\n" + string.Join("\n", lines) + more);
    }

    private void NewSmartPlaylist()
    {
        var editor = new SmartPlaylistEditorViewModel(_library, _ui, "Untitled Smart Playlist", null, isNew: true);
        if (!_ui.ShowSmartPlaylistEditor(editor)) return;
        var playlist = _library.CreatePlaylist(editor.Name.Trim(), editor.ToRules());
        var item = Playlists.FirstOrDefault(p => p.PlaylistId == playlist.Id);
        if (item is not null) SelectedSource = item;
    }

    private void EditSmartPlaylist(SourceItem? item)
    {
        if (item is not { IsSmart: true }) return;
        var playlist = _library.Playlists.FirstOrDefault(p => p.Id == item.PlaylistId);
        if (playlist is null) return;
        var editor = new SmartPlaylistEditorViewModel(_library, _ui, playlist.Name, playlist.Rules, isNew: false);
        if (!_ui.ShowSmartPlaylistEditor(editor)) return;
        _library.SetSmartRules(playlist.Id, editor.ToRules());
        if (editor.Name.Trim() != playlist.Name) _library.RenamePlaylist(playlist.Id, editor.Name);
        if (_selectedSource?.PlaylistId == playlist.Id) ScheduleRefresh(TimeSpan.Zero);
    }

    /// <summary>Asks for a name, then makes a playlist of these songs and opens it.</summary>
    private void NewPlaylist(string suggestedName, IReadOnlyList<long> ids)
    {
        var name = _ui.Prompt("New Playlist", "Playlist name:", suggestedName);
        if (string.IsNullOrWhiteSpace(name)) return;
        var playlist = _library.CreatePlaylist(name);
        if (ids.Count > 0) _library.AddToPlaylist(playlist.Id, ids);
        var item = Playlists.FirstOrDefault(p => p.PlaylistId == playlist.Id);
        if (item is not null) SelectedSource = item;
    }

    // ================= Importing =================

    public bool IsScanning
    {
        get => _isScanning;
        internal set   // internal: the self-test sets it to check that removing waits for a scan
        {
            if (!Set(ref _isScanning, value)) return;
            ScanProgressed(0, 0);
            RescanCommand.RaiseCanExecuteChanged();
            RemoveFromLibraryCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Adds folders (watched from now on) and loose files (e.g. dropped on the window).</summary>
    public async Task ImportAsync(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var folders = list.Where(Directory.Exists).ToList();
        var files = list.Where(File.Exists).ToList();
        foreach (var f in folders) _library.AddWatchFolder(f);
        if (folders.Count > 0) await ScanAsync(folders, "Adding music");
        if (files.Count > 0) await ScanFilesAsync(files);
    }

    public async Task ScanAsync(IReadOnlyList<string> folders, string verb)
    {
        if (folders.Count == 0 || _isScanning) return;
        IsScanning = true;
        var progress = new Progress<ScanProgress>(p =>
        {
            Activity = !_isScanning || p.Finished ? _activity :
                p.FilesProcessed == 0 ? $"{verb}… found {p.FilesFound:N0} files" : $"{verb}… {p.FilesProcessed:N0} of {p.FilesFound:N0} files";
            if (_isScanning) ScanProgressed(p.FilesFound, p.FilesProcessed);   // the taskbar button's bar
        });
        try
        {
            var result = await _scanner.ScanFoldersAsync(folders, progress);
            Activity = Summary(result);
            ClearActivityLater(6);
        }
        catch (Exception ex)
        {
            Activity = $"{verb} stopped: {ex.Message}";
            ClearActivityLater(8);
        }
        finally
        {
            IsScanning = false;
            RaiseLibraryEmptyChanged();
            Refresh();
        }
    }

    private async Task ScanFilesAsync(IReadOnlyList<string> files)
    {
        IsScanning = true;
        try
        {
            var result = await _scanner.ScanFilesAsync(files);
            Activity = Summary(result);
            ClearActivityLater(6);
        }
        finally
        {
            IsScanning = false;
            Refresh();
        }
    }

    /// <summary>Called when the folder watcher applied changes it noticed on its own.</summary>
    public void OnWatcherApplied(ScanProgress result)
    {
        Activity = Summary(result);
        ClearActivityLater(5);
    }

    private static string Summary(ScanProgress r)
    {
        var parts = new List<string>();
        if (r.Added > 0) parts.Add($"added {TimeFormat.Count(r.Added, "song", "songs")}");
        if (r.Updated > 0) parts.Add($"updated {r.Updated:N0}");
        if (r.Removed > 0) parts.Add($"removed {r.Removed:N0} missing");
        if (parts.Count == 0) return "Your library is up to date.";
        var text = string.Join(", ", parts) + ".";
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}
