using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Syncs in batches with conversions (spec "Batches"), on the runner's fake iPod with a fake converter that writes a tiny
/// real MP3. No ffmpeg, no real iPod, no real library.
/// </summary>
public static class IpodSyncBatchTests
{
    private static readonly IpodPlan Mp3 = new(IpodAction.ToMp3, AudioFormat.Mp3, 192, "MP3 192");

    /// <summary>Writes a tiny MP3 for every song, except <paramref name="failId"/>; can hold each conversion briefly.</summary>
    private sealed class Mp3Converter(long failId = -1) : IAudioConverter
    {
        public int Calls;

        public ConversionResult Convert(Track source, IpodPlan plan, string outputPath, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            ct.ThrowIfCancellationRequested();
            if (source.Id == failId) return ConversionResult.Fail("the file is damaged");
            WriteMp3(outputPath, (int)(source.Id % 5));
            var size = new FileInfo(outputPath).Length;
            var g = GaplessFor(source.Id);
            return new ConversionResult(new ConvertedAudio(outputPath, AudioFormat.Mp3, size, 192, 44100, 0, Math.Max(1000, source.DurationMs),
                g.Pregap, g.SampleCount, g.Postgap), null);
        }
    }

    /// <summary>The fake converter's gapless values: different per song, and none (all 0) for every fifth id.</summary>
    private static GaplessValues GaplessFor(long id) =>
        id % 5 == 0 ? GaplessValues.None : new GaplessValues((uint)(1105 + id), 264_600UL + (ulong)id * 1000, (uint)(471 + id));

    private sealed class Reporter(Action<IpodSyncProgress> report) : IProgress<IpodSyncProgress>
    {
        public void Report(IpodSyncProgress value) => report(value);
    }

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod sync in batches (fake iPod, fake converter):");
        AllBatches(t, dir);
        StopPartWay(t, dir);
        OneFails(t, dir);
        NoConverter(t, dir);
        OnlyWhatWasPreviewed(t, dir);
        PlaylistsLast(t, dir);
        ReplacementHeldBack(t, dir);
        LaterSaveFails(t, dir);
        RecordSaveFails(t, dir);
    }

    /// <summary>A rig with iPod songs 1-12 in the library and 7 new songs, a "Mix" of the 7, and a runner saving 3 songs at a time.</summary>
    private static (Rig Rig, IpodSyncRunner Runner, string Temp, long MixId) Make(string dir, IAudioConverter? converter)
    {
        var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 7, withPlayCounts: false);
        var mix = r.Library.CreatePlaylist("Mix");
        r.Library.AddToPlaylist(mix.Id, Enumerable.Range(200, 7).Select(n => r.Songs[n].Id));
        var temp = Directory.CreateDirectory(Path.Combine(r.Work, "convert")).FullName;
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked),
            _ => TestModels.Classic, r.BackupRoot, converter, batchSongs: 3, tempRoot: temp);
        return (r, runner, temp, mix.Id);
    }

    /// <summary>The new songs are planned as "convert to MP3 192"; the rest as usual.</summary>
    private static IpodSyncInput Converting(Rig r, IReadOnlySet<string>? unticked = null, int[]? alsoConvert = null, int[]? copy = null)
    {
        var ids = Enumerable.Range(200, 7).Concat(alsoConvert ?? []).Except(copy ?? []).Select(n => r.Songs[n].Id).ToHashSet();
        return Input(r, unticked: unticked) with { FormatFor = s => ids.Contains(s.Id) ? Mp3 : FormatInfo.PlanForIpod(s) };
    }

    /// <summary>A first, ordinary sync that links iPod songs 1-12 and leaves the 7 new songs for later.</summary>
    private static void FirstSync(Check t, Rig r, string what)
    {
        var input = Input(r, noRecord: true);
        var unticked = IpodSyncPlanner.Plan(input).Add.Select(a => a.Item.Key).ToHashSet();
        input = Input(r, noRecord: true, unticked: unticked);
        var first = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True(what + ": the setup sync succeeds", first is { Synced: true, Added: 0 }, first.Message);
    }

    private static int PlaylistEntries(Rig r, ulong ipodId) =>
        IpodSnapshot.Read(r.Root).Database.Playlists.Where(p => p.PlaylistId == ipodId && p.Dataset == 2).Select(p => p.Items.Count).DefaultIfEmpty(-1).Max();

    /// <summary>A song deleted from the library during the sync isn't removed by a later batch: it waits for the next preview.</summary>
    private static void OnlyWhatWasPreviewed(Check t, string dir)
    {
        var (r, runner, _, _) = Make(dir, new Mp3Converter());
        using var _r = r;
        FirstSync(t, r, "previewed only");
        var input = Converting(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("previewed only: the preview removes nothing", plan.Remove.Count == 0);
        var deleted = false;
        var result = runner.Run(r.Root, plan, input, new Reporter(p =>
        {
            if (p.Step == "Saving Wheelhouse's notes about your iPod" && !deleted) { deleted = true; r.Library.Remove([r.Songs[1].Id]); }
        }));
        t.True("previewed only: the sync adds the 7 songs and removes nothing", result is { Synced: true, Added: 7, Removed: 0 }, result.Message);
        t.True("previewed only: the song deleted mid-sync is still on the iPod", OnIpod(r, IpodSyncScenario.Pid(1)) is not null);
        // Held back like an unticked removal: the next preview offers it (in Review, as an iPod song not in the library).
        t.True("previewed only: the next preview offers it again",
            result.NewPlan is { } next && (next.Remove.Any(x => x.OnIpod.DbTrackId == IpodSyncScenario.Pid(1))
                                           || next.Review.Any(x => x.OnIpod.DbTrackId == IpodSyncScenario.Pid(1))),
            $"remove {result.NewPlan?.Remove.Count} review {result.NewPlan?.Review.Count}");
    }

    /// <summary>Playlists on the iPod are left as they were by earlier batches; the last batch updates and deletes them.</summary>
    private static void PlaylistsLast(Check t, string dir)
    {
        var (r, runner, _, _) = Make(dir, new Mp3Converter());
        using var _r = r;
        var keep = r.Library.CreatePlaylist("Keep");
        r.Library.AddToPlaylist(keep.Id, [r.Songs[1].Id]);
        var old = r.Library.CreatePlaylist("Old");
        r.Library.AddToPlaylist(old.Id, [r.Songs[2].Id]);
        FirstSync(t, r, "playlists last");
        var links = r.Records.Load(Identity)!.Playlists;
        var keepId = links.Single(p => p.LibraryPlaylistId == keep.Id).IpodPlaylistId;
        var oldId = links.Single(p => p.LibraryPlaylistId == old.Id).IpodPlaylistId;
        t.True("playlists last: both playlists are on the iPod", PlaylistEntries(r, keepId) == 1 && PlaylistEntries(r, oldId) == 1);

        r.Library.DeletePlaylist(old.Id);
        r.Library.AddToPlaylist(keep.Id, Enumerable.Range(200, 7).Select(n => r.Songs[n].Id));
        var input = Converting(r);
        var plan = IpodSyncPlanner.Plan(input);
        var atSave = new List<(int Keep, int Old)>();
        var result = runner.Run(r.Root, plan, input, new Reporter(p =>
        {
            if (p.Step == "Saving Wheelhouse's notes about your iPod") atSave.Add((PlaylistEntries(r, keepId), PlaylistEntries(r, oldId)));
        }));
        t.True("playlists last: the sync succeeds", result is { Synced: true, Added: 7 }, result.Message);
        t.True("playlists last: earlier batches leave the playlists alone; the last one updates and deletes them",
            atSave.SequenceEqual([(1, 1), (1, 1), (8, -1)]), string.Join(" ", atSave));
        t.True("playlists last: the record forgets the deleted playlist and keeps the other",
            r.Records.Load(Identity)!.Playlists.Select(p => p.LibraryPlaylistId).Contains(keep.Id)
            && r.Records.Load(Identity)!.Playlists.All(p => p.LibraryPlaylistId != old.Id));
    }

    /// <summary>A removal and an update go in batch 1 with a replacement whose conversion fails: the iPod keeps the old audio, offered again.</summary>
    private static void ReplacementHeldBack(Check t, string dir)
    {
        var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), newSongs: 7, withPlayCounts: false);
        using var _r = r;
        FirstSync(t, r, "held back");
        var before = r.Records.Load(Identity)!.Songs.Single(l => l.IpodPersistentId == IpodSyncScenario.Pid(5));
        var oldLocation = OnIpod(r, IpodSyncScenario.Pid(5))!.Location;
        r.Library.Update([r.Songs[3].Id], x => x.Title = "Renamed Three");
        r.Library.Remove([r.Songs[4].Id]);
        r.Library.Update([r.Songs[5].Id], x => x.Bitrate = 256);
        var temp = Directory.CreateDirectory(Path.Combine(r.Work, "convert")).FullName;
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked),
            _ => TestModels.Classic, r.BackupRoot, new Mp3Converter(r.Songs[5].Id), batchSongs: 3, tempRoot: temp);
        var input = Converting(r, alsoConvert: [5]);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("held back: the preview has the update, the removal and the replacement",
            plan.Update.Count == 1 && plan.Remove.Count == 1 && plan.ReplaceAudio.Count == 1 && plan.Add.Count == 7,
            $"update {plan.Update.Count} remove {plan.Remove.Count} replace {plan.ReplaceAudio.Count} add {plan.Add.Count}");
        var result = runner.Run(r.Root, plan, input);
        t.True("held back: the sync carries on and adds the 7 songs", result is { Synced: true, Added: 7, Removed: 1 }, result.Message);
        t.True("held back: the removal and the update were made",
            OnIpod(r, IpodSyncScenario.Pid(4)) is null && OnIpod(r, IpodSyncScenario.Pid(3))?.Title == "Renamed Three");
        t.True("held back: the song whose conversion failed keeps its old audio", OnIpod(r, IpodSyncScenario.Pid(5))?.Location == oldLocation);
        var link = r.Records.Load(Identity)!.Songs.Single(l => l.IpodPersistentId == IpodSyncScenario.Pid(5));
        t.True("held back: its record link keeps the old file facts",
            link.AudioKey == before.AudioKey && link.FileSize == before.FileSize && link.SentAs == before.SentAs);
        t.True("held back: the next preview offers the replacement again",
            result.NewPlan is { } next && next.ReplaceAudio.Count == 1 && next.ReplaceAudio[0].OnIpod.DbTrackId == IpodSyncScenario.Pid(5)
            && next.Remove.Count == 0 && next.Update.Count == 0);
    }

    /// <summary>Batch 2's save fails (a song file vanished): batch 1 stays, with a consistent record, and the result says so.</summary>
    private static void LaterSaveFails(Check t, string dir)
    {
        var (r, runner, temp, _) = Make(dir, new Mp3Converter());
        using var _r = r;
        var input = Converting(r, copy: [205]);   // song 205 is copied as it is, so its file is read at the save
        var plan = IpodSyncPlanner.Plan(input);
        var gone = false;
        var result = runner.Run(r.Root, plan, input, new Reporter(p =>
        {
            if (!gone && p.Step == IpodSyncRunner.ConvertingStep(4, 7)) { gone = true; File.Delete(r.Songs[205].Path); }
        }));
        t.True("later save fails: a partial sync, with what was added",
            result is { Synced: true, Incomplete: true, Added: 3 }
            && result.Message == $"3 of 7 songs were added before the sync stopped (\"{r.Songs[205].DisplayTitle}\" can't go on the iPod: the file is missing). Sync again to add the rest.",
            result.Message + " | " + string.Join("; ", result.Problems));
        t.True("later save fails: the message holds no file path", !result.Message.Contains(r.Work) && !result.Message.Contains(":\\"));
        t.True("later save fails: what stopped it is in the problems", result.Problems.Any(p => p.StartsWith("What stopped the sync: ")));
        t.Equal("later save fails: the iPod holds batch 1 only (batch 2 rolled back)", 15, IpodSnapshot.Read(r.Root).Database.Tracks.Count);
        var record = r.Records.Load(Identity)!;
        var after = IpodSnapshot.Read(r.Root);
        t.True("later save fails: the record from batch 1 matches the iPod",
            record.Fingerprint == after.Fingerprint && record.Songs.Count == 15
            && record.Songs.All(l => after.Database.Tracks.Any(x => x.DbTrackId == l.IpodPersistentId)));
        var next = IpodSyncPlanner.Plan(Converting(r, copy: [205]));
        t.True("later save fails: the next plan adds the rest (the missing song is skipped)",
            next.Add.Select(a => a.Song.Id).Order().SequenceEqual(new[] { 203, 204, 206 }.Select(n => r.Songs[n].Id).Order())
            && next.Skipped.Any(s => s.Song.Id == r.Songs[205].Id), $"add {next.Add.Count} skipped {next.Skipped.Count}");
        t.True("later save fails: no converted files are left behind", !Directory.EnumerateFileSystemEntries(temp).Any());
    }

    /// <summary>The record can't be saved after batch 1: the sync stops there instead of matching later batches blindly.</summary>
    private static void RecordSaveFails(Check t, string dir)
    {
        var (r, runner, temp, _) = Make(dir, new Mp3Converter());
        using var _r = r;
        var input = Converting(r);
        var plan = IpodSyncPlanner.Plan(input);
        r.Records.FailSave = true;
        var result = runner.Run(r.Root, plan, input);
        t.True("record save fails: it stops after batch 1 and says to sync again",
            result is { Synced: true, Incomplete: true, Added: 3 } && result.Message.EndsWith("Sync again to add the rest.")
            && result.Problems.Any(p => p.Contains("couldn't save its notes")), result.Message + " | " + string.Join("; ", result.Problems));
        t.Equal("record save fails: the iPod holds batch 1 only", 15, IpodSnapshot.Read(r.Root).Database.Tracks.Count);
        t.True("record save fails: no converted files are left behind", !Directory.EnumerateFileSystemEntries(temp).Any());
    }

    private static int MixEntries(Rig r) =>
        IpodSnapshot.Read(r.Root).Database.Playlists.Where(p => p.Name == "Mix" && p.Dataset == 2).Select(p => p.Items.Count).DefaultIfEmpty(-1).Max();

    private static void AllBatches(Check t, string dir)
    {
        var (r, runner, temp, _) = Make(dir, new Mp3Converter());
        using var _r = r;
        var input = Converting(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("batches: the plan adds the 7 new songs, all converted to MP3 192",
            plan.Add.Count == 7 && plan.Add.All(a => plan.Formats[a.Song.Id] == Mp3), $"add {plan.Add.Count}");

        var saves = 0;
        var mixAtSave = new List<int>();
        var steps = new List<IpodSyncProgress>();
        var result = runner.Run(r.Root, plan, input, new Reporter(p =>
        {
            steps.Add(p);
            if (p.Step == "Saving Wheelhouse's notes about your iPod") { saves++; mixAtSave.Add(MixEntries(r)); }
        }));
        t.True("batches: the sync succeeds with all 7 added", result is { Synced: true, Incomplete: false, Added: 7 }, result.Message);
        t.True("batches: 3 saves of at most 3 songs", saves == 3, $"saves {saves}");
        t.True("batches: the playlist is made only by the last save, with all 7 songs",
            mixAtSave.SequenceEqual([-1, -1, 7]), string.Join(",", mixAtSave));
        var onIpod = IpodSnapshot.Read(r.Root).Database.Tracks.Count;
        t.Equal("batches: the iPod holds 12 + 7 songs", 19, onIpod);
        var record = r.Records.Load(Identity)!;
        var newLinks = record.Songs.Where(l => Enumerable.Range(200, 7).Any(n => r.Songs[n].Id == l.LibraryTrackId)).ToList();
        t.True("batches: the record links all 7 new songs, sent as mp3192",
            newLinks.Count == 7 && newLinks.All(l => l.SentAs == "mp3192"), string.Join(",", newLinks.Select(l => l.SentAs)));
        // The converter's gapless values are written into each new song and read back unchanged (gapless flag on only
        // when there is a sample count; the album flag stays off).
        var db = IpodSnapshot.Read(r.Root).Database;
        var gaplessBad = newLinks.Select(l => (Link: l, Track: db.Tracks.FirstOrDefault(x => x.DbTrackId == l.IpodPersistentId)))
            .Where(x =>
            {
                var g = GaplessFor(x.Link.LibraryTrackId);
                return x.Track is null || x.Track.Pregap != g.Pregap || x.Track.SampleCount != g.SampleCount || x.Track.Postgap != g.Postgap
                    || x.Track.GaplessTrackFlag != (g.SampleCount > 0 ? 1u : 0u) || x.Track.GaplessAlbumFlag != 0;
            })
            .Select(x => $"{x.Link.LibraryTrackId}: {x.Track?.Pregap}/{x.Track?.SampleCount}/{x.Track?.Postgap}/{x.Track?.GaplessTrackFlag}")
            .ToList();
        t.True("batches: each converted song reads back with its gapless values", gaplessBad.Count == 0, string.Join(", ", gaplessBad));
        t.True("batches: the test covers songs with and without gapless values",
            newLinks.Any(l => GaplessFor(l.LibraryTrackId).SampleCount > 0) && newLinks.Any(l => GaplessFor(l.LibraryTrackId).SampleCount == 0),
            string.Join(",", newLinks.Select(l => l.LibraryTrackId)));
        t.True("batches: progress says converting with the song's name and counts up to 7",
            steps.Any(p => p.Step == IpodSyncRunner.ConvertingStep(1, 7) && p.Current is not null)
            && steps.Where(p => p.Total == 7).Max(p => p.Done) == 7
            && steps.Where(p => p.Total == 7).Select(p => p.Done).Zip(steps.Where(p => p.Total == 7).Select(p => p.Done).Skip(1)).All(x => x.Second >= x.First),
            string.Join(" ", steps.Select(p => p.Done)));
        t.True("batches: the next plan has nothing left to add", result.NewPlan is { } next && next.Add.Count == 0, $"{result.NewPlan?.Add.Count}");
        t.True("batches: no converted files are left behind", !Directory.EnumerateFileSystemEntries(temp).Any());
    }

    private static void StopPartWay(Check t, string dir)
    {
        var (r, runner, temp, _) = Make(dir, new Mp3Converter());
        using var _r = r;
        var input = Converting(r);
        var plan = IpodSyncPlanner.Plan(input);
        using var cts = new CancellationTokenSource();
        var result = runner.Run(r.Root, plan, input, new Reporter(p => { if (p.Total == 7 && p.Done >= 6) cts.Cancel(); }), cts.Token);
        t.True("stop: finished batches stay and the message says how far it got",
            result is { Synced: true, Incomplete: true, Added: 6 } && result.Message == "Stopped: 6 of 7 songs added. Sync again to add the rest.",
            result.Message);
        t.Equal("stop: the iPod holds the 6 songs of the finished batches", 18, IpodSnapshot.Read(r.Root).Database.Tracks.Count);
        t.Equal("stop: the result line shows the stop message", result.Message,
            IpodPageText.ResultLine(result, DateTime.Now, System.Globalization.CultureInfo.InvariantCulture));
        var again = IpodSyncPlanner.Plan(Converting(r));
        t.True("stop: the next plan adds only the song that's left", again.Add.Count == 1 && again.Remove.Count == 0,
            $"add {again.Add.Count} remove {again.Remove.Count}");
        t.True("stop: no converted files are left behind", !Directory.EnumerateFileSystemEntries(temp).Any());
        var rest = runner.Run(r.Root, again, Converting(r));
        t.True("stop: syncing again adds the rest", rest is { Synced: true, Incomplete: false, Added: 1 } && MixEntries(r) == 7, rest.Message);
    }

    private static void OneFails(Check t, string dir)
    {
        var (r, _, temp, _) = Make(dir, null);
        using var _r = r;
        var failing = r.Songs[203];
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked),
            _ => TestModels.Classic, r.BackupRoot, new Mp3Converter(failing.Id), batchSongs: 3, tempRoot: temp);
        var input = Converting(r);
        var result = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("a failed conversion: the others are added and the sync carries on", result is { Synced: true, Added: 6 }, result.Message);
        t.True("a failed conversion is listed with its reason",
            result.Problems.Count(p => p.Contains("couldn't be converted")) == 1
            && result.Problems.Any(p => p.Contains(failing.DisplayTitle) && p.EndsWith("the file is damaged")), string.Join("; ", result.Problems));
        t.True("a failed conversion: the song is offered again next time",
            result.NewPlan is { } next && next.Add.Count == 1 && next.Add[0].Song.Id == failing.Id);
        t.Equal("a failed conversion: the playlist holds the 6 songs that made it", 6, MixEntries(r));
        t.True("a failed conversion: no converted files are left behind", !Directory.EnumerateFileSystemEntries(temp).Any());
    }

    private static void NoConverter(Check t, string dir)
    {
        var (r, runner, _, _) = Make(dir, null);
        using var _r = r;
        var input = Converting(r);
        var before = TreeHash(r.Root);
        var result = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("no converter: a plan with conversions is refused and nothing changes",
            !result.Synced && result.Message.Contains("ffmpeg") && result.Message.Contains("Nothing was changed.") && TreeHash(r.Root) == before,
            result.Message);
        var skipped = IpodSyncPlanner.Plan(input with { CanConvert = false });
        t.True("no converter: the page's plan skips the songs with the reason instead",
            skipped.Add.Count == 0 && skipped.Skipped.Count == 7 && skipped.Skipped.All(s => s.Item3 == "the converter (ffmpeg) is missing"),
            string.Join("; ", skipped.Skipped.Select(s => s.Item3)));
    }
}
