using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>Plan → change set, then a dry-run save of it on a fake iPod (a temp folder with the mm-style database).</summary>
public static class IpodChangeSetBuilderTests
{
    public static void Run(Check t, string dir, byte[] guid)
    {
        Console.WriteLine("iPod plan → change set:");
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-builder-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var root = MakeIpod(work, dir);
            var snap = IpodSnapshot.Read(root);
            var s = new IpodSyncScenario { Folder = Directory.CreateDirectory(Path.Combine(work, "library")).FullName, Database = snap.Database };
            var plan = IpodSyncPlanner.Plan(s.FullInput(snap));
            var cover = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB", "cover-64x48.jpg"));
            var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
            var (changes, addKeys) = IpodChangeSetBuilder.Build(plan, new HashSet<string>(), now, _ => cover);

            Songs(t, changes, addKeys);
            Playlists(t, changes);
            var unticked = IpodChangeSetBuilder.Build(plan, new HashSet<string> { "add:200", "replace:103" }, now, _ => cover).Changes;
            t.True("unticked add: left out of the adds and every playlist", unticked.Add.Count == 0
                && unticked.Playlists.OfType<CreateIpodPlaylist>().All(c => c.NewSongKeys.Count == 0));
            t.True("unticked replacement: left out", unticked.Replace.Select(r => r.Update.TrackId).SequenceEqual([4u]));

            Batches(t, plan, now, work);

            Exception? error = null;
            try { IpodLibrarySave.Open(root).Save(changes, guid, dryRun: true); }
            catch (Exception ex) { error = ex; }
            t.True("the full scenario's change set passes a dry-run save", error is null, error?.Message);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    /// <summary>SelectBatch, and Build for one batch: only its songs, converted audio in place of the source, playlists last.</summary>
    private static void Batches(Check t, IpodSyncPlan plan, DateTimeOffset now, string work)
    {
        var none = new HashSet<string>();
        var ticked = plan.ReplaceAudio.Where(r => !r.Item.Unticked).Select(r => r.Item.Key)
            .Concat(plan.Add.Where(a => !a.Item.Unticked).Select(a => a.Item.Key)).ToList();
        var all = IpodChangeSetBuilder.SelectBatch(plan, none);
        t.True("batch: a small sync is one batch in plan order (replacements first)", all.IsLast && all.Keys.SequenceEqual(ticked),
            string.Join(",", all.Keys) + " / " + string.Join(",", ticked));
        var first = IpodChangeSetBuilder.SelectBatch(plan, none, maxSongs: 1);
        t.True("batch: at most maxSongs, and not the last", !first.IsLast && first.Keys.SequenceEqual(ticked.Take(1)));
        var tiny = IpodChangeSetBuilder.SelectBatch(plan, none, maxBytes: 1);
        t.True("batch: a song bigger than the byte limit still goes alone", tiny.Keys.Count == 1);

        var flac = plan.Add.Single(a => a.Item.Key == "add:201").Song;
        var (without, _) = IpodChangeSetBuilder.Build(plan, none, now);
        t.True("batch: a song needing conversion is left out until it is converted", without.Add.All(a => a.Track.Title != flac.Title));
        var file = Path.Combine(work, "201.m4a");
        File.WriteAllBytes(file, new byte[1234]);
        var converted = new Dictionary<long, Wheelhouse.Core.Conversion.ConvertedAudio>
        {
            [flac.Id] = new(file, Wheelhouse.Core.Models.AudioFormat.Alac, 1234, 900, 44100, 16, 5000, SampleCount: 220500),
        };
        var (one, _) = IpodChangeSetBuilder.Build(plan, none, now, converted: converted, batchKeys: new HashSet<string> { "add:201" });
        t.True("batch: only the batch's song, from the converted file with its facts",
            one.Add.Count == 1 && one.Add[0] is { SourceFile: var src, Track: { Encoding: IpodAudioEncoding.Alac, SizeBytes: 1234, LengthMs: 5000, SampleCount: 220500 } }
            && src == file && one.Replace.Count == 0);
        t.True("batch: playlists wait for the last batch", one.Playlists.Count == 0);
        var (lastOne, _) = IpodChangeSetBuilder.Build(plan, none, now, converted: converted, batchKeys: ticked.ToHashSet());
        t.True("batch: the last batch carries the playlists", lastOne.Playlists.Count > 0 && lastOne.Add.Any(a => a.SourceFile == file));
    }

    private static string MakeIpod(string work, string dir)
    {
        var root = Path.Combine(work, "iPod");
        var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
        for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", $"F{f:00}"));
        for (var i = 1; i <= 12; i++)
            File.WriteAllText(Path.Combine(root, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"), $"song {i}");
        File.Copy(Path.Combine(dir, "mm-style.itdb"), Path.Combine(itunes, "iTunesDB"));
        var artwork = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Artwork")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB", "mm-style.ArtworkDB"), Path.Combine(artwork, "ArtworkDB"));
        return root;
    }

    private static void Songs(Check t, IpodChangeSet changes, IReadOnlyDictionary<string, long> addKeys)
    {
        t.True("removals: the plan's removed songs by track id", changes.Remove.Order().SequenceEqual(new uint[] { 5, 6, 9, 11 }));
        var updates = changes.Update.ToDictionary(u => u.TrackId);
        t.True("one update per track", updates.Count == changes.Update.Count);
        t.True("update: tags from the library song", updates.TryGetValue(2, out var two) && two.Title == "Second Song" && two.Genre is not null);
        t.True("update: a hand-paired song gets the library's tags", updates.TryGetValue(10, out var ten) && ten.Title == "Middle");
        t.True("plays-only update when the tag update is unticked (10 library plays go to the iPod)",
            updates.TryGetValue(1, out var one) && one.Title is null && one.PlayCount == 10 && one.Rating == 0);
        var replace = changes.Replace.ToDictionary(r => r.Update.TrackId);
        t.True("replacements: new bitrate and new lyrics", replace.Keys.Order().SequenceEqual(new uint[] { 3, 4 }));
        t.True("replacement: one entry with format, size, length, bitrate, rate and lyrics flag",
            replace.TryGetValue(3, out var r3) && r3.Update.Encoding == IpodAudioEncoding.Mp3 && r3.Update.SizeBytes == new FileInfo(r3.SourceFile).Length
            && r3.Update.BitrateKbps == 256 && r3.Update.SampleRateHz == 44100 && r3.Update.LengthMs > 0 && r3.Update.HasLyrics == false
            && r3.Update.Title is not null);
        t.True("replacement: new lyrics set the lyrics flag", replace.TryGetValue(4, out var r4) && r4.Update.HasLyrics == true);
        t.True("covers: only the song whose cover changed", changes.Covers.Count == 1 && changes.Covers[0].TrackId == 2 && changes.Covers[0].Image is { Length: > 0 });
        t.True("adds: the ticked new song with its key", changes.Add.Count == 1 && changes.Add[0].Key == "add:200"
            && addKeys.Count == 1 && addKeys["add:200"] == 200);
        t.True("adds: plays and rating carried (decision 3)", changes.Add[0].Track.PlayCount == 4 && changes.Add[0].Track.Rating == 60);
    }

    private static void Playlists(Check t, IpodChangeSet changes)
    {
        var create = changes.Playlists.OfType<CreateIpodPlaylist>().SingleOrDefault();
        t.True("playlist create: key, name, songs on the iPod then new songs", create is not null && create.Key == "pl:1"
            && create.Name == "Road Trip" && create.TrackIds.SequenceEqual([1u]) && create.NewSongKeys.SequenceEqual(["add:200"]));
        var set = changes.Playlists.OfType<SetIpodPlaylist>().SingleOrDefault();
        t.True("playlist update: members in library order", set is not null && set.PersistentId == 0xBBBB
            && set.TrackIds!.SequenceEqual(new uint[] { 3, 7, 1 }) && set.NewSongKeys.Count == 0);
        t.True("playlist delete", changes.Playlists.OfType<DeleteIpodPlaylist>().Select(d => d.PersistentId).SequenceEqual(new ulong[] { 0xCCCC }));
    }
}
