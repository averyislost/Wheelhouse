using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Remove from Library (songs, Cover Flow albums, browser artists/albums), the Music Folders window's view model, and
/// the device-record lookup behind the iPod warning. Synthetic songs in a temp folder; no real library, settings or iPod.
/// </summary>
public static class LibraryRemovalTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("remove from library, Music Folders window:");
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-removal-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            Messages(t);
            LinkedIds(t, work);
            await SongRemoval(t, work);
            await FolderWindow(t, work);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    private static void Messages(Check t)
    {
        t.Equal("remove message: several songs",
            "Remove 3 songs from your library? Their play counts and ratings in Wheelhouse are lost. The music files stay where they are.",
            LibraryRemoval.SongsMessage(3, null, onIpod: false, stillInFolder: false));
        t.Equal("remove message: one song",
            "Remove 1 song from your library? Its play count and rating in Wheelhouse are lost. The music file stays where it is.",
            LibraryRemoval.SongsMessage(1, null, onIpod: false, stillInFolder: false));
        t.True("remove message: songs on an iPod add the iPod sentence",
            LibraryRemoval.SongsMessage(3, null, onIpod: true, stillInFolder: false).EndsWith(
                " Some of these songs are on your iPod. If it syncs your entire library, the next sync removes them from it too.", StringComparison.Ordinal));
        t.True("remove message: an album is named",
            LibraryRemoval.SongsMessage(12, "the album “Blue”", false, false).StartsWith("Remove the album “Blue” (12 songs) from your library?", StringComparison.Ordinal));
        t.True("remove message: files still in a music folder come back (said plainly)",
            LibraryRemoval.SongsMessage(2, null, false, stillInFolder: true).Contains("come back the next time Wheelhouse checks that folder", StringComparison.Ordinal));
        t.Equal("folder message: several songs",
            @"Remove “C:\Music” from Wheelhouse? Its 3 songs leave your library (play counts and ratings too). The files stay where they are.",
            LibraryRemoval.FolderMessage(@"C:\Music", 3, onIpod: false));
        t.Equal("folder message: one song",
            @"Remove “C:\Music” from Wheelhouse? Its 1 song leaves your library (its play count and rating too). The file stays where it is.",
            LibraryRemoval.FolderMessage(@"C:\Music", 1, onIpod: false));
        t.True("folder message: no songs", LibraryRemoval.FolderMessage(@"C:\Music", 0, false).Contains("None of the songs in your library come from it.", StringComparison.Ordinal));
        t.True("remove: a failure reading the iPod notes just leaves the sentence out",
            !LibraryRemoval.AnyOnIpod([1L], () => throw new IOException("locked")) && LibraryRemoval.AnyOnIpod([1L, 2L], () => new HashSet<long> { 2 }));
        t.True("folder prefix: C:\\Music doesn't take in C:\\Music2",
            LibraryRemoval.IsUnder(@"C:\Music\a.mp3", LibraryRemoval.Prefixes([@"C:\Music"]))
            && !LibraryRemoval.IsUnder(@"C:\Music2\a.mp3", LibraryRemoval.Prefixes([@"C:\Music"])));
        t.Equal("remove message: an album title shared by several artists says so",
            "Remove 3 albums named “Greatest Hits” (37 songs, by several artists) from your library? Their play counts and ratings in Wheelhouse are lost. The music files stay where they are.",
            LibraryRemoval.SongsMessage(37, "3 albums named “Greatest Hits”", false, false, severalArtists: true));
        t.Equal("folder message: a nested folder whose song stays (it's inside a folder still watched)",
            @"Remove “C:\Music\Live” from Wheelhouse? Its 1 song stays in your library because it's also inside “C:\Music”, which Wheelhouse still watches.",
            LibraryRemoval.FolderMessage(@"C:\Music\Live", 1, 0, @"C:\Music", onIpod: false));
        t.Equal("folder message: some leave, some stay",
            @"Remove “C:\Music” from Wheelhouse? 2 of its 3 songs leave your library (play counts and ratings too). The other 1 stays because it's also inside “C:\Music\Live”, which Wheelhouse still watches. The files stay where they are.",
            LibraryRemoval.FolderMessage(@"C:\Music", 3, 2, @"C:\Music\Live", onIpod: false));
        t.Equal("folder message: several songs stay, kept by more than one folder",
            @"Remove “C:\Music” from Wheelhouse? Its 4 songs stay in your library because they're also inside another folder Wheelhouse still watches.",
            LibraryRemoval.FolderMessage(@"C:\Music", 4, 0, null, onIpod: false));

        // A drive root: "C:\" stays "C:\" (not "C:", which Windows reads as the current folder on that drive).
        t.True("drive root: a stored “C:” is the whole drive, not the current folder",
            LibraryRemoval.Prefixes(["C:"]).SequenceEqual([@"C:\"]) && LibraryRemoval.Prefixes([@"C:\"]).SequenceEqual([@"C:\"])
            && LibraryRemoval.IsUnder(@"C:\Songs\a.mp3", LibraryRemoval.Prefixes(["C:"])),
            string.Join("|", LibraryRemoval.Prefixes(["C:"])));
        t.True("drive root: “C:” and “C:\\” are the same folder", MusicLibrary.SameFolder("C:", @"C:\") && MusicLibrary.NormalizeFolder("C:") == @"C:\"
            && MusicLibrary.NormalizeFolder(@"C:\Music\") == @"C:\Music");
        using var roots = new MusicLibrary(null);
        roots.AddWatchFolder(@"C:\");
        t.True("drive root: adding C:\\ stores “C:\\”; adding “C:” again is a duplicate; removing “C:” removes it",
            roots.WatchFolders.SequenceEqual([@"C:\"]) && !roots.AddWatchFolder("C:") && roots.RemoveWatchFolder("C:") && roots.WatchFolders.Count == 0,
            string.Join("|", roots.WatchFolders));
        t.True("drive root: a song at the top of the drive counts for C:\\",
            MusicFoldersViewModel.Count([@"C:\"], [new Track { Id = 1, Path = @"C:\song.mp3" }], _ => true)[0].Songs == 1);
    }

    private static void LinkedIds(Check t, string work)
    {
        var folder = Path.Combine(work, "devices");
        var store = new IpodDeviceRecordStore(folder);
        t.Equal("device records: none yet → no linked songs", 0, store.LinkedLibraryIds().Count);
        store.Save("ipod-a", new IpodDeviceRecord { Songs = [new IpodSongLink { LibraryTrackId = 1 }, new IpodSongLink { LibraryTrackId = 2 }] });
        store.Save("ipod-a", new IpodDeviceRecord { Songs = [new IpodSongLink { LibraryTrackId = 2 }] });   // the older one becomes a backup
        store.Save("ipod-b", new IpodDeviceRecord { Songs = [new IpodSongLink { LibraryTrackId = 7 }] });
        File.WriteAllText(Path.Combine(folder, "broken.json"), "{ not json");
        var ids = store.LinkedLibraryIds();
        t.True("device records: linked songs from every iPod's main record (not backups; a damaged file is skipped)",
            ids.SetEquals([2L, 7L]), string.Join(",", ids));

        // A damaged main record falls back to its newest good backup, the same as loading it for a sync.
        File.WriteAllText(store.PathFor("ipod-a"), "{ damaged");
        ids = store.LinkedLibraryIds();
        t.True("device records: a damaged main record uses its backup (like Load)", ids.SetEquals([1L, 2L, 7L]), string.Join(",", ids));
    }

    private static Track Song(string path, string title, string artist, string album, string genre = "Rock", int no = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        return new Track
        {
            Path = path, Title = title, Artist = artist, AlbumArtist = artist, Album = album, Genre = genre, TrackNumber = no,
            DurationMs = 180_000, FileSize = 3,
        };
    }

    private static (MainViewModel Vm, MusicLibrary Library, FakeUi Ui, FakePlayer Player) MakeVm(string work, string name)
    {
        var library = new MusicLibrary(null);
        var ui = new FakeUi();
        var player = new FakePlayer();
        var store = new SettingsStore(Path.Combine(work, name + "-settings"));
        var vm = new MainViewModel(library, new LibraryScanner(library), new TagEditor(library), player, ui, store.Load(), store);
        return (vm, library, ui, player);
    }

    private static async Task SongRemoval(Check t, string work)
    {
        var music = Path.Combine(work, "gone-folder");
        var (vm, library, ui, player) = MakeVm(work, "songs");
        library.AddOrUpdateFromScan(
        [
            Song(Path.Combine(music, "a1.mp3"), "A1", "Alpha", "First", no: 1), Song(Path.Combine(music, "a2.mp3"), "A2", "Alpha", "First", no: 2),
            Song(Path.Combine(music, "a3.mp3"), "A3", "Alpha", "Second", no: 1), Song(Path.Combine(music, "b1.mp3"), "B1", "Beta", "Third", "Jazz", 1),
            Song(Path.Combine(music, "b2.mp3"), "B2", "Beta", "Third", "Jazz", 2),
        ]);
        Track ByTitle(string title) => library.Snapshot().Single(x => x.Title == title);
        var a1 = ByTitle("A1");
        var a2 = ByTitle("A2");
        var b1 = ByTitle("B1");

        t.True("remove from library: nothing selected → can't run", !vm.RemoveFromLibraryCommand.CanExecute(null));
        vm.SelectedRows = new List<object> { new TrackRowViewModel(a1), new TrackRowViewModel(a2) };
        t.True("remove from library: songs selected → can run", vm.RemoveFromLibraryCommand.CanExecute(null));

        ui.ConfirmAnswer = false;
        var removed = await vm.RemoveFromLibraryAsync(null);
        t.True("remove from library: asks first, with a plain message; No keeps them",
            removed == 0 && library.Count == 5 && ui.Confirms.Count == 1 && ui.Confirms[0].Title == "Remove from Library?"
            && ui.Confirms[0].Message == "Remove 2 songs from your library? Their play counts and ratings in Wheelhouse are lost. The music files stay where they are.",
            ui.Confirms.LastOrDefault().Message);

        // Playing A1 (then A2, A3 next): A1 keeps playing; A2 leaves Up Next and the play order.
        vm.PlayFrom(library.Snapshot().OrderBy(x => x.Title).ToList(), 0, "test");
        t.Equal("remove from library: A1 is playing", a1.Id, player.CurrentTrackId);
        vm.IpodLinkedSongs = () => new HashSet<long> { b1.Id };
        ui.ConfirmAnswer = true;
        vm.SelectedRows = new List<object> { new TrackRowViewModel(a1), new TrackRowViewModel(a2) };
        removed = await vm.RemoveFromLibraryAsync(null);
        t.True("remove from library: Yes removes them (files stay)", removed == 2 && library.Get(a1.Id) is null && library.Get(a2.Id) is null
            && File.Exists(a1.Path) && File.Exists(a2.Path));
        t.True("remove from library: no iPod sentence when none of them is on an iPod", !ui.Confirms[^1].Message.Contains("iPod", StringComparison.Ordinal));
        t.True("remove from library: the playing song keeps playing", player.CurrentTrackId == a1.Id && player.State == Wheelhouse.Core.Playback.PlayerState.Playing);
        t.True("remove from library: removed songs leave Up Next and the next-song slot",
            vm.UpNext.All(q => q.Track.Id != a2.Id) && player.NextId != a2.Id, $"next {player.NextId}");

        // Cover Flow album: every song of the album, named in the question, iPod sentence (B1 is on an iPod).
        await vm.WhenRefreshed;
        vm.Refresh();
        await vm.WhenRefreshed;
        var third = vm.Albums.FirstOrDefault(a => a.Title == "Third");
        t.True("cover flow: the album is listed", third is not null);
        if (third is not null)
        {
            ui.ConfirmAnswer = false;
            await vm.RemoveFromLibraryAsync(third);
            var msg = ui.Confirms[^1].Message;
            t.True("cover flow album: names the album and counts its songs; mentions the iPod",
                msg.StartsWith("Remove the album “Third” (2 songs) from your library?", StringComparison.Ordinal)
                && msg.Contains("Some of these songs are on your iPod.", StringComparison.Ordinal), msg);
        }

        // Column browser: "All" and genres can't be removed; an artist removes only that artist's songs.
        var all = new BrowserItem("All (2 Artists)", null);
        t.True("browser: “All …” and genres have no Remove",
            !vm.RemoveFromLibraryCommand.CanExecute(new BrowserTarget(BrowserColumn.Artist, all))
            && !vm.RemoveFromLibraryCommand.CanExecute(new BrowserTarget(BrowserColumn.Genre, new BrowserItem("Rock", "Rock")))
            && await vm.RemoveFromLibraryAsync(new BrowserTarget(BrowserColumn.Album, all)) == 0);
        t.True("browser: Play is offered for an artist, not for “All …”",
            vm.PlayBrowserItemCommand.CanExecute(new BrowserTarget(BrowserColumn.Artist, new BrowserItem("Beta", "Beta")))
            && !vm.PlayBrowserItemCommand.CanExecute(new BrowserTarget(BrowserColumn.Artist, all)));
        ui.ConfirmAnswer = true;
        removed = await vm.RemoveFromLibraryAsync(new BrowserTarget(BrowserColumn.Artist, new BrowserItem("Beta", "Beta")));
        t.True("browser artist: removes every song by that artist, nothing else",
            removed == 2 && library.Snapshot().Select(x => x.Title).OrderBy(x => x).SequenceEqual(["A3"])
            && ui.Confirms[^1].Message.StartsWith("Remove everything by “Beta” (2 songs)", StringComparison.Ordinal), ui.Confirms[^1].Message);

        var lib = new List<Track>
        {
            new() { Id = 1, Title = "x", Artist = "Ann", AlbumArtist = "Ann", Album = "One", Genre = "Pop", TrackNumber = 2 },
            new() { Id = 2, Title = "y", Artist = "Ann", AlbumArtist = "Ann", Album = "One", Genre = "Pop", TrackNumber = 1 },
            new() { Id = 3, Title = "z", Artist = "Ann", AlbumArtist = "Ann", Album = "Two", Genre = "Jazz" },
            new() { Id = 4, Title = "w", Artist = "Bob", AlbumArtist = "Bob", Album = "One", Genre = "Pop" },
        };
        // Play (what the browser lists): the search and genre apply.
        t.True("browser play: an album under the chosen artist only, in album order",
            MainViewModel.BrowserSongs(lib, "", null, "Ann", "One").Select(x => x.Id).SequenceEqual([2L, 1]));
        t.True("browser play: the genre and search apply",
            MainViewModel.BrowserSongs(lib, "", "Jazz", "Ann", null).Select(x => x.Id).SequenceEqual([3L])
            && MainViewModel.BrowserSongs(lib, "Bob", null, null, "One").Select(x => x.Id).SequenceEqual([4L]));

        // Remove: the whole artist or album, whatever the search and genre.
        var annItem = new BrowserTarget(BrowserColumn.Artist, new BrowserItem("Ann", "Ann"));
        var (annSongs, annWhat, _) = LibraryRemoval.WholeTarget(lib, annItem, null);
        t.True("remove artist: every song by the artist, in every genre (the search and genre don't narrow it)",
            annSongs.Select(x => x.Id).OrderBy(x => x).SequenceEqual([1L, 2, 3]) && annWhat == "everything by “Ann”");
        var oneItem = new BrowserTarget(BrowserColumn.Album, new BrowserItem("One", "One"));
        var (annOne, annOneWhat, annSeveral) = LibraryRemoval.WholeTarget(lib, oneItem, "Ann");
        t.True("remove album with an artist chosen: only that artist's album",
            annOne.Select(x => x.Id).SequenceEqual([2L, 1]) && annOneWhat == "the album “One”" && !annSeveral);
        var (allOne, allOneWhat, allSeveral) = LibraryRemoval.WholeTarget(lib, oneItem, null);
        t.True("remove album with “All” artists: every album of that title, and the question says several artists",
            allOne.Count == 3 && allOneWhat == "2 albums named “One”" && allSeveral);
        var solo = LibraryRemoval.WholeTarget(lib, new BrowserTarget(BrowserColumn.Album, new BrowserItem("Two", "Two")), null);
        t.True("remove album with “All” artists, one artist: the usual wording", solo.What == "the album “Two”" && !solo.SeveralArtists);
        // Cover Flow during a search lists only the matching songs of an album; Remove takes the whole album.
        var searched = LibraryQuery.Albums(lib.Where(x => x.Id == 1)).Single();
        var (coverSongs, coverWhat, _) = LibraryRemoval.WholeTarget(lib, new AlbumViewModel(searched), null);
        t.True("remove a Cover Flow album found by a search: the whole album (same album key), not only the matches",
            coverSongs.Select(x => x.Id).SequenceEqual([2L, 1]) && coverWhat == "the album “One”");

        // A song whose file is still in a watched folder: the question says it comes back.
        var kept = Path.Combine(work, "watched");
        library.AddWatchFolder(kept);
        library.AddOrUpdateFromScan([Song(Path.Combine(kept, "k.mp3"), "K", "Kay", "Kept")]);
        vm.SelectedRows = new List<object> { new TrackRowViewModel(library.Snapshot().Single(x => x.Title == "K")) };
        ui.ConfirmAnswer = false;
        await vm.RemoveFromLibraryAsync(null);
        t.True("remove from library: a file still in a music folder → the question says it comes back",
            ui.Confirms[^1].Message.Contains("comes back the next time Wheelhouse checks that folder", StringComparison.Ordinal), ui.Confirms[^1].Message);

        // The view model: a search that hides some of the artist's songs doesn't narrow "everything by".
        library.AddOrUpdateFromScan([Song(Path.Combine(music, "k2.mp3"), "Other K", "Kay", "Second Kept", "Jazz")]);
        vm.SearchText = "Other";
        ui.ConfirmAnswer = false;
        await vm.RemoveFromLibraryAsync(new BrowserTarget(BrowserColumn.Artist, new BrowserItem("Kay", "Kay")));
        t.True("remove artist during a search: the question counts all of the artist's songs",
            ui.Confirms[^1].Message.StartsWith("Remove everything by “Kay” (2 songs)", StringComparison.Ordinal), ui.Confirms[^1].Message);
        vm.SearchText = "";

        // Not during a scan (it could add removed songs straight back with new ids).
        vm.SelectedRows = new List<object> { new TrackRowViewModel(library.Snapshot().Single(x => x.Title == "K")) };
        var asked = ui.Confirms.Count;
        vm.IsScanning = true;
        t.True("remove from library: unavailable while a scan runs (and nothing is asked)",
            !vm.RemoveFromLibraryCommand.CanExecute(null) && await vm.RemoveFromLibraryAsync(null) == 0 && ui.Confirms.Count == asked);
        vm.IsScanning = false;
        t.True("remove from library: available again after the scan", vm.RemoveFromLibraryCommand.CanExecute(null));

        // Delete pressed twice quickly: asked once; the second press does nothing.
        ui.ConfirmAnswer = true;
        var first = vm.RemoveFromLibraryAsync(null);
        var second = vm.RemoveFromLibraryAsync(null);
        var (r1, r2) = (await first, await second);
        t.True("remove from library: a second press while the first is busy does nothing (asked once)",
            r1 == 1 && r2 == 0 && ui.Confirms.Count == asked + 1, $"{r1} {r2} asked {ui.Confirms.Count - asked}");

        // The ⋯ menu's Music Folders… only opens the window: nothing is removed by opening it.
        var before = (library.Count, library.WatchFolders.Count);
        vm.MusicFoldersCommand.Execute(null);
        t.True("music folders: the menu opens the window and changes nothing",
            ui.LastMusicFolders is not null && (library.Count, library.WatchFolders.Count) == before);
        ui.PickFolderAnswer = null;
        await vm.AddMusicFolderAsync();
        t.Equal("add music folder: cancelled → no new folder", before.Item2, library.WatchFolders.Count);
        vm.Dispose();
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20);
    }

    private static async Task FolderWindow(Check t, string work)
    {
        var a = Directory.CreateDirectory(Path.Combine(work, "Music")).FullName;
        var live = Directory.CreateDirectory(Path.Combine(a, "Live")).FullName;
        var a2 = Directory.CreateDirectory(Path.Combine(work, "Music2")).FullName;
        var gone = Path.Combine(work, "Deleted album");   // watched, but the folder no longer exists
        var library = new MusicLibrary(null);
        foreach (var f in new[] { a, live, a2 }) library.AddWatchFolder(f);
        library.AddOrUpdateFromScan(
        [
            Song(Path.Combine(a, "1.mp3"), "M1", "X", "M"), Song(Path.Combine(a, "2.mp3"), "M2", "X", "M"),
            Song(Path.Combine(live, "l.mp3"), "L1", "X", "Live"), Song(Path.Combine(a2, "o.mp3"), "O1", "Y", "Other"),
        ]);
        library.AddWatchFolder(gone);
        var gonePaths = Enumerable.Range(1, 3).Select(i => Path.Combine(gone, $"{i}.mp3")).ToList();
        library.AddOrUpdateFromScan(gonePaths.Select((p, i) => Song(p, $"G{i + 1}", "Test", "Wheelhouse Test Album", no: i + 1)).ToList());
        Directory.Delete(gone, true);
        var goneId = library.Snapshot().First(x => x.Title == "G1").Id;

        var ui = new FakeUi();
        var addCalls = 0;
        var added = Directory.CreateDirectory(Path.Combine(work, "Added")).FullName;
        using var vm = new MusicFoldersViewModel(library, ui, () => { addCalls++; library.AddWatchFolder(added); return Task.CompletedTask; },
            () => new HashSet<long> { goneId });
        await vm.RefreshAsync();
        MusicFolderRow Row(string path) => vm.Folders.Single(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
        t.True("music folders: every watched folder is listed", vm.Folders.Count == 4);
        t.True("music folders: song counts (a nested watched folder counts for both; Music doesn't take in Music2)",
            Row(a).Songs == 3 && Row(live).Songs == 1 && Row(a2).Songs == 1 && Row(gone).Songs == 3,
            string.Join(", ", vm.Folders.Select(f => $"{f.Path}={f.Songs}")));
        t.True("music folders: a deleted folder shows Not found; the others don't",
            Row(gone).IsMissing && !Row(a).IsMissing && Row(gone).SongsText == "3 songs" && vm.StatusText.Contains("Not found", StringComparison.Ordinal));
        t.True("music folders: Remove needs a selected folder", !vm.RemoveCommand.CanExecute(null));
        vm.SelectedFolder = Row(gone);
        t.True("music folders: Remove is available once a folder is selected", vm.RemoveCommand.CanExecute(null));

        t.True("music folders: the songs that leave with a folder skip ones inside another watched folder that stays",
            MusicFoldersViewModel.SongsLeaving(a, library.WatchFolders, library.Snapshot()).Count == 2
            && MusicFoldersViewModel.SongsLeaving(live, library.WatchFolders, library.Snapshot()).Count == 0);

        ui.ConfirmAnswer = false;
        var done = await vm.RemoveAsync(Row(gone));
        t.True("remove folder: asks first; No changes nothing",
            !done && library.Count == 7 && library.WatchFolders.Count == 4
            && ui.Confirms[^1].Title == "Remove Music Folder?"
            && ui.Confirms[^1].Message == $"Remove “{gone}” from Wheelhouse? Its 3 songs leave your library (play counts and ratings too). The files stay where they are. "
               + "Some of these songs are on your iPod. If it syncs your entire library, the next sync removes them from it too.",
            ui.Confirms[^1].Message);

        ui.ConfirmAnswer = true;
        done = await vm.RemoveAsync(Row(gone));
        t.True("remove folder: Yes stops watching it and removes its songs (others stay)",
            done && library.Count == 4 && !library.WatchFolders.Contains(gone, StringComparer.OrdinalIgnoreCase)
            && library.Snapshot().All(x => !x.Title.StartsWith('G')));
        t.True("remove folder: the list is recounted", vm.Folders.Count == 3 && vm.Folders.All(f => !f.IsMissing) && !vm.StatusText.Contains("Not found", StringComparison.Ordinal));

        // Live is inside Music, which stays: its song stays, and the question says so (matching the "1 song" in the list).
        ui.ConfirmAnswer = false;
        await vm.RemoveAsync(Row(live));
        t.Equal("remove folder: a nested folder's song stays, and the question says why",
            $"Remove “{live}” from Wheelhouse? Its 1 song stays in your library because it's also inside “{a}”, which Wheelhouse still watches.",
            ui.Confirms[^1].Message);
        ui.ConfirmAnswer = true;

        done = await vm.RemoveAsync(Row(a));
        t.True("remove folder: a song inside another watched folder that stays is kept",
            done && library.Snapshot().Select(x => x.Title).OrderBy(x => x).SequenceEqual(["L1", "O1"])
            && ui.Confirms[^1].Message.Contains("2 of its 3 songs leave your library", StringComparison.Ordinal)
            && ui.Confirms[^1].Message.Contains($"The other 1 stays because it's also inside “{live}”", StringComparison.Ordinal), ui.Confirms[^1].Message);

        // While a scan runs, Remove waits (the scan could add the songs straight back).
        var scanning = true;
        using (var during = new MusicFoldersViewModel(library, ui, () => Task.CompletedTask, isScanning: () => scanning))
        {
            await during.RefreshAsync();
            during.SelectedFolder = during.Folders[0];
            var asked = ui.Confirms.Count;
            t.True("remove folder during a scan: unavailable, with a wait line, and nothing is asked",
                !during.RemoveCommand.CanExecute(null) && during.WaitText.Length > 0
                && !await during.RemoveAsync(during.Folders[0]) && ui.Confirms.Count == asked && library.WatchFolders.Count == 2);
            scanning = false;
            during.ScanningChanged();
            t.True("remove folder: available again after the scan, no wait line", during.RemoveCommand.CanExecute(null) && during.WaitText.Length == 0);
        }

        // The window closed while the songs were being counted: no question, nothing removed.
        using (var gate = new ManualResetEventSlim(false))
        {
            var closing = new MusicFoldersViewModel(library, ui, () => Task.CompletedTask, () => { gate.Wait(5000); return new HashSet<long>(); });
            await closing.RefreshAsync();
            var asked = ui.Confirms.Count;
            var pending = closing.RemoveAsync(closing.Folders[0]);
            closing.Dispose();
            gate.Set();
            t.True("remove folder: closing the window while counting → no question, nothing removed",
                !await pending && ui.Confirms.Count == asked && library.WatchFolders.Count == 2);
        }

        vm.AddFolderCommand.Execute(null);
        await WaitFor(() => vm.Folders.Any(f => string.Equals(f.Path, added, StringComparison.OrdinalIgnoreCase)));
        t.True("music folders: Add Folder… runs the add flow and the list shows the new folder",
            addCalls == 1 && vm.Folders.Any(f => string.Equals(f.Path, added, StringComparison.OrdinalIgnoreCase)));
        library.Dispose();
    }
}
