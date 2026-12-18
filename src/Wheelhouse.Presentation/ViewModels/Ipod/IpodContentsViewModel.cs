using System.ComponentModel;
using Wheelhouse.Cd;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One playlist on the iPod, with a tick box.</summary>
public sealed class IpodContentsPlaylistViewModel(IpodContentsViewModel owner, IpodListedPlaylist playlist, bool ticked) : ObservableObject
{
    public IpodListedPlaylist Playlist { get; } = playlist;
    public string Name => string.IsNullOrWhiteSpace(Playlist.Name) ? "Untitled playlist" : Playlist.Name;
    public string Detail { get; } = IpodPageText.PlaylistLine(playlist);
    public bool IsSmart => Playlist.Kind == IpodPlaylistKind.Smart;
    /// <summary>Something can be done with it: import or remove.</summary>
    public bool CanTick => Playlist.WhyNotImport is null || Playlist.WhyNotRemove is null;
    public string? Tip => CanTick ? null : Playlist.WhyNotRemove;

    private bool _isTicked = ticked;
    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (CanTick && Set(ref _isTicked, value)) owner.PlaylistTicked(this);
        }
    }
}

/// <summary>A library playlist kept off this iPod, with "Allow again".</summary>
public sealed record IpodKeptOffViewModel(string Name, RelayCommand AllowCommand);

/// <summary>
/// The On This iPod tab (spec 2026-12-16): the iPod's playlists, the songs only it has (artist → album → song), and where
/// copied songs go. The page makes the comparison and runs what is started here. UI thread only.
/// </summary>
public sealed class IpodContentsViewModel : IpodLinesViewModel
{
    /// <summary>A search that finds up to this many songs shows them all open.</summary>
    private const int OpenAllUpTo = 300;

    private readonly IpodPageViewModel _page;
    private IpodSnapshot? _snapshot;
    private IpodContents _contents = IpodContents.Empty;
    private IReadOnlyList<IpodOverviewNode> _lines = [];
    /// <summary>What the person ticked or unticked; every other song starts unticked, as playlists do, because the same ticks
    /// also say what Remove from iPod deletes.</summary>
    private readonly Dictionary<ulong, bool> _choices = [];
    private readonly HashSet<ulong> _tickedPlaylists = [];
    /// <summary>The lines that were open before the search.</summary>
    private IReadOnlySet<string>? _openBefore;

    internal IpodContentsViewModel(IpodPageViewModel page)
    {
        _page = page;
        ImportCommand = new RelayCommand(() => _ = ImportAsync(), () => ImportOffReason is null);
        RemoveCommand = new RelayCommand(() => _ = RemoveAsync(), () => RemoveOffReason is null);
        ChangeFolderCommand = new RelayCommand(ChangeFolder);
        page.PropertyChanged += OnPageChanged;
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IpodPageViewModel.CanSync):
                RefreshButtons();
                break;
            case nameof(IpodPageViewModel.ShowsContents):
            case nameof(IpodPageViewModel.IsActive):
                RefreshFolder();   // the watched folders or another iPod's page may have changed it
                break;
        }
    }

    private bool _isWorking;
    /// <summary>The iPod is being compared with the library.</summary>
    public bool IsWorking { get => _isWorking; internal set => Set(ref _isWorking, value); }

    private bool _isReady;
    /// <summary>There is a comparison to show.</summary>
    public bool IsReady { get => _isReady; private set => Set(ref _isReady, value); }

    /// <summary>Shows a new comparison; the person's ticks stay.</summary>
    internal void Show(IpodSnapshot snapshot, IpodContents contents)
    {
        (_snapshot, _contents) = (snapshot, contents);
        // Only the playlists Wheelhouse doesn't have: one linked to a library playlist, or with the same name, is in both.
        // The iPod's own Podcasts list is left out: it can be neither imported nor removed.
        var notInLibrary = contents.Playlists.Where(p => p.LibraryPlaylist is null && p.Kind != IpodPlaylistKind.Podcasts).ToList();
        _tickedPlaylists.IntersectWith(notInLibrary.Select(p => p.Id));
        Playlists = notInLibrary.Select(p => new IpodContentsPlaylistViewModel(this, p, _tickedPlaylists.Contains(p.Id))).ToList();
        KeptOff = contents.KeptOff.Select(p => new IpodKeptOffViewModel(p.Name, new RelayCommand(() => _ = _page.AllowPlaylistAsync(p), () => _page.WhyNotRead() is null))).ToList();
        IsReady = true;
        ShowSongs();
        foreach (var name in new[] { nameof(Playlists), nameof(PlaylistsHeader), nameof(PlaylistsSummary), nameof(KeptOff), nameof(SongsHeader), nameof(HasSongs), nameof(SongsSummary) }) OnPropertyChanged(name);
        Changed();
    }

    // ---------- Playlists ----------

    public IReadOnlyList<IpodContentsPlaylistViewModel> Playlists { get; private set; } = [];
    /// <summary>Only the iPod's playlists that aren't in Wheelhouse (see <see cref="Show"/>).</summary>
    public string PlaylistsHeader => $"Playlists not in Wheelhouse ({Playlists.Count:N0})";
    /// <summary>Said instead of the list when there are none.</summary>
    public string? PlaylistsSummary => !IsReady || Playlists.Count > 0 ? null
        : _contents.Playlists.All(p => p.Kind == IpodPlaylistKind.Podcasts) ? "There are no playlists on this iPod." : "Every playlist on this iPod is in Wheelhouse already.";
    public IReadOnlyList<IpodKeptOffViewModel> KeptOff { get; private set; } = [];

    private List<IpodListedPlaylist> Ticked => Playlists.Where(p => p.IsTicked).Select(p => p.Playlist).ToList();

    /// <summary>All ticked, none, or null for some. Setting it ticks them all, or none when all were.</summary>
    public bool? AllPlaylistsTicked
    {
        get
        {
            var can = Playlists.Where(p => p.CanTick).ToList();
            var ticked = can.Count(p => p.IsTicked);
            return ticked == 0 ? false : ticked == can.Count ? true : null;
        }
        set
        {
            var on = AllPlaylistsTicked != true;
            foreach (var p in Playlists) p.IsTicked = on;
            OnPropertyChanged();
        }
    }

    internal void PlaylistTicked(IpodContentsPlaylistViewModel row)
    {
        if (row.IsTicked) _tickedPlaylists.Add(row.Playlist.Id);
        else _tickedPlaylists.Remove(row.Playlist.Id);
        Changed();
    }

    private bool _copyMissing = true;
    /// <summary>"Also copy songs that aren't in your library".</summary>
    public bool CopyMissing
    {
        get => _copyMissing;
        set
        {
            if (Set(ref _copyMissing, value)) Changed();
        }
    }

    /// <summary>What importing the ticked playlists copies besides the ticked songs ("12 songs (85 MB) will be copied…"), or what
    /// they will lack; else null.</summary>
    public string? PlaylistsNote
    {
        get
        {
            var lists = Ticked.Where(p => p.WhyNotImport is null).ToList();
            var ticked = TickedSongs.Select(x => x.Id).ToHashSet();
            var needed = _contents.NeededFor(lists).Where(id => !ticked.Contains(id)).ToList();
            if (needed.Count == 0) return null;
            return CopyMissing ? IpodPageText.WillCopy(needed.Count, Bytes(needed), FolderText) : IpodPageText.WillLack(needed.Count, _contents.NeededFor(lists.Where(p => p.CanLink)).Count > 0);
        }
    }

    // ---------- The two buttons: both lists' ticks ----------

    /// <summary>"2 playlists and 57 songs (420 MB) ticked", or null with nothing ticked.</summary>
    public string? TickedText
    {
        get
        {
            var (lists, songs) = (Ticked.Count, TickedSongs);
            if (lists == 0 && songs.Count == 0) return null;
            var parts = new List<string>();
            if (lists > 0) parts.Add(TimeFormat.Count(lists, "playlist", "playlists"));
            if (songs.Count > 0) parts.Add($"{TimeFormat.Count(songs.Count, "song", "songs")} ({TimeFormat.Size(songs.Sum(x => (long)x.Song.Size))})");
            return string.Join(" and ", parts) + " ticked";
        }
    }

    /// <summary>Imports the ticked playlists and songs in one go.</summary>
    public RelayCommand ImportCommand { get; }
    public string? ImportOffReason => WhyNotRead() ?? (Ticked is var lists && TickedSongs.Count == 0
        ? lists.Count == 0 ? "Tick the playlists or songs to import." : lists.Find(p => p.WhyNotImport is null) is null ? lists[0].WhyNotImport : null
        : null);

    /// <summary>Shows what will be imported, then imports it.</summary>
    internal Task ImportAsync()
    {
        if (ImportOffReason is not null || _snapshot is not { } snapshot) return Task.CompletedTask;
        var lists = Ticked.Where(p => p.WhyNotImport is null).ToList();
        var wanted = TickedSongs.Select(s => s.Id).ToHashSet();
        var ticked = wanted.Count;
        if (CopyMissing) wanted.UnionWith(_contents.NeededFor(lists));
        var songs = _contents.OnlyOnIpod.Where(s => wanted.Contains(s.Id)).ToList();   // the iPod's order
        if (songs.Count > 0 && !HaveFolder()) return Task.CompletedTask;
        var lacking = CopyMissing ? null : PlaylistsNote;
        if (!_page.AskWithWindow(IpodContentsActionViewModel.ForImport(_page.Name, lists, songs, songs.Count - ticked, songs.Count > 0 ? _page.ImportFolder : null, lacking))
            || ImportOffReason is not null || !_page.IsLatest(snapshot)) return Task.CompletedTask;
        return _page.ImportAsync(_page.ImportRequest(snapshot, _contents, songs.Select(s => s.Id).ToList(), lists, complete: lists.Count == 0 || CopyMissing));
    }

    /// <summary>Takes the ticked playlists and songs off the iPod in one save, after showing what will go.</summary>
    public RelayCommand RemoveCommand { get; }
    public string? RemoveOffReason => _page.WhyNotChange() ?? WhyNotRead() ?? (Ticked is var lists && TickedSongs.Count == 0
        ? lists.Count == 0 ? "Tick the playlists or songs to remove." : lists.Find(p => p.WhyNotRemove is null) is null ? lists[0].WhyNotRemove : null
        : null);

    internal Task RemoveAsync() => RemoveOffReason is not null ? Task.CompletedTask
        : _page.RemoveAsync(Ticked.Where(p => p.WhyNotRemove is null).ToList(), TickedSongs);

    // ---------- Songs ----------

    public bool HasSongs => _contents.OnlyOnIpod.Count > 0;
    public string SongsHeader => $"Songs not in Wheelhouse ({_contents.OnlyOnIpod.Count:N0})";
    /// <summary>Said instead of the list when there is nothing to copy.</summary>
    public string? SongsSummary => IsReady && !HasSongs ? "Every song on this iPod is in your library." : null;

    private string _search = "";
    public string Search
    {
        get => _search;
        set
        {
            var had = _search.Trim().Length > 0;
            if (!Set(ref _search, value ?? "")) return;
            var has = _search.Trim().Length > 0;
            if (has && !had) _openBefore = OpenLines.ToHashSet();
            if (!has && had && _openBefore is { } open)
            {
                OpenLines = open;
                _openBefore = null;
            }
            ShowSongs();
            OnPropertyChanged(nameof(AllSongsTicked));
        }
    }

    private bool IsTicked(IpodOnlySong s) => s.CanCopy && _choices.TryGetValue(s.Id, out var on) && on;

    private void ShowSongs()
    {
        var found = IpodContentsTree.Search(_contents.OnlyOnIpod, _search);
        _lines = IpodContentsTree.Make(found, IsTicked);
        if (_search.Trim().Length > 0) OpenLines = found.Count <= OpenAllUpTo ? IpodContentsTree.Parents(_lines) : new HashSet<string>();
        ShowLines(_lines);
        OnPropertyChanged(nameof(NothingFound));
    }

    public bool NothingFound => HasSongs && _lines.Count == 0;

    protected override bool TickNode(IpodOverviewNode node, bool on)
    {
        if (_page.IsSyncing) return false;
        SetTicked(node, on);
        Changed();
        return true;
    }

    private void SetTicked(IpodOverviewNode node, bool on)
    {
        foreach (var key in node.SetTicked(on)) _choices[IpodContentsTree.IdOf(key)] = on;
    }

    /// <summary>The songs on show (a search narrows them): all ticked, none, or null for some.</summary>
    public bool? AllSongsTicked
    {
        get => _lines.Where(l => l.Tickable > 0).Select(l => l.Ticked).Distinct().ToList() switch { [] => false, [var one] => one, _ => null };
        set
        {
            var on = AllSongsTicked != true;
            if (!_page.IsSyncing)
                foreach (var line in _lines) SetTicked(line, on);
            foreach (var row in Rows) row.RefreshTick();
            Changed();
        }
    }

    private List<IpodOnlySong> TickedSongs => _contents.OnlyOnIpod.Where(IsTicked).ToList();


    private long Bytes(IReadOnlyList<ulong> ids)
    {
        var wanted = ids.ToHashSet();
        return _contents.OnlyOnIpod.Where(s => wanted.Contains(s.Id)).Sum(s => (long)s.Song.Size);
    }

    // ---------- Where songs go ----------

    public RelayCommand ChangeFolderCommand { get; }
    public string FolderText => _page.ImportFolder ?? "no folder chosen yet";
    public IReadOnlyList<CdFolderLayoutOption> FolderLayouts => CdPageViewModel.AllFolderLayouts;
    public CdFolderLayoutOption? SelectedFolderLayout
    {
        get => FolderLayouts.First(o => o.Layout == IpodImportSettings.Layout(_page.Options.Settings));
        set
        {
            if (value is null || value == SelectedFolderLayout) return;
            _page.Options.Settings.IpodImportLayout = value.Layout;
            _page.Options.SaveSettings();
            RefreshFolder();
        }
    }

    /// <summary>Where the first ticked song goes inside the folder, or null. Made from the iPod's song list: names in the
    /// file itself win when it is copied, and the files aren't read for this.</summary>
    public string? ExamplePath
    {
        get
        {
            if ((_contents.OnlyOnIpod.FirstOrDefault(IsTicked) ?? _contents.OnlyOnIpod.FirstOrDefault(s => s.CanCopy)) is not { } song) return null;
            var track = new Track();
            IpodImporter.Fill(track, song.Song);
            return RipNaming.PathInside(_page.ImportFolder ?? "", IpodImporter.FileInfoFor(track),
                Path.GetExtension(song.Song.Location ?? "").ToLowerInvariant(), IpodImportSettings.Layout(_page.Options.Settings));
        }
    }

    private void ChangeFolder()
    {
        if (_page.PickImportFolder() is not { Length: > 0 } folder) return;
        _page.Options.Settings.IpodImportFolder = folder;
        _page.Options.SaveSettings();
        RefreshFolder();
    }

    /// <summary>Without any folder yet (a new library), asks for one first.</summary>
    private bool HaveFolder()
    {
        if (_page.ImportFolder is null) ChangeFolder();
        return _page.ImportFolder is not null;
    }

    private void RefreshFolder()
    {
        foreach (var name in new[] { nameof(FolderText), nameof(SelectedFolderLayout), nameof(ExamplePath), nameof(PlaylistsNote) }) OnPropertyChanged(name);
    }

    // ---------- Buttons ----------

    /// <summary>Also while the list on screen is from before the iPod was last read (after a sync, until it is compared again).</summary>
    private string? WhyNotRead() => _page.WhyNotRead() ?? (_page.IsLatest(_snapshot) ? null : IpodPageText.Reading);

    private void Changed()
    {
        foreach (var name in new[] { nameof(AllPlaylistsTicked), nameof(AllSongsTicked), nameof(PlaylistsNote), nameof(TickedText), nameof(ExamplePath) }) OnPropertyChanged(name);
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        foreach (var name in new[] { nameof(ImportOffReason), nameof(RemoveOffReason) }) OnPropertyChanged(name);
        ImportCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
        foreach (var row in KeptOff) row.AllowCommand.RaiseCanExecuteChanged();
    }
}
