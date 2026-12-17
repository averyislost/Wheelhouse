using Wheelhouse.Cd;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>What is on the iPod compared with the library, and copying it: a fake iPod with tiny real MP3s in a temp folder.</summary>
public static class IpodImportTests
{
    private const ulong Mix = 0xBBBB, Empty = 0xCCCC;
    private const string MixName = "Mix ß & Æ";
    private static ulong Pid(int n) => IpodSyncScenario.Pid(n);

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("Importing from the iPod (fake iPod):");
        FileNames(t);
        OnADrive(t);
        FailedByAlbum(t);
        Comparing(t, dir);
        CopiesSongs(t, dir);
        KeepsWhatTheFileSays(t, dir);
        Trouble(t, dir);
        Playlists(t, dir);
        PlaylistsThatStayApart(t, dir);
        Ticks(t, dir);
    }

    /// <summary>What couldn't be copied is listed by album.</summary>
    private static void FailedByAlbum(Check t)
    {
        static IpodTrack Song(string title, string artist, string album) => new() { TrackId = 1, DbTrackId = 1,
            Strings = new Dictionary<int, string> { [MhodType.Title] = title, [MhodType.Artist] = artist, [MhodType.Album] = album } };
        IpodCopyFailure gone = new("its file is missing", "their files are missing"), other = new("something went wrong");
        var better = Enumerable.Range(1, 11).Select(n => Song($"Song {n}", "3 Doors Down", n == 2 ? "the better life" : "The Better Life")).ToList();
        void Says(string name, IReadOnlyList<string> lines, params string[] expected) => t.True("failed: " + name, lines.SequenceEqual(expected), string.Join(" | ", lines));
        Says("a whole album is one line", IpodImportFailures.Lines(better.Select(s => (s, gone)).ToList(), better), "11 songs from \"The Better Life\" by 3 Doors Down weren't copied: their files are missing.");
        Says("part of an album names the songs", IpodImportFailures.Lines([(better[0], gone), (better[4], gone)], better), "2 of 11 songs from \"The Better Life\" by 3 Doors Down weren't copied (\"Song 1\", \"Song 5\"): their files are missing.");
        Says("… but not a long list of them", IpodImportFailures.Lines(better.Take(8).Select(s => (s, gone)).ToList(), better),
            "8 of 11 songs from \"The Better Life\" by 3 Doors Down weren't copied (\"Song 1\", \"Song 2\", \"Song 3\", \"Song 4\", \"Song 5\" and 3 more): their files are missing.");
        var loner = Song("Alone", "Bonobo", "Migration");
        Says("one song keeps its name, other albums and reasons their own line", IpodImportFailures.Lines([(better[0], gone), (better[1], gone), (loner, gone), (better[2], other)], [.. better.Take(3), loner]),
            "2 of 3 songs from \"The Better Life\" by 3 Doors Down weren't copied (\"Song 1\", \"Song 2\"): their files are missing.", "\"Alone\" wasn't copied: its file is missing.", "\"Song 3\" wasn't copied: something went wrong.");
        Says("songs without names", IpodImportFailures.Lines([(Song("", "", ""), gone), (Song("", "", ""), gone)], [Song("", "", ""), Song("", "", "")]), "2 songs from \"Unknown Album\" by Unknown Artist weren't copied: their files are missing.");
        Says("nothing failed", IpodImportFailures.Lines([], better));
    }

    /// <summary>A real iPod is a whole drive, unlike the folders of the other checks.</summary>
    private static void OnADrive(Check t)
    {
        t.True("drive: a song on an iPod that is a whole drive is on it", IpodImporter.IsInside(@"E:\", @"E:\iPod_Control\Music\F01\3 Do.m4a") && IpodImporter.IsInside(@"e:\", @"E:\iPod_Control\Music\F01\3 Do.m4a"));
        t.True("drive: so are the drive itself and a folder on it", IpodImporter.IsInside(@"E:\", @"E:\") && IpodImporter.IsInside(@"E:\", @"E:\Songs") && IpodImporter.IsInside(@"E:\", @"E:\Songs\"));
        t.True("drive: another drive isn't", !IpodImporter.IsInside(@"E:\", @"D:\Music") && !IpodImporter.IsInside(@"E:\", @"D:\"));
        t.True("drive: an iPod in a folder works the same", IpodImporter.IsInside(@"C:\ipod", @"C:\ipod\Songs") && IpodImporter.IsInside(@"C:\ipod\", @"C:\ipod")
            && !IpodImporter.IsInside(@"C:\ipod", @"C:\ipod2\Songs") && !IpodImporter.IsInside(@"C:\ipod", @"C:\ipod\..\secret.mp3"));
    }

    /// <summary>A rig whose iPod songs are real (silent) MP3s without any tags.</summary>
    internal static Rig RealRig(string dir, IReadOnlyCollection<int> librarySongs, bool plays = true)
    {
        var r = MakeRig(dir, librarySongs, 0, plays);
        for (var n = 1; n <= 12; n++) WriteMp3(OnDisk(r, n), n);
        return r;
    }

    private static string OnDisk(Rig r, int n) => Path.Combine(r.Root, "iPod_Control", "Music", $"F0{n % 4}", $"T{n:000}.mp3");

    private static IpodContents Contents(Rig r, IpodSnapshot? snapshot = null) =>
        IpodContents.Make(snapshot ?? IpodSnapshot.Read(r.Root), r.Library.Snapshot(), r.Library.Playlists, r.Records.Load(Identity));

    private static string Music(Rig r) => Path.Combine(r.Work, "imported");

    private static IpodImportRequest Request(Rig r, IReadOnlyList<ulong>? songs = null, IReadOnlyList<ulong>? lists = null, bool complete = true,
        RipFolderLayout layout = RipFolderLayout.ArtistAlbum, string? folder = null)
    {
        var snapshot = IpodSnapshot.Read(r.Root);
        var contents = Contents(r, snapshot);
        var playlists = contents.Playlists.Where(p => lists?.Contains(p.Id) == true).ToList();
        return new IpodImportRequest(snapshot, contents, songs ?? (complete ? contents.NeededFor(playlists) : []), playlists, complete, folder ?? Music(r), layout, TimeZoneInfo.Local);
    }

    private static IpodImportOutcome Import(Rig r, IpodImportRequest request, IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default)
    {
        var access = TestAccess.For(r, r.Runner, []);
        var outcome = new IpodImporter(r.Library, access).Run(request, progress, ct);
        access.SaveImported(Identity, outcome.Notes);
        return outcome;
    }

    private static string[] Files(Rig r) => !Directory.Exists(Music(r)) ? [] : Directory.EnumerateFiles(Music(r), "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Music(r), f)).Order(StringComparer.Ordinal).ToArray();

    private static void FileNames(Check t)
    {
        var info = new RipTrackInfo("Artist", "Album", "Title", 3, 1, 1, Year: 1999);
        string Name(RipTrackInfo i, RipFolderLayout l = RipFolderLayout.ArtistAlbum) => RipNaming.PathInside(@"C:\Music", i, ".mp3", l)!;
        t.Equal("names: artist and album folders", @"Artist\Album\03 Title.mp3", Name(info));
        t.Equal("names: one folder", @"Artist - Album\03 Title.mp3", Name(info, RipFolderLayout.ArtistDashAlbum));
        t.Equal("names: with the year", @"Artist\1999 - Album\03 Title.mp3", Name(info, RipFolderLayout.ArtistYearAlbum));
        t.Equal("names: only the album", @"Album\03 Title.mp3", Name(info, RipFolderLayout.Album));
        t.Equal("names: no track number", @"Artist\Album\Title.mp3", Name(info with { TrackNumber = 0 }));
        t.Equal("names: neither number nor title", @"Artist\Album\Unknown Title.mp3", Name(info with { TrackNumber = 0, Title = " " }));
        t.Equal("names: a title Windows reserves", @"Artist\Album\CON_.mp3", Name(info with { TrackNumber = 0, Title = "CON" }));
        t.Equal("names: disc 2 of an unknown number", @"Artist\Album\2-03 Title.mp3",
            Name(IpodImporter.FileInfoFor(new Track { Artist = "Artist", Album = "Album", Title = "Title", TrackNumber = 3, DiscNumber = 2 })));
    }

    private static void Comparing(Check t, string dir)
    {
        using var r = MakeRig(dir, [3, 4, 5, 6, 7, 8], 0);
        using var more = MakeRig(dir, [2, 9], 0);
        foreach (var n in new[] { 2, 9 }) r.Songs[n] = more.Songs[n];   // not in r's library
        var c = Contents(r);
        t.True("compare: the songs the library lacks, in the iPod's order", c.OnlyOnIpod.Select(s => s.Id).SequenceEqual([Pid(1), Pid(2), Pid(9), Pid(10), Pid(11), Pid(12)]));
        t.True("compare: each library song is found", c.InLibrary.Count == 6 && c.InLibrary[Pid(4)] == r.Songs[4].Id);
        t.True("compare: playlists with their sizes, without the main list", c.Playlists.Select(p => (p.Id, p.Name, p.Songs.Count, p.Missing)).SequenceEqual([(Mix, MixName, 4, 2), (Empty, "Empty", 0, 0)])
            && c.Playlists[0].Songs.SequenceEqual([Pid(3), Pid(7), Pid(11), Pid(1)]));
        t.True("compare: only on the iPod", c.Playlists.All(p => p.LibraryPlaylist is null && p.WhyNotImport is null && p.WhyNotRemove is null));
        var same = r.Library.CreatePlaylist("mix ß & æ");
        t.True("compare: one with the same name goes with it, but isn't linked", Contents(r).Playlists[0] is { IsLinked: false, WhyNotImport: null } p && p.LibraryPlaylist?.Id == same.Id);
        var record = new IpodDeviceRecord { Playlists = [new() { IpodPlaylistId = Mix, LibraryPlaylistId = same.Id }], KeptOffPlaylists = [same.Id, 999] };
        r.Records.Save(Identity, record);
        t.True("compare: a linked one is in Wheelhouse already; kept-off ones that are gone aren't listed", Contents(r) is var linked && linked.Playlists[0] is { IsLinked: true, WhyNotImport: not null }
            && linked.KeptOff.Select(k => k.Id).SequenceEqual([same.Id]));

        // Song by song: what can't be copied and what is probably there already.
        IpodContents With(Func<IpodTrack, IpodTrack> change, params int[] library)
        {
            var snap = IpodSnapshot.Read(r.Root);
            var db = new ITunesDatabase { Header = snap.Database.Header, DatasetTypes = snap.Database.DatasetTypes, Tracks = snap.Database.Tracks.Select(change).ToList(),
                Playlists = snap.Database.Playlists, Albums = snap.Database.Albums };
            return IpodContents.Make(IpodSyncScenario.Snapshot(db, 0, r.Root), library.Select(n => r.Songs[n]).ToList(), [], null);
        }
        static IpodTrack Copy(IpodTrack p, string? title = null, string? location = null, uint media = 1) => new()
        {
            TrackId = p.TrackId, DbTrackId = p.DbTrackId, Size = p.Size, LengthMs = p.LengthMs, MediaType = media,
            Strings = p.Strings.Where(s => s.Key != MhodType.Location || location != "").ToDictionary(s => s.Key,
                s => s.Key == MhodType.Title && title is not null ? title : s.Key == MhodType.Location && location is not null ? location : s.Value),
        };
        IpodOnlySong Only(IpodContents x, int n) => x.OnlyOnIpod.Single(s => s.Id == Pid(n));
        var odd = With(p => p.DbTrackId == Pid(9) ? Copy(p, location: ":iPod_Control:Music:F01:T.m4p") : p.DbTrackId == Pid(10) ? Copy(p, location: "")
            : p.DbTrackId == Pid(11) ? Copy(p, media: 4) : p.DbTrackId == Pid(12) ? Copy(p, media: 0) : p);
        t.True("compare: protected songs and songs without a file are listed with a reason", Only(odd, 9) is { WhyNot: "copy-protected", StartsTicked: false } && !Only(odd, 10).CanCopy);
        t.True("compare: podcasts are left out, songs of no stated kind are not", odd.OnlyOnIpod.All(s => s.Id != Pid(11)) && Only(odd, 12).StartsTicked);
        var alike = With(p => p.DbTrackId == Pid(9) ? Copy(p, title: "Σίσυφος (feat. Someone)") : p, 9);
        t.True("compare: a song that looks like a library song starts unticked", Only(alike, 9) is { LooksLike: { } like, StartsTicked: false, StandIn: not null } && like == r.Songs[9]);
        var near = With(p => p, 2);
        t.True("compare: another song of the album that is just as long never stands in for it", Only(near, 1) is { LooksLike: not null, StandIn: null });
        var twice = With(p => p.DbTrackId == Pid(10) ? new IpodTrack { TrackId = p.TrackId, DbTrackId = p.DbTrackId, Size = 5, LengthMs = 180500, Strings = new Dictionary<int, string>
            { [MhodType.Title] = "Σίσυφος", [MhodType.Artist] = "Ψάλτης", [MhodType.Location] = ":iPod_Control:Music:F02:T010.mp3" } } : p);
        t.True("compare: of two copies on the iPod only the first starts ticked", Only(twice, 9).StartsTicked && Only(twice, 10) is { StartsTicked: false } second && second.CopyOf == Pid(9));
    }

    private static void CopiesSongs(Check t, string dir)
    {
        using var r = RealRig(dir, Enumerable.Range(1, 8).ToList());
        var ipod = TreeHash(r.Root);
        var before = IpodSnapshot.Read(r.Root).Database.Tracks.ToDictionary(x => x.DbTrackId);
        var steps = new List<IpodSyncProgress>();
        var outcome = Import(r, Request(r, [Pid(9), Pid(10), Pid(12)]), new IpodPlaylistRemovalTests.Inline(steps.Add));
        t.True("copy: says what it did", outcome.Result is { Done: true, Problems.Count: 0, Message: "Copied 3 songs from your iPod." }, outcome.Result.Message + string.Join("|", outcome.Result.Problems));
        t.True("copy: proper folders and names", Files(r).SequenceEqual(new[] { @"The Zeta\Alpha Album\03 Middle.mp3", @"Ümlaut Ünited\Symbols\01 🎵 Emoji Track.mp3", @"Ψάλτης\Ελληνικά\01 Σίσυφος.mp3" }), string.Join("|", Files(r)));
        t.True("copy: the iPod isn't touched", TreeHash(r.Root) == ipod);
        t.True("copy: progress counts the songs", steps.Count == 4 && steps[1] is { Done: 1, Total: 3, Current: "🎵 Emoji Track" });

        var song = r.Library.GetByPath(Path.Combine(Music(r), @"The Zeta\Alpha Album\03 Middle.mp3"))!;
        t.True("copy: the library has the iPod's details", song is { Title: "Middle", Artist: "Mid", AlbumArtist: "The Zeta", Album: "Alpha Album", TrackNumber: 3, Year: 2012 });
        var file = TagReader.Read(song.Path);
        t.True("copy: the copy's empty tags are filled in", file is { Title: "Middle", Artist: "Mid", AlbumArtist: "The Zeta", Album: "Alpha Album", TrackNumber: 3, Year: 2012 });
        t.True("copy: the library knows the file as it is now", song.FileSize == new FileInfo(song.Path).Length && song.Format == AudioFormat.Mp3);
        foreach (var n in new[] { 9, 10, 12 })
        {
            var (track, p) = (r.Library.Get(r.Records.Load(Identity)!.Songs.Single(l => l.IpodPersistentId == Pid(n)).LibraryTrackId)!, before[Pid(n)]);
            t.True($"copy: song {n} keeps its rating, plays and skips", (track.Rating, track.PlayCount, track.SkipCount) == (p.Rating, (int)p.PlayCount, (int)p.SkipCount)
                && (p.LastPlayedRaw == 0) == (track.LastPlayedUtc is null), $"{track.PlayCount} {p.PlayCount}");
        }
        t.True("copy: the test iPod did have plays and ratings", before.Values.Any(p => p.PlayCount > 0) && before.Values.Any(p => p.Rating > 0));
        t.True("copy: the ticks still follow the iPod", IpodFirstMatch.Applies(r.Records.Load(Identity)));
        t.True("copy: the list is shorter afterwards", Contents(r).OnlyOnIpod.Select(s => s.Id).SequenceEqual([Pid(11)]));

        var input = Input(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("copy: the next sync has nothing to do for them", plan.Add.Count == 0 && plan.Remove.Count == 0 && !plan.Replacements.Any()
            && !plan.Update.Any(u => u.Song.Path.StartsWith(Music(r))) && plan.Review.All(x => x.OnIpod.DbTrackId == Pid(11)),
            $"add {plan.Add.Count} remove {plan.Remove.Count} update {plan.Update.Count} review {plan.Review.Count}");
        var plays = r.Library.Snapshot().Where(x => x.Path.StartsWith(Music(r))).Sum(x => x.PlayCount);
        t.True("copy: and after it their plays are the same", r.Runner.Run(r.Root, plan, input).Synced
            && r.Library.Snapshot().Where(x => x.Path.StartsWith(Music(r))).Sum(x => x.PlayCount) == plays);
        t.Equal("copy: all twelve songs are still on the iPod", 12, IpodSnapshot.Read(r.Root).Database.Tracks.Count);
    }

    private static void KeepsWhatTheFileSays(Check t, string dir)
    {
        using var r = RealRig(dir, Enumerable.Range(1, 8).ToList());
        var own = TagReader.Read(OnDisk(r, 9));
        (own.Title, own.Artist, own.Album, own.TrackNumber) = ("Sisyphus", "Psaltis", "Greek", 7);
        TagWriter.Write(own);
        File.WriteAllText(OnDisk(r, 10), "not music at all");
        var taken = Path.Combine(Music(r), "Psaltis - Greek", "07 Sisyphus.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(taken)!);
        File.WriteAllText(taken, "mine");
        var outcome = Import(r, Request(r, [Pid(9), Pid(10)], layout: RipFolderLayout.ArtistDashAlbum));
        t.True("tags: the file's own names win, and an existing file is never overwritten", File.ReadAllText(taken) == "mine"
            && r.Library.GetByPath(taken.Replace("Sisyphus", "Sisyphus (2)")) is { Title: "Sisyphus", Year: 2009 }, string.Join("|", Files(r)));
        var damaged = Path.Combine(Music(r), "Ümlaut Ünited - Symbols", "01 🎵 Emoji Track.mp3");
        t.True("tags: a file that can't be read is copied as it is, with the iPod's names", outcome.Result.Problems.Count == 0 && File.ReadAllText(damaged).Contains("not music at all")
            && r.Library.GetByPath(damaged) is { Title: "🎵 Emoji Track", Artist: "Ümlaut Ünited" },
            string.Join("|", outcome.Result.Problems) + (File.Exists(damaged) ? File.ReadAllText(damaged) : "no file") + r.Library.GetByPath(damaged));
        var request = Request(r, [Pid(11)]);
        var song = request.Contents.OnlyOnIpod.Single(s => s.Id == Pid(11)).Song;
        File.WriteAllText(Path.ChangeExtension(OnDisk(r, 11), ".flac"), "not music either");
        var flac = new IpodTrack { TrackId = song.TrackId, DbTrackId = song.DbTrackId, TrackNumber = 9, Strings = song.Strings.ToDictionary(x => x.Key, x => x.Key == MhodType.Location ? x.Value.Replace(".mp3", ".flac") : x.Value) };
        Import(r, request with { Contents = IpodContents.Make(IpodSyncScenario.Snapshot(new ITunesDatabase { Header = request.Snapshot.Database.Header, DatasetTypes = [], Tracks = [flac], Playlists = [], Albums = [] }, 0, r.Root), [], [], null),
            Layout = RipFolderLayout.ArtistDashAlbum });
        t.True("tags: where no tags can be written the copy is exactly the iPod's", Files(r).Any(f => f.EndsWith("09 zz Last.flac") && File.ReadAllText(Path.Combine(Music(r), f)) == "not music either"), string.Join("|", Files(r)));
        t.True("tags: no half-copied files are left", !Files(r).Any(f => f.EndsWith(".part")));
    }

    private static void Trouble(Check t, string dir)
    {
        using var r = RealRig(dir, Enumerable.Range(1, 8).ToList());
        File.Delete(OnDisk(r, 10));
        var outcome = Import(r, Request(r, [Pid(9), Pid(10), Pid(11)]));
        t.True("trouble: a song whose file is missing is listed, the others are copied", outcome.Result is { Done: true, Message: "Copied 2 songs from your iPod.", Problems: ["\"🎵 Emoji Track\" wasn't copied: its file is missing on the iPod."] },
            string.Join("|", outcome.Result.Problems));

        using var s = RealRig(dir, Enumerable.Range(1, 8).ToList());
        using (var stop = new CancellationTokenSource())
        {
            var stopped = Import(s, Request(s, [Pid(9), Pid(10), Pid(11)], [Mix]), new IpodPlaylistRemovalTests.Inline(p => { if (p.Done == 1) stop.Cancel(); }), stop.Token);
            t.True("trouble: Stop keeps what is finished and makes no playlist", stopped.Result.Message == "Stopped. 1 song of 3 was copied and stays in your library. No playlists were imported."
                && Files(s).Length == 1 && s.Records.Load(Identity)!.Songs.Count == 1 && s.Library.Playlists.All(p => p.Name != MixName), stopped.Result.Message);
        }

        using var u = RealRig(dir, Enumerable.Range(1, 8).ToList());
        var gone = Import(u, Request(u, [Pid(9), Pid(10)]), new IpodPlaylistRemovalTests.Inline(p => { if (p.Done == 1) Directory.Move(Path.Combine(u.Root, "iPod_Control"), Path.Combine(u.Work, "unplugged")); }));
        t.True("trouble: an unplugged iPod ends it once", gone.Result.Message.StartsWith("The iPod was unplugged. 1 song of 2") && gone.Result.Problems.Count == 0, gone.Result.Message);

        using var v = RealRig(dir, Enumerable.Range(1, 8).ToList());
        void Refused(string name, IpodImportOutcome o, string says) => t.True("trouble: " + name, !o.Result.Done && o.Result.Message.Contains(says) && o.Result.Message.EndsWith("Nothing was copied.")
            && v.Library.Count == 8, o.Result.Message);
        Refused("a folder on the iPod is refused", Import(v, Request(v, [Pid(9)], folder: Path.Combine(v.Root, "Songs"))), "on the iPod itself");
        Refused("no folder at all", Import(v, Request(v, [Pid(9)]) with { Folder = null }), "Choose a folder");
        Refused("too little room", new IpodImporter(v.Library, TestAccess.For(v, v.Runner, [])) { FreeSpace = _ => 1000 }.Run(Request(v, [Pid(9)])), "isn't enough room");
        File.WriteAllText(Path.Combine(v.Work, "file"), "");
        Refused("a folder that can't be made", Import(v, Request(v, [Pid(9)], folder: Path.Combine(v.Work, "file", "sub"))), "can't use the folder");
        t.True("trouble: a song path that leaves the iPod isn't read", Outside(v).Result.Problems is [var p] && p.Contains("missing"));
    }

    private static IpodImportOutcome Outside(Rig r)
    {
        WriteMp3(Path.Combine(r.Work, "secret.mp3"), 1);
        var request = Request(r, [Pid(9)]);
        var song = request.Contents.OnlyOnIpod.Single(s => s.Id == Pid(9));
        var moved = new IpodTrack { TrackId = song.Song.TrackId, DbTrackId = Pid(9), Strings = new Dictionary<int, string> { [MhodType.Title] = "x", [MhodType.Location] = ":..:secret.mp3" } };
        var db = new ITunesDatabase { Header = request.Snapshot.Database.Header, DatasetTypes = [], Tracks = [moved], Playlists = [], Albums = [] };
        var snapshot = IpodSyncScenario.Snapshot(db, 0, r.Root);
        return new IpodImporter(r.Library, TestAccess.For(r, r.Runner, [])).Run(request with { Snapshot = snapshot, Contents = IpodContents.Make(snapshot, [], [], null) });
    }

    private static void Playlists(Check t, string dir)
    {
        using var r = RealRig(dir, Enumerable.Range(2, 9).ToList());   // without songs 1, 11 and 12
        var mine = r.Library.CreatePlaylist(MixName);
        var outcome = Import(r, Request(r, lists: [Mix]));
        var made = r.Library.Playlists.Single(p => p.Name == MixName + " 2");
        var titles = r.Library.GetPlaylistTracks(made.Id).Select(x => x.Title).ToList();
        t.True("playlist: same songs, same order, the missing ones copied", titles.SequenceEqual(["Ænigma", "Day After", "zz Last", "The Opening"]), string.Join("|", titles));
        t.True("playlist: one with the same name isn't touched", r.Library.Playlists.Single(p => p.Id == mine.Id).TrackIds.Count == 0);
        t.True("playlist: says so", outcome.Result.Message == $"Copied 2 songs from your iPod. Imported the playlist \"{MixName} 2\".", outcome.Result.Message);
        t.True("playlist: it is linked to the iPod's", r.Records.Load(Identity)!.Playlists.Single() is { IpodPlaylistId: Mix } l && l.LibraryPlaylistId == made.Id && Contents(r).Playlists[0].IsLinked);
        r.Library.DeletePlaylist(mine.Id);
        r.Library.RenamePlaylist(made.Id, MixName);
        var plan = IpodSyncPlanner.Plan(Input(r));
        t.True("playlist: the next sync neither copies, changes nor removes it", plan.Playlists.All(p => p.IpodPlaylistId != Mix && p.Library?.Id != made.Id), string.Join("|", plan.Playlists));

        using var w = RealRig(dir, Enumerable.Range(2, 9).ToList());
        var without = Import(w, Request(w, lists: [Mix, Empty], complete: false));
        t.True("playlist: without copying it has what the library has", without.Result is { Message: "Imported 2 playlists.", Problems.Count: 0 } && Files(w).Length == 0
            && w.Library.GetPlaylistTracks(w.Library.Playlists.Single(p => p.Name == MixName).Id).Count == 2);
        t.True("playlist: then the next sync makes the iPod's the same", IpodSyncPlanner.Plan(Input(w)).Playlists.Any(p => p is { Action: IpodPlaylistAction.Update, IpodPlaylistId: Mix }));

        using var none = RealRig(dir, [5]);
        t.True("playlist: one without any song in the library isn't made", Import(none, Request(none, lists: [Mix], complete: false)).Result is { Done: false, Problems.Count: 1 }
            && none.Library.Playlists.All(p => p.Name != MixName));
    }

    /// <summary>Playlists a sync couldn't keep the same: the iPod's own stays and no second one is made there.</summary>
    private static void PlaylistsThatStayApart(Check t, string dir)
    {
        using var r = RealRig(dir, Enumerable.Range(1, 12).ToList());
        var request = Request(r, lists: [Mix]);
        Import(r, request with { Playlists = [request.Playlists[0] with { Kind = IpodPlaylistKind.Smart }] });
        var made = r.Library.Playlists.Single(p => p.Name == MixName);
        var record = r.Records.Load(Identity)!;
        t.True("apart: a smart playlist becomes a plain list", !made.IsSmart && made.TrackIds.Count == 4 && record.Playlists.Count == 0 && record.KeptOffPlaylists.SequenceEqual([made.Id]));
        t.True("apart: the next sync leaves both as they are", IpodSyncPlanner.Plan(Input(r)).Playlists.All(p => p.Library?.Id != made.Id && p.IpodPlaylistId != Mix));

        using var s = RealRig(dir, Enumerable.Range(2, 9).ToList());
        File.Delete(OnDisk(s, 11));
        var outcome = Import(s, Request(s, lists: [Mix]));
        t.True("apart: a playlist that couldn't be completed isn't linked, so the iPod's loses nothing", s.Records.Load(Identity) is { Playlists.Count: 0, KeptOffPlaylists.Count: 1 }
            && outcome.Result.Problems.Any(p => p.Contains("without 1 song that couldn't be copied")), string.Join("|", outcome.Result.Problems));
    }

    /// <summary>"Selected music": what was imported is ticked, so that a sync doesn't take it off the iPod.</summary>
    private static void Ticks(Check t, string dir)
    {
        using var r = RealRig(dir, Enumerable.Range(2, 9).ToList());
        r.Records.Save(Identity, new IpodDeviceRecord { Mode = IpodSyncMode.Selected, LastSyncedUtc = DateTime.UtcNow, Selection = new IpodSelection { ArtistsLinked = true, AlbumKeys = [r.Songs[5].AlbumKey] } });
        Import(r, Request(r, lists: [Mix]));
        var selection = r.Records.Load(Identity)!.Selection;
        t.True("ticks: the copied songs and the playlist are ticked, the rest stays", selection.SongIds.Count == 2 && selection.PlaylistIds.Count == 1 && selection.AlbumKeys.Count == 1);
        var plan = IpodSyncPlanner.Plan(Input(r, IpodSyncMode.Selected, selection: selection));
        t.True("ticks: the next sync removes neither", plan.Remove.All(x => x.OnIpod.DbTrackId != Pid(1) && x.OnIpod.DbTrackId != Pid(11)) && plan.Playlists.All(p => p.IpodPlaylistId != Mix));

        r.Records.Save(Identity, new IpodDeviceRecord { LoadedFromBackup = false });
        File.WriteAllText(r.Records.PathFor(Identity), "{ damaged");
        var access = TestAccess.For(r, r.Runner, []);
        t.True("notes from a backup copy aren't changed", !access.SaveImported(Identity, new IpodImportNotes([], [], [5])) && !access.AllowPlaylist(Identity, 5));
    }
}
