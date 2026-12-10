using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// A stand-in for the Recycle Bin: deletes the paths (temp test files only) in order and, like the shell, stops the
/// batch at the first item that fails: a locked file (sharing violation), a path in <see cref="Refuse"/> (the shell
/// would delete it for good, so the recycler refuses) or in <see cref="Stubborn"/> (an unexplained failure). Remembers
/// every call. <see cref="Room"/> is the free room in its Recycle Bin.
/// </summary>
internal sealed class FakeRecycler : FileRecyclerBase
{
    public List<IReadOnlyList<string>> Calls { get; } = [];
    public HashSet<string> Refuse { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Stubborn { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Paths the "system" deletes but reports with no Recycle Bin copy.</summary>
    public HashSet<string> Nuke { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Func<string, long?> Room { get; set; } = _ => 1L << 40;
    /// <summary>Which volume a path is on (default: the drive root).</summary>
    public Func<string, string>? Volume { get; set; }
    public override string VolumeOf(string path) => Volume?.Invoke(path) ?? base.VolumeOf(path);
    public List<string> RoomAsked { get; } = [];
    /// <summary>Runs at the start of every send (tests look at the library then).</summary>
    public Action? BeforeSend { get; set; }

    public override long? RecycleBinRoom(string path)
    {
        lock (RoomAsked) RoomAsked.Add(path);
        return Room(path);
    }

    protected override IReadOnlyDictionary<string, int>? SendToRecycleBin(IReadOnlyList<string> paths)
    {
        lock (Calls) Calls.Add(paths.ToList());
        BeforeSend?.Invoke();
        var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            if (Refuse.Contains(p)) { results[p] = Cancelled; break; }
            if (Stubborn.Contains(p)) { results[p] = unchecked((int)0x80004005); break; }
            try
            {
                if (Directory.Exists(p)) Directory.Delete(p, true);
                else File.Delete(p);
                results[p] = Nuke.Contains(p) ? DeletedNotRecycledCode : 0;
            }
            catch (IOException) { results[p] = SharingViolation; break; }
            catch (UnauthorizedAccessException) { results[p] = AccessDeniedCode; break; }
        }
        return results;
    }

    public IEnumerable<string> AllPaths => Calls.SelectMany(c => c);
}

/// <summary>Like <see cref="FakeRecycler"/> but gives no per-path answer (stops at the first stubborn path).</summary>
internal sealed class SilentRecycler : FileRecyclerBase
{
    public int Calls { get; private set; }
    public HashSet<string> Stubborn { get; } = new(StringComparer.OrdinalIgnoreCase);
    public override long? RecycleBinRoom(string path) => 1L << 40;

    protected override IReadOnlyDictionary<string, int>? SendToRecycleBin(IReadOnlyList<string> paths)
    {
        Calls++;
        foreach (var p in paths)
        {
            if (Stubborn.Contains(p)) break;
            File.Delete(p);
        }
        return null;
    }
}

/// <summary>
/// Remove from Library with the music files moved to the Recycle Bin: the three-way question, which files may go,
/// partial failures, and tidying emptied album folders. Everything happens on files made in a temp folder.
/// </summary>
public static class RecycleBinTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("remove from library: Recycle Bin:");
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-recycle-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            Messages(t);
            Leftovers(t, work);
            Recycler(t, work);
            Tidy(t, work);
            await Routing(t, work);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    private static string Touch(string path, int bytes = 3)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static void Messages(Check t)
    {
        t.Equal("recycle: title for songs", "Remove 12 songs?", LibraryRemoval.RecycleTitle(12, null));
        t.Equal("recycle: title for an album", "Remove the album “Blue”?", LibraryRemoval.RecycleTitle(9, "the album “Blue”"));
        t.Equal("recycle: the question for several songs",
            "These 12 songs will be removed from your library. Their play counts and ratings in Wheelhouse are lost.\n\n"
            + "Do you also want to move the music files to the Recycle Bin? You can restore them from there if you change your mind.\n\n"
            + "If you choose Remove from Library Only, the files stay where they are.",
            LibraryRemoval.RecycleMessage(12, null, onIpod: false, stillInFolder: false, severalArtists: false, noRecycleBin: 0));
        t.Equal("recycle: the question for one song, still in a music folder, on an iPod",
            "This song will be removed from your library. Its play count and rating in Wheelhouse are lost.\n\n"
            + "Do you also want to move the music file to the Recycle Bin? You can restore it from there if you change your mind.\n\n"
            + "If you choose Remove from Library Only, the file stays where it is. It's in one of your music folders, so it comes back the next time Wheelhouse checks that folder. To stop that, remove the folder in ⋯ > Music Folders.\n\n"
            + "This song is on your iPod. If the iPod syncs your entire library, the next sync removes it from the iPod too.",
            LibraryRemoval.RecycleMessage(1, null, onIpod: true, stillInFolder: true, severalArtists: false, noRecycleBin: 0));
        var albums = LibraryRemoval.RecycleMessage(37, "3 albums named “Greatest Hits”", false, false, severalArtists: true, noRecycleBin: 2);
        t.True("recycle: albums by several artists, and files on a drive with no Recycle Bin",
            albums.StartsWith("37 songs, by several artists, will be removed from your library.", StringComparison.Ordinal)
            && albums.Contains("2 of the files are on a network or removable drive, which has no Recycle Bin, so they stay where they are.", StringComparison.Ordinal),
            albums);
        var tooBig = LibraryRemoval.RecycleMessage(12, null, false, false, false, noRecycleBin: 0, tooBig: 1);
        t.True("recycle: the question says which files don't fit",
            tooBig.Contains("\n\n1 of the files is too big for the Recycle Bin, so it stays where it is.\n\n", StringComparison.Ordinal), tooBig);
        t.Equal("recycle: no file can go → the plain question gets this sentence",
            " The files are on a network or removable drive, which has no Recycle Bin, so they stay where they are.", LibraryRemoval.NotTriedSentences(3, 0, 3));
        t.Equal("recycle: none fit → the plain question says they're too big",
            " The files are too big for the Recycle Bin, so they stay where they are.", LibraryRemoval.NotTriedSentences(0, 4, 4));
        t.Equal("recycle: one file too big", " The file is too big for the Recycle Bin, so it stays where it is.", LibraryRemoval.NotTriedSentences(0, 1, 1));
        t.Equal("recycle: both reasons",
            " 1 of the files is on a network or removable drive, which has no Recycle Bin, so it stays where it is. 2 of the files are too big for the Recycle Bin, so they stay where they are.",
            LibraryRemoval.NotTriedSentences(1, 2, 3));
        t.Equal("recycle: nothing to say when the files are missing", "", LibraryRemoval.NotTriedSentences(0, 0, 0));
        t.Equal("recycle: done", "Moved 12 songs to the Recycle Bin and removed them from your library.", LibraryRemoval.RecycledText(12, 12));
        t.Equal("recycle: done, one", "Moved 1 song to the Recycle Bin and removed it from your library.", LibraryRemoval.RecycledText(1, 1));
        t.Equal("recycle: done, some files already missing",
            "Removed 12 songs from your library and moved 10 files to the Recycle Bin.", LibraryRemoval.RecycledText(12, 10));
        t.Equal("recycle: done, with emptied album folders",
            "Moved 12 songs and 2 emptied album folders to the Recycle Bin and removed the songs from your library.", LibraryRemoval.RecycledText(12, 12, 2));
        t.Equal("recycle: done, one song and its folder",
            "Moved 1 song and 1 emptied album folder to the Recycle Bin and removed the song from your library.", LibraryRemoval.RecycledText(1, 1, 1));
        t.Equal("recycle: done, missing files and a folder",
            "Removed 12 songs from your library and moved 10 files and 1 emptied album folder to the Recycle Bin.", LibraryRemoval.RecycledText(12, 10, 1));
        t.Equal("recycle: partly",
            "Removed 12 songs from your library. 2 files couldn't be moved to the Recycle Bin and were left where they are:",
            LibraryRemoval.PartlyRecycledMessage(12, 2));
        t.Equal("recycle: partly, one file",
            "Removed 3 songs from your library. 1 file couldn't be moved to the Recycle Bin and was left where it is:",
            LibraryRemoval.PartlyRecycledMessage(3, 1));
        t.Equal("recycle: partly, with emptied album folders",
            "Removed 12 songs from your library and moved 3 emptied album folders to the Recycle Bin. 2 files couldn't be moved to the Recycle Bin and were left where they are:",
            LibraryRemoval.PartlyRecycledMessage(12, 2, 3));
        t.True("recycle: the reasons are plain",
            LibraryRemoval.FailureLine(@"C:\a.mp3", RecycleFailure.InUse) == @"C:\a.mp3 — in use (for example, the song that's playing)"
            && LibraryRemoval.FailureLine("x", RecycleFailure.AccessDenied) == "x — access denied"
            && LibraryRemoval.FailureLine("x", RecycleFailure.NoRecycleBin) == "x — no Recycle Bin on that drive"
            && LibraryRemoval.FailureLine("x", RecycleFailure.TooBig) == "x — too big for the Recycle Bin"
            && LibraryRemoval.FailureLine("x", RecycleFailure.Other) == "x — Windows couldn't move it");
        t.True("recycle: a network path has no Recycle Bin", !FileRecycling.IsOnLocalFixedDrive(@"\\server\share\a.mp3"));

        t.True("recycle room: fits only with 10% spare; unknown or no room never fits",
            FileRecycling.Fits(900, 1000) && !FileRecycling.Fits(901, 1000) && !FileRecycling.Fits(1, null) && !FileRecycling.Fits(0, 0)
            && FileRecycling.Fits(0, 1000));
        t.True("recycle: big removals (over 200 songs or over 5 GB) make Cancel the default",
            !FileRecycling.IsBigRemoval(200, 5L << 30) && FileRecycling.IsBigRemoval(201, 0) && FileRecycling.IsBigRemoval(1, (5L << 30) + 1));
    }

    private static void Leftovers(Check t, string work)
    {
        t.True("tidy: covers, logs, playlists, desktop.ini and Thumbs.db are leftovers (any case)",
            new[] { "cover.jpg", "FOLDER.JPEG", "a.png", "b.gif", "c.bmp", "d.webp", "info.txt", "x.nfo", "rip.log", "cd.cue", "p.m3u", "p.m3u8", "p.pls",
                    "c.sfv", "c.md5", "x.accurip", "desktop.ini", "Thumbs.db", "THUMBS.DB" }.All(FileRecycling.IsLeftover));
        t.True("tidy: audio and unknown files are not leftovers",
            !new[] { "a.mp3", "b.flac", "c.m4a", "notes.docx", "video.mp4", "noext" }.Any(FileRecycling.IsLeftover));

        var w = Path.Combine(work, "lib");
        var live = Path.Combine(w, "Live");
        var watched = new[] { w, live };
        var drive = Path.GetPathRoot(work)!;
        t.True("tidy: a folder inside a watched folder may be tidied", FileRecycling.MayTidy(Path.Combine(w, "Artist", "Album"), watched));
        t.True("tidy: never a watched folder, one holding a watched folder, a drive root, or a folder outside the watched ones",
            !FileRecycling.MayTidy(w, watched) && !FileRecycling.MayTidy(live, watched) && !FileRecycling.MayTidy(work, watched)
            && !FileRecycling.MayTidy(drive, watched) && !FileRecycling.MayTidy(Path.Combine(work, "Downloads"), watched)
            && !FileRecycling.MayTidy(w + Path.DirectorySeparatorChar, watched));
    }

    private static void Recycler(Check t, string work)
    {
        var dir = Path.Combine(work, "recycler");
        var a = Touch(Path.Combine(dir, "a.mp3"));
        var b = Touch(Path.Combine(dir, "b.mp3"));
        var locked = Touch(Path.Combine(dir, "playing.mp3"));
        var fake = new FakeRecycler();
        RecycleResult result;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            result = fake.Recycle([a, b, locked, Path.Combine(dir, "missing.mp3")]);
        t.True("recycler: the files that went are listed; a file in use stays with the reason; a missing one is ignored",
            result.Recycled.Count == 2 && !File.Exists(a) && !File.Exists(b) && File.Exists(locked)
            && result.Failed.Count == 1 && result.Failed[0].Path == locked && result.Failed[0].Why == RecycleFailure.InUse,
            string.Join(", ", result.Failed));
        t.True("recycler: a file found in use isn't tried again", fake.Calls.Count == 1, fake.Calls.Count.ToString());

        // A locked file early in a big batch stops the rest of that batch (as the shell does): the rest go on the retry,
        // in a few calls, not one per file.
        var many = Enumerable.Range(0, 400).Select(i => Touch(Path.Combine(dir, "many", $"{i:D3}.mp3"))).ToList();
        fake = new FakeRecycler();
        using (new FileStream(many[3], FileMode.Open, FileAccess.Read, FileShare.None))
            result = fake.Recycle(many);
        t.True("recycler: one locked file among 400 → the others still go, in 2 calls",
            result.Recycled.Count == 399 && result.Failed.Single().Why == RecycleFailure.InUse && fake.Calls.Count == 2,
            $"{result.Recycled.Count} moved, {fake.Calls.Count} calls");

        // A file the system reports failing gets one try of its own; the rest go on together: a few calls, not 400.
        many = Enumerable.Range(0, 400).Select(i => Touch(Path.Combine(dir, "stubborn", $"{i:D3}.mp3"))).ToList();
        fake = new FakeRecycler();
        foreach (var i in new[] { 5, 150, 390 }) fake.Stubborn.Add(Path.GetFullPath(many[i]));
        result = fake.Recycle(many);
        t.True("recycler: 3 stubborn files among 400 → the other 397 go, in far fewer calls than files",
            result.Recycled.Count == 397 && result.Failed.Count == 3 && result.Failed.All(f => f.Why == RecycleFailure.Other) && fake.Calls.Count <= 8,
            $"{result.Recycled.Count} moved, {fake.Calls.Count} calls");

        // If the system doesn't say which file failed, the rest are retried in halves: still far fewer calls than files.
        many = Enumerable.Range(0, 400).Select(i => Touch(Path.Combine(dir, "silent", $"{i:D3}.mp3"))).ToList();
        var silent = new SilentRecycler();
        foreach (var i in new[] { 0, 150, 390 }) silent.Stubborn.Add(Path.GetFullPath(many[i]));
        result = silent.Recycle(many);
        t.True("recycler: no per-file answer, 3 stubborn files among 400 → the other 397 go, in under 60 calls",
            result.Recycled.Count == 397 && result.Failed.Count == 3 && silent.Calls < 60, $"{result.Recycled.Count} moved, {silent.Calls} calls");

        // A file the shell would delete for good is refused: it stays, reported as "no Recycle Bin", never tried again.
        var keep = Touch(Path.Combine(dir, "refuse", "keep.mp3"));
        var go = Touch(Path.Combine(dir, "refuse", "go.mp3"));
        fake = new FakeRecycler();
        fake.Refuse.Add(Path.GetFullPath(keep));
        result = fake.Recycle([keep, go]);
        t.True("recycler: a file Windows would delete for good stays (no Recycle Bin); the rest still go",
            File.Exists(keep) && !File.Exists(go) && result.Failed.Single() == (Path.GetFullPath(keep), RecycleFailure.NoRecycleBin)
            && fake.AllPaths.Count(p => p.Equals(Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) == 1);

        // Reported done but with no Recycle Bin copy: listed as deleted, never counted as moved, not tried again.
        var nuked = Touch(Path.Combine(dir, "nuke", "gone.mp3"));
        var fineToo = Touch(Path.Combine(dir, "nuke", "fine.mp3"));
        fake = new FakeRecycler();
        fake.Nuke.Add(Path.GetFullPath(nuked));
        result = fake.Recycle([nuked, fineToo]);
        t.True("recycler: done without a Recycle Bin copy → reported as deleted, not as moved",
            result.Recycled.SequenceEqual([Path.GetFullPath(fineToo)]) && result.Failed.Single() == (Path.GetFullPath(nuked), RecycleFailure.DeletedNotRecycled)
            && fake.Calls.Count == 1, string.Join(", ", result.Failed));
        t.Equal("recycler: its line in the list", "x — Windows deleted it instead of moving it to the Recycle Bin",
            LibraryRemoval.FailureLine("x", RecycleFailure.DeletedNotRecycled));
        t.Equal("recycler: the message doesn't say it was left where it is",
            "Removed 3 songs from your library. 2 files weren't moved to the Recycle Bin:", LibraryRemoval.PartlyRecycledMessage(3, 2, 0, deleted: 1));
        var nukeRoot = Path.Combine(dir, "nuke-tidy");
        var nukeAlbum = Path.GetFullPath(Path.Combine(nukeRoot, "Album"));
        var song = Touch(Path.Combine(nukeAlbum, "01.mp3"));
        Touch(Path.Combine(nukeAlbum, "cover.jpg"));
        File.Delete(song);
        fake = new FakeRecycler();
        fake.Nuke.Add(nukeAlbum);
        var tidied = FileRecycling.TidyFolders([song], [nukeRoot], fake);
        t.True("recycler: a folder Windows deleted instead of recycling isn't counted as tidied",
            tidied.Count == 0 && fake.AllPaths.Contains(nukeAlbum, StringComparer.OrdinalIgnoreCase));

        // Room is measured per volume: a drive mounted in a folder has its own Recycle Bin.
        var onC = Touch(Path.Combine(dir, "vol", "c", "a.mp3"), 600);
        var onMount = Touch(Path.Combine(dir, "vol", "mount", "b.mp3"), 600);
        var songsByPath = new[] { onC, onMount }.Select(p => new Track { Path = Path.GetFullPath(p) }).ToList();
        string Vol(string p) => p.Contains(Path.Combine("vol", "mount"), StringComparison.OrdinalIgnoreCase) ? "M" : "C";
        var sorted = RemovalFiles.Sort(songsByPath, _ => true, p => Vol(p) == "M" ? 1000 : 100, Vol);
        t.True("recycle room: each volume is measured on its own (the mounted one fits, the other doesn't)",
            sorted.Recyclable.SequenceEqual([Path.GetFullPath(onMount)]) && sorted.TooBig.SequenceEqual([Path.GetFullPath(onC)]));
        sorted = RemovalFiles.Sort(songsByPath, _ => true, _ => 1000, _ => "C");
        t.True("recycle room: files on one volume are added up (1,200 bytes don't fit in 1,000)",
            sorted.Recyclable.Count == 0 && sorted.TooBig.Count == 2);
    }

    private static void Tidy(Check t, string work)
    {
        var w = Path.Combine(work, "tidy");
        string F(params string[] parts) => Touch(Path.Combine([w, .. parts]));
        var recycled = new List<string>
        {
            F("Artist1", "AlbumA", "01.mp3"),          // leftovers only → AlbumA, then the empty Artist1
            F("Artist2", "AlbumB", "01.mp3"),          // another song stays → kept
            F("Artist2", "AlbumC", "01.mp3"),          // an unknown file stays → kept
            F("Artist3", "AlbumD", "01.mp3"),          // a subfolder → kept
            F("Artist4", "AlbumE", "01.mp3"),          // leftovers → AlbumE; Artist4 still has a picture → kept
            F("loose.mp3"),                            // straight in the watched folder → the watched folder is never tidied
        };
        F("Artist1", "AlbumA", "cover.JPG"); F("Artist1", "AlbumA", "desktop.ini"); F("Artist1", "AlbumA", "rip.log");
        F("Artist2", "AlbumB", "02.flac");
        F("Artist2", "AlbumC", "notes.docx");
        F("Artist3", "AlbumD", "Scans", "back.jpg");
        F("Artist4", "AlbumE", "folder.jpg"); F("Artist4", "artist.jpg");
        F("cover.jpg");
        foreach (var r in recycled) File.Delete(r);   // as if they just went to the Recycle Bin

        var fake = new FakeRecycler();
        var done = FileRecycling.TidyFolders(recycled, [w], fake);
        bool Gone(params string[] parts) => !Directory.Exists(Path.Combine([w, .. parts]));
        t.True("tidy: a folder with only leftovers goes, then its parent once it's empty",
            Gone("Artist1", "AlbumA") && Gone("Artist1"), string.Join(", ", done));
        t.True("tidy: a folder with another song stays", !Gone("Artist2", "AlbumB"));
        t.True("tidy: a folder with an unknown file stays", !Gone("Artist2", "AlbumC"));
        t.True("tidy: a folder with a subfolder stays", !Gone("Artist3", "AlbumD"));
        t.True("tidy: a parent that isn't empty stays", Gone("Artist4", "AlbumE") && !Gone("Artist4"));
        t.True("tidy: the watched folder itself is never tidied", Directory.Exists(w));
        t.True("tidy: only those three folders went, each to the recycler (never deleted another way)",
            done.Count == 3 && fake.AllPaths.Count() == 3, string.Join(", ", done));

        // Limits: at most 10 leftover files and 20 MB, so a broad folder of photos or notes stays.
        var w2 = Path.Combine(work, "tidy-limits");
        string G(params string[] parts) => Touch(Path.Combine([w2, .. parts]));
        var gone = new List<string>
        {
            G("Ten", "01.mp3"), G("Eleven", "01.mp3"), G("Big", "01.mp3"), G("JustUnder", "01.mp3"), G("NoRoom", "Album", "01.mp3"),
        };
        for (var i = 0; i < 10; i++) G("Ten", $"scan{i}.jpg");
        for (var i = 0; i < 11; i++) G("Eleven", $"photo{i}.jpg");
        Touch(Path.Combine(w2, "Big", "poster.png"), (int)FileRecycling.TidyMaxBytes + 1);
        Touch(Path.Combine(w2, "JustUnder", "poster.png"), (int)FileRecycling.TidyMaxBytes);
        G("NoRoom", "Album", "cover.jpg");
        foreach (var r in gone) File.Delete(r);
        fake = new FakeRecycler { Room = p => p.Contains("NoRoom", StringComparison.OrdinalIgnoreCase) ? null : 1L << 40 };
        done = FileRecycling.TidyFolders(gone, [w2], fake);
        bool Gone2(params string[] parts) => !Directory.Exists(Path.Combine([w2, .. parts]));
        t.True("tidy limits: 10 leftover files → tidied; 11 → kept", Gone2("Ten") && !Gone2("Eleven"), string.Join(", ", done));
        t.True("tidy limits: leftovers up to 20 MB → tidied; over 20 MB → kept", Gone2("JustUnder") && !Gone2("Big"));
        t.True("tidy: a folder whose drive's Recycle Bin room can't be told stays", !Gone2("NoRoom", "Album") && !Gone2("NoRoom"));
        t.True("tidy: the result names the tidied folders",
            done.Count == 2 && done.Contains(Path.GetFullPath(Path.Combine(w2, "Ten"))) && done.Contains(Path.GetFullPath(Path.Combine(w2, "JustUnder"))),
            string.Join(", ", done));
    }

    private static (MainViewModel Vm, MusicLibrary Library, FakeUi Ui, FakeRecycler Recycler) MakeVm(string work)
    {
        var library = new MusicLibrary(null);
        var ui = new FakeUi();
        var store = new SettingsStore(Path.Combine(work, "settings"));
        var vm = new MainViewModel(library, new LibraryScanner(library), new TagEditor(library), new FakePlayer(), ui, store.Load(), store);
        var recycler = new FakeRecycler();
        vm.Recycler = recycler;
        vm.CanRecycle = p => !p.Contains("removable", StringComparison.OrdinalIgnoreCase);   // a pretend USB stick
        return (vm, library, ui, recycler);
    }

    private static List<Track> AddSongs(MusicLibrary library, params string[] paths)
    {
        library.AddOrUpdateFromScan(paths.Select((p, i) => new Track
        {
            Path = Touch(p), Title = Path.GetFileNameWithoutExtension(p), Artist = "A", AlbumArtist = "A", Album = "B", TrackNumber = i + 1, DurationMs = 1000,
        }).ToList());
        return paths.Select(p => library.Snapshot().Single(x => string.Equals(x.Path, Path.GetFullPath(p), StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private static void Select(MainViewModel vm, IEnumerable<Track> songs) =>
        vm.SelectedRows = songs.Select(s => (object)new TrackRowViewModel(s)).ToList();

    private static async Task Routing(Check t, string work)
    {
        var music = Path.Combine(work, "routing");
        var (vm, library, ui, recycler) = MakeVm(work);
        var songs = AddSongs(library, Path.Combine(music, "Album", "1.mp3"), Path.Combine(music, "Album", "2.mp3"));
        Select(vm, songs);

        ui.RemoveChoiceAnswer = RemoveChoice.Cancel;
        var removed = await vm.RemoveFromLibraryAsync(null);
        t.True("recycle: Cancel changes nothing (no files touched)",
            removed == 0 && library.Count == 2 && recycler.Calls.Count == 0 && songs.All(s => File.Exists(s.Path)) && ui.Confirms.Count == 0);
        t.True("recycle: the three-way question is asked with the plain title",
            ui.RemoveChoices.Count == 1 && ui.RemoveChoices[0].Title == "Remove 2 songs?"
            && ui.RemoveChoices[0].Message.Contains("move the music files to the Recycle Bin", StringComparison.Ordinal));

        ui.RemoveChoiceAnswer = RemoveChoice.LibraryOnly;
        Select(vm, songs);
        removed = await vm.RemoveFromLibraryAsync(null);
        t.True("recycle: Remove from Library Only doesn't touch the files",
            removed == 2 && library.Count == 0 && recycler.Calls.Count == 0 && songs.All(s => File.Exists(s.Path))
            && vm.Activity == "Removed 2 songs from your library.", vm.Activity);

        // Move to Recycle Bin: exactly the chosen files on drives with a Recycle Bin; the emptied album folder goes too.
        var album = Path.Combine(music, "Kept Album");
        library.AddWatchFolder(music);
        songs = AddSongs(library, Path.Combine(album, "1.mp3"), Path.Combine(album, "2.mp3"), Path.Combine(music, "Other", "3.mp3"));
        Touch(Path.Combine(album, "cover.jpg"));
        Select(vm, songs.Take(2));
        ui.RemoveChoiceAnswer = RemoveChoice.RecycleBin;
        var inLibraryAtSend = -1;
        recycler.BeforeSend = () => { if (inLibraryAtSend < 0) inLibraryAtSend = library.Count; };
        removed = await vm.RemoveFromLibraryAsync(null);
        recycler.BeforeSend = null;
        t.True("recycle: Move to Recycle Bin sends exactly the chosen files",
            removed == 2 && recycler.Calls.Count >= 1 && recycler.Calls[0].OrderBy(x => x).SequenceEqual(songs.Take(2).Select(s => s.Path).OrderBy(x => x))
            && songs.Take(2).All(s => !File.Exists(s.Path)) && File.Exists(songs[2].Path) && library.Count == 1);
        t.True("recycle: the songs leave the library before their files are moved (so the pre-opened next song is let go)", inLibraryAtSend == 1,
            inLibraryAtSend.ToString());
        t.True("recycle: a small removal keeps Move to Recycle Bin as the default", ui.RemoveChoiceCancelDefault[^1] == false);
        t.True("recycle: the album folder left with only its cover goes to the Recycle Bin too (the music folder stays)",
            !Directory.Exists(album) && recycler.AllPaths.Contains(album, StringComparer.OrdinalIgnoreCase) && Directory.Exists(music)
            && vm.LastRemovalFolders.SequenceEqual([album], StringComparer.OrdinalIgnoreCase));
        t.Equal("recycle: the status line names the emptied folder",
            "Moved 2 songs and 1 emptied album folder to the Recycle Bin and removed the songs from your library.", vm.Activity);
        t.True("recycle: no list when every file went", ui.ListMessages.Count == 0);

        // Partly: one file in use, one on a removable drive, one already missing. All three leave the library.
        var inUse = Path.Combine(music, "Mixed", "playing.mp3");
        var stick = Path.Combine(work, "removable", "song.mp3");
        var missing = Path.Combine(music, "Mixed", "gone.mp3");
        var fine = Path.Combine(music, "Mixed", "fine.mp3");
        songs = AddSongs(library, inUse, stick, missing, fine);
        File.Delete(missing);
        Select(vm, songs);
        var callsBefore = recycler.Calls.Count;
        using (new FileStream(inUse, FileMode.Open, FileAccess.Read, FileShare.None))
            removed = await vm.RemoveFromLibraryAsync(null);
        t.True("recycle partly: only the files on a drive with a Recycle Bin are tried (not the removable one, not the missing one)",
            recycler.Calls[callsBefore].OrderBy(x => x).SequenceEqual(new[] { inUse, fine }.Select(Path.GetFullPath).OrderBy(x => x)));
        t.True("recycle partly: every chosen song still leaves the library", removed == 4 && songs.All(s => library.Get(s.Id) is null));
        t.True("recycle partly: the files that stayed are listed with plain reasons (the missing one isn't)",
            ui.ListMessages.Count == 1 && ui.ListMessages[0].Title == "Some Files Weren't Moved"
            && ui.ListMessages[0].Message == "Removed 4 songs from your library. 2 files couldn't be moved to the Recycle Bin and were left where they are:"
            && ui.ListMessages[0].Header == "Show the files (2)"
            && ui.ListMessages[0].Items.Contains(Path.GetFullPath(inUse) + " — in use (for example, the song that's playing)")
            && ui.ListMessages[0].Items.Contains(Path.GetFullPath(stick) + " — no Recycle Bin on that drive")
            && ui.ListMessages[0].Items.Count == 2,
            string.Join(" | ", ui.ListMessages.LastOrDefault().Items ?? []));
        t.True("recycle partly: the file in use and the removable one are still there", File.Exists(inUse) && File.Exists(stick) && !File.Exists(fine));
        t.True("recycle partly: the folder still holding a song isn't tidied", Directory.Exists(Path.Combine(music, "Mixed")));

        // Nothing can go to the Recycle Bin: the plain question, with a sentence saying why.
        songs = AddSongs(library, Path.Combine(work, "removable", "two.mp3"));
        Select(vm, songs);
        ui.ConfirmAnswer = false;
        var asked = ui.RemoveChoices.Count;
        await vm.RemoveFromLibraryAsync(null);
        t.True("recycle: only removable-drive files → no Recycle Bin choice, the plain question says why",
            ui.RemoveChoices.Count == asked && ui.Confirms.Count == 1
            && ui.Confirms[0].Message.EndsWith("The file is on a network or removable drive, which has no Recycle Bin, so it stays where it is.", StringComparison.Ordinal),
            ui.Confirms.LastOrDefault().Message);

        // Not during a scan.
        vm.IsScanning = true;
        t.True("recycle: unavailable during a scan (nothing asked)", await vm.RemoveFromLibraryAsync(null) == 0 && ui.Confirms.Count == 1 && ui.RemoveChoices.Count == asked);
        vm.IsScanning = false;

        // The Recycle Bin is too full (or its room can't be told): no Recycle Bin choice; the plain question says why.
        songs = AddSongs(library, Path.Combine(music, "Full", "1.mp3"), Path.Combine(music, "Full", "2.mp3"));   // 3 bytes each
        foreach (var room in new long?[] { 6, null })
        {
            recycler.Room = _ => room;
            Select(vm, songs);
            var confirms = ui.Confirms.Count;
            var calls = recycler.Calls.Count;
            await vm.RemoveFromLibraryAsync(null);
            t.True($"recycle: files that don't fit (room {room?.ToString() ?? "unknown"}) → no Recycle Bin choice, nothing moved, the question says why",
                ui.RemoveChoices.Count == asked && ui.Confirms.Count == confirms + 1 && recycler.Calls.Count == calls
                && ui.Confirms[^1].Message.EndsWith("The files are too big for the Recycle Bin, so they stay where they are.", StringComparison.Ordinal)
                && songs.All(s => File.Exists(s.Path) && library.Get(s.Id) is not null),
                ui.Confirms[^1].Message);
        }
        recycler.Room = _ => 1000;
        Select(vm, songs);
        await vm.RemoveFromLibraryAsync(null);
        t.True("recycle: with room, the Recycle Bin is offered again", ui.RemoveChoices.Count == asked + 1);

        // A big removal (over 200 songs) makes Cancel the default button.
        var many = AddSongs(library, Enumerable.Range(0, 201).Select(i => Path.Combine(music, "Many", $"{i:D3}.mp3")).ToArray());
        Select(vm, many);
        ui.RemoveChoiceAnswer = RemoveChoice.Cancel;
        await vm.RemoveFromLibraryAsync(null);
        t.True("recycle: over 200 songs → Cancel is the default button", ui.RemoveChoiceCancelDefault[^1]);
        Select(vm, many.Take(200));
        await vm.RemoveFromLibraryAsync(null);
        t.True("recycle: 200 songs → Move to Recycle Bin stays the default", !ui.RemoveChoiceCancelDefault[^1]);
        vm.Dispose();
        library.Dispose();
    }
}
