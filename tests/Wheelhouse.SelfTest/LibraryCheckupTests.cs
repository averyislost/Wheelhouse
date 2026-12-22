using System.Diagnostics;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using static Wheelhouse.SelfTest.LibraryViewsTests;

namespace Wheelhouse.SelfTest;

/// <summary>File ▸ Library Checkup: the rules, ignoring, and the window's logic. Made-up songs and folders only.</summary>
public static class LibraryCheckupTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public static void Run(Check t)
    {
        Console.WriteLine("library checkup:");
        Covers(t);
        Gaps(t);
        Details(t);
        Files(t);
        Duplicates(t);
        Quality(t);
        Ignoring(t);
        Big(t);
        OneThread.Run(() => InWindow(t));
    }

    private static List<LibraryQuery.AlbumGroup> Albums(params Track[] songs) => LibraryQuery.Albums(songs);
    private static string Text(IEnumerable<CheckupFinding> found) => string.Join(" | ", found.Select(f => $"{f.Title}: {f.Note}"));

    /// <summary>Every folder is there, with these files.</summary>
    private static CheckupFolders With(params string[] files) => new(_ => new FolderLook(FolderState.Found, files.ToHashSet(StringComparer.OrdinalIgnoreCase)), _ => true, _ => false);

    private static Track[] Numbered(string album, int count, params int[] numbers) =>
        numbers.Select((n, i) => { var s = Song(100 + i, "Amy", album, n); s.TrackCount = count; return s; }).ToArray();

    private static void Covers(Check t)
    {
        var (bare, inside) = (Song(1, "Amy", "Bare", 1), Song(2, "Amy", "Inside", 1));
        inside.HasEmbeddedArtwork = true;
        var second = Song(3, "Amy", "Inside", 2);
        var loose = Song(4, "Amy", "", 1);
        t.Equal("covers: an album without one; one song with a picture is enough; songs without an album aren't one", "Bare: 1 song",
            Text(LibraryCheckup.MissingCovers(Albums(bare, inside, second, loose), With("a.mp3"))));
        foreach (var name in new[] { "Cover.JPG", "folder.png", "AlbumArt_{1}_Large.jpg" })
            t.Equal($"covers: {name} in the folder is one", 0, LibraryCheckup.MissingCovers(Albums(bare), With(name)).Count);
        t.Equal("covers: another picture isn't", 1, LibraryCheckup.MissingCovers(Albums(bare), With("booklet page 1.jpg")).Count);
        foreach (var state in new[] { FolderState.Missing, FolderState.Unreadable })
            t.Equal($"covers: nothing is said about a folder that is {state}", 0, LibraryCheckup.MissingCovers(Albums(bare), new CheckupFolders(_ => new FolderLook(state, None))).Count);
    }

    private static void Gaps(Check t)
    {
        string In(params Track[] songs) => Text(LibraryCheckup.AlbumGaps(Albums(songs)));
        t.Equal("gaps: numbers in between", "A: Missing 4, 7 of 12", In(Numbered("A", 12, 1, 2, 3, 5, 6, 8, 9, 10, 11, 12)));
        t.Equal("gaps: at the end, known from the count", "A: Missing 4, 5 of 5", In(Numbered("A", 5, 1, 2, 3)));
        t.Equal("gaps: no count, complete as far as anyone knows", "", In(Numbered("A", 0, 1, 2, 3)));
        t.Equal("gaps: a count lower than the numbers", "A: Missing 3 of 4", In(Numbered("A", 2, 1, 2, 4)));
        t.Equal("gaps: a row of numbers", "A: Missing 2-6, 8 of 9", In(Numbered("A", 9, 1, 7, 9)));
        t.Equal("gaps: fewer than 3 numbered songs aren't looked at", "", In(Numbered("A", 12, 1, 9)));
        t.Equal("gaps: a double and an unnumbered song don't count", "", In([.. Numbered("A", 3, 1, 2, 3, 3), Song(9, "Amy", "A", 0)]));
        t.Equal("gaps: songs without an album", "", In(Numbered("", 12, 1, 2, 9)));

        Track On(int disc, int n, int count = 0) { var s = Song(disc * 100 + n, "Amy", "Set", n, disc: disc); s.TrackCount = count; return s; }
        t.Equal("gaps: disc by disc", "Set: Disc 2: missing 2 of 4", In(On(1, 1), On(1, 2), On(1, 3), On(2, 1), On(2, 3), On(2, 4)));
        t.Equal("gaps: a disc that counts on isn't missing the first ones", "", In(On(1, 1), On(1, 2), On(1, 3), On(2, 4), On(2, 5), On(2, 6)));
        t.Equal("gaps: the disc is in the number (101, 201)", "", In(On(0, 101), On(0, 102), On(0, 103), On(0, 201), On(0, 202), On(0, 203)));
        t.Equal("gaps: missing with the disc in the number", "Set: Disc 1: missing 3 of 4", In(On(0, 101), On(0, 102), On(0, 104), On(0, 201), On(0, 202), On(0, 203)));

        var guest = Song(50, "Amy feat. Bob", "A", 3);
        guest.AlbumArtist = "";
        guest.Path = @"C:\made-up\Amy\A\3.mp3";
        t.Equal("gaps: a guest's song in the same folder isn't missing", "", In([.. Numbered("A", 4, 1, 2, 4), guest]));
        guest.Path = @"C:\made-up\Elsewhere\A\3.mp3";
        t.Equal("gaps: in another folder it is", "A: Missing 3 of 4", In([.. Numbered("A", 4, 1, 2, 4), guest]));
        t.Equal("gaps: a very long list is cut short", "1, 3, 5, 7, 9, 11, 13, 15 and 2 more", LibraryCheckup.Ranges([1, 3, 5, 7, 9, 11, 13, 15, 17, 19]));
    }

    private static void Details(Check t)
    {
        var (full, none, one) = (Song(1, "Amy", "A", 1, "Full", "Soul", 2001), new Track { Id = 2, Path = @"C:\made-up\untitled.mp3" }, Song(3, "Amy", "A", 2, "One", "", 2001));
        t.Equal("details: which are missing", "One: No genre | untitled: No title, artist, album, track number, year or genre",
            string.Join(" | ", LibraryCheckup.MissingDetails(Albums(full, none, one)).Select(f => $"{f.Title}: {f.Note}").Order()));
    }

    private static void Files(Check t)
    {
        var (here, gone) = (Song(1, "Amy", "A", 1), Song(2, "Amy", "A", 2));
        var away = Enumerable.Range(1, 40).Select(n => { var s = Song(100 + n, "Bob", "B", n); s.Path = $@"Q:\Music\B{n}\{n}.mp3"; return s; }).ToArray();
        var unplugged = Song(300, "Cat", "C", 1);
        unplugged.Path = @"C:\made-up-share\C\1.mp3";
        var asked = new List<string>();
        CheckupFolders Disk(params string[] missing) => new(f => missing.Any(m => f.StartsWith(m, StringComparison.OrdinalIgnoreCase))
                ? new FolderLook(FolderState.Missing, None) : new FolderLook(FolderState.Found, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(here.Path) }),
            f => { asked.Add(f); return !missing.Any(m => f.StartsWith(m, StringComparison.OrdinalIgnoreCase)); }, _ => false);
        var albums = Albums([here, gone, .. away, unplugged]);
        var found = LibraryCheckup.MissingFiles(albums, [@"C:\made-up", @"C:\made-up-share"], Disk(@"Q:\", @"C:\made-up-share"));
        t.Equal("files: a drive and a folder that are away are one line each, then the songs", @"C:\made-up-share: 1 song | Q:\: 40 songs | Song 2: ", Text(found));
        t.True("files: those lines are marked, the song's isn't", found[0].NotConnected && found[1].NotConnected && !found[2].NotConnected && found[2].Subtitle == gone.Path);
        t.Equal("files: a drive is asked for once", 1, asked.Count(a => a == @"Q:\"));
        t.Equal("files: an album folder that is gone: song by song", 1, LibraryCheckup.MissingFiles(Albums(gone), [@"C:\made-up"], Disk(@"C:\made-up\Amy\A")).Count(f => !f.NotConnected));
        t.Equal("files: a folder that can't be read says nothing", 0, LibraryCheckup.MissingFiles(Albums(here, gone), [], new CheckupFolders(_ => new FolderLook(FolderState.Unreadable, None), _ => true)).Count);
        t.Equal("files: one the listing spells differently is there", 0, LibraryCheckup.MissingFiles(Albums(gone), [], new CheckupFolders(_ => new FolderLook(FolderState.Found, None), _ => true, _ => true)).Count);

        var looked = new List<string>();
        var folders = new CheckupFolders(f => { looked.Add(f); return new FolderLook(FolderState.Found, None); }, f => f != @"Q:\");
        folders.LookAtAll([here, gone, .. away], null, default);
        t.Equal("files: a folder is read once, those of an absent drive never", @"C:\made-up\Amy\A", string.Join(",", looked));
        t.Equal("files: they count as missing", FolderState.Missing, folders.Look(@"Q:\Music\B1").State);
        folders.Forget([@"C:\made-up\Amy\A"]);
        folders.Look(@"C:\made-up\Amy\A");
        t.Equal("files: forgotten = read again", 2, looked.Count);
    }

    private static void Duplicates(Check t)
    {
        Track Copy(long id, string artist, string title, int ms, string album = "A", AudioFormat format = AudioFormat.Mp3, int kbps = 192)
        {
            var s = Song(id, artist, album, 1, title);
            (s.DurationMs, s.Format, s.Bitrate) = (ms, format, kbps);
            return s;
        }
        string In(params Track[] songs) => string.Join(" | ", LibraryCheckup.Duplicates(Albums(songs)).Select(f => string.Join(",", f.Songs.Select(s => s.Id))));
        t.Equal("duplicates: case and spacing don't matter; the best one first", "3,2,1", In(Copy(1, "Amy", "Song", 200_000, kbps: 128), Copy(2, "AMY ", "song", 201_000, "Best of", kbps: 320),
            Copy(3, "Amy", "Song  ", 202_000, "Other", AudioFormat.Flac, 900)));
        t.Equal("duplicates: more than 2 seconds apart aren't", "", In(Copy(1, "Amy", "Song", 200_000), Copy(2, "Amy", "Song", 202_001)));
        t.Equal("duplicates: small steps don't join a short and a long one", "1,2", In(Copy(1, "Amy", "Song", 200_000), Copy(2, "Amy", "Song", 201_900), Copy(3, "Amy", "Song", 203_800)));
        t.Equal("duplicates: another artist or title", "", In(Copy(1, "Amy", "Song", 200_000), Copy(2, "Bob", "Song", 200_000), Copy(3, "Amy", "Song (Live)", 200_000)));
        t.Equal("duplicates: without a title, artist or length nothing is said", "", In(Copy(1, "", "Song", 9000), Copy(2, "", "Song", 9000), Copy(3, "Amy", "X", 0), Copy(4, "Amy", "X", 0)));
    }

    private static void Quality(Check t)
    {
        bool Low(AudioFormat format, int kbps)
        {
            var s = Song(1, "Amy", "A", 1);
            (s.Format, s.Bitrate) = (format, kbps);
            return LibraryCheckup.LowQuality(Albums(s)).Count == 1;
        }
        t.True("quality: MP3 and WMA under 192", Low(AudioFormat.Mp3, 160) && Low(AudioFormat.Wma, 128) && !Low(AudioFormat.Mp3, 192) && !Low(AudioFormat.Wma, 192));
        t.True("quality: AAC and Ogg under 128", Low(AudioFormat.Aac, 96) && Low(AudioFormat.Ogg, 112) && !Low(AudioFormat.Aac, 128) && !Low(AudioFormat.Ogg, 128));
        t.True("quality: Opus under 96", Low(AudioFormat.Opus, 64) && !Low(AudioFormat.Opus, 96));
        t.True("quality: a file made at 128 that came out at 125 is fine", !Low(AudioFormat.Aac, 125) && Low(AudioFormat.Aac, 120));
        t.True("quality: never lossless, nor an unknown bit rate", !Low(AudioFormat.Flac, 100) && !Low(AudioFormat.Alac, 100) && !Low(AudioFormat.Mp3, 0));
    }

    private static void Ignoring(Check t)
    {
        var folder = Path.Combine(Path.GetTempPath(), "wheelhouse-checkup-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var songs = Enumerable.Range(1, 3).Select(n => Song(n, "Amy", "A", n, "Same")).ToArray();
            CheckupFinding Of(CheckupKind kind, params Track[] of) => new(kind, of.Select(s => s.Path).ToList(), "x", "", "", of);
            var ignored = new CheckupIgnored(folder);
            t.True("ignoring: saved", ignored.Set([Of(CheckupKind.Duplicates, songs[0], songs[1])], true) && File.Exists(Path.Combine(folder, CheckupIgnored.FileName)));
            var again = new CheckupIgnored(folder);
            t.True("ignoring: remembered, for that check only", again.Has(Of(CheckupKind.Duplicates, songs[0], songs[1])) && !again.Has(Of(CheckupKind.LowQuality, songs[0])));
            t.True("ignoring: a new copy brings a duplicate back", !again.Has(Of(CheckupKind.Duplicates, songs)));
            again.Set([Of(CheckupKind.Duplicates, songs[0], songs[1])], false);
            t.True("ignoring: and undone", !new CheckupIgnored(folder).Has(Of(CheckupKind.Duplicates, songs[0], songs[1])));
            File.WriteAllText(Path.Combine(folder, CheckupIgnored.FileName), "{ broken");
            t.True("ignoring: a damaged file ignores nothing", !new CheckupIgnored(folder).Has(Of(CheckupKind.Duplicates, songs[0])));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void Big(Check t)
    {
        var songs = Enumerable.Range(0, 50_000).Select(i =>
        {
            var s = Song(i + 1, $"Artist {i / 10 % 1500}", $"Album {i / 10}", i % 10 + 1, $"Song {i % 20_000}", i % 7 == 0 ? "" : "Rock", 2000);
            (s.Format, s.Bitrate, s.TrackCount) = (AudioFormat.Mp3, i % 3 == 0 ? 128 : 320, 12);
            return s;
        }).ToArray();
        var folders = With("a.mp3");
        var watch = Stopwatch.StartNew();
        var albums = LibraryQuery.Albums(songs);
        folders.LookAtAll(songs, null, default);
        var found = LibraryCheckup.MissingCovers(albums, folders).Count + LibraryCheckup.AlbumGaps(albums).Count + LibraryCheckup.MissingDetails(albums).Count
            + LibraryCheckup.MissingFiles(albums, [@"C:\made-up"], folders).Count + LibraryCheckup.Duplicates(albums).Count + LibraryCheckup.LowQuality(albums).Count;
        Console.WriteLine($"  50,000 songs: every check in {watch.ElapsedMilliseconds} ms ({found:N0} findings)");
        t.True("50,000 songs: under 5 seconds, without the disk", found > 50_000 && watch.ElapsedMilliseconds < 5000);
    }

    // ---------- The window ----------

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++) await Task.Delay(20);
    }

    private static async Task InWindow(Check t)
    {
        var songs = new List<Track>
        {
            Song(0, "Amy", "First", 1, "Same", "Soul", 2001), Song(0, "Amy", "Best", 1, "Same", "Soul", 2002), Song(0, "Amy", "First", 2, "Other", "", 2001),
            Song(0, "Bob", "Book", 1, "Chapter", "", 0),
        };
        songs[3].KindChoice = MediaKind.Audiobook;
        using var rig = new Rig(songs, TagEditor.LibraryOnly);
        var (vm, library) = (rig.Vm, rig.Library);
        File.Delete(songs[2].Path);
        LibraryCheckupViewModel? window = null;
        LibraryCheckupViewModel Open(Func<IReadOnlyList<Track>, Task>? remove = null, CheckupFolders? folders = null) => window = new LibraryCheckupViewModel(library, rig.Ui, vm.CheckupIgnored,
            new CheckupTools(Info, null, _ => Task.CompletedTask, remove ?? (s => vm.RemoveFromLibraryAsync(s))), folders, delay: TimeSpan.FromMilliseconds(20));
        var info = new List<string>();
        Task Info(IReadOnlyList<Track> s) { info.Add(string.Join(",", s.Select(x => x.Title))); return Task.CompletedTask; }
        string Counts() => string.Join(",", window!.Checks.Select(c => c.CountText));
        void Go(CheckupKind kind) => window!.SelectedCheck = window.Checks.Single(c => c.Kind == kind);
        string Rows() => string.Join(" | ", window!.Rows.Select(r => (r.IsHeading ? "# " : "") + r.Title));

        Open();
        t.True("window: nothing yet", Counts() == "…,…,…,…,…,…" && window!.EmptyText == "Checking…");
        await window!.CheckAgainAsync();
        t.Equal("window: the counts, audiobooks left out", "2,0,1,1,1,0", Counts());
        t.True("window: done", !window.IsChecking && window.StatusText == "" && window.CheckAgainCommand.CanExecute(null));
        t.True("window: covers; no look-up without the service", Rows() == "First | Best" && window.ShowsCoverButtons && !window.ShowsLookUp && !window.ShowsRemove);
        window.Select(window.Rows);
        t.True("window: a cover for one album at a time", !window.ChooseCoverCommand.CanExecute(null));

        Go(CheckupKind.Duplicates);
        t.Equal("window: a heading and its copies", "# Same | Best | First", Rows().Replace("First | Best", "Best | First"));
        window.Select([window.Rows[0]]);
        t.True("window: a heading can't be chosen", !window.GetInfoCommand.CanExecute(null) && !window.IgnoreCommand.CanExecute(null));
        window.Select(window.Rows);
        t.True("window: not every copy can be removed", !window.RemoveCommand.CanExecute(null) && window.StatusText.StartsWith("Leave at least one copy"));
        window.GetInfoCommand.Execute(null);
        await window.Work;
        t.Equal("window: Get Info on both copies", "Same,Same", info.Single());

        // Remove one: asked first, then the lines follow.
        window.Select([window.Rows[2]]);
        var leaving = window.Rows[2].Songs[0].Id;
        rig.Ui.ConfirmAnswer = false;
        window.RemoveCommand.Execute(null);
        await window.Work;
        t.True("window: remove asks, and Cancel keeps it", rig.Ui.Confirms.Count == 1 && library.Get(leaving) is not null);
        rig.Ui.ConfirmAnswer = true;
        window.RemoveCommand.Execute(null);
        await window.Work;
        await Until(() => window.Rows.Count == 0);
        t.True("window: removed from the library, its file stays, the group is gone", library.Get(leaving) is null && songs.Take(2).All(s => File.Exists(s.Path)) && window.EmptyText == "Nothing found.");

        // A missing song: its message says nothing about a file that stays.
        Go(CheckupKind.MissingFiles);
        window.Select([window.Rows[0]]);
        window.ShowCommand.Execute(null);
        await window.Work;
        t.Equal("window: Show for a missing song", songs[2].Path, rig.Ui.Revealed.Single());
        rig.Ui.ConfirmAnswer = false;
        window.RemoveCommand.Execute(null);
        await window.Work;
        t.True("window: a missing song's question doesn't say its file stays", !rig.Ui.Confirms[^1].Message.Contains("stays"));

        // Fixing a tag checks again; ignoring hides.
        Go(CheckupKind.MissingDetails);
        t.Equal("window: no genre", "No genre", window.Rows.Single().Note);
        window.Select(window.Rows);
        window.IgnoreCommand.Execute(null);
        await window.LastRefresh;
        t.True("window: ignored", window.Rows.Count == 0 && window.SelectedCheck.CountText == "0" && window.EmptyText.Contains("1 you chose to ignore"));
        window.ShowIgnored = true;
        await window.LastRefresh;
        window.Select(window.Rows);
        t.True("window: Show ignored", window.Rows is [{ IsIgnored: true }] && window.IgnoreText == "Stop Ignoring" && window.SelectedCheck.CountText == "0");
        window.IgnoreCommand.Execute(null);
        await window.LastRefresh;
        t.True("window: back again, still chosen", window.SelectedCheck.CountText == "1" && window.Selected.Count == 1 && window.IgnoreText == "Ignore");
        library.Update([window.Rows[0].Songs[0].Id], s => s.Genre = "Soul");
        await Until(() => window.Rows.Count == 0);
        t.Equal("window: a fixed song leaves the list by itself", "0", window.SelectedCheck.CountText);
        window.Dispose();

        // A drive that is away.
        library.AddOrUpdateFromScan([new Track { Path = @"Q:\Music\1.mp3", Title = "Far", Artist = "Cat", Album = "C", TrackNumber = 1 }]);
        Open(folders: new CheckupFolders(folderExists: f => f != @"Q:\" && Directory.Exists(f)));
        await window!.CheckAgainAsync();
        Go(CheckupKind.MissingFiles);
        window.Select([window.Rows.Single(r => r.Finding.NotConnected)]);
        t.True("window: songs of an absent drive can't be removed or shown", !window.RemoveCommand.CanExecute(null) && !window.ShowCommand.CanExecute(null) && window.StatusText.StartsWith("Connect the drive"));
        window.Dispose();

        // Closing stops a check that is running.
        using var hold = new ManualResetEventSlim();
        var looks = 0;
        Open(folders: new CheckupFolders(_ => { Interlocked.Increment(ref looks); hold.Wait(5000); return new FolderLook(FolderState.Found, None); }, _ => true));
        library.AddOrUpdateFromScan([new Track { Path = @"C:\made-up\two\1.mp3", Title = "Two", Artist = "Cat", Album = "C", TrackNumber = 2 }]);
        var running = window!.CheckAgainAsync();
        await Until(() => Volatile.Read(ref looks) == 1);
        window.Dispose();
        hold.Set();
        await running;
        t.Equal("window: closing it stops the check", 1, looks);

        // From the menu, with the real tools.
        rig.Ui.OnLibraryCheckup = w => window = w;
        vm.LibraryCheckupCommand.Execute(null);
        t.True("menu: File > Library Checkup opens it", window is { Checks.Count: 6 });
        await window!.LastCheck;
        t.True("menu: Remove takes a list of songs", vm.RemoveFromLibraryCommand.CanExecute(library.Snapshot()) && !vm.RemoveFromLibraryCommand.CanExecute(new List<Track>()));
    }
}
