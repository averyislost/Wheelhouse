using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>Which column of the column browser an item was picked from.</summary>
public enum BrowserColumn { Genre, Artist, Album }

/// <summary>An item right-clicked in the column browser (the parameter of the browser's Play and Remove commands).</summary>
public sealed record BrowserTarget(BrowserColumn Column, BrowserItem Item);

/// <summary>Removing songs and folders from the library, playing a browser item, and the Music Folders window.</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// Removes songs from the library after asking. Parameter: null = the selected songs; an <see cref="AlbumViewModel"/>
    /// = that album (Cover Flow); a <see cref="BrowserTarget"/> = that artist or album in the column browser (not "All").
    /// </summary>
    public RelayCommand RemoveFromLibraryCommand { get; private set; } = null!;

    /// <summary>Plays the songs of a <see cref="BrowserTarget"/> (an artist or album in the column browser).</summary>
    public RelayCommand PlayBrowserItemCommand { get; private set; } = null!;

    /// <summary>Opens the Music Folders window.</summary>
    public RelayCommand MusicFoldersCommand { get; private set; } = null!;

    /// <summary>
    /// Library song ids that are on an iPod Wheelhouse syncs (the app reads its saved device records). Called off the
    /// UI thread. Null = no iPods known, so no iPod sentence is added.
    /// </summary>
    public Func<IReadOnlySet<long>>? IpodLinkedSongs { get; set; }

    private void CreateLibraryCommands()
    {
        RemoveFromLibraryCommand = new RelayCommand(p => _ = RemoveFromLibraryAsync(p), CanRemoveFromLibrary);
        PlayBrowserItemCommand = new RelayCommand(p => _ = PlayBrowserItemAsync(p as BrowserTarget),
            p => p is BrowserTarget { Item.Value: not null });
        MusicFoldersCommand = new RelayCommand(OpenMusicFolders);
    }

    /// <summary>
    /// Not while a music folder check (scan) is running: the scan could add a removed song straight back with a new id.
    /// Not while another removal is asking or running.
    /// </summary>
    private bool CanRemoveFromLibrary(object? p) => !_isScanning && !_isRemoving && p switch
    {
        null => HasSelection,
        AlbumViewModel => true,
        LibraryTile tile => tile.Kind != TileKind.Genre,
        BrowserTarget b => b.Item.Value is not null && b.Column != BrowserColumn.Genre,
        _ => false,
    };

    private bool _isRemoving;

    private void SetRemoving(bool value)
    {
        _isRemoving = value;
        RemoveFromLibraryCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Asks, then removes. Returns how many songs were removed (0 if cancelled or nothing to remove). An artist or album
    /// (browser or Cover Flow) means the whole artist or album in the library: the search and genre don't narrow it.
    /// </summary>
    internal async Task<int> RemoveFromLibraryAsync(object? target)
    {
        if (!CanRemoveFromLibrary(target)) return 0;
        SetRemoving(true);
        try
        {
            var selected = target is null ? SelectedTrackList() : null;
            var artist = _selectedArtist?.Value;
            var (songs, what, severalArtists) = await Task.Run(() =>
                selected is not null ? (selected, null, false) : LibraryRemoval.WholeTarget(_library.Snapshot(), target!, artist));
            if (songs.Count == 0) return 0;
            var ids = songs.Select(t => t.Id).Distinct().ToList();
            var linked = IpodLinkedSongs;
            var watched = _library.WatchFolders;
            var recycler = Recycler;
            var canRecycle = CanRecycle;
            var (onIpod, stillInFolder, files) = await Task.Run(() =>
            {
                var ipod = LibraryRemoval.AnyOnIpod(ids, linked);
                var roots = LibraryRemoval.Prefixes(watched).Where(Directory.Exists).ToList();
                var stays = songs.Any(t => LibraryRemoval.IsUnder(t.Path, roots) && File.Exists(t.Path));
                return (ipod, stays, recycler is null ? RemovalFiles.Empty : RemovalFiles.Sort(songs, canRecycle, recycler.RecycleBinRoom, recycler.VolumeOf));
            });
            if (_isScanning)
            {
                Activity = LibraryRemoval.WaitForScan;
                ClearActivityLater(4);
                return 0;
            }

            var choice = RemoveChoice.Cancel;
            if (recycler is not null && files.Recyclable.Count > 0)
                choice = _ui.AskRemoveFromLibrary(LibraryRemoval.RecycleTitle(ids.Count, what),
                    LibraryRemoval.RecycleMessage(ids.Count, what, onIpod, stillInFolder, severalArtists, files.NoRecycleBin.Count, files.TooBig.Count),
                    cancelIsDefault: FileRecycling.IsBigRemoval(ids.Count, files.RecyclableBytes));
            else if (_ui.Confirm("Remove from Library?", LibraryRemoval.SongsMessage(ids.Count, what, onIpod, stillInFolder, severalArtists)
                         + LibraryRemoval.NotTriedSentences(files.NoRecycleBin.Count, files.TooBig.Count, files.AllFiles)))
                choice = RemoveChoice.LibraryOnly;
            if (choice == RemoveChoice.Cancel) return 0;

            // The songs leave the library and Up Next first, which also lets go of the next song the player has
            // opened in advance, so only the song actually playing is "in use". Every chosen song leaves, also those
            // whose file then can't be moved. The folder watcher may see the deletions; removing twice is harmless.
            var removed = await Task.Run(() =>
            {
                _library.Remove(ids);
                return ids.Count(id => _library.Get(id) is null);
            });
            _queue.RemoveTracks(ids.ToHashSet());   // at once, not when the library's event arrives (harmless twice)
            if (choice == RemoveChoice.RecycleBin && recycler is not null)
            {
                var (recycled, folders) = await Task.Run(() =>
                {
                    var result = recycler.Recycle(files.Recyclable);
                    return (result, FileRecycling.TidyFolders(result.Recycled, watched, recycler));
                });
                LastRemovalFolders = folders;
                ReportRecycled(removed, recycled, files, folders.Count);
            }
            else if (removed > 0)
            {
                Activity = $"Removed {TimeFormat.Count(removed, "song", "songs")} from your library.";
                ClearActivityLater(4);
            }
            return removed;
        }
        finally
        {
            SetRemoving(false);
        }
    }

    /// <summary>The emptied album folders the last Recycle Bin removal moved too (for tests).</summary>
    internal IReadOnlyList<string> LastRemovalFolders { get; private set; } = [];

    /// <summary>The status line, or a message with the files that couldn't be moved.</summary>
    private void ReportRecycled(int removed, RecycleResult recycled, RemovalFiles files, int folders)
    {
        var left = recycled.Failed.Concat(files.NotTried).ToList();
        if (left.Count == 0)
        {
            if (removed == 0 && recycled.Recycled.Count == 0) return;
            Activity = LibraryRemoval.RecycledText(removed, recycled.Recycled.Count, folders);
            ClearActivityLater(5);
            return;
        }
        _ui.ShowMessageWithList("Some Files Weren't Moved", LibraryRemoval.PartlyRecycledMessage(removed, left.Count, folders,
            left.Count(f => f.Why == RecycleFailure.DeletedNotRecycled)),
            LibraryRemoval.FilesListHeader(left.Count), left.Select(f => LibraryRemoval.FailureLine(f.Path, f.Why)).ToList());
    }

    /// <summary>Moves files to the Recycle Bin (never deletes). Null = the Recycle Bin choice isn't offered (tests, practice mode).</summary>
    public IFileRecycler? Recycler { get; set; }

    /// <summary>Whether a file's drive has a Recycle Bin (local fixed drive). Tests replace it so they don't depend on the machine.</summary>
    public Func<string, bool> CanRecycle { get; set; } = FileRecycling.IsOnLocalFixedDrive;

    /// <summary>The songs a column-browser item plays: what selecting it would list (search and the columns to its left apply).</summary>
    private Task<List<Track>> BrowserSongsAsync(BrowserTarget target)
    {
        var search = _searchText;
        var genre = _selectedGenre?.Value;
        var artist = target.Column == BrowserColumn.Artist ? target.Item.Value : _selectedArtist?.Value;
        var album = target.Column == BrowserColumn.Album ? target.Item.Value : null;
        if (target.Column == BrowserColumn.Genre) (genre, artist) = (target.Item.Value, null);
        return Task.Run(() => BrowserSongs(_library.Snapshot(), search, genre, artist, album));
    }

    /// <summary>Songs matching the search and the given column values (null = any), in album order.</summary>
    public static List<Track> BrowserSongs(IReadOnlyList<Track> tracks, string search, string? genre, string? artist, string? album)
    {
        static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        var matching = LibraryQuery.Search(tracks, search)
            .Where(t => (genre is null || Same(t.Genre, genre)) && (artist is null || Same(t.EffectiveAlbumArtist, artist))
                        && (album is null || Same(t.Album, album)));
        return LibraryQuery.Albums(matching).SelectMany(a => a.Tracks).ToList();
    }

    private async Task PlayBrowserItemAsync(BrowserTarget? target)
    {
        if (target?.Item.Value is not { } name) return;
        var songs = await BrowserSongsAsync(target);
        PlayFrom(songs, 0, name);
    }

    private void OpenMusicFolders()
    {
        using var folders = new MusicFoldersViewModel(_library, _ui, AddMusicFolderAsync, IpodLinkedSongs, isScanning: () => _isScanning);
        void OnChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IsScanning)) folders.ScanningChanged();
        }
        PropertyChanged += OnChanged;
        try
        {
            _ = folders.RefreshAsync();
            _ui.ShowMusicFolders(folders);
        }
        finally
        {
            PropertyChanged -= OnChanged;
        }
    }

    /// <summary>Asks for a folder, then adds and scans it (the ⋯ menu, Ctrl+O and the Music Folders window).</summary>
    public async Task AddMusicFolderAsync()
    {
        var folder = _ui.PickFolder("Choose a folder with your music");
        if (folder is not null) await ImportAsync(new[] { folder });
    }
}

/// <summary>
/// The music files of songs being removed: those that may go to the Recycle Bin (local fixed drive, and they fit in
/// that drive's Recycle Bin), those on a drive with none, and those that don't fit. Files already missing are in none
/// (the songs just leave the library). <see cref="RecyclableBytes"/> is the size of the recyclable ones.
/// </summary>
public sealed record RemovalFiles(IReadOnlyList<string> Recyclable, IReadOnlyList<string> NoRecycleBin, IReadOnlyList<string> TooBig, long RecyclableBytes)
{
    public static readonly RemovalFiles Empty = new([], [], [], 0);

    /// <summary>Every file that stays where it is without being tried, with the reason.</summary>
    public IEnumerable<(string Path, RecycleFailure Why)> NotTried =>
        NoRecycleBin.Select(p => (p, RecycleFailure.NoRecycleBin)).Concat(TooBig.Select(p => (p, RecycleFailure.TooBig)));

    public int AllFiles => Recyclable.Count + NoRecycleBin.Count + TooBig.Count;

    /// <summary>
    /// Sorts the files. Per drive, the files' total size must fit in that drive's Recycle Bin (<see cref="FileRecycling.Fits"/>
    /// with <paramref name="room"/>); if not, or the room can't be told, none of that drive's files are offered.
    /// </summary>
    public static RemovalFiles Sort(IEnumerable<Track> songs, Func<string, bool> canRecycle, Func<string, long?> room, Func<string, string>? volumeOf = null)
    {
        volumeOf ??= p => Path.GetPathRoot(Path.GetFullPath(p)) ?? "";
        var no = new List<string>();
        var byDrive = new Dictionary<string, List<(string Path, long Bytes)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in songs.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path)) continue;   // also never a folder
            if (!canRecycle(path))
            {
                no.Add(path);
                continue;
            }
            long bytes;
            try { bytes = new FileInfo(path).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var drive = volumeOf(path);
            if (!byDrive.TryGetValue(drive, out var list)) byDrive[drive] = list = [];
            list.Add((path, bytes));
        }
        var yes = new List<string>();
        var tooBig = new List<string>();
        long total = 0;
        foreach (var files in byDrive.Values)
        {
            var bytes = files.Sum(f => f.Bytes);
            if (FileRecycling.Fits(bytes, room(files[0].Path)))
            {
                yes.AddRange(files.Select(f => f.Path));
                total += bytes;
            }
            else tooBig.AddRange(files.Select(f => f.Path));
        }
        return new RemovalFiles(yes, no, tooBig, total);
    }
}

/// <summary>The wording and path rules for removing songs and music folders from the library.</summary>
public static class LibraryRemoval
{
    /// <summary>The title of the three-way question: "Remove 12 songs?", "Remove the album “Blue”?".</summary>
    public static string RecycleTitle(int count, string? what) =>
        what is null ? $"Remove {TimeFormat.Count(count, "song", "songs")}?" : $"Remove {what}?";

    /// <summary>The three-way question: [Move to Recycle Bin] [Remove from Library Only] [Cancel]. Paragraphs split by a blank line.</summary>
    public static string RecycleMessage(int count, string? what, bool onIpod, bool stillInFolder, bool severalArtists, int noRecycleBin, int tooBig = 0)
    {
        var one = count == 1;
        var songs = TimeFormat.Count(count, "song", "songs");
        var first = what is null
            ? (one ? "This song will be removed from your library." : $"These {songs} will be removed from your library.")
            : $"{songs}{(severalArtists ? ", by several artists," : "")} will be removed from your library.";
        first += one ? " Its play count and rating in Wheelhouse are lost." : " Their play counts and ratings in Wheelhouse are lost.";
        var parts = new List<string>
        {
            first,
            one ? "Do you also want to move the music file to the Recycle Bin? You can restore it from there if you change your mind."
                : "Do you also want to move the music files to the Recycle Bin? You can restore them from there if you change your mind.",
        };
        // Some files are always offered here, so these say "K of the files".
        if (noRecycleBin > 0) parts.Add(NotTriedSentence(noRecycleBin, int.MaxValue, tooBig: false));
        if (tooBig > 0) parts.Add(NotTriedSentence(tooBig, int.MaxValue, tooBig: true));
        var only = one ? "If you choose Remove from Library Only, the file stays where it is." : "If you choose Remove from Library Only, the files stay where they are.";
        if (stillInFolder)
            only += one
                ? " It's in one of your music folders, so it comes back the next time Wheelhouse checks that folder. To stop that, remove the folder in ⋯ > Music Folders."
                : " Files still in one of your music folders come back the next time Wheelhouse checks that folder. To stop that, remove the folder in ⋯ > Music Folders.";
        parts.Add(only);
        if (onIpod) parts.Add(IpodSentence(one));
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Added to the plain question (when none of the files can go to the Recycle Bin): why they stay. Empty if all files
    /// are missing. Starts with a space.
    /// </summary>
    public static string NotTriedSentences(int noRecycleBin, int tooBig, int allFiles) =>
        (noRecycleBin > 0 ? " " + NotTriedSentence(noRecycleBin, allFiles, tooBig: false) : "")
        + (tooBig > 0 ? " " + NotTriedSentence(tooBig, allFiles, tooBig: true) : "");

    /// <summary>"The files are …" when it's all of them, else "K of the files are …".</summary>
    private static string NotTriedSentence(int count, int allFiles, bool tooBig)
    {
        var why = tooBig ? "too big for the Recycle Bin" : "on a network or removable drive, which has no Recycle Bin";
        if (count >= allFiles) return count == 1 ? $"The file is {why}, so it stays where it is." : $"The files are {why}, so they stay where they are.";
        return count == 1 ? $"1 of the files is {why}, so it stays where it is." : $"{count:N0} of the files are {why}, so they stay where they are.";
    }

    private static string Folders(int folders) => TimeFormat.Count(folders, "emptied album folder", "emptied album folders");

    /// <summary>The status line after a Recycle Bin removal where every file went (and <paramref name="folders"/> emptied album folders).</summary>
    public static string RecycledText(int removed, int recycledFiles, int folders = 0)
    {
        var songs = TimeFormat.Count(removed, "song", "songs");
        if (recycledFiles != removed)
            return $"Removed {songs} from your library and moved {TimeFormat.Count(recycledFiles, "file", "files")}"
                   + (folders > 0 ? $" and {Folders(folders)}" : "") + " to the Recycle Bin.";
        if (folders > 0)
            return $"Moved {songs} and {Folders(folders)} to the Recycle Bin and removed the {(removed == 1 ? "song" : "songs")} from your library.";
        return removed == 1 ? "Moved 1 song to the Recycle Bin and removed it from your library."
            : $"Moved {songs} to the Recycle Bin and removed them from your library.";
    }

    /// <summary>The message when some files stayed where they are (the list follows).</summary>
    /// <paramref name="deleted"/>: how many of those Windows deleted instead (then "left where they are" isn't true).
    public static string PartlyRecycledMessage(int removed, int leftFiles, int folders = 0, int deleted = 0) =>
        $"Removed {TimeFormat.Count(removed, "song", "songs")} from your library"
        + (folders > 0 ? $" and moved {Folders(folders)} to the Recycle Bin" : "") + ". " + (deleted > 0
            ? (leftFiles == 1 ? "1 file wasn't moved to the Recycle Bin:" : $"{leftFiles:N0} files weren't moved to the Recycle Bin:")
            : leftFiles == 1
                ? "1 file couldn't be moved to the Recycle Bin and was left where it is:"
                : $"{leftFiles:N0} files couldn't be moved to the Recycle Bin and were left where they are:");

    public static string FilesListHeader(int files) => $"Show the files ({files:N0})";

    /// <summary>One line of that list: the path and why it stayed.</summary>
    public static string FailureLine(string path, RecycleFailure why) => path + " — " + why switch
    {
        RecycleFailure.InUse => "in use (for example, the song that's playing)",
        RecycleFailure.AccessDenied => "access denied",
        RecycleFailure.NoRecycleBin => "no Recycle Bin on that drive",
        RecycleFailure.TooBig => "too big for the Recycle Bin",
        RecycleFailure.DeletedNotRecycled => "Windows deleted it instead of moving it to the Recycle Bin",
        _ => "Windows couldn't move it",
    };

    /// <summary>Shown when removing isn't possible because a scan is running.</summary>
    public const string WaitForScan = "Wait for the music folder check to finish, then try again.";

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Every library song an album or artist stands for, ignoring the search and genre: a Cover Flow album = all songs
    /// with its album key; a browser artist = all songs by that album artist; a browser album = that title by the
    /// selected artist, or with "All" artists every album of that title (then <c>SeveralArtists</c> may be true).
    /// Also returns the words naming it in the question.
    /// </summary>
    public static (List<Track> Songs, string? What, bool SeveralArtists) WholeTarget(IReadOnlyList<Track> library, object target, string? selectedArtist)
    {
        static List<Track> InOrder(IEnumerable<Track> songs) => LibraryQuery.Albums(songs).SelectMany(a => a.Tracks).ToList();
        switch (target)
        {
            case AlbumViewModel a:
                return (InOrder(library.Where(t => t.AlbumKey == a.Key)), $"the album “{a.Title}”", false);
            case LibraryTile { Album: { } album }:
                return WholeTarget(library, album, selectedArtist);
            case LibraryTile { Kind: TileKind.Artist } tile:   // its key is the album artist, trimmed and lower case; "" = none
                return (InOrder(library.Where(t => Same(t.EffectiveAlbumArtist, tile.Key))),
                    tile.Key.Length == 0 ? "everything without an artist" : $"everything by “{tile.Title}”", false);
            case BrowserTarget { Column: BrowserColumn.Artist, Item.Value: { } artist }:
                return (InOrder(library.Where(t => Same(t.EffectiveAlbumArtist, artist))), $"everything by “{artist}”", false);
            case BrowserTarget { Column: BrowserColumn.Album, Item.Value: { } album }:
                var songs = InOrder(library.Where(t => Same(t.Album, album) && (selectedArtist is null || Same(t.EffectiveAlbumArtist, selectedArtist))));
                var albums = songs.Select(t => t.AlbumKey).Distinct().Count();
                return albums > 1 ? (songs, $"{albums} albums named “{album}”", true) : (songs, $"the album “{album}”", false);
            default:
                return ([], null, false);
        }
    }

    /// <summary>
    /// The question asked before songs are removed. <paramref name="what"/> names an album or artist ("the album “X”"),
    /// or is null for selected songs.
    /// </summary>
    public static string SongsMessage(int count, string? what, bool onIpod, bool stillInFolder, bool severalArtists = false)
    {
        var one = count == 1;
        var songs = TimeFormat.Count(count, "song", "songs");
        if (severalArtists) songs += ", by several artists";
        var text = what is null ? $"Remove {songs} from your library?" : $"Remove {what} ({songs}) from your library?";
        text += one
            ? " Its play count and rating in Wheelhouse are lost. The music file stays where it is."
            : " Their play counts and ratings in Wheelhouse are lost. The music files stay where they are.";
        if (stillInFolder)
            text += one
                ? " The file is still in one of your music folders, so it comes back the next time Wheelhouse checks that folder. To stop that, remove the folder in ⋯ > Music Folders."
                : " Files still in one of your music folders come back the next time Wheelhouse checks that folder. To stop that, remove the folder in ⋯ > Music Folders.";
        if (onIpod) text += " " + IpodSentence(one);
        return text;
    }

    /// <summary>The question asked before a music folder is removed (every song in it leaves).</summary>
    public static string FolderMessage(string folder, int songs, bool onIpod) => FolderMessage(folder, songs, songs, null, onIpod);

    /// <summary>
    /// The question asked before a music folder is removed. <paramref name="inFolder"/> = the songs inside it (the count
    /// in the list); <paramref name="leaving"/> = those that leave the library. The others stay because they are also
    /// inside <paramref name="keptBy"/> (or, when null, another watched folder).
    /// </summary>
    public static string FolderMessage(string folder, int inFolder, int leaving, string? keptBy, bool onIpod)
    {
        var staying = inFolder - leaving;
        var where = keptBy is null ? "another folder Wheelhouse still watches" : $"“{keptBy}”, which Wheelhouse still watches";
        var text = $"Remove “{folder}” from Wheelhouse? ";
        if (inFolder == 0) text += "None of the songs in your library come from it.";
        else if (leaving == 0)
            text += staying == 1
                ? $"Its 1 song stays in your library because it's also inside {where}."
                : $"Its {TimeFormat.Count(staying, "song", "songs")} stay in your library because they're also inside {where}.";
        else
        {
            text += leaving == 1
                ? (inFolder == 1 ? "Its 1 song leaves your library (its play count and rating too)." : $"1 of its {inFolder} songs leaves your library (its play count and rating too).")
                : leaving == inFolder
                    ? $"Its {TimeFormat.Count(leaving, "song", "songs")} leave your library (play counts and ratings too)."
                    : $"{leaving:N0} of its {inFolder:N0} songs leave your library (play counts and ratings too).";
            if (staying > 0)
                text += staying == 1
                    ? $" The other 1 stays because it's also inside {where}."
                    : $" The other {staying:N0} stay because they're also inside {where}.";
            text += leaving == 1 ? " The file stays where it is." : " The files stay where they are.";
        }
        if (onIpod) text += " " + IpodSentence(leaving == 1);
        return text;
    }

    private static string IpodSentence(bool one) => one
        ? "This song is on your iPod. If the iPod syncs your entire library, the next sync removes it from the iPod too."
        : "Some of these songs are on your iPod. If it syncs your entire library, the next sync removes them from it too.";

    /// <summary>Whether any of the ids is linked on an iPod. A failure to read the records counts as "no".</summary>
    public static bool AnyOnIpod(IEnumerable<long> ids, Func<IReadOnlySet<long>>? linked)
    {
        if (linked is null) return false;
        try
        {
            var set = linked();
            return ids.Any(set.Contains);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Each folder as a prefix ending in a separator, so "C:\Music" doesn't match "C:\Music2\…".</summary>
    public static List<string> Prefixes(IEnumerable<string> folders) =>
        folders.Select(MusicLibrary.NormalizeFolder)
            .Select(f => Path.EndsInDirectorySeparator(f) ? f : f + Path.DirectorySeparatorChar)
            .ToList();

    public static bool IsUnder(string path, IReadOnlyList<string> prefixes)
    {
        foreach (var p in prefixes)
            if (path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
