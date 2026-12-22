using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>The backups on this PC: listing, cleaning up, deleting and restoring, on fake iPods in temp folders.</summary>
public static class IpodBackupsTests
{
    private static readonly byte[] Guid8 = Convert.FromHexString(GuidHex);

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod backups (fake iPods):");
        WhatACleanupDeletes(t);
        ListsAndDeletes(t, dir);
        RestoresAndUndoes(t, dir);
        NamesPodcasts(t, dir);
        FilesAndPlays(t, dir);
        CoversComeBack(t, dir);
        Failures(t, dir);
        Refusals(t, dir);
        await Page(t, dir);
        await CleanUpFromThePage(t, dir);
    }

    // ---------- The store ----------

    private static void WhatACleanupDeletes(Check t)
    {
        IpodBackupInfo B(DateTime made, string? owner = "me", bool kept = false, bool now = false) => new(made.ToString("s"), made, 1,
            new IpodBackupLabel { Owner = owner is null ? null : IpodIdentity.FileKey(owner), Kept = kept }) { MadeThisRun = now };
        // Two a day for 20 days in December, and three each in October and November.
        var december = Enumerable.Range(1, 20).SelectMany(d => new[] { B(new(2026, 12, d, 9, 0, 0)), B(new(2026, 12, d, 18, 0, 0)) }).ToList();
        var older = new[] { 10, 11 }.SelectMany(m => new[] { 3, 12, 25 }.Select(d => B(new(2026, m, d)))).ToList();
        var gone = IpodBackupStore.ToCleanUp([.. december, .. older], "me");
        t.Equal("cleanup: 10 newest and the newest of each month stay", 40 + 6 - 10 - 2, gone.Count);
        t.True("cleanup: the 10 newest stay", !gone.Any(b => b.Made >= new DateTime(2026, 12, 16)));
        t.True("cleanup: October's and November's newest stay", !gone.Any(b => b.Made.Month < 12 && b.Made.Day == 25) && gone.Count(b => b.Made.Month < 12) == 4);
        var special = new[] { B(new(2026, 12, 1, 1, 0, 0), kept: true), B(new(2026, 12, 1, 2, 0, 0), now: true), B(new(2026, 12, 1, 3, 0, 0), owner: "other"), B(new(2026, 12, 1, 4, 0, 0), owner: null) };
        t.True("cleanup: Keep, made in this run, another iPod's and unknown ones stay", !IpodBackupStore.ToCleanUp([.. december, .. special], "me").Intersect(special).Any());
        t.Equal("cleanup: few backups = nothing to do", 0, IpodBackupStore.ToCleanUp(december.Take(10).ToList(), "me").Count);
    }

    /// <summary>A rig as a real iPod is: its song list signed, and its music files as long as the list says.</summary>
    private static Rig RealRig(string dir, int songs, bool withPlayCounts = true)
    {
        var r = MakeRig(dir, Enumerable.Range(1, songs).ToList(), 0, withPlayCounts);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), ITunesDbDocument.Load(SongList(r.Root)).Write(Guid8));
        foreach (var song in IpodSnapshot.Read(r.Root).Database.Tracks)
            using (var file = File.OpenWrite(IpodDevice.LocationToPath(r.Root, song.Location!))) file.SetLength(song.Size);
        return r;
    }

    private static string Make(Rig r, DateTime made, bool label = true)
    {
        var folder = IpodBackup.Create(IpodDevice.TryOpen(r.Root)!, r.BackupRoot, made);
        if (label) IpodBackupStore.LabelNew(folder, Identity, "iPod", IpodBackupReason.Sync);
        return folder;
    }

    private static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; }
        catch (T) { return true; }
    }

    private static void ListsAndDeletes(Check t, string dir)
    {
        using var r = RealRig(dir, 12);
        var backups = TestAccess.Backups(r);
        var store = new IpodBackupStore(r.BackupRoot);
        t.Equal("list: no folder yet = none", 0, backups.List(r.Root, Identity, "iPod").Count);

        var labelled = Make(r, new(2026, 12, 1, 10, 0, 0));
        var old = Make(r, new(2026, 11, 1, 10, 0, 0), label: false);
        var other = Make(r, new(2026, 10, 1, 10, 0, 0), label: false);
        var list = IpodSongList.PathOn(other);
        File.WriteAllBytes(list, ITunesDbDocument.Load(File.ReadAllBytes(list)).Write([1, 2, 3, 4, 5, 6, 7, 8]));
        Directory.CreateDirectory(Path.Combine(r.BackupRoot, "2026-12-02 100000.partial", "iPod_Control", "iTunes"));
        Directory.CreateDirectory(Path.Combine(r.BackupRoot, "My stuff", "iPod_Control", "iTunes"));

        t.True("list: without the iPod's ID nothing is recognised", backups.List(r.Root, null, null).Count(b => b.Label.Owner is null) == 2 && !File.Exists(Path.Combine(old, IpodBackupStore.LabelFile)));
        var all = backups.List(r.Root, Identity, "iPod");
        t.True("list: newest first; unfinished and other folders left out", all.Select(b => b.Folder).SequenceEqual([labelled, old, other]));
        t.True("list: an old backup is recognised by its signature, another iPod's isn't", IIpodBackups.IsOf(all[0], Identity) && IIpodBackups.IsOf(all[1], Identity) && !IIpodBackups.IsOf(all[2], Identity));
        t.True("list: counts and sizes", all.All(b => b.Label.Songs == 12 && b.Label.Playlists == 2 && b.Bytes > 1000), $"{all[0].Label.Songs} {all[0].Label.Playlists}");
        t.True("list: a label holds neither the ID nor the GUID", !Directory.GetFiles(r.BackupRoot, IpodBackupStore.LabelFile, SearchOption.AllDirectories)
            .Select(File.ReadAllText).Any(s => s.Contains(GuidHex, StringComparison.OrdinalIgnoreCase) || s.Contains(Identity, StringComparison.OrdinalIgnoreCase)));

        backups.SetKept(old, true);
        t.True("keep: remembered, and the rest of the label stays", backups.List(r.Root, null, null)[1].Label is { Kept: true, Owner: not null, Songs: 12 });

        // Deleting: only a backup, only in the backups folder.
        var elsewhere = Path.Combine(r.Work, "2026-12-01 100000");
        Directory.CreateDirectory(Path.Combine(elsewhere, "iPod_Control", "iTunes"));
        var odd = Make(r, new(2026, 9, 1, 10, 0, 0));
        File.WriteAllText(Path.Combine(odd, "holiday.txt"), "mine");
        var before = TreeHash(r.Work);
        t.True("delete: another folder is refused", Throws<ArgumentException>(() => store.Delete(elsewhere)));
        t.True("delete: a path out of the backups folder is refused", Throws<ArgumentException>(() => store.Delete(Path.Combine(r.BackupRoot, "..", "2026-12-01 100000"))));
        t.True("delete: the backups folder itself is refused", Throws<ArgumentException>(() => store.Delete(r.BackupRoot)));
        t.True("delete: a folder inside a backup is refused", Throws<ArgumentException>(() => store.Delete(Path.Combine(labelled, "iPod_Control"))));
        t.True("delete: another name is refused", Throws<ArgumentException>(() => store.Delete(Path.Combine(r.BackupRoot, "My stuff"))));
        t.True("delete: a backup with something else in it is refused", Throws<ArgumentException>(() => store.Delete(odd)));
        t.True("delete: the iPod is refused", Throws<ArgumentException>(() => store.Delete(r.Root)));
        t.True("delete: a refusal changes nothing", TreeHash(r.Work) == before);

        File.SetAttributes(IpodSongList.PathOn(labelled), FileAttributes.ReadOnly);
        var done = backups.Delete([all[0], new IpodBackupInfo(elsewhere, all[0].Made, 5, new())]);
        t.True("delete: the backup goes, read-only files too; the refused one is reported", done is { Count: 1, Problems.Count: 1 } && done.Bytes == all[0].Bytes && !Directory.Exists(labelled) && Directory.Exists(elsewhere));
        var left = Path.Combine(r.BackupRoot, "2026-08-01 100000.deleting");
        Directory.CreateDirectory(Path.Combine(left, "iPod_Control", "iTunes"));
        backups.Delete([]);
        t.True("delete: what an interrupted one left is finished; the rest stays", !Directory.Exists(left) && Directory.Exists(old) && Directory.Exists(other)
            && Directory.Exists(Path.Combine(r.BackupRoot, "2026-12-02 100000.partial")) && Directory.Exists(Path.Combine(r.BackupRoot, "My stuff")));
    }

    // ---------- Restoring ----------

    private static void Sync(Rig r, bool first = false, IpodSyncMode mode = IpodSyncMode.EntireLibrary)
    {
        var input = Input(r, mode, noRecord: first);
        var result = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        if (!result.Synced) throw new InvalidOperationException(result.Message);
    }

    private static Track AddSong(Rig r, int n)
    {
        var track = r.Scenario.File(n);
        WriteMp3(track.Path, n);
        track.FileSize = new FileInfo(track.Path).Length;
        r.Library.AddOrUpdateFromScan([track]);
        return r.Songs[n] = track;
    }

    private static IpodBackupInfo Newest(IIpodBackups b, Rig r) => b.List(r.Root, Identity, "iPod")[0];
    private static byte[] SongList(string root) => File.ReadAllBytes(IpodSongList.PathOn(root));
    private static IpodWorkResult Restore(IIpodBackups b, Rig r, IpodBackupInfo from) => b.Restore(r.Root, Identity, b.LookAtRestore(r.Root, Identity, from), null, default);

    private static void RestoresAndUndoes(Check t, string dir)
    {
        using var r = RealRig(dir, 12);
        Sync(r, first: true);
        var backups = TestAccess.Backups(r);
        t.True("back up now", backups.BackUpNow(r.Root, Identity, null) is { Done: true, Problems.Count: 0 });
        var good = Newest(backups, r);
        t.True("back up now: labelled as made by hand", good.Label is { Reason: IpodBackupReason.Manual, Songs: 12 } && good.MadeThisRun);
        var goodList = SongList(r.Root);

        // Something else changes the iPod: a song and a playlist go from the list, their files stay.
        var save = IpodLibrarySave.Open(r.Root);
        save.Save(new IpodChangeSet { Playlists = [new CreateIpodPlaylist("x", "Later", [1u], [])] }, Guid8);
        var document = ITunesDbDocument.Load(SongList(r.Root));
        document.RemoveTracks([2u, 3u]);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), document.Write(Guid8));
        var changedList = SongList(r.Root);
        var music = TreeHash(Path.Combine(r.Root, "iPod_Control", "Music"));

        var look = backups.LookAtRestore(r.Root, Identity, good);
        t.True("look: songs that come back, none that leave", look.Plan is { ComesBack.Count: 2, Leaves.Count: 0, LeftOut.Count: 0, Songs.Count: 12, PlaysLost: 0 }, look.Problem);
        t.True("look: writes nothing", SongList(r.Root).AsSpan().SequenceEqual(changedList));
        var result = backups.Restore(r.Root, Identity, look, null, default);
        t.True("restore: done", result is { Done: true, Problems.Count: 0 }, result.Message + string.Join(" ", result.Problems));
        t.True("restore: the song list is the backup's, byte for byte", SongList(r.Root).AsSpan().SequenceEqual(goodList));
        t.True("restore: signed for this iPod, no music touched", Hash58.Verify(SongList(r.Root), Guid8) && TreeHash(Path.Combine(r.Root, "iPod_Control", "Music")) == music);
        var undo = Newest(backups, r);
        t.True("restore: the iPod as it was is backed up first", undo.Folder == result.BackupFolder && undo.Label.Reason == IpodBackupReason.Restore && SongList(undo.Folder).AsSpan().SequenceEqual(changedList));
        t.True("undo: restoring that one brings the changed list back", Restore(backups, r, undo).Done && SongList(r.Root).AsSpan().SequenceEqual(changedList));
        t.True("undo: links of songs that left are forgotten", r.Records.Load(Identity)!.Songs.Count == 10);
    }

    /// <summary>Podcast episodes and audiobooks are never called songs (averyislost's find, Dec 22 2026).</summary>
    private static void NamesPodcasts(Check t, string dir)
    {
        using var r = RealRig(dir, 12, withPlayCounts: false);
        var plain = Make(r, new(2026, 12, 1, 10, 0, 0));
        var document = ITunesDbDocument.Load(SongList(r.Root));
        document.UpdateTracks([new IpodTrackUpdate(2) { Kind = IpodMediaKind.Podcast }, new IpodTrackUpdate(3) { Kind = IpodMediaKind.Podcast },
            new IpodTrackUpdate(4) { Kind = IpodMediaKind.Audiobook }]);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), document.Write(Guid8));
        var mixed = Make(r, new(2026, 12, 2, 10, 0, 0));
        var backups = TestAccess.Backups(r);
        var all = backups.List(r.Root, Identity, "iPod");
        t.Equal("names: a backup with every kind", "9 songs, 1 audiobook file and 2 podcast episodes", IpodBackupText.Holds(all[0].Label));
        t.Equal("names: only songs", "12 songs", IpodBackupText.Holds(all[1].Label));

        // A label from before these were counted apart is counted again, and keeps the rest.
        var label = Path.Combine(mixed, IpodBackupStore.LabelFile);
        File.WriteAllLines(label, File.ReadAllLines(label).Where(l => !l.Contains("PodcastEpisodes") && !l.Contains("AudiobookFiles")));
        backups.SetKept(mixed, true);
        t.True("names: without the iPod an older label is counted, not changed", IpodBackupText.Holds(backups.List(r.Root, null, null)[0].Label).Contains("2 podcast episodes")
            && !File.ReadAllText(label).Contains("\"PodcastEpisodes\": 2"));
        t.True("names: with it the counts are saved, the rest stays", backups.List(r.Root, Identity, "iPod")[0].Label is { Kept: true, Songs: 12, PodcastEpisodes: 2, AudiobookFiles: 1, Reason: IpodBackupReason.Sync }
            && File.ReadAllText(label).Contains("\"PodcastEpisodes\": 2"));

        // One episode's file goes; the other episode and the audiobook only leave the list.
        var tracks = IpodSnapshot.Read(r.Root).Database.Tracks;
        File.Delete(IpodDevice.LocationToPath(r.Root, tracks.Single(x => x.TrackId == 2).Location!));
        document = ITunesDbDocument.Load(SongList(r.Root));
        document.RemoveTracks([3u, 4u]);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), document.Write(Guid8));
        var plan = backups.LookAtRestore(r.Root, Identity, all[0]).Plan!;
        var none = new HashSet<ulong>();
        var lines = IpodBackupText.RestoreLines(plan, none);
        t.Equal("names: an episode that can't come back", "Can't come back: 1 podcast episode", lines.Single(l => l.Id == "out").Title);
        t.True("names: its show and artist too", lines.Single(l => l.Id == "out").Children.Single() is { Detail: "1 podcast episode" } artist && artist.Children.Single().Detail == "1 podcast episode");
        t.Equal("names: what comes back", "Comes back: 1 audiobook file and 1 podcast episode", lines.Single(l => l.Id == "back").Title);
        t.True("names: the question and the result", IpodBackupText.RestoreQuestion(all[0], plan).Contains("9 songs, 1 audiobook file, 1 podcast episode and 3 playlists")
            && plan.Playlists.Count(p => p.Name == "Podcasts") == 1 && IpodBackupText.Restored(plan).Contains("1 podcast episode"),     // the third is the iPod's own Podcasts list
            IpodBackupText.RestoreQuestion(all[0], plan) + string.Join("|", plan.Playlists.Select(p => p.Name)));
        var leaving = plan with { Leaves = plan.LeftOut, LeftOut = [] };
        t.True("names: a leaving episode, and its file that stays", IpodBackupText.RestoreLines(leaving, none).Single(l => l.Id == "leave").Title == "Leaves the iPod's list: 1 podcast episode"
            && IpodBackupText.RestoreWarnings(leaving, none).Single().StartsWith("The file of 1 podcast episode"));
        t.True("names: the plain backup is untouched", Directory.Exists(plain));
    }

    private static void FilesAndPlays(Check t, string dir)
    {
        using var r = RealRig(dir, 11, withPlayCounts: false);
        Sync(r, first: true, mode: IpodSyncMode.EntireLibrary);
        var backups = TestAccess.Backups(r);
        backups.BackUpNow(r.Root, Identity, null);
        var early = Newest(backups, r);

        // Two songs are synced later; one of them then leaves the library's disk. Plays are synced, and more are made after that.
        AddSong(r, 200);
        AddSong(r, 201);
        Sync(r);
        var record = r.Records.Load(Identity)!;
        ulong Pid(int n) => record.Songs.Single(l => l.LibraryTrackId == r.Songs[n].Id).IpodPersistentId;
        string FileOf(int n) => IpodDevice.LocationToPath(r.Root, OnIpod(r, Pid(n))!.Location!);
        string mine = FileOf(200), only = FileOf(201);
        File.Delete(r.Songs[201].Path);
        var playsFile = Path.Combine(dir, "play-counts.bin");
        var onIpod = Path.Combine(r.Root, "iPod_Control", "iTunes", "Play Counts");
        File.Copy(playsFile, onIpod);
        Sync(r);
        var played = r.Library.Snapshot().ToDictionary(x => x.Id, x => (x.PlayCount, x.Rating));
        File.Copy(playsFile, onIpod);

        // One of the backup's songs has gone from the iPod, and another's file is a different one now.
        var gone = IpodDevice.LocationToPath(r.Root, OnIpod(r, IpodSyncScenario.Pid(5))!.Location!);
        File.Delete(gone);

        var look = backups.LookAtRestore(r.Root, Identity, early);
        t.True("look: later songs leave, a song without its file is left out", look.Plan is { Leaves.Count: 2, LeftOut.Count: 1 } p && p.Songs.Count == early.Label.Songs - 1,
            look.Problem ?? $"leaves {look.Plan!.Leaves.Count}, out {look.Plan.LeftOut.Count}, songs {look.Plan.Songs.Count} of {early.Label.Songs}");
        t.True("look: waiting plays are counted as lost", look.Plan!.PlaysLost > 0);
        t.True("look: only the file that Wheelhouse sent and the library still has would go", look.FilesToDelete!.SetEquals([Pid(200)]));
        var warnings = IpodBackupText.RestoreWarnings(look.Plan, look.FilesToDelete!);
        t.True("look: the warnings name the plays and the file that stays", warnings.Count == 2 && warnings[0].Contains("sync first") && warnings[1].Contains("1 song"), string.Join(" | ", warnings));

        var result = backups.Restore(r.Root, Identity, look, null, default);
        t.True("restore: done", result is { Done: true, Problems.Count: 0 }, result.Message + string.Join(" ", result.Problems));
        t.True("restore: that file is deleted, the other stays", !File.Exists(mine) && File.Exists(only));
        t.True("restore: the left out song isn't in the list", OnIpod(r, IpodSyncScenario.Pid(5)) is null && IpodSnapshot.Read(r.Root).Database.Tracks.Count == look.Plan.Songs.Count);
        t.True("restore: waiting plays can't land on other songs", !File.Exists(onIpod) && File.Exists(onIpod + ".bak"));

        // The next sync: nothing counted twice, and the iPod gets the library's plays again.
        Sync(r);
        t.True("next sync: no plays are counted twice, no rating changes", r.Library.Snapshot().All(x => played[x.Id] == (x.PlayCount, x.Rating)));
        Sync(r);
        t.True("the one after: still not", r.Library.Snapshot().All(x => played[x.Id] == (x.PlayCount, x.Rating)));
        t.True("next sync: the library's plays are on the iPod again", Enumerable.Range(1, 11).Where(n => n != 5).All(n => OnIpod(r, IpodSyncScenario.Pid(n))!.PlayCount == played[r.Songs[n].Id].PlayCount));

        // Another file in a song's place.
        backups.BackUpNow(r.Root, Identity, null);
        var last = Newest(backups, r);
        File.WriteAllText(IpodDevice.LocationToPath(r.Root, OnIpod(r, IpodSyncScenario.Pid(6))!.Location!), "a different song, of another length altogether");
        var doc = ITunesDbDocument.Load(SongList(r.Root));
        doc.RemoveTracks([OnIpod(r, IpodSyncScenario.Pid(6))!.TrackId]);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), doc.Write(Guid8));
        t.True("look: a song whose place holds another file is left out", backups.LookAtRestore(r.Root, Identity, last).Plan!.LeftOut.Any(x => x.DbTrackId == IpodSyncScenario.Pid(6)));
    }

    /// <summary>Tags changed since the backup are sent again; the cover database goes back; picture files that only grew stay as they are.</summary>
    private static void CoversComeBack(Check t, string dir)
    {
        using var r = RealRig(dir, 12, withPlayCounts: false);
        Sync(r, first: true);
        var artwork = Path.Combine(r.Root, "iPod_Control", "Artwork");
        string grown = Path.Combine(artwork, "F1061_1.ithmb"), changed = Path.Combine(artwork, "F1055_1.ithmb"), missing = Path.Combine(artwork, "F1068_1.ithmb");
        foreach (var f in new[] { grown, changed, missing }) File.WriteAllBytes(f, [1, 2, 3, 4]);
        var backups = TestAccess.Backups(r);
        backups.BackUpNow(r.Root, Identity, null);
        var early = Newest(backups, r);
        var covers = File.ReadAllBytes(Path.Combine(artwork, "ArtworkDB"));

        File.WriteAllBytes(grown, [1, 2, 3, 4, 5, 6]);
        File.WriteAllBytes(changed, [1, 9, 3, 4, 5]);
        File.Delete(missing);
        var other = ArtworkDbOf(covers);
        File.WriteAllBytes(Path.Combine(artwork, "ArtworkDB"), other);
        r.Tags.Apply([r.Songs[4].Id], new Wheelhouse.Core.Tags.TagEdit { Title = "A new title" });
        Sync(r);
        t.True("tags: the new title is on the iPod", OnIpod(r, IpodSyncScenario.Pid(4))!.Title == "A new title");

        var result = Restore(backups, r, early);
        t.True("restore: done", result is { Done: true, Problems.Count: 0 }, result.Message + string.Join(" ", result.Problems));
        t.True("covers: the cover database is the backup's again", File.ReadAllBytes(Path.Combine(artwork, "ArtworkDB")).AsSpan().SequenceEqual(covers));
        t.True("covers: a grown picture file stays; a changed and a missing one come back", File.ReadAllBytes(grown).Length == 6
            && File.ReadAllBytes(changed).SequenceEqual(new byte[] { 1, 2, 3, 4 }) && File.ReadAllBytes(missing).SequenceEqual(new byte[] { 1, 2, 3, 4 }));
        t.True("tags: the old title is back", OnIpod(r, IpodSyncScenario.Pid(4))!.Title != "A new title");
        Sync(r);
        t.True("tags: the next sync sends the new one again", OnIpod(r, IpodSyncScenario.Pid(4))!.Title == "A new title");
    }

    private static byte[] ArtworkDbOf(byte[] covers)
    {
        var doc = IPod.ArtworkDb.ArtworkDbDocument.Parse(covers);
        doc.ClearTrackLinks(doc.Images.Select(i => i.DbTrackId).Where(i => i != 0).Take(2).ToList());
        return doc.Serialize();
    }

    /// <summary>A failure or a power cut at any step leaves the iPod and the notes as they were.</summary>
    private static void Failures(Check t, string dir)
    {
        using var r = RealRig(dir, 11, withPlayCounts: false);
        Sync(r, first: true);
        var backups = TestAccess.Backups(r);
        backups.BackUpNow(r.Root, Identity, null);
        var early = Newest(backups, r);
        AddSong(r, 200);
        Sync(r);
        File.Copy(Path.Combine(dir, "play-counts.bin"), Path.Combine(r.Root, "iPod_Control", "iTunes", "Play Counts"));
        var (ipod, notes) = (TreeHash(r.Root), TreeHash(r.RecordFolder));

        var steps = 0;
        backups.BeforeSave = s => s.BeforePublishStep = _ => { steps++; throw new IOException("count"); };
        Restore(backups, r, early);
        var ok = TreeHash(r.Root) == ipod;
        var cut = true;
        var tried = 0;
        for (var at = 0; at < 20; at++)
        {
            var reached = false;
            void Stop(int step) { if (step == at) { reached = true; throw new IOException("unplugged"); } }
            backups.BeforeSave = s => s.BeforePublishStep = Stop;
            var failed = Restore(backups, r, early);
            if (!reached) { t.True("failure: the last try, with no failure, goes through", failed.Done, failed.Message); break; }
            tried++;
            ok &= !failed.Done && TreeHash(r.Root) == ipod && TreeHash(r.RecordFolder) == notes;
            backups.BeforeSave = s => { s.BeforePublishStep = Stop; s.SimulateCrash = true; };
            Restore(backups, r, early);
            using (IpodWriterLock.Acquire(Identity)) IpodTransaction.Recover(r.Root);
            cut &= TreeHash(r.Root) == ipod && TreeHash(r.RecordFolder) == notes;
        }
        t.True($"failure: at each of {tried} steps the iPod and the notes stay as they were", ok && tried >= 3);
        t.True("power cut: at each step the next connection puts everything back", cut);
    }

    private static void Refusals(Check t, string dir)
    {
        using var r = RealRig(dir, 12, withPlayCounts: false);
        Sync(r, first: true);
        var backups = TestAccess.Backups(r);
        backups.BackUpNow(r.Root, Identity, null);
        var good = Newest(backups, r);
        var look = backups.LookAtRestore(r.Root, Identity, good);
        var before = TreeHash(r.Root);

        var other = good with { Label = new IpodBackupLabel { Owner = "someone" } };
        t.True("refused: another iPod's backup", backups.LookAtRestore(r.Root, Identity, other) is { Problem: not null, Plan: null });
        t.True("refused: an unknown iPod's backup", backups.LookAtRestore(r.Root, Identity, good with { Label = new() }).Plan is null);
        t.True("refused: another iPod in its place", !backups.Restore(r.Root, "someone else", look, null, default).Done && !backups.BackUpNow(r.Root, "someone else", null).Done);
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            t.True("stopped: nothing changes", !backups.Restore(r.Root, Identity, look, null, stop.Token).Done);
        }
        var nano = IpodIdentifier.Identify(new IpodEvidence("MC060", null, null));
        t.True("refused: an iPod nano with a second song database, with its reason", nano.Capabilities is not null && TestAccess.Backups(r, nano).LookAtRestore(r.Root, Identity, good).Problem!.Contains("second song database"));
        t.True("refused: a model Wheelhouse can't write to", TestAccess.Backups(r, TestModels.Unsupported).LookAtRestore(r.Root, Identity, good).Plan is null);
        t.True("refused: nothing was changed by any of these", TreeHash(r.Root) == before);

        var doc = ITunesDbDocument.Load(SongList(r.Root));
        doc.RemoveTracks([1u]);
        File.WriteAllBytes(IpodSongList.PathOn(r.Root), doc.Write(Guid8));
        before = TreeHash(r.Root);
        t.True("refused: the iPod changed since the window was opened", !backups.Restore(r.Root, Identity, look, null, default).Done && TreeHash(r.Root) == before);

        r.Records.FailSave = true;
        var result = Restore(backups, r, good);
        t.True("notes that can't be saved are reported", result is { Done: true, Problems.Count: 1 });
    }

    // ---------- The page ----------

    private static async Task Page(Check t, string dir)
    {
        using var r = RealRig(dir, 12, withPlayCounts: false);
        Sync(r, first: true);
        Make(r, new(2026, 11, 1, 10, 0, 0));
        var unknown = Make(r, new(2026, 12, 5, 10, 0, 0), label: false);
        var list = IpodSongList.PathOn(unknown);
        File.WriteAllBytes(list, ITunesDbDocument.Load(File.ReadAllBytes(list)).Write(new byte[8]));
        var ui = new FakeUi();
        var settings = new Presentation.Services.AppSettings();
        using var page = new IpodPageViewModel(r.Root, r.Library, TestAccess.For(r, r.Runner, [], backups: TestAccess.Backups(r)), ui,
            new IpodPageOptions { Settings = settings, Debounce = TimeSpan.Zero, SaveDelay = TimeSpan.Zero }) { IsActive = true };
        await TestPage.LoadAsync(page);
        var tab = page.Backups;
        t.True("tab: Sync is in front and the folder isn't read yet", page.HasBackups && page.ShowsSync && !tab.IsReady);
        page.ShowsBackups = true;
        await page.WhenIdleAsync();
        t.True("tab: only its own buttons", !page.ShowsSync && !page.ShowsContents && page.ShowsBackupsButtons && !page.ShowsSyncButton && !page.ShowsContentsButtons);
        t.True("tab: this iPod's first, the unknown one under a heading", tab.Rows.Select(x => x.Heading).SequenceEqual([null, null, IpodBackupText.Unknown]) && tab.TotalText.StartsWith("3 backups"),
            string.Join("|", tab.Rows.Select(x => x.DateText + x.Heading)));
        t.True("restore: off without a choice", !tab.RestoreCommand.CanExecute(null) && tab.RestoreOffReason == IpodBackupText.ChooseOne);
        tab.Rows[2].IsSelected = true;
        t.True("restore: off for an unknown iPod's; deleting is allowed", tab.RestoreOffReason == IpodBackupText.NotThisIpod && tab.DeleteCommand.CanExecute(null));
        tab.ShowCommand.Execute(null);
        t.True("show in File Explorer: opens that folder", Path.GetDirectoryName(ui.Revealed.Single()) == unknown);

        ui.ConfirmAnswer = false;
        await page.DeleteBackupsAsync([tab.Rows[2].Info]);
        t.True("delete: no = nothing", Directory.Exists(unknown) && ui.Confirms.Count == 1);
        ui.ConfirmAnswer = true;
        await page.DeleteBackupsAsync([tab.Rows[2].Info]);
        await page.WhenIdleAsync();
        t.True("delete: yes = gone, and the list knows", !Directory.Exists(unknown) && tab.Rows.Count == 2 && page.ResultText!.StartsWith("Deleted 1 backup"), page.ResultText);

        tab.Rows[1].IsKept = true;
        await page.WhenIdleAsync();
        t.True("keep: saved", new IpodBackupStore(r.BackupRoot).List()[1].Label.Kept);

        await page.BackUpNowAsync();
        await page.WhenIdleAsync();
        t.True("back up now: a new row", tab.Rows.Count == 3 && tab.Rows[0].ReasonText == "Made by hand" && !page.ResultIsProblem && page.ShowsResult);
        page.ShowsContents = true;
        t.True("a backup's result is only on this tab", !page.ShowsResult && !page.ShowsBackups);
        page.ShowsBackups = true;

        ui.ConfirmAnswer = false;
        var before = TreeHash(r.Root);
        await page.RestoreAsync(tab.Rows[1].Info);
        var window = ui.ContentsActions.Single();
        t.True("restore: the window says what will happen; Cancel = nothing", window.ConfirmText == "Restore now" && window.Question.Contains("12 songs") && window.Rows.Count > 0 && TreeHash(r.Root) == before);
        ui.ConfirmAnswer = true;
        await page.RestoreAsync(tab.Rows[1].Info);
        await page.WhenIdleAsync();
        t.True("restore: done, with a backup of before in the list", page.ResultText!.StartsWith("Restored") && !page.ResultIsProblem && tab.Rows[0].ReasonText == "Before a restore" && !page.IsSyncing, page.ResultText);

        using var plain = new IpodPageViewModel(r.Root, r.Library, TestAccess.For(r, r.Runner, []), ui, new IpodPageOptions());
        t.True("without backups to offer there is no tab", !plain.HasBackups);
    }

    private static async Task CleanUpFromThePage(Check t, string dir)
    {
        using var r = RealRig(dir, 12, withPlayCounts: false);
        Sync(r, first: true);
        // 14 of December (4 too many) and one of November; all as if made in an earlier run.
        for (var d = 1; d <= 14; d++) Make(r, new(2026, 12, d, 10, 0, 0));
        var november = Make(r, new(2026, 11, 3, 10, 0, 0));
        IpodBackupStore.ForgetMade();
        int Count() => Directory.GetDirectories(r.BackupRoot).Length;
        var total = Count();

        var ui = new FakeUi { ConfirmAnswer = false };
        var settings = new Presentation.Services.AppSettings();
        var runner = new ScriptedRunner();
        using var page = new IpodPageViewModel(r.Root, r.Library, TestAccess.For(r, runner, [], backups: TestAccess.Backups(r)), ui,
            new IpodPageOptions { Settings = settings, Debounce = TimeSpan.Zero, SaveDelay = TimeSpan.Zero }) { IsActive = true };
        await TestPage.LoadAsync(page);

        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, "Not this time.", 0, 0, 0, [], null, null));
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("cleanup: a sync that failed never asks", ui.Confirms.All(c => c.Title != IpodBackupText.CleanUpTitle) && Count() == total);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("cleanup: the first time it asks, with the number and the size", ui.Confirms.Count(c => c.Title == IpodBackupText.CleanUpTitle) == 1 && ui.Confirms[^1].Message.Contains("5 old backups"), ui.Confirms.LastOrDefault().Message);
        t.True("cleanup: no = nothing goes, and it is off", Count() == total && settings.IpodBackupCleanup == false && !page.Backups.CleansUp);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("cleanup: it doesn't ask again", ui.Confirms.Count(c => c.Title == IpodBackupText.CleanUpTitle) == 1);

        await page.SetCleanUpAsync(true);
        t.True("cleanup: turning it on asks first; no = still off", Count() == total && settings.IpodBackupCleanup == false && ui.Confirms.Count(c => c.Title == IpodBackupText.CleanUpTitle) == 2);
        ui.ConfirmAnswer = true;
        await page.SetCleanUpAsync(true);
        await page.WhenIdleAsync();
        t.True("cleanup: yes = the old ones go, November's newest stays", Count() == total - 5 && settings.IpodBackupCleanup == true && Directory.Exists(november), $"{total} {Count()}");

        for (var d = 1; d <= 3; d++) Make(r, new(2026, 12, d, 11, 0, 0));
        IpodBackupStore.ForgetMade();
        var asked = ui.Confirms.Count;
        var kept = Count();
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("cleanup: from then on without a question, and the sync's result stays", Count() == kept - 3 && ui.Confirms.Count == asked && page.ResultText!.StartsWith("Last sync"), page.ResultText);
        await page.SetCleanUpAsync(false);
        t.True("cleanup: off again without a question", settings.IpodBackupCleanup == false && ui.Confirms.Count == asked);
    }
}
