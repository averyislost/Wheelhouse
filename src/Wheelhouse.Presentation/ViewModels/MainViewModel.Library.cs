using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;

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
            var (onIpod, stillInFolder) = await Task.Run(() =>
            {
                var ipod = LibraryRemoval.AnyOnIpod(ids, linked);
                var roots = LibraryRemoval.Prefixes(watched).Where(Directory.Exists).ToList();
                return (ipod, songs.Any(t => LibraryRemoval.IsUnder(t.Path, roots) && File.Exists(t.Path)));
            });
            if (_isScanning)
            {
                Activity = LibraryRemoval.WaitForScan;
                ClearActivityLater(4);
                return 0;
            }
            if (!_ui.Confirm("Remove from Library?", LibraryRemoval.SongsMessage(ids.Count, what, onIpod, stillInFolder, severalArtists))) return 0;
            var removed = await Task.Run(() => _library.Remove(ids));
            if (removed > 0)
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

/// <summary>The wording and path rules for removing songs and music folders from the library.</summary>
public static class LibraryRemoval
{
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
