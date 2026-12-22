using System.Security.Cryptography;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The sync runner on a fake iPod (a temp folder holding the mm-style database, its Play Counts and a made-up library of
/// tiny generated MP3s). Never touches a real iPod or the real library or device records.
/// </summary>
public static class IpodSyncRunnerTests
{
    public const string GuidHex = "0123456789abcdef";
    public const string Identity = "guid:" + GuidHex;

    /// <summary>One fake iPod, a library, a record store and a runner, all in a temp folder.</summary>
    public sealed class Rig : IDisposable
    {
        public required string Work { get; init; }
        public required string Root { get; init; }
        public required MusicLibrary Library { get; init; }
        public required FlakyStore Records { get; init; }
        public required TagEditor Tags { get; init; }
        public required IpodSyncRunner Runner { get; init; }
        public required IpodSyncScenario Scenario { get; init; }
        public string BackupRoot => Path.Combine(Work, "backups");
        public string RecordFolder => Path.Combine(Work, "devices");
        /// <summary>iPod song n (1-12) → its library track, when the library has it.</summary>
        public Dictionary<int, Track> Songs { get; } = [];

        public void Dispose()
        {
            Library.Dispose();
            try { Directory.Delete(Work, true); } catch (IOException) { }
        }
    }

    /// <summary>A record store whose saves can be made to fail.</summary>
    public sealed class FlakyStore(string folder) : IpodDeviceRecordStore(folder)
    {
        public bool FailSave { get; set; }

        public override void Save(string identity, IpodDeviceRecord record)
        {
            if (FailSave) throw new IOException("the disk is full");
            base.Save(identity, record);
        }
    }

    /// <summary>A tiny but real MP3 (silent frames) so tag writers and readers work on it.</summary>
    public static void WriteMp3(string path, int seed)
    {
        var frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x64;   // MPEG-1 Layer III, 128 kbps, 44.1 kHz
        var bytes = new List<byte>();
        for (var i = 0; i < 20 + seed % 5; i++) bytes.AddRange(frame);
        File.WriteAllBytes(path, bytes.ToArray());
    }

    /// <summary>
    /// Builds a fake iPod from a copy of the mm-style fixture (12 songs, persistent id 0x1000 + n) and a library holding
    /// <paramref name="librarySongs"/> of them (matching tags) plus <paramref name="newSongs"/> not on the iPod.
    /// </summary>
    public static Rig MakeRig(string dir, IReadOnlyCollection<int> librarySongs, int newSongs, bool withPlayCounts = true, IProgress<string>? log = null)
    {
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-runner-" + Guid.NewGuid().ToString("N")[..8]);
        var root = Path.Combine(work, "iPod");
        var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
        for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", $"F{f:00}"));
        for (var i = 1; i <= 12; i++)
            File.WriteAllText(Path.Combine(root, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"), $"song {i}");
        File.Copy(Path.Combine(dir, "mm-style.itdb"), Path.Combine(itunes, "iTunesDB"));
        if (withPlayCounts) File.Copy(Path.Combine(dir, "play-counts.bin"), Path.Combine(itunes, "Play Counts"));
        var artwork = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Artwork")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB", "mm-style.ArtworkDB"), Path.Combine(artwork, "ArtworkDB"));

        var scenario = new IpodSyncScenario
        {
            Folder = Directory.CreateDirectory(Path.Combine(work, "media")).FullName,
            Database = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"))),
        };
        var library = new MusicLibrary(null);
        var records = new FlakyStore(Path.Combine(work, "devices"));
        var tags = new TagEditor(library);
        var runner = new IpodSyncRunner(library, records, tags,
            _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => TestModels.Classic, Path.Combine(work, "backups"));
        var rig = new Rig { Work = work, Root = root, Library = library, Records = records, Tags = tags, Runner = runner, Scenario = scenario };

        var seed = 0;
        foreach (var n in librarySongs)
        {
            var track = scenario.Like(n, 100 + n);
            WriteMp3(track.Path, seed++);
            track.FileSize = new FileInfo(track.Path).Length;
            library.AddOrUpdateFromScan([track]);
            rig.Songs[n] = track;
        }
        for (var i = 0; i < newSongs; i++)
        {
            var track = scenario.File(200 + i);
            WriteMp3(track.Path, seed++);
            track.FileSize = new FileInfo(track.Path).Length;
            library.AddOrUpdateFromScan([track]);
            rig.Songs[200 + i] = track;
        }
        return rig;
    }

    /// <summary>The planner's input for the rig's current library and iPod, with its saved record (or none).</summary>
    public static IpodSyncInput Input(Rig r, IpodSyncMode mode = IpodSyncMode.EntireLibrary, bool noRecord = false,
        IReadOnlyDictionary<ulong, ReviewChoice>? review = null, IReadOnlySet<string>? unticked = null, IpodSelection? selection = null)
    {
        selection ??= new IpodSelection();
        var snap = IpodSnapshot.Read(r.Root);
        var (playlists, members) = IpodSyncPlanner.PlaylistsToSync(r.Library, mode, selection);
        return new IpodSyncInput(r.Library.Snapshot(), playlists, IpodSyncSelection.Chosen(r.Library, mode, selection), snap,
            noRecord ? null : r.Records.Load(Identity), unticked ?? new HashSet<string>(),
            review ?? new Dictionary<ulong, ReviewChoice>(), _ => null)
        { Mode = mode, PlaylistMembers = members };
    }

    public static string TreeHash(string root)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(root, f) + "\n"));
            if (File.Exists(f)) sha.AppendData(File.ReadAllBytes(f));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod sync runner (fake iPod):");
        FirstAndSecondSync(t, dir);
        Edits(t, dir);
        Refusals(t, dir);
        Cancel(t, dir);
        UnreadableRecord(t, dir);
        RatingsToFiles(t, dir);
        PlaySafety(t, dir);
        HandPairedSurvives(t, dir);
        ExtraCopyGoes(t, dir);
        RatedSongsKeepTheirCover(t, dir);
        MassLoss(t, dir);
        PageChoices(t, dir);
        RecoveryFirst(t, dir);
        PlanCommandIsReadOnly(t, dir);
        FakeCommandRehearsal(t, dir);
        IpodSyncBatchTests.Run(t, dir);
    }

    /// <summary>A hand-paired song stays paired in later syncs, even when its library song isn't ticked in Selected mode.</summary>
    private static void HandPairedSurvives(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 11).ToList(), newSongs: 1, withPlayCounts: false);
        var selection = new IpodSelection { AlbumKeys = [r.Songs[1].AlbumKey] };
        var pair = new Dictionary<ulong, ReviewChoice> { [IpodSyncScenario.Pid(12)] = ReviewChoice.PairWith };
        var input = Input(r, IpodSyncMode.Selected, noRecord: true, review: pair, selection: selection) with
        {
            ReviewPairs = new Dictionary<ulong, long> { [IpodSyncScenario.Pid(12)] = r.Songs[200].Id },
        };
        var plan = IpodSyncPlanner.Plan(input);
        t.True("first sync: song 12 is hand-paired to a song that isn't ticked, and nothing is removed", plan.Remove.Count == 0
            && plan.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(12) && l.HandPaired));
        var first = r.Runner.Run(r.Root, plan, input);
        t.True("first sync succeeds", first.Synced, first.Message);
        var link = r.Records.Load(Identity)!.Songs.SingleOrDefault(l => l.IpodPersistentId == IpodSyncScenario.Pid(12));
        t.True("the record remembers the hand-pairing", link is { HandPaired: true } && link.LibraryTrackId == r.Songs[200].Id);

        input = Input(r, IpodSyncMode.Selected, selection: selection);
        plan = IpodSyncPlanner.Plan(input);
        t.True("second sync: the hand-paired song is not listed for removal", plan.Remove.All(x => x.OnIpod.DbTrackId != IpodSyncScenario.Pid(12)));
        var second = r.Runner.Run(r.Root, plan, input);
        t.True("second sync keeps the pairing", second.Synced && OnIpod(r, IpodSyncScenario.Pid(12)) is not null
            && r.Records.Load(Identity)!.Songs.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(12) && l.HandPaired));
    }

    /// <summary>Keep, then change your mind: the kept song is paired with a library song that is on the iPod already, and one sync settles it.</summary>
    private static void ExtraCopyGoes(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 11).ToList(), newSongs: 1, withPlayCounts: false);
        var pid = IpodSyncScenario.Pid(12);
        var input = Input(r, noRecord: true, review: new Dictionary<ulong, ReviewChoice> { [pid] = ReviewChoice.Keep });
        t.True("extra copy: the first sync keeps song 12 and adds the library song beside it",
            r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input) is { Synced: true, Added: 1 } && r.Records.Load(Identity)!.KeptUnmatched.Contains(pid));
        input = Input(r, review: new Dictionary<ulong, ReviewChoice> { [pid] = ReviewChoice.PairWith }) with { ReviewPairs = new Dictionary<ulong, long> { [pid] = r.Songs[200].Id } };
        // Playlists made on the iPod by something else: one with the old copy, one with both copies.
        var other = r.Records.Load(Identity)!.Songs.Single(l => l.LibraryTrackId == r.Songs[200].Id).IpodPersistentId;
        uint Tid(ulong p) => OnIpod(r, p)!.TrackId;
        uint first = Tid(IpodSyncScenario.Pid(1)), second = Tid(IpodSyncScenario.Pid(2)), old = Tid(pid), stays = Tid(other);
        IpodLibrarySave.Open(r.Root).Save(new IpodChangeSet { Playlists = [new CreateIpodPlaylist("a", "Old copy", [first, old, second], []),
            new CreateIpodPlaylist("b", "Both", [old, first, stays], [])] }, Convert.FromHexString(GuidHex));
        input = input with { Ipod = IpodSnapshot.Read(r.Root) };
        var before = IpodSnapshot.Read(r.Root).Database.Tracks.Count;
        var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        var record = r.Records.Load(Identity)!;
        ulong[] Listed(string name) => IpodSnapshot.Read(r.Root).Database is var db
            ? db.Playlists.First(p => p.Name == name).Items.Select(i => db.Tracks.Single(x => x.TrackId == i.TrackId).DbTrackId).ToArray() : [];
        t.True("extra copy: the song that stays takes its place in the iPod's own playlists, once",
            Listed("Old copy").SequenceEqual([IpodSyncScenario.Pid(1), other, IpodSyncScenario.Pid(2)])
            && Listed("Both").SequenceEqual([IpodSyncScenario.Pid(1), other]));
        t.True("extra copy: pairing it removes only that copy, in one sync", result is { Synced: true, Removed: 1, Added: 0 } && OnIpod(r, pid) is null
            && IpodSnapshot.Read(r.Root).Database.Tracks.Count == before - 1, result.Message);
        t.True("extra copy: the other copy stays linked, and the song is no longer remembered as kept",
            record.Songs.Single(l => l.LibraryTrackId == r.Songs[200].Id).IpodPersistentId is var left && OnIpod(r, left) is not null && !record.KeptUnmatched.Contains(pid));
        t.True("extra copy: nothing is left to review", result.NewPlan is { Review.Count: 0, Kept.Count: 0, Remove.Count: 0, Add.Count: 0 });
    }

    /// <summary>Stars are written into the song's file. That changed file must not be taken for a new cover (averyislost, Dec 22 2026).</summary>
    private static void RatedSongsKeepTheirCover(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 3], newSongs: 2, withPlayCounts: false);
        void Cover(Track song, int seed)
        {
            var png = Path.Combine(r.Work, "cover.png");
            ArtworkTests.WritePng(png, ArtworkTests.Seeded(64, 64, seed));
            TagWriter.ChangePictures(song, old => TagWriter.WithFrontCover(old, File.ReadAllBytes(png)));
        }
        foreach (var song in r.Library.Snapshot())
        {
            if (song.Id != r.Songs[201].Id) Cover(song, 1);     // 201 has none
            var file = new FileInfo(song.Path);
            (song.FileSize, song.FileModifiedUtc) = (file.Length, file.LastWriteTimeUtc);
        }
        IpodSyncInput Now() => Input(r) with { CoverHash = IpodSyncRunner.CoverHashOf };
        IpodSongLink Link(int n) => r.Records.Load(Identity)!.Songs.Single(l => l.LibraryTrackId == r.Songs[n].Id);
        void Rate(int stars, params int[] songs) => r.Tags.ApplyAsync(songs.Select(n => r.Songs[n].Id).ToList(), new TagEdit { Stars = stars }).GetAwaiter().GetResult();

        var input = Now();
        t.True("rated: setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input) is { Synced: true, Added: 2 });
        t.True("rated: the first sync remembers every song's cover, matched and added ones, and which have none",
            Link(1).CoverHash is { Length: 64 } && Link(200).CoverHash is { Length: 64 } && Link(201).CoverHash == IpodSongLink.NoCover);

        Rate(5, 1, 200, 201);
        var plan = IpodSyncPlanner.Plan(Now());
        t.True("rated: the files did change", Link(1).FileModifiedUtc != r.Library.Get(r.Songs[1].Id)!.FileModifiedUtc);
        t.True("rated: only the ratings are sent, no cover", plan.Update.Count == 0 && plan.NewCoverHashes.Count == 0 && plan.PlaysAndRatings.Count == 3
            && IpodPreview.Sections(plan).Single(s => s.Kind == IpodPreviewKind.Plays).Lines.All(l => l.Detail == "rating from Wheelhouse"));

        // Notes from before covers were remembered: nothing is known about any of them.
        var record = r.Records.Load(Identity)!;
        foreach (var link in record.Songs) link.CoverHash = null;
        r.Records.Save(Identity, record);
        plan = IpodSyncPlanner.Plan(Now());
        // Song 1 was on the iPod before, without a cover; 200 went there with one.
        t.True("rated: the same with notes that know no covers, for a song whose cover the iPod shows (and one that has none)",
            plan.Update.All(u => u.Song.Id == r.Songs[1].Id) && plan.PlaysAndRatings.Count == 3);
        t.True("rated: …but a cover the iPod doesn't show at all is offered, and the line names the rating too", plan.Update.Count == 1
            && IpodPreview.Sections(plan).Single(s => s.Kind == IpodPreviewKind.Update).Lines.Single().Detail == "cover, rating");

        input = Now();
        t.True("rated: that sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        t.True("rated: the ratings are on the iPod", OnIpod(r, Link(1).IpodPersistentId)!.Rating == 100 && OnIpod(r, Link(200).IpodPersistentId)!.Rating == 100);
        plan = IpodSyncPlanner.Plan(Now());
        t.True("rated: now every cover is known, and nothing is left to do", r.Records.Load(Identity)!.Songs.All(l => l.CoverHash is not null)
            && plan.Update.Count + plan.Add.Count + plan.PlaysAndRatings.Count == 0);

        Cover(r.Library.Get(r.Songs[1].Id)!, 2);
        Cover(r.Library.Get(r.Songs[201].Id)!, 2);
        plan = IpodSyncPlanner.Plan(Now());
        t.True("rated: a really changed cover, and a first one, are still sent",
            plan.Update.Select(u => u.Song.Id).Order().SequenceEqual(new[] { r.Songs[1].Id, r.Songs[201].Id }.Order()) && plan.NewCoverHashes.Count == 2);
    }

    /// <summary>An empty library, or one that lost most of what was synced, doesn't produce ticked removals.</summary>
    private static void MassLoss(Check t, string dir)
    {
        using (var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0, withPlayCounts: false))
        {
            var input = Input(r, noRecord: true);
            t.True("setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
            r.Library.Remove(r.Library.Snapshot().Select(x => x.Id).ToList());
            input = Input(r);
            var plan = IpodSyncPlanner.Plan(input);
            t.True("an empty library lists the songs for removal, all unticked, with a warning",
                plan.Remove.Count == 12 && plan.Remove.All(x => x.Item.Unticked) && plan.Warning is not null && !plan.IsBigRemoval);
            var before = IpodSnapshot.Read(r.Root).Database.Tracks.Count;
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("syncing that plan removes nothing", result.Synced && result.Removed == 0 && IpodSnapshot.Read(r.Root).Database.Tracks.Count == before);
        }

        var db = ITunesDbReader.Read(Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, "captured-album-index-36.b64"))));
        Track Song(long id) => new() { Id = id, Title = "Song " + id, Artist = "A", Album = "B" };
        IpodSyncPlan PlanWith(int firstLibraryId, IReadOnlySet<string>? ticked = null, IReadOnlySet<string>? unticked = null)
        {
            var record = new IpodDeviceRecord();
            for (var i = 0; i < 30; i++)
                record.Songs.Add(IpodSyncScenario.LinkOf(Song(i + 1), db.Tracks[i].DbTrackId));
            var library = Enumerable.Range(firstLibraryId, 31 - firstLibraryId).Select(i => Song(i)).ToList();
            return IpodSyncPlanner.Plan(new IpodSyncInput(library, [], library.Select(x => x.Id).ToHashSet(),
                IpodSyncScenario.Snapshot(db, 50_000_000_000), record, unticked ?? new HashSet<string>(),
                new Dictionary<ulong, ReviewChoice>(), _ => null) { Ticked = ticked ?? new HashSet<string>() });
        }
        var ordinary = PlanWith(6);   // 5 of 30 gone
        t.True("ordinary deletions still plan ticked removals and no warning",
            ordinary.Remove.Count == 5 && ordinary.Remove.All(x => !x.Item.Unticked) && ordinary.Warning is null);
        var mass = PlanWith(26);      // 25 of 30 gone
        t.True("most synced songs gone (over 20 and over half): removals unticked with a warning",
            mass.Remove.Count == 25 && mass.Remove.All(x => x.Item.Unticked) && mass.Warning is not null);

        // Ticking held-back removals by hand (the page's "Ticked" set).
        var heldKey = mass.Remove[0].Item.Key;
        var one = PlanWith(26, ticked: new HashSet<string> { heldKey });
        t.True("a held-back removal ticked by hand is ticked, and the others stay unticked",
            one.Remove.Single(x => x.Item.Key == heldKey).Item.Unticked == false
            && one.Remove.Count(x => x.Item.Unticked) == 24);
        var oneSize = (long)one.Remove.Single(x => x.Item.Key == heldKey).OnIpod.Size;
        t.True("the ticked removal counts in BytesToRemove", one.BytesToRemove == oneSize && mass.BytesToRemove == 0,
            $"{one.BytesToRemove} vs {oneSize}");
        var (changeSet, _) = IpodChangeSetBuilder.Build(one, new HashSet<string>(), DateTimeOffset.UtcNow);
        t.True("the change set removes only the ticked one", changeSet.Remove.Count == 1);
        t.True("the warning stays while any removal is still held back", one.Warning is not null);
        var all = PlanWith(26, ticked: mass.Remove.Select(x => x.Item.Key).ToHashSet());
        t.True("no warning once every held-back removal is ticked", all.Warning is null && all.Remove.All(x => !x.Item.Unticked));
        var both = PlanWith(26, ticked: new HashSet<string> { heldKey }, unticked: new HashSet<string> { heldKey });
        t.True("a key in both Ticked and Unticked stays unticked", both.Remove.Single(x => x.Item.Key == heldKey).Item.Unticked);
        var ordinaryTicked = PlanWith(6, ticked: ordinary.Remove.Select(x => x.Item.Key).ToHashSet());
        t.True("Ticked changes nothing for removals that weren't held back",
            ordinaryTicked.Remove.Count == 5 && ordinaryTicked.Remove.All(x => !x.Item.Unticked) && ordinaryTicked.Warning is null);
    }

    /// <summary>The runner saves the page's choices from the input, and the selection can be copied safely.</summary>
    private static void PageChoices(Check t, string dir)
    {
        var original = new IpodSelection { PlaylistIds = [1], Artists = ["A"], Genres = ["G"], AlbumKeys = ["K"] };
        var copy = original.Clone();
        copy.PlaylistIds.Add(2); copy.Artists.Add("B"); copy.Genres.Clear(); copy.AlbumKeys[0] = "Z";
        t.True("changing a Clone() leaves the original alone", original.PlaylistIds.SequenceEqual([1L]) && original.Artists.SequenceEqual(["A"])
            && original.Genres.SequenceEqual(["G"]) && original.AlbumKeys.SequenceEqual(["K"]));

        using var r = MakeRig(dir, [1, 2, 3], 1, withPlayCounts: false);
        var input = Input(r, noRecord: true) with
        {
            Selection = new IpodSelection { Artists = ["Made Up Artist"] }, EjectWhenDone = true,
        };
        var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input, startFresh: true);
        t.True("a start-fresh sync succeeds", result.Synced, result.Message);
        var saved = r.Records.Load(Identity)!;
        t.True("the record has the page's selection and Eject when done", saved.Selection.Artists.SequenceEqual(["Made Up Artist"]) && saved.EjectWhenDone);
        input.Selection!.Artists.Add("Added After The Sync");
        t.True("the saved selection is a copy: changing the input's afterwards doesn't change the record",
            r.Records.Load(Identity)!.Selection.Artists.SequenceEqual(["Made Up Artist"]));

        input = Input(r);
        var again = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        var kept = r.Records.Load(Identity)!;
        t.True("a normal run with no selection keeps the record's", again.Synced && kept.Selection.Artists.SequenceEqual(["Made Up Artist"]) && kept.EjectWhenDone,
            again.Message);
    }

    /// <summary>An interrupted earlier sync is finished after a backup, and the result never claims nothing changed.</summary>
    private static void RecoveryFirst(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0, withPlayCounts: false);
        var leftover = Path.Combine(r.Root, IpodTransaction.RecoveryFolder, "interrupted");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "stray.txt"), "left over");
        File.WriteAllText(Path.Combine(r.Root, "iPod_Control", "iTunes", "OTGPlaylistInfo"), "x");   // makes the sync refuse after recovery
        var input = Input(r, noRecord: true);
        var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("a refusal after recovery doesn't say nothing was changed", !result.Synced && !result.Message.Contains("Nothing was changed")
            && result.Message.Contains("earlier sync"), result.Message);
        t.True("the interrupted change was cleaned up", !Directory.Exists(Path.Combine(r.Root, IpodTransaction.RecoveryFolder))
            || !Directory.EnumerateFileSystemEntries(Path.Combine(r.Root, IpodTransaction.RecoveryFolder)).Any());
        t.True("a backup was made before recovery and returned", result.BackupFolder is { } b && Directory.Exists(b));
    }

    private static int LibraryPlays(Rig r) => Enumerable.Range(1, 11).Sum(n => r.Songs[n].PlayCount);

    private static int IpodPlays(Rig r) => Enumerable.Range(1, 11).Sum(n => (int)OnIpod(r, IpodSyncScenario.Pid(n))!.PlayCount);

    /// <summary>Plays from the iPod reach the library exactly once, whatever fails along the way.</summary>
    private static void PlaySafety(Check t, string dir)
    {
        // The notes can't be saved: the iPod is updated, but plays are held back instead of risking a double count later.
        using (var r = MakeRig(dir, Enumerable.Range(1, 11).ToList(), newSongs: 0))
        {
            var expected = IpodPlays(r);
            r.Records.FailSave = true;
            var input = Input(r, noRecord: true);
            var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("when the notes can't be saved the iPod is still reported as updated, with a plain explanation",
                result.Synced && result.Message.Contains("couldn't save its notes") && result.Problems.Count > 0, result.Message);
            t.True("...and no plays were added to the library", LibraryPlays(r) == 0);
            r.Records.FailSave = false;
            input = Input(r, noRecord: true);
            var again = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("the next sync adds them once (no baseline: the higher count wins)", again.Synced && LibraryPlays(r) == expected && expected > 0,
                $"library {LibraryPlays(r)} expected {expected}");
        }

        // The library update fails after the notes were saved: library and notes are put back, and the next sync adds the plays once.
        using (var r = MakeRig(dir, Enumerable.Range(1, 11).ToList(), newSongs: 0))
        {
            var expected = IpodPlays(r);
            var fire = true;
            r.Library.Changed += (_, e) =>
            {
                if (fire && e.Kind == LibraryChangeKind.StatsUpdated) { fire = false; throw new InvalidOperationException("boom"); }
            };
            var input = Input(r, noRecord: true);
            var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("a failed library update is reported but the sync still counts", result.Synced && result.Problems.Any(p => p.Contains("play counts")), result.Message);
            t.True("the library is put back as it was", LibraryPlays(r) == 0);
            t.True("the notes no longer claim those plays were merged", r.Records.Load(Identity)!.Songs.Count < 11);
            input = Input(r);
            var again = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            t.True("the next sync adds the plays exactly once", again.Synced && LibraryPlays(r) == expected, $"library {LibraryPlays(r)} expected {expected}");
        }

        // Plays made in Wheelhouse between the preview and the sync are kept.
        using (var r = MakeRig(dir, Enumerable.Range(1, 11).ToList(), newSongs: 0))
        {
            var input = Input(r, noRecord: true);
            var plan = IpodSyncPlanner.Plan(input);
            var played = plan.PlaysAndRatings.First(p => p.Outcome.Library.PlayCount > 0).Song;
            var iPodCount = plan.PlaysAndRatings.First(p => p.Song.Id == played.Id).Outcome.Library.PlayCount;
            r.Library.Update([played.Id], x => x.PlayCount += 5);
            var result = r.Runner.Run(r.Root, plan, input);
            t.True("plays made after the preview are kept", result.Synced && played.PlayCount == iPodCount + 5, $"{played.PlayCount} vs {iPodCount + 5}");
        }
    }

    private static void PlanCommandIsReadOnly(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 10).ToList(), newSongs: 2);
        var input = Input(r, noRecord: true);
        var first = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("setup sync succeeds", first.Synced, first.Message);

        // A library file like the real one (Wheelhouse's own JSON), in its own folder.
        var libFolder = Path.Combine(r.Work, "lib-file");
        using (var lib = new MusicLibrary(new LibraryStore(libFolder)))
        {
            lib.AddOrUpdateFromScan(r.Library.Snapshot().Select(x => x.Clone()).ToList());
            lib.CreatePlaylist("Mix");
            lib.SaveNow();
        }
        var libraryJson = Path.Combine(libFolder, "library.json");
        string Everything() => string.Join("|", TreeHash(r.Root), TreeHash(r.RecordFolder), TreeHash(r.BackupRoot), TreeHash(libFolder));
        var before = Everything();
        var guid = new IpodGuid(GuidHex, "test", GuidCheck.Unchecked);

        var text = new StringWriter();
        var code = IpodSyncCommands.Plan(r.Root, libraryJson, [], text, r.RecordFolder, _ => guid);
        var output = text.ToString();
        t.True("--ipod-sync-plan runs", code == 0, output);
        t.True("it says nothing was written", output.Contains("Read-only: nothing was written."));
        t.True("it shows counts and the saved notes", output.Contains("Plan: 0 to add") && output.Contains("linked songs"), output);
        t.True("it never prints the iPod's ID in full", !output.Contains(GuidHex) && output.Contains("01…ef"));
        t.True("the plan command changed nothing (iPod, notes, backups and library file are byte-identical)", Everything() == before);

        text = new StringWriter();
        code = IpodSyncCommands.Plan(r.Root, libraryJson, ["selected", "playlist:Mix"], text, Path.Combine(r.Work, "no-such-folder"), _ => guid);
        t.True("selected mode with a playlist and no saved notes runs", code == 0 && text.ToString().Contains("selected songs only")
            && text.ToString().Contains("none yet"), text.ToString());
        t.True("it did not create the missing notes folder", !Directory.Exists(Path.Combine(r.Work, "no-such-folder")));
        t.True("and still changed nothing", Everything() == before);

        // The "what's different" breakdown: one song's album artist changed in the library, no saved notes.
        var libFolder2 = Path.Combine(r.Work, "lib-file-2");
        using (var lib = new MusicLibrary(new LibraryStore(libFolder2)))
        {
            var songs = r.Library.Snapshot().Select(x => x.Clone()).ToList();
            songs[0].AlbumArtist = "Breakdown Test";
            lib.AddOrUpdateFromScan(songs);
            lib.SaveNow();
        }
        text = new StringWriter();
        code = IpodSyncCommands.Plan(r.Root, Path.Combine(libFolder2, "library.json"), [], text, Path.Combine(r.Work, "no-such-folder"), _ => guid);
        output = text.ToString();
        t.True("the preview explains updates tag by tag", code == 0 && output.Contains("What's different in the songs to update")
            && output.Contains("  album artist: ") && output.Contains("library \"Breakdown Test\""), output);
    }

    /// <summary>The hand-run whole-flow command, on a backup made from the fixture (plus a few generated songs).</summary>
    private static void FakeCommandRehearsal(Check t, string dir)
    {
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-fakecmd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var backup = Path.Combine(work, "backup");
            var itunes = Directory.CreateDirectory(Path.Combine(backup, "iPod_Control", "iTunes")).FullName;
            File.Copy(Path.Combine(dir, "mm-style.itdb"), Path.Combine(itunes, "iTunesDB"));
            var media = Directory.CreateDirectory(Path.Combine(work, "media")).FullName;
            for (var i = 1; i <= 3; i++)
                IpodTestAlbumTests.WriteSilentMp3(Path.Combine(media, $"0{i} Rehearsal {i}.mp3"), 400, $"Rehearsal {i}", "Rehearsal Album", i, 3);
            var before = TreeHash(backup) + TreeHash(media);
            var text = new StringWriter();
            var code = IpodSyncCommands.Fake(backup, media, text);
            t.True("--ipod-sync-fake runs the whole flow with no surprises", code == 0, text.ToString());
            t.True("it leaves the source backup and media folder alone", TreeHash(backup) + TreeHash(media) == before);

            var realLooking = Path.Combine(work, "real");
            Directory.CreateDirectory(Path.Combine(realLooking, "iPod_Control", "Music", "F00"));
            Directory.CreateDirectory(Path.Combine(realLooking, "iPod_Control", "iTunes"));
            File.Copy(Path.Combine(dir, "mm-style.itdb"), Path.Combine(realLooking, "iPod_Control", "iTunes", "iTunesDB"));
            File.WriteAllText(Path.Combine(realLooking, "iPod_Control", "Music", "F00", "ABCD.mp3"), "x");
            text = new StringWriter();
            t.True("--ipod-sync-fake refuses a folder that looks like a real iPod", IpodSyncCommands.Fake(realLooking, media, text) == 1
                && text.ToString().Contains("real iPod"), text.ToString());
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    public static IpodTrack? OnIpod(Rig r, ulong pid) => IpodSnapshot.Read(r.Root).Database.Tracks.FirstOrDefault(x => x.DbTrackId == pid);

    private static void FirstAndSecondSync(Check t, string dir)
    {
        // Library: iPod songs 1-11 and two new songs. iPod song 12 has no library match (Review).
        using var r = MakeRig(dir, Enumerable.Range(1, 11).ToList(), newSongs: 2);
        var mix = r.Library.CreatePlaylist("Mix");
        r.Library.AddToPlaylist(mix.Id, [r.Songs[1].Id, r.Songs[200].Id, r.Songs[3].Id]);

        var input = Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("first plan: 11 matched, the 2 new songs to add, iPod song 12 held in Review",
            plan.Add.Count == 2 && plan.Review.Count == 1 && plan.Remove.Count == 0 && plan.NewLinks.Count == 11,
            $"add {plan.Add.Count} review {plan.Review.Count} remove {plan.Remove.Count} links {plan.NewLinks.Count}");

        var merged = IpodSnapshot.Read(r.Root).Database.Tracks.ToDictionary(x => x.DbTrackId);
        var expectedPlays = Enumerable.Range(1, 11).Sum(n => (int)merged[IpodSyncScenario.Pid(n)].PlayCount);
        t.True("the Play Counts fixture holds plays for the library's songs", expectedPlays > 0);

        var steps = new List<string>();
        var review = new Dictionary<ulong, ReviewChoice> { [IpodSyncScenario.Pid(12)] = ReviewChoice.Keep };
        input = Input(r, noRecord: true, review: review);
        plan = IpodSyncPlanner.Plan(input);
        var before = TreeHash(r.Root);
        var result = r.Runner.Run(r.Root, plan, input, new SyncProgress<IpodSyncProgress>(p => { if (!steps.Contains(p.Step)) steps.Add(p.Step); }));
        t.True("first sync succeeds", result.Synced, result.Message);
        t.True("first sync: 2 added", result is { Added: 2, Removed: 0 }, $"added {result.Added} removed {result.Removed}");
        t.True("first sync: a backup folder was made outside the iPod", result.BackupFolder is { } b && Directory.Exists(b) && b.StartsWith(r.BackupRoot));
        t.True("first sync: progress reported the main steps", steps.Contains("Backing up your iPod's song list") && steps.Contains("Copying to your iPod"));
        t.True("first sync: no problems", result.Problems.Count == 0, string.Join("; ", result.Problems));
        t.True("the iPod changed", TreeHash(r.Root) != before);

        var after = IpodSnapshot.Read(r.Root);
        t.True("the iPod holds 14 songs and still holds the Review song that was kept",
            after.Database.Tracks.Count == 14 && after.Database.Tracks.Any(x => x.DbTrackId == IpodSyncScenario.Pid(12)));
        var record = r.Records.Load(Identity)!;
        t.True("the record has a link for every library song (11 + 2 new, persistent ids filled in)",
            record.Songs.Count == 13 && record.Songs.All(l => l.IpodPersistentId != 0)
            && record.Songs.Select(l => l.IpodPersistentId).Distinct().Count() == 13);
        t.True("each new song's link points at the iPod song with its title", new[] { 200, 201 }.All(n =>
            record.Songs.Single(l => l.LibraryTrackId == r.Songs[n].Id) is { } l && OnIpod(r, l.IpodPersistentId)?.Title == r.Songs[n].Title));
        t.True("the kept Review song is remembered", record.KeptUnmatched.SequenceEqual([IpodSyncScenario.Pid(12)]));
        t.True("the record has the fresh fingerprint and a sync time", record.Fingerprint == after.Fingerprint && record.LastSyncedUtc is not null);
        var mixLink = record.Playlists.SingleOrDefault(p => p.LibraryPlaylistId == mix.Id);
        t.True("every library playlist is linked, and Mix holds its 3 songs on the iPod",
            record.Playlists.Count == r.Library.Playlists.Count && mixLink is not null
            && after.Database.Playlists.Where(p => p.PlaylistId == mixLink.IpodPlaylistId).Any(p => p.Items.Count == 3));
        t.True("plays from the iPod landed in the library", Enumerable.Range(1, 11).Sum(n => r.Songs[n].PlayCount) == expectedPlays,
            $"library {Enumerable.Range(1, 11).Sum(n => r.Songs[n].PlayCount)} expected {expectedPlays}");
        t.True("the result carries a fresh plan with nothing left to do", result.NewPlan is { Add.Count: 0, Update.Count: 0, ReplaceAudio.Count: 0, Remove.Count: 0, Review.Count: 0 },
            result.NewPlan is null ? "no plan" : $"add {result.NewPlan.Add.Count} update {result.NewPlan.Update.Count} replace {result.NewPlan.ReplaceAudio.Count} remove {result.NewPlan.Remove.Count} review {result.NewPlan.Review.Count}");

        // The old plan is out of date now: nothing is written and a refreshed plan comes back.
        var stale = r.Runner.Run(r.Root, plan, input);
        t.True("a plan from before the sync is refused with a refreshed preview", !stale.Synced && stale.NewPlan is not null
            && stale.Message == "Your iPod changed since the preview (another app may have synced it). The preview has been refreshed.");
        t.True("a refused stale plan wrote nothing", stale.BackupFolder is null && Directory.GetDirectories(r.BackupRoot).Length == 1);

        // Second sync, nothing changed: an empty change set, but the record and fingerprint are refreshed.
        var recordBefore = r.Records.Load(Identity)!;
        var playsBefore = Enumerable.Range(1, 11).Sum(n => r.Songs[n].PlayCount);
        Thread.Sleep(20);
        input = Input(r);
        plan = IpodSyncPlanner.Plan(input);
        var second = r.Runner.Run(r.Root, plan, input);
        t.True("second sync with nothing changed succeeds with nothing to do", second is { Synced: true, Added: 0, Updated: 0, Removed: 0 }, second.Message);
        var recordAfter = r.Records.Load(Identity)!;
        t.True("second sync refreshes the record's sync time and keeps the fingerprint current",
            recordAfter.LastSyncedUtc > recordBefore.LastSyncedUtc && recordAfter.Fingerprint == IpodSnapshot.Read(r.Root).Fingerprint
            && recordAfter.Songs.Count == 13);
        t.True("plays are not added twice on a re-run", Enumerable.Range(1, 11).Sum(n => r.Songs[n].PlayCount) == playsBefore);
        t.True("the library plays match the iPod's own counts", Enumerable.Range(1, 11).All(n =>
            OnIpod(r, IpodSyncScenario.Pid(n))!.PlayCount == r.Songs[n].PlayCount));
    }

    private static void Edits(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 1, withPlayCounts: false);
        var mix = r.Library.CreatePlaylist("Mix");
        r.Library.AddToPlaylist(mix.Id, [r.Songs[1].Id, r.Songs[2].Id]);
        var input = Input(r, noRecord: true);
        var first = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("setup sync succeeds (12 matched, 1 added)", first is { Synced: true, Added: 1 }, first.Message);

        // A tag edit: updated in place.
        r.Library.Update([r.Songs[2].Id], x => x.Title = "Renamed Two");
        input = Input(r);
        var plan = IpodSyncPlanner.Plan(input);
        var result = r.Runner.Run(r.Root, plan, input);
        t.True("a tag edit is an in-place update", result is { Synced: true, Updated: 1, Added: 0, Removed: 0 }, result.Message);
        t.True("the iPod song has the new title", OnIpod(r, IpodSyncScenario.Pid(2))?.Title == "Renamed Two");

        // A re-encoded file: replaced.
        var oldLocation = OnIpod(r, IpodSyncScenario.Pid(3))!.Location;
        r.Library.Update([r.Songs[3].Id], x => x.Bitrate = 256);
        input = Input(r);
        plan = IpodSyncPlanner.Plan(input);
        t.True("a re-encoded file plans a replacement", plan.ReplaceAudio.Count == 1);
        result = r.Runner.Run(r.Root, plan, input);
        t.True("the replacement is counted as an update", result is { Synced: true, Updated: 1 }, result.Message);
        t.True("the iPod song points at a new file", OnIpod(r, IpodSyncScenario.Pid(3))!.Location != oldLocation);
        t.True("the old file is gone from the iPod", !File.Exists(IpodDevice.LocationToPath(r.Root, oldLocation!)));

        // A playlist edit.
        r.Library.AddToPlaylist(mix.Id, [r.Songs[4].Id]);
        input = Input(r);
        plan = IpodSyncPlanner.Plan(input);
        result = r.Runner.Run(r.Root, plan, input);
        var linked = r.Records.Load(Identity)!.Playlists.Single(p => p.LibraryPlaylistId == mix.Id).IpodPlaylistId;
        t.True("a playlist edit reaches the iPod", result.Synced && IpodSnapshot.Read(r.Root).Database.Playlists.Where(p => p.PlaylistId == linked).All(p => p.Items.Count == 3),
            result.Message);

        // A song deleted from the library is removed (entire-library mode).
        r.Library.Remove([r.Songs[5].Id]);
        input = Input(r);
        plan = IpodSyncPlanner.Plan(input);
        t.True("a deleted song plans a removal", plan.Remove.Count == 1);
        result = r.Runner.Run(r.Root, plan, input);
        t.True("the song is removed from the iPod and the record", result is { Synced: true, Removed: 1 }
            && OnIpod(r, IpodSyncScenario.Pid(5)) is null && r.Records.Load(Identity)!.Songs.All(l => l.IpodPersistentId != IpodSyncScenario.Pid(5)), result.Message);
        t.True("every sync kept its backup", Directory.GetDirectories(r.BackupRoot).Length >= 5);
    }

    private static void Refusals(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 1, withPlayCounts: false);
        var input = Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        var ipodBefore = TreeHash(r.Root);
        var recordsBefore = Directory.GetFiles(r.RecordFolder).Length;
        IpodSyncResult locked;
        using (IpodWriterLock.Acquire(Identity))
            locked = r.Runner.Run(r.Root, plan, input);
        t.True("a second Run while the lock is held says it is already syncing", !locked.Synced && locked.Message.StartsWith("Already syncing this iPod"), locked.Message);
        t.True("the refusal ends with Nothing was changed.", locked.Message.EndsWith("Nothing was changed."));
        t.True("a locked iPod is left untouched and no record or backup is made",
            TreeHash(r.Root) == ipodBefore && Directory.GetFiles(r.RecordFolder).Length == recordsBefore && !Directory.Exists(r.BackupRoot));
        // A model Wheelhouse can't write yet (here an iPod 2nd generation) is refused before anything is touched.
        var nanoRunner = new IpodSyncRunner(r.Library, r.Records, r.Tags,
            _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => TestModels.Unsupported, r.BackupRoot);
        var dbPath = Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB");
        var dbBefore = File.ReadAllBytes(dbPath);
        var nano = nanoRunner.Run(r.Root, plan, input);
        t.True("an unsupported model is refused with a plain reason", !nano.Synced && nano.Message.Contains("can't sync an iPod (2nd generation)")
            && nano.Message.EndsWith("Nothing was changed."), nano.Message);
        t.True("…and the iPod's database, records and backups are untouched", File.ReadAllBytes(dbPath).SequenceEqual(dbBefore)
            && TreeHash(r.Root) == ipodBefore && Directory.GetFiles(r.RecordFolder).Length == recordsBefore && !Directory.Exists(r.BackupRoot));

        var ok = r.Runner.Run(r.Root, plan, input);
        t.True("once the lock is released the sync works", ok.Synced, ok.Message);
        t.Equal("the record remembers the model number (not personal)", "MC297", r.Records.Load(Identity)?.ModelNumber);

        // The iPod's database changed after planning (another app synced it).
        input = Input(r);
        plan = IpodSyncPlanner.Plan(input);
        IpodLibrarySave.Open(r.Root).Save(new IpodChangeSet
        {
            Update = [new IpodTrackUpdate(OnIpod(r, IpodSyncScenario.Pid(1))!.TrackId) { Title = "Changed elsewhere" }],
        }, Hash58.ParseGuid(GuidHex));
        var afterOther = TreeHash(r.Root);
        var recordFiles = Directory.GetFiles(r.RecordFolder).Select(f => File.ReadAllText(f)).ToList();
        var refused = r.Runner.Run(r.Root, plan, input);
        t.True("a database changed since the preview returns a new plan and writes nothing",
            !refused.Synced && refused.NewPlan is not null && TreeHash(r.Root) == afterOther && refused.BackupFolder is null);
        t.True("the refreshed plan is for the iPod as it is now", refused.NewPlan!.SnapshotFingerprint == IpodSnapshot.Read(r.Root).Fingerprint
            && refused.NewPlan.SnapshotFingerprint != plan.SnapshotFingerprint);
        t.True("the record is untouched by a refused sync", Directory.GetFiles(r.RecordFolder).Select(f => File.ReadAllText(f)).SequenceEqual(recordFiles));
    }

    private static void Cancel(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 2, withPlayCounts: false);
        var input = Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        var before = TreeHash(r.Root);
        using var cts = new CancellationTokenSource();
        var result = r.Runner.Run(r.Root, plan, input,
            new SyncProgress<IpodSyncProgress>(p => { if (p.Current is not null) cts.Cancel(); }), cts.Token);
        t.True("cancelling during the copy stops the sync", !result.Synced && result.Message.EndsWith("Nothing was changed."), result.Message);
        t.True("a cancelled sync leaves the iPod byte-for-byte as it was", TreeHash(r.Root) == before);
        t.True("a cancelled sync saves no record", !Directory.GetFiles(r.RecordFolder).Any());
        using (var again = IpodWriterLock.Acquire(Identity))
            t.True("the lock is released after a cancel", again is not null);
        var retry = r.Runner.Run(r.Root, plan, input);
        t.True("the same plan can be synced after a cancel", retry.Synced, retry.Message);
    }

    private static void UnreadableRecord(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0, withPlayCounts: false);
        var input = Input(r, noRecord: true);
        var first = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("setup sync succeeds", first.Synced, first.Message);

        foreach (var f in Directory.GetFiles(r.RecordFolder)) File.WriteAllText(f, "not json {{{");
        r.Library.Update([r.Songs[2].Id], x => x.Genre = "Edited Genre");
        input = Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        var before = TreeHash(r.Root);
        var refused = r.Runner.Run(r.Root, plan, input);
        t.True("an unreadable record is refused with a plain message", !refused.Synced && refused.Message.Contains("damaged")
            && refused.Message.EndsWith("Nothing was changed."), refused.Message);
        t.True("a refused sync because of the record changes nothing and makes no backup", TreeHash(r.Root) == before);
        t.True("the result says start fresh is needed", refused.NeedsStartFresh);

        var fresh = r.Runner.Run(r.Root, plan, input, startFresh: true);
        t.True("starting fresh syncs", fresh.Synced, fresh.Message);
        t.True("starting fresh writes a good record again", r.Records.Load(Identity)?.Songs.Count == 12);
        t.True("the edit made it to the iPod", OnIpod(r, IpodSyncScenario.Pid(2))?.Genre == "Edited Genre");
    }

    private static void RatingsToFiles(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 0, withPlayCounts: false);
        var input = Input(r, noRecord: true);
        var first = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("setup sync succeeds", first.Synced, first.Message);

        // Rate song 4 on the iPod (a fresh change to the database, as another app or the iPod itself would make).
        var guid = Hash58.ParseGuid(GuidHex);
        IpodLibrarySave.Open(r.Root).Save(new IpodChangeSet
        {
            Update = [new IpodTrackUpdate(OnIpod(r, IpodSyncScenario.Pid(4))!.TrackId) { Rating = 80 }, new IpodTrackUpdate(OnIpod(r, IpodSyncScenario.Pid(6))!.TrackId) { Rating = 40 }],
        }, guid);
        // Song 6's file is not a real MP3, so its rating can't be saved into the file.
        File.WriteAllText(r.Songs[6].Path, "this is not audio");
        r.Songs[6].FileSize = new FileInfo(r.Songs[6].Path).Length;

        input = Input(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("the plan sees both ratings coming from the iPod", plan.PlaysAndRatings.Count(p => p.Outcome.RatingFromIpod) == 2);
        var result = r.Runner.Run(r.Root, plan, input);
        t.True("the sync still counts when a rating can't be written to a file", result.Synced, result.Message);
        t.True("both ratings reach the library", r.Songs[4].Rating == 80 && r.Songs[6].Rating == 40);
        t.True("the library and the saved notes agree on a rating even when its file couldn't be written",
            r.Records.Load(Identity)!.Songs.Single(l => l.LibraryTrackId == r.Songs[6].Id).Rating == r.Songs[6].Rating);
        using (var written = TagLib.File.Create(r.Songs[4].Path))
            t.True("a rating is written into its song file and reads back", FileTagExtras.ReadRating(written) == 80);
        t.True("writing iPod ratings adds nothing to the undo history", !r.Tags.CanUndo);
        t.True("the file that couldn't be written is listed in Problems", result.Problems.Count >= 1
            && result.Problems.Any(p => p.Contains(Path.GetFileName(r.Songs[6].Path))), string.Join("; ", result.Problems));
        t.True("the fresh plan has nothing left to do (the rating write didn't make the file look changed)",
            result.NewPlan is { Update.Count: 0, ReplaceAudio.Count: 0, PlaysAndRatings.Count: 0 });
    }
}
