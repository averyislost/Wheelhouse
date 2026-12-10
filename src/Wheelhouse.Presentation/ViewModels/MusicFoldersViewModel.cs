using System.Collections.ObjectModel;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One watched folder in the Music Folders window.</summary>
public sealed class MusicFolderRow
{
    public MusicFolderRow(string path, int songs, bool exists)
    {
        Path = path;
        Songs = songs;
        Exists = exists;
    }

    public string Path { get; }
    /// <summary>Library songs whose file is inside this folder.</summary>
    public int Songs { get; }
    public bool Exists { get; }
    public bool IsMissing => !Exists;
    public string SongsText => TimeFormat.Count(Songs, "song", "songs");
}

/// <summary>
/// The Music Folders window: the folders Wheelhouse watches, how many library songs each holds, and which can't be
/// found. "Remove" stops watching a folder and takes its songs out of the library (files stay). Counting and removing
/// run off the UI thread (one pass over the library), so it stays quick with 50,000+ songs.
/// </summary>
public sealed class MusicFoldersViewModel : ObservableObject, IDisposable
{
    private readonly MusicLibrary _library;
    private readonly IUiServices _ui;
    private readonly Func<Task> _addFolder;
    private readonly Func<IReadOnlySet<long>>? _ipodLinked;
    private readonly Func<string, bool> _folderExists;
    private readonly Timer _refreshTimer;
    private MusicFolderRow? _selected;
    private bool _isBusy;
    private bool _isCounting;
    private int _version;
    private bool _disposed;

    /// <param name="addFolder">Asks for a folder and adds it (the main window's Add Music Folder flow).</param>
    /// <param name="ipodLinked">Library ids on an iPod Wheelhouse syncs (for the warning), or null.</param>
    /// <param name="folderExists">Whether a folder exists (tests can fake it); Directory.Exists by default.</param>
    /// <param name="isScanning">Whether a music folder check is running (Remove waits for it); call <see cref="ScanningChanged"/> when it changes.</param>
    public MusicFoldersViewModel(MusicLibrary library, IUiServices ui, Func<Task> addFolder,
        Func<IReadOnlySet<long>>? ipodLinked = null, Func<string, bool>? folderExists = null, Func<bool>? isScanning = null)
    {
        _library = library;
        _ui = ui;
        _addFolder = addFolder;
        _ipodLinked = ipodLinked;
        _folderExists = folderExists ?? Directory.Exists;
        _isScanning = isScanning ?? (() => false);
        _refreshTimer = new Timer(_ => _ui.Post(() => _ = RefreshAsync()), null, Timeout.Infinite, Timeout.Infinite);
        AddFolderCommand = new RelayCommand(() => _ = AddFolderAsync(), () => !_isBusy);
        RemoveCommand = new RelayCommand(() => _ = RemoveSelectedAsync(), () => !_isBusy && !IsScanning && _selected is not null);
        _library.Changed += OnLibraryChanged;
    }

    private readonly Func<bool> _isScanning;

    /// <summary>A music folder check is running: Remove waits (the check could add removed songs straight back).</summary>
    public bool IsScanning => _isScanning();

    /// <summary>A muted line while a scan runs, else empty.</summary>
    public string WaitText => IsScanning ? "Wait for the music folder check to finish before removing a folder." : "";

    /// <summary>Call (on the UI thread) when the scan starts or stops.</summary>
    public void ScanningChanged()
    {
        OnPropertyChanged(nameof(IsScanning));
        OnPropertyChanged(nameof(WaitText));
        RemoveCommand.RaiseCanExecuteChanged();
    }

    public ObservableCollection<MusicFolderRow> Folders { get; } = [];

    public MusicFolderRow? SelectedFolder
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value)) RemoveCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            AddFolderCommand.RaiseCanExecuteChanged();
            RemoveCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsEmpty => Folders.Count == 0;

    /// <summary>A line under the list: counting, or a hint when nothing is watched.</summary>
    public string StatusText => _isCounting ? "Counting songs…"
        : Folders.Count == 0 ? "Wheelhouse isn't watching any folders. Choose Add Folder to add your music."
        : Folders.Any(f => f.IsMissing) ? "“Not found” means the folder was moved, renamed or deleted, or its drive isn't plugged in. Its songs stay in your library until you remove the folder."
        : "";

    public RelayCommand AddFolderCommand { get; }
    public RelayCommand RemoveCommand { get; }

    /// <summary>Recounts on a background thread; only the newest count is shown.</summary>
    public async Task RefreshAsync()
    {
        if (_disposed) return;
        var version = ++_version;
        _isCounting = true;
        OnPropertyChanged(nameof(StatusText));
        var folders = _library.WatchFolders;
        var exists = _folderExists;
        var rows = await Task.Run(() => Count(folders, _library.Snapshot(), exists));
        if (version != _version || _disposed) return;
        var keep = _selected?.Path;
        Folders.Clear();
        foreach (var row in rows) Folders.Add(row);
        SelectedFolder = Folders.FirstOrDefault(f => string.Equals(f.Path, keep, StringComparison.OrdinalIgnoreCase));
        _isCounting = false;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>One pass over the library: songs under each folder (a song inside two nested folders counts for both).</summary>
    public static List<MusicFolderRow> Count(IReadOnlyList<string> folders, IReadOnlyList<Track> tracks, Func<string, bool> exists)
    {
        var prefixes = LibraryRemoval.Prefixes(folders);
        var counts = new int[folders.Count];
        foreach (var t in tracks)
            for (var i = 0; i < prefixes.Count; i++)
                if (t.Path.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase)) counts[i]++;
        return folders.Select((f, i) => new MusicFolderRow(f, counts[i], exists(f))).ToList();
    }

    /// <summary>
    /// Library ids of the songs that leave with <paramref name="folder"/>: those inside it, except songs also inside
    /// another watched folder that stays.
    /// </summary>
    public static List<long> SongsLeaving(string folder, IReadOnlyList<string> allFolders, IReadOnlyList<Track> tracks) =>
        Leaving(folder, allFolders, tracks).Ids;

    /// <summary>
    /// What removing <paramref name="folder"/> does: how many songs are inside it, the ids that leave, and the other
    /// watched folder that keeps the rest (null if none stay, or if several folders keep them).
    /// </summary>
    public static (int InFolder, List<long> Ids, string? KeptBy) Leaving(string folder, IReadOnlyList<string> allFolders, IReadOnlyList<Track> tracks)
    {
        var mine = LibraryRemoval.Prefixes([folder]);
        var others = allFolders.Where(f => !MusicLibrary.SameFolder(f, folder)).ToList();
        var otherPrefixes = LibraryRemoval.Prefixes(others);
        var inFolder = 0;
        var ids = new List<long>();
        var keepers = new HashSet<int>();
        foreach (var t in tracks)
        {
            if (!LibraryRemoval.IsUnder(t.Path, mine)) continue;
            inFolder++;
            var keeper = otherPrefixes.FindIndex(p => t.Path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (keeper < 0) ids.Add(t.Id);
            else keepers.Add(keeper);
        }
        return (inFolder, ids, keepers.Count == 1 ? others[keepers.First()] : null);
    }

    private async Task AddFolderAsync()
    {
        await _addFolder();
        await RefreshAsync();
    }

    private Task RemoveSelectedAsync() => _selected is { } row ? RemoveAsync(row) : Task.CompletedTask;

    /// <summary>Asks, then stops watching the folder and removes its songs. True if it was removed.</summary>
    public async Task<bool> RemoveAsync(MusicFolderRow row)
    {
        if (_isBusy || IsScanning) return false;
        IsBusy = true;
        try
        {
            var folders = _library.WatchFolders;
            var ipodLinked = _ipodLinked;
            var (inFolder, ids, keptBy, onIpod) = await Task.Run(() =>
            {
                var (count, leaving, kept) = Leaving(row.Path, folders, _library.Snapshot());
                return (count, leaving, kept, LibraryRemoval.AnyOnIpod(leaving, ipodLinked));
            });
            // The window closed while counting, or a scan started (it could add the songs straight back).
            if (_disposed || IsScanning) return false;
            if (!_ui.Confirm("Remove Music Folder?", LibraryRemoval.FolderMessage(row.Path, inFolder, ids.Count, keptBy, onIpod))) return false;
            _library.RemoveWatchFolder(row.Path);
            if (ids.Count > 0) await Task.Run(() => _library.Remove(ids));
            return true;
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if (_disposed || e.Kind is not (LibraryChangeKind.TracksAdded or LibraryChangeKind.TracksRemoved or LibraryChangeKind.TracksUpdated
                or LibraryChangeKind.WatchFoldersChanged or LibraryChangeKind.Reloaded)) return;
        // Many changes in a row (a scan) recount once, half a second after the last one.
        try { _refreshTimer.Change(TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { /* the window just closed */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _library.Changed -= OnLibraryChanged;
        _refreshTimer.Dispose();
    }
}
