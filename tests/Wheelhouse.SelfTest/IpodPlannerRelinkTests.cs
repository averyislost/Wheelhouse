using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Songs removed from the library and added back (new ids) are matched again instead of being removed and re-added;
/// switching between Selected and Entire; saved Review choices for songs that are left alone. Synthetic data only.
/// </summary>
public static class IpodPlannerRelinkTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod sync planner: songs added back, switching modes:");
        var mm = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        var captured = ITunesDbReader.Read(Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, "captured-album-index-36.b64"))));
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-relink-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            AddedBack(t, mm, work);
            MassGoneAddedBack(t, captured);
            Modes(t, mm, captured, work);
            UpgradedRip(t, mm, work);
            HandPairedAddedBack(t, mm, captured, work);
            UnsureGoneLink(t, mm, work);
            RecordPath(t, work);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    private static IpodSyncScenario Scenario(ITunesDatabase db, string work) =>
        new() { Folder = Directory.CreateDirectory(Path.Combine(work, Guid.NewGuid().ToString("N")[..6])).FullName, Database = db };

    private static IpodSyncInput Input(ITunesDatabase db, List<Track> lib, IReadOnlySet<long> chosen, IpodDeviceRecord? record,
        IpodSyncMode mode = IpodSyncMode.EntireLibrary, Dictionary<ulong, ReviewChoice>? choices = null, Dictionary<ulong, long>? pairs = null,
        IReadOnlySet<string>? unticked = null) =>
        new(lib, [], chosen, IpodSyncScenario.Snapshot(db, 50_000_000_000), record, unticked ?? new HashSet<string>(), choices ?? [], _ => null)
        {
            Mode = mode, ReviewPairs = pairs ?? [], WhyNotCopyable = _ => null,
        };

    private static IpodDeviceRecord RecordOf(IEnumerable<(Track Song, ulong Pid)> links, bool handPaired = false)
    {
        var record = new IpodDeviceRecord();
        foreach (var (song, pid) in links)
        {
            var link = IpodSyncScenario.LinkOf(song, pid);
            link.HandPaired = handPaired;
            record.Songs.Add(link);
        }
        return record;
    }

    /// <summary>A library song with the tags, album and length of an iPod song (no file needed: copying is faked).</summary>
    private static Track Copy(IpodTrack p, long id) => new()
    {
        Id = id, Path = $@"C:\fake-library\{id}.mp3", Title = p.Title ?? "", Artist = p.Artist ?? "", Album = p.Album ?? "",
        AlbumArtist = p.AlbumArtist ?? "", Genre = p.Genre ?? "", Composer = p.Composer ?? "", Year = (int)p.Year,
        TrackNumber = (int)p.TrackNumber, TrackCount = (int)p.TotalTracks, DiscNumber = (int)p.DiscNumber, DiscCount = (int)p.TotalDiscs,
        Compilation = p.Compilation, DurationMs = p.LengthMs, FileSize = 1000, Format = AudioFormat.Mp3, SampleRate = 44100, Bitrate = 192,
    };

    private static void AddedBack(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var old = Enumerable.Range(1, 6).Select(n => (Song: s.Like(n, 100 + n), Pid: IpodSyncScenario.Pid(n))).ToList();

        // The whole library rebuilt: same songs, new ids.
        var rebuilt = Enumerable.Range(1, 6).Select(n => s.Like(n, 300 + n)).ToList();
        var plan = IpodSyncPlanner.Plan(Input(db, rebuilt, rebuilt.Select(x => x.Id).ToHashSet(), RecordOf(old)));
        t.True("added back with new ids: nothing added, nothing removed",
            plan.Add.Count == 0 && plan.Remove.Count == 0, $"add {plan.Add.Count} remove {plan.Remove.Count}");
        t.True("added back with new ids: every song is linked again to its new id",
            Enumerable.Range(1, 6).All(n => plan.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(n) && l.LibraryTrackId == 300 + n && !l.HandPaired))
            && plan.Review.All(r => r.OnIpod.DbTrackId > IpodSyncScenario.Pid(6)));
        t.True("added back with new ids: no warning", plan.Warning is null);

        // Three added back, three really gone.
        var some = Enumerable.Range(1, 3).Select(n => s.Like(n, 300 + n)).ToList();
        var mixed = IpodSyncPlanner.Plan(Input(db, some, some.Select(x => x.Id).ToHashSet(), RecordOf(old)));
        t.True("some added back, some gone: only the gone ones are removed (ticked)",
            mixed.Remove.Select(r => r.OnIpod.DbTrackId).OrderBy(x => x).SequenceEqual([IpodSyncScenario.Pid(4), IpodSyncScenario.Pid(5), IpodSyncScenario.Pid(6)])
            && mixed.Remove.All(r => !r.Item.Unticked) && mixed.Add.Count == 0);
        t.True("some added back, some gone: the gone ones are not in Review",
            mixed.Review.All(r => r.OnIpod.DbTrackId is not (0x1004 or 0x1005 or 0x1006)));

        // A hand-paired link whose library song is gone: removed as before, even if a look-alike is back.
        var paired = RecordOf([old[0]], handPaired: true);
        var back = new List<Track> { s.Like(1, 301) };
        var handPlan = IpodSyncPlanner.Plan(Input(db, back, back.Select(x => x.Id).ToHashSet(), paired));
        t.True("a hand-paired link whose library song is gone is still removed",
            handPlan.Remove.Any(r => r.OnIpod.DbTrackId == IpodSyncScenario.Pid(1)) && handPlan.NewLinks.All(l => l.IpodPersistentId != IpodSyncScenario.Pid(1)));

        // Selected mode keeps its own rules: the gone link is matched again (chosen → linked; not chosen → left alone).
        var sel = IpodSyncPlanner.Plan(Input(db, rebuilt, new HashSet<long> { 301 }, RecordOf(old), IpodSyncMode.Selected));
        t.True("selected mode, added back: the chosen one is linked, the others are left alone, nothing removed",
            sel.Remove.Count == 0 && sel.Add.Count == 0 && sel.NewLinks.Select(l => l.LibraryTrackId).SequenceEqual([301L])
            && sel.Review.All(r => r.OnIpod.DbTrackId > IpodSyncScenario.Pid(6)));
    }

    private static void MassGoneAddedBack(Check t, ITunesDatabase db)
    {
        var tracks = db.Tracks.GroupBy(p => p.DbTrackId).Select(g => g.First()).Take(30).ToList();
        var record = RecordOf(tracks.Select((p, i) => (Copy(p, i + 1), p.DbTrackId)));

        // Everything added back with new ids: no "most are gone" warning, nothing added or removed.
        var all = tracks.Select((p, i) => Copy(p, 1001 + i)).ToList();
        var allPlan = IpodSyncPlanner.Plan(Input(db, all, all.Select(x => x.Id).ToHashSet(), record));
        t.True("a whole folder added back: no warning, nothing added or removed",
            allPlan.Warning is null && allPlan.Add.Count == 0 && allPlan.Remove.Count == 0, $"add {allPlan.Add.Count} remove {allPlan.Remove.Count}");

        // 25 of 30 gone, 5 added back, plus two copies of a gone song (can't tell which, so it goes to Review): the
        // other removals are unticked, and nothing is added, not even the two look-alikes.
        var lib = tracks.Take(5).Select((p, i) => Copy(p, 1001 + i)).ToList();
        lib.Add(Copy(tracks[10], 2001));
        lib.Add(Copy(tracks[10], 2002));
        var plan = IpodSyncPlanner.Plan(Input(db, lib, lib.Select(x => x.Id).ToHashSet(), record));
        t.True("most gone but some added back: the added-back songs are linked, the gone ones held back unticked with a warning",
            plan.Remove.Count == 24 && plan.Remove.All(r => r.Item.Unticked) && plan.Warning is not null
            && plan.NewLinks.Count(l => l.LibraryTrackId > 1000 && l.LibraryTrackId < 2000) == 5,
            $"remove {plan.Remove.Count} links {plan.NewLinks.Count}");
        t.True("most gone: nothing is added (the look-alikes wait for Review)",
            plan.Add.Count == 0 && plan.Skipped.Count(x => x.Song.Id is 2001 or 2002) == 2
            && plan.Review.Any(r => r.OnIpod.DbTrackId == tracks[10].DbTrackId && r.Candidates.Count == 2),
            $"add {plan.Add.Count}");    }

    /// <summary>The same file under a new library id (removed, then found again by a scan).</summary>
    private static Track Again(IpodSyncScenario s, int n, Track old, long id)
    {
        var t = s.Like(n, id);
        t.Title = old.Title; t.Path = old.Path; t.FileSize = old.FileSize; t.FileModifiedUtc = old.FileModifiedUtc;
        return t;
    }

    /// <summary>An album removed and a better rip with the same tags added: the audio is replaced, not removed and re-added.</summary>
    private static void UpgradedRip(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var old = s.Like(1, 101);
        var record = RecordOf([(old, IpodSyncScenario.Pid(1))]);
        var better = s.Like(1, 301);
        better.Bitrate = 320;
        var plan = IpodSyncPlanner.Plan(Input(db, [better], new HashSet<long> { 301 }, record));
        t.True("added back as a better rip: new audio is sent (no add, no remove)",
            plan.ReplaceAudio.Count == 1 && plan.ReplaceAudio[0].Song.Id == 301 && plan.ReplaceAudio[0].OnIpod.DbTrackId == IpodSyncScenario.Pid(1)
            && plan.Add.Count == 0 && plan.Remove.Count == 0, $"replace {plan.ReplaceAudio.Count} add {plan.Add.Count} remove {plan.Remove.Count}");
        var link = plan.NewLinks.Single(l => l.IpodPersistentId == IpodSyncScenario.Pid(1));
        t.True("better rip: linked to the new id with the new audio facts; plays start from \"no last sync\"",
            link.LibraryTrackId == 301 && link.AudioKey == IpodSongFacts.AudioKey(better) && link.LibraryPath == better.Path);

        var unticked = IpodSyncPlanner.Plan(Input(db, [better], new HashSet<long> { 301 }, record, unticked: new HashSet<string> { "replace:301" }));
        var untickedLink = unticked.NewLinks.Single(l => l.IpodPersistentId == IpodSyncScenario.Pid(1));
        t.True("better rip, new audio unticked: the link keeps the old audio facts, so it's offered again next time",
            untickedLink.AudioKey == IpodSongFacts.AudioKey(old));
        t.True("better rip, new audio unticked: no tags were sent either, so the tag hash is \"not sent\"",
            untickedLink.TagHash == IpodSyncPlanner.NotSent);

        // A stale path: the file at the old path is now a different song (replaced in place). Not relinked by path.
        var stale = s.Like(2, 401);
        stale.Path = old.Path;
        var staleRecord = RecordOf([(old, IpodSyncScenario.Pid(1))]);
        staleRecord.Songs[0].LibraryPath = old.Path;
        var stalePlan = IpodSyncPlanner.Plan(Input(db, [stale], new HashSet<long> { 401 }, staleRecord));
        t.True("a path that now holds a different song isn't used to relink",
            stalePlan.NewLinks.All(l => !(l.IpodPersistentId == IpodSyncScenario.Pid(1) && l.LibraryTrackId == 401))
            && stalePlan.Remove.Any(r => r.OnIpod.DbTrackId == IpodSyncScenario.Pid(1)));
        var samePlace = s.Like(1, 402);
        samePlace.Path = old.Path;
        samePlace.Bitrate = 320;
        var samePlacePlan = IpodSyncPlanner.Plan(Input(db, [samePlace], new HashSet<long> { 402 }, staleRecord));
        t.True("a better rip saved over the old file (same path, same song): relinked by path, new audio sent",
            samePlacePlan.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(1) && l.LibraryTrackId == 402)
            && samePlacePlan.ReplaceAudio.Count == 1 && samePlacePlan.Remove.Count == 0);

        var same = s.Like(1, 302);
        var samePlan = IpodSyncPlanner.Plan(Input(db, [same], new HashSet<long> { 302 }, record));
        t.True("added back with the same audio: no new audio, nothing added or removed",
            samePlan.ReplaceAudio.Count == 0 && samePlan.Add.Count == 0 && samePlan.Remove.Count == 0
            && samePlan.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(1) && l.LibraryTrackId == 302));
    }

    /// <summary>A hand-paired song (its library tags differ from the iPod's) removed and found again by a scan.</summary>
    private static void HandPairedAddedBack(Check t, ITunesDatabase mm, ITunesDatabase captured, string work)
    {
        var s = Scenario(mm, work);
        var old = s.Like(1, 101);
        old.Title = "Different Spelling";   // why it had to be paired by hand
        var record = RecordOf([(old, IpodSyncScenario.Pid(1))], handPaired: true);
        record.Songs[0].LibraryPath = old.Path;
        var back = Again(s, 1, old, 301);
        var plan = IpodSyncPlanner.Plan(Input(mm, [back], new HashSet<long> { 301 }, record));
        t.True("hand-paired, added back (same file): found again by its file and still hand-paired; nothing added or removed",
            plan.Add.Count == 0 && plan.Remove.Count == 0
            && plan.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(1) && l.LibraryTrackId == 301 && l.HandPaired));

        // Same file, but the record is older and has no path: size + time + audio find it.
        record.Songs[0].LibraryPath = null;
        var noPath = IpodSyncPlanner.Plan(Input(mm, [back], new HashSet<long> { 301 }, record));
        t.True("hand-paired, added back, older record without a path: found by size, time and audio",
            noPath.Add.Count == 0 && noPath.Remove.Count == 0 && noPath.NewLinks.Any(l => l.LibraryTrackId == 301 && l.HandPaired));

        // Two library songs that both look like the file: not guessed (the hand-paired link is removed, as before).
        var twin = Again(s, 1, old, 302);
        twin.Path = Path.Combine(s.Folder, "copy.mp3");
        var unsure = IpodSyncPlanner.Plan(Input(mm, [back, twin], new HashSet<long> { 301, 302 }, record));
        t.True("hand-paired, two files look the same: no guess",
            unsure.NewLinks.All(l => l.IpodPersistentId != IpodSyncScenario.Pid(1)) && unsure.Remove.Any(r => r.OnIpod.DbTrackId == IpodSyncScenario.Pid(1)));

        // The removal unticked by hand, and the file came back changed (new time, new place): not added a second time.
        var moved = Again(s, 1, old, 303);
        moved.Path = Path.Combine(s.Folder, "moved.mp3");
        moved.FileModifiedUtc = old.FileModifiedUtc.AddDays(1);
        var held = IpodSyncPlanner.Plan(Input(mm, [moved], new HashSet<long> { 303 }, record,
            unticked: new HashSet<string> { IpodSyncPlanner.RemoveKey(IpodSyncScenario.Pid(1)) }));
        t.True("hand-paired, removal unticked by hand, re-added: nothing added (held back by size and audio)",
            held.Add.Count == 0 && held.Remove.Single().Item.Unticked
            && held.Skipped.Any(x => x.Song.Id == 303 && x.Reason.Contains("chose not to remove", StringComparison.Ordinal)));

        // MassGone: 30 synced (one hand-paired, tags differ), 29 really gone, the hand-paired one added back.
        var tracks = captured.Tracks.GroupBy(p => p.DbTrackId).Select(g => g.First()).Take(30).ToList();
        var lib = tracks.Select((p, i) => Copy(p, i + 1)).ToList();
        for (var i = 0; i < lib.Count; i++) { lib[i].FileSize = 5000 + i; lib[i].Path = $@"C:\fake-library\old{i}.mp3"; }
        lib[0].Title = "Spelled Differently";
        var mass = RecordOf(lib.Select((x, i) => (x, tracks[i].DbTrackId)));
        foreach (var l in mass.Songs) l.LibraryPath = lib.Single(x => x.Id == l.LibraryTrackId).Path;
        mass.Songs[0].HandPaired = true;
        var readded = Copy(tracks[0], 1001);
        readded.Title = lib[0].Title; readded.Path = lib[0].Path; readded.FileSize = lib[0].FileSize;
        var massPlan = IpodSyncPlanner.Plan(Input(captured, [readded], new HashSet<long> { 1001 }, mass));
        t.True("most gone + the hand-paired song added back: found again, still hand-paired, nothing added; the rest held back unticked",
            massPlan.Add.Count == 0 && massPlan.Warning is not null && massPlan.Remove.Count == 29 && massPlan.Remove.All(r => r.Item.Unticked)
            && massPlan.NewLinks.Any(l => l.IpodPersistentId == tracks[0].DbTrackId && l.LibraryTrackId == 1001 && l.HandPaired),
            $"add {massPlan.Add.Count} remove {massPlan.Remove.Count}");
    }

    /// <summary>A gone link whose tags fit two library songs (duplicate files): Review, not remove + add both.</summary>
    private static void UnsureGoneLink(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var record = RecordOf([(s.Like(1, 101), IpodSyncScenario.Pid(1))]);
        var dup1 = s.Like(1, 301);
        var dup2 = s.Like(1, 302);
        var plan = IpodSyncPlanner.Plan(Input(db, [dup1, dup2], new HashSet<long> { 301, 302 }, record));
        t.True("gone link with two possible matches: in Review with both, not removed, neither added",
            plan.Remove.Count == 0 && plan.Add.Count == 0
            && plan.Review.Any(r => r.OnIpod.DbTrackId == IpodSyncScenario.Pid(1) && r.Candidates.Count == 2)
            && plan.Skipped.Count(x => x.Song.Id is 301 or 302) == 2,
            $"remove {plan.Remove.Count} add {plan.Add.Count} review {plan.Review.Count}");
    }

    /// <summary>The record's new LibraryPath: older files without it still load; new ones keep it.</summary>
    private static void RecordPath(Check t, string work)
    {
        var store = new IpodDeviceRecordStore(Path.Combine(work, "records"));
        File.WriteAllText(store.PathFor("old-ipod"), """{ "Songs": [ { "IpodPersistentId": 4097, "LibraryTrackId": 7, "FileSize": 10, "AudioKey": "mp3" } ] }""");
        var oldRecord = store.Load("old-ipod");
        t.True("record: an older file without LibraryPath loads (path empty)",
            oldRecord is { Songs.Count: 1 } && oldRecord.Songs[0].LibraryPath is null && oldRecord.Songs[0].LibraryTrackId == 7);
        store.Save("new-ipod", new IpodDeviceRecord { Songs = [new IpodSongLink { IpodPersistentId = 1, LibraryTrackId = 2, LibraryPath = @"C:\Music\a.mp3" }] });
        t.Equal("record: LibraryPath is kept through save and load", @"C:\Music\a.mp3", store.Load("new-ipod")!.Songs[0].LibraryPath);
    }

    private static void Modes(Check t, ITunesDatabase mm, ITunesDatabase captured, string work)
    {
        // Entire sync first (30 songs linked), then Selected with one chosen: the others are removed, and it's a big removal.
        var tracks = captured.Tracks.GroupBy(p => p.DbTrackId).Select(g => g.First()).Take(30).ToList();
        var lib = tracks.Select((p, i) => Copy(p, i + 1)).ToList();
        var record = RecordOf(lib.Select((x, i) => (x, tracks[i].DbTrackId)));
        var sel = IpodSyncPlanner.Plan(Input(captured, lib, new HashSet<long> { 1 }, record, IpodSyncMode.Selected));
        t.True("Entire then Selected: songs linked earlier but not chosen now are planned for removal, as a big removal",
            sel.Remove.Count == 29 && sel.IsBigRemoval && sel.Add.Count == 0, $"remove {sel.Remove.Count}");

        // Selected sync first (song 1 linked), then Entire: song 2 is already on the iPod, so it's linked, not added again.
        var s = Scenario(mm, work);
        var both = new List<Track> { s.Like(1, 101), s.Like(2, 102) };
        var afterSelected = RecordOf([(both[0], IpodSyncScenario.Pid(1))]);
        var entire = IpodSyncPlanner.Plan(Input(mm, both, both.Select(x => x.Id).ToHashSet(), afterSelected));
        t.True("Selected then Entire: no duplicate adds (the song already on the iPod is linked)",
            entire.Add.Count == 0 && entire.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(2) && l.LibraryTrackId == 102));

        // Saved Review choices for a song that is now left alone in Selected mode do nothing.
        var pid2 = IpodSyncScenario.Pid(2);
        var removeChoice = IpodSyncPlanner.Plan(Input(mm, both, new HashSet<long> { 101 }, null, IpodSyncMode.Selected,
            new Dictionary<ulong, ReviewChoice> { [pid2] = ReviewChoice.Remove }));
        t.True("Selected: a saved Remove for a song that is now left alone removes nothing",
            removeChoice.Remove.All(r => r.OnIpod.DbTrackId != pid2) && removeChoice.Review.All(r => r.OnIpod.DbTrackId != pid2));
        var pairChoice = IpodSyncPlanner.Plan(Input(mm, both, new HashSet<long> { 101 }, null, IpodSyncMode.Selected,
            new Dictionary<ulong, ReviewChoice> { [pid2] = ReviewChoice.PairWith }, new Dictionary<ulong, long> { [pid2] = 102 }));
        t.True("Selected: a saved Pair with for a song that is now left alone links nothing",
            pairChoice.NewLinks.All(l => l.IpodPersistentId != pid2) && pairChoice.Remove.Count == 0);
    }
}
