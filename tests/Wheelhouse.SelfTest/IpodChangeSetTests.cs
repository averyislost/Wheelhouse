using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using static Wheelhouse.SelfTest.IpodUpdateTests;

namespace Wheelhouse.SelfTest;

/// <summary>One save carrying every kind of change (remove, edit, new audio, add, playlists), on a fake iPod folder.</summary>
public static class IpodChangeSetTests
{
    private const ulong Mix = 0xBBBB, Empty = 0xCCCC;

    public static void Run(Check t, string dir, byte[] guid)
    {
        OneWriteTests(t, dir, guid);
        Console.WriteLine("iPod one-save change sets (fake iPod):");
        var mm = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        var playCounts = File.ReadAllBytes(Path.Combine(dir, "play-counts.bin"));
        var ids = ITunesDbDocument.Load(mm).Tracks.Select(m => m.U32(0x10)).ToArray();
        var song = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")))[0];
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-changeset-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            var newA = Path.Combine(work, "New A.mp3");
            var newB = Path.Combine(work, "New B.mp3");
            var reripped = Path.Combine(work, "Re-ripped.m4a");
            File.WriteAllBytes(newA, Filled(song.SizeBytes, 1));
            File.WriteAllBytes(newB, Filled(song.SizeBytes, 2));
            File.WriteAllBytes(reripped, Filled(3_210_000, 3));
            var ipods = 0;
            string MakeIpod()
            {
                var root = Path.Combine(work, $"iPod{ipods++}");
                var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
                for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", $"F{f:00}"));
                for (var i = 1; i <= 12; i++)
                    File.WriteAllText(Path.Combine(root, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"), $"song {i}");
                File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), mm);
                File.WriteAllBytes(Path.Combine(itunes, "Play Counts"), playCounts);
                return root;
            }
            string Db(string root) => Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB");
            string Music(string root, string rel) => Path.Combine(root, rel.TrimStart(':').Replace(':', '/').Replace('/', Path.DirectorySeparatorChar));

            uint renamed = ids[0], replaced = ids[1], removed = ids[2], kept = ids[4];
            var oldReplacedFile = ITunesDbReader.Read(mm).Tracks.Single(x => x.TrackId == replaced).Location!;
            var changes = new IpodChangeSet
            {
                Remove = [removed],
                Update = [new IpodTrackUpdate(renamed) { Title = "Renamed In One Save" }],
                Replace = [new IpodReplaceAudio(reripped, new IpodTrackUpdate(replaced)
                    { Encoding = IpodAudioEncoding.Aac, SampleRateHz = 44100, LengthMs = 200000, BitrateKbps = 256 })],
                Add =
                [
                    new IpodSongToAdd(newA, song with { Title = "New Song A" }, Key: "a"),
                    new IpodSongToAdd(newB, song with { Title = "New Song B" }, Key: "b"),
                ],
                Playlists = [new CreateIpodPlaylist("mix", "Sync Mix", [kept], ["b"])],
            };

            // 1. Everything in one save.
            var one = MakeIpod();
            var result = TrySave(() => IpodLibrarySave.Open(one).Save(changes, guid, pathStart: 0), out var error);
            t.True("one save with every kind of change succeeds", result is not null, error);
            if (result is not null)
            {
                var db = ITunesDbReader.ReadFile(Db(one));
                var byId = db.Tracks.ToDictionary(x => x.TrackId);
                t.Equal("12 songs - 1 removed + 2 added", 13, db.Tracks.Count);
                t.True("removed song gone from the database and its file deleted", !byId.ContainsKey(removed)
                    && !File.Exists(Path.Combine(one, "iPod_Control", "Music", "F03", "T003.mp3")));
                t.Equal("renamed song has its new title", "Renamed In One Save", byId[renamed].Title);
                var newLocation = byId[replaced].Location!;
                t.True("replaced song points at a new .m4a file of the new size",
                    newLocation != oldReplacedFile && newLocation.EndsWith(".m4a") && byId[replaced].Size == 3_210_000, newLocation);
                t.True("replaced song: new file in place with the new bytes, old file gone",
                    File.Exists(Music(one, newLocation)) && File.ReadAllBytes(Music(one, newLocation)).AsSpan().SequenceEqual(File.ReadAllBytes(reripped))
                    && !File.Exists(Music(one, oldReplacedFile)));
                t.True("replaced song's new location reported by track id",
                    result.ReplacedLocations.TryGetValue(replaced, out var reported) && reported == newLocation.TrimStart(':').Replace(':', '/'), reported);
                t.True("replaced song's old file reported as removed", result.RemovedFiles.Contains(oldReplacedFile.TrimStart(':').Replace(':', '/')));
                var a = db.Tracks.SingleOrDefault(x => x.Title == "New Song A");
                var b = db.Tracks.SingleOrDefault(x => x.Title == "New Song B");
                t.True("both new songs added with their files", a is not null && b is not null
                    && File.ReadAllBytes(Music(one, a.Location!)).AsSpan().SequenceEqual(File.ReadAllBytes(newA))
                    && File.ReadAllBytes(Music(one, b.Location!)).AsSpan().SequenceEqual(File.ReadAllBytes(newB)));
                var mix = db.Playlists.Where(p => p.Name == "Sync Mix").ToList();
                t.True("new playlist holds the old song then the new one (both datasets)", mix.Count == 2 && b is not null
                    && mix.All(p => p.Items.Select(i => i.TrackId).SequenceEqual([kept, b.TrackId])),
                    string.Join(" | ", mix.Select(p => string.Join(",", p.Items.Select(i => i.TrackId)))));
                t.True("created playlist's id reported by key", result.CreatedPlaylists.TryGetValue("mix", out var pid) && mix.All(p => p.PlaylistId == pid));
                t.True("database signed for this iPod", Hash58.Verify(File.ReadAllBytes(Db(one)), guid));
                t.True("Play Counts merged and kept as .bak", !File.Exists(Path.Combine(one, "iPod_Control", "iTunes", "Play Counts"))
                    && File.Exists(Path.Combine(one, "iPod_Control", "iTunes", "Play Counts.bak")));
                t.True("no recovery folder left", !Directory.Exists(Path.Combine(one, IpodTransaction.RecoveryFolder)));
            }

            // 2. A crash at every publish step: after Recover the iPod is exactly as before.
            var steps = 0;
            var allRestored = true;
            for (var step = 0; step < 30; step++)
            {
                var root = MakeIpod();
                var before = Snapshot(root);
                var save = IpodLibrarySave.Open(root);
                save.SimulateCrash = true;
                var at = step;
                save.BeforePublishStep = s => { if (s == at) throw new IOException("simulated power cut"); };
                if (!Throws<IOException>(() => save.Save(changes, guid, pathStart: 0))) break;
                steps++;
                IpodTransaction.Recover(root);
                if (!SameFiles(before, Snapshot(root))) { allRestored = false; t.True($"crash at publish step {step}: iPod restored", false); }
            }
            // 2 adds + 1 replacement + Play Counts.bak + iTunesDB, then removing Play Counts, the removed and the replaced song.
            t.Equal("crash tested at every publish step", 8, steps);
            t.True("after a crash at any publish step, Recover leaves the iPod byte-identical", allRestored && steps > 0);
            {
                var root = MakeIpod();
                var before = Snapshot(root);
                var save = IpodLibrarySave.Open(root);
                save.BeforePublishStep = s => { if (s == 4) throw new IOException("simulated unplug"); };
                t.True("a failed (not crashed) save restores everything at once",
                    Throws<IOException>(() => save.Save(changes, guid, pathStart: 0)) && SameFiles(before, Snapshot(root)));
            }

            // 2b. Progress, and stopping while files are still being copied.
            {
                var root = MakeIpod();
                var reports = new List<IpodCopyProgress>();
                var done = TrySave(() => IpodLibrarySave.Open(root).Save(changes, guid, pathStart: 0, progress: new SyncProgress(reports.Add)), out var perr);
                t.True("a save with a progress reporter succeeds", done is not null, perr);
                var total = reports.Count > 0 ? reports[0].FilesTotal : 0;
                t.True("progress is reported once before each file and once at the end",
                    total > 0 && reports.Count == total + 1 && reports.Select(r => r.FilesDone).SequenceEqual(Enumerable.Range(0, total + 1)),
                    string.Join(",", reports.Select(r => r.FilesDone)));
                t.True("the last report says everything is done", reports.Count > 0 && reports[^1].FilesDone == reports[^1].FilesTotal
                    && reports[^1].BytesDone == reports[^1].BytesTotal && reports[^1].BytesTotal > 0);
                t.True("bytes only go up", reports.Zip(reports.Skip(1), (a, b) => b.BytesDone >= a.BytesDone).All(x => x));
                t.True("a song file being copied names its source", reports.Any(r => r.CurrentSource == newA));
            }
            {
                var root = MakeIpod();
                var before = Snapshot(root);
                using var cts = new CancellationTokenSource();
                var stopped = Throws<OperationCanceledException>(() => IpodLibrarySave.Open(root).Save(changes, guid, pathStart: 0,
                    progress: new SyncProgress(r => { if (r.FilesDone == 1) cts.Cancel(); }), ct: cts.Token));
                t.True("stopping while files are being copied throws OperationCanceledException", stopped);
                t.True("a stopped save leaves the iPod byte-identical", SameFiles(before, Snapshot(root)));
                t.True("a stopped save leaves no recovery folder", !Directory.Exists(Path.Combine(root, IpodTransaction.RecoveryFolder)));
            }
            {
                var root = MakeIpod();
                using var cts = new CancellationTokenSource();
                var save = IpodLibrarySave.Open(root);
                save.BeforePublishStep = s => { if (s == 0) cts.Cancel(); };
                var late = TrySave(() => save.Save(changes, guid, pathStart: 0, ct: cts.Token), out var lerr);
                t.True("stopping once publishing has begun is ignored: the save finishes", late is not null && cts.IsCancellationRequested, lerr);
                t.True("…and leaves a valid, signed database", late is not null && Hash58.Verify(File.ReadAllBytes(Db(root)), guid)
                    && ITunesDbReader.ReadFile(Db(root)).Tracks.Count == 13);
            }

            // 3. Refusals happen before anything is written.
            foreach (var (label, bad) in new (string, IpodChangeSet)[]
            {
                ("a playlist naming a new song that isn't in the save", changes with { Playlists = [new CreateIpodPlaylist("mix", "Sync Mix", [kept], ["nope"])] }),
                ("editing a song that is also being removed", changes with { Update = [new IpodTrackUpdate(removed) { Title = "x" }] }),
                ("new audio for a song that is also being removed",
                    changes with { Replace = [new IpodReplaceAudio(reripped, new IpodTrackUpdate(removed) { Encoding = IpodAudioEncoding.Aac })] }),
                ("a song both edited and given new audio", changes with { Update = [new IpodTrackUpdate(replaced) { Title = "x" }] }),
                ("two new songs with the same key", changes with { Add = [changes.Add[0], changes.Add[1] with { Key = "a" }] }),
                ("a playlist listing the removed song", changes with { Playlists = [new CreateIpodPlaylist("mix", "Sync Mix", [removed], [])] }),
                ("changing the master playlist", changes with { Playlists = [new SetIpodPlaylist(0xAAAA, "x", null, [])] }),
                ("new audio file missing", changes with { Replace = [new IpodReplaceAudio(Path.Combine(work, "gone.m4a"), new IpodTrackUpdate(replaced) { Encoding = IpodAudioEncoding.Aac })] }),
                ("a song file change outside Replace", changes with { Update = [new IpodTrackUpdate(renamed) { HasLyrics = true, SizeBytes = 123 }] }),
                ("new audio without its format", changes with { Replace = [new IpodReplaceAudio(reripped, changes.Replace[0].Update with { Encoding = null })] }),
                ("new audio whose format doesn't match the file",
                    changes with { Replace = [new IpodReplaceAudio(reripped, changes.Replace[0].Update with { Encoding = IpodAudioEncoding.Mp3 })] }),
            })
            {
                var root = MakeIpod();
                var before = Snapshot(root);
                string? message = null;
                try { IpodLibrarySave.Open(root).Save(bad, guid, pathStart: 0); }
                catch (Exception e) { message = e.Message; }
                t.True($"refused: {label}; iPod byte-identical", message is not null && SameFiles(before, Snapshot(root)), message ?? "not refused");
                if (label.StartsWith("a song both")) t.True("both edited and given new audio: plain message", message?.EndsWith("Nothing was changed.") == true, message);
                if (label.EndsWith("outside Replace")) t.Equal("song file change outside Replace: message", "Song file changes go in Replace. Nothing was changed.", message);
                if (label.StartsWith("new audio w")) t.True($"{label}: plain message", message?.EndsWith("Nothing was changed.") == true, message);
            }
            {
                string? message = null;
                try { IpodLibrarySave.Open(MakeIpod()).Save(changes with { Playlists = [new CreateIpodPlaylist("mix", "Sync Mix", [], ["nope"])] }, guid); }
                catch (Exception e) { message = e.Message; }
                t.True("refusal message ends \"Nothing was changed.\"", message?.EndsWith("Nothing was changed.") == true, message);
            }

            // 4. Adding new songs to an existing playlist, deleting another, in the same save.
            {
                var root = MakeIpod();
                var mixBefore = ITunesDbReader.Read(mm).Playlists.First(p => p.Dataset == 3 && p.PlaylistId == Mix).Items.Select(i => i.TrackId).ToList();
                var r = TrySave(() => IpodLibrarySave.Open(root).Save(new IpodChangeSet
                {
                    Add = [new IpodSongToAdd(newA, song with { Title = "Appended" }, Key: "x")],
                    Playlists = [new SetIpodPlaylist(Mix, null, null, ["x"]), new DeleteIpodPlaylist(Empty)],
                }, guid, pathStart: 0), out var err);
                var db = ITunesDbReader.ReadFile(Db(root));
                var x = db.Tracks.SingleOrDefault(s => s.Title == "Appended");
                t.True("existing playlist gains the new song after its current songs", r is not null && x is not null
                    && db.Playlists.Where(p => p.PlaylistId == Mix).All(p => p.Items.Select(i => i.TrackId).SequenceEqual(mixBefore.Append(x.TrackId))), err);
                t.True("other playlist deleted in the same save", db.Playlists.All(p => p.PlaylistId != Empty));
            }

            // 4b. Saves never change the opened view: a dry run, or a refused save, then a real save on the same object
            // gives exactly what one save gives (plays merged once, songs added once).
            {
                var single = MakeIpod();
                var expected = IpodLibrarySave.Open(single).Save(changes, guid, pathStart: 0);

                var dry = MakeIpod();
                var save = IpodLibrarySave.Open(dry);
                var view = save.Document.Root.Serialize();
                var trial = save.Save(changes, guid, pathStart: 0, dryRun: true);
                var real = TrySave(() => save.Save(changes, guid, pathStart: 0), out var err);
                t.True("dry run then save on one object = one save (plays merged once)",
                    real is not null && trial.PlayCountsMerged == 7 && real.PlayCountsMerged == 7
                    && real.Database.AsSpan().SequenceEqual(expected.Database) && SameFiles(Snapshot(single), Snapshot(dry)), err);
                t.True("the opened view is unchanged after saving", save.Document.Root.Serialize().AsSpan().SequenceEqual(view));

                var retry = MakeIpod();
                var again = IpodLibrarySave.Open(retry);
                var refused = Throws<Exception>(() => again.Save(changes with { Playlists = [new CreateIpodPlaylist("mix", "Sync Mix", [removed], [])] }, guid, pathStart: 0));
                var fixedSave = TrySave(() => again.Save(changes, guid, pathStart: 0), out var err2);
                t.True("a refused save then a corrected save on one object = one save", refused && fixedSave is not null
                    && fixedSave.Database.AsSpan().SequenceEqual(expected.Database) && SameFiles(Snapshot(single), Snapshot(retry)), err2);
            }

            // 5. An empty change set saves exactly what the old empty save does (Play Counts merged).
            {
                var oldWay = MakeIpod();
                var newWay = MakeIpod();
                IpodLibrarySave.Open(oldWay).Save([], [], guid);
                IpodLibrarySave.Open(newWay).Save(new IpodChangeSet(), guid);
                t.True("empty change set = old empty save", SameFiles(Snapshot(oldWay), Snapshot(newWay)));
            }
            {
                // Consuming Play Counts alone is a write, and every write first repairs a dataset 2 that disagrees.
                var root = MakeIpod();
                // The fixture was edited after signing, so sign it again for this fake iPod (the write re-signs anyway).
                File.WriteAllBytes(Db(root), Hash58.Sign(File.ReadAllBytes(Path.Combine(dir, "mm-style.ds2-mismatch.itdb")), guid));
                IpodLibrarySave.Open(root).Save(new IpodChangeSet(), guid);
                var expected = File.ReadAllBytes(Path.Combine(dir, "mm-style.ds2-mismatch-then-merge.itdb"));
                var written = File.ReadAllBytes(Db(root));
                t.True("Play-Counts-only save on a mismatched dataset 2 = iOpenPod byte for byte",
                    written.AsSpan().SequenceEqual(expected), Describe(written, expected));
            }
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// ITunesDbDocument.Apply = ONE iOpenPod write of several changes. mm-style.one-write-*.itdb were made by
    /// tests/tools/make_ipod_fixtures.py (one_write): identities come from the database as read, so a removed song's
    /// ids or a deleted playlist's id are never reused, and new occurrences are numbered in one pass at the end.
    /// </summary>
    private static void OneWriteTests(Check t, string dir, byte[] guid)
    {
        Console.WriteLine("iPod one write with several changes (ported from iOpenPod):");
        var mm = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        var ids = ITunesDbDocument.Load(mm).Tracks.Select(m => m.U32(0x10)).ToArray();
        uint first = ids[0], second = ids[1], third = ids[2], fifth = ids[4], last = ids[^1];
        var songs1 = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")));
        var songs3 = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-3.json")));
        IReadOnlyList<NewIpodTrack> twoNew = songs3.Take(2).Select(s => s with { Playlists = [] }).ToList();

        foreach (var (name, apply) in new (string, Func<ITunesDbDocument, ApplyResult>)[]
        {
            ("remove-12-add-1", d => d.Apply([last], [], songs1, [])),
            ("remove-3-title-add-1-pl-create", d => d.Apply([third], [new(first) { Title = "Renamed" }], songs1,
                [new NewPlaylistEdit("Combo", [second], [0])])),
            ("pl-delete-create", d => d.Apply([], [], [], [new DeletePlaylistEdit(Empty), new NewPlaylistEdit("New", [first])])),
            ("remove-12-pl-create", d => d.Apply([last], [], [], [new NewPlaylistEdit("New", [first])])),
            ("everything", d => d.Apply([third],
                [
                    new(first) { Title = "One Save" },
                    new(second) { Location = "iPod_Control/Music/F03/NEWA.mp3", SizeBytes = 4321000, Encoding = IpodAudioEncoding.Mp3, SampleRateHz = 44100 },
                ],
                twoNew,
                [new DeletePlaylistEdit(Empty), new ChangePlaylistEdit(Mix, null, null, [1]), new NewPlaylistEdit("Sync Mix", [fifth], [0])])),
        })
        {
            var expected = File.ReadAllBytes(Path.Combine(dir, $"mm-style.one-write-{name}.itdb"));
            var written = Attempt(() =>
            {
                var doc = ITunesDbDocument.Load(mm);
                apply(doc);
                return doc.Write(guid);
            }, out var error);
            t.True($"one write {name}: matches iOpenPod byte for byte", written is not null && written.AsSpan().SequenceEqual(expected),
                error ?? Describe(written!, expected));
        }
        {
            var doc = ITunesDbDocument.Load(mm);
            var r = doc.Apply([third], [], songs1, [new NewPlaylistEdit("Combo", [second], [0])]);
            t.True("one write reports removed files, added songs and new playlist ids",
                r.RemovedLocations.SequenceEqual([":iPod_Control:Music:F03:T003.mp3"]) && r.Added.Count == 1 && r.Added[0].TrackId == 13
                && r.CreatedPlaylists.Count == 1 && r.CreatedPlaylists[0] == 0xCCCD,
                $"{string.Join(",", r.RemovedLocations)} {string.Join(",", r.Added.Select(a => a.TrackId))} {string.Join(",", r.CreatedPlaylists.Select(p => p.ToString("X")))}");
        }

        // Refusals leave the document exactly as it was, whichever part of the write is refused.
        foreach (var (label, apply) in new (string, Action<ITunesDbDocument>)[]
        {
            ("a new playlist listing a song removed in the same write", d => d.Apply([third], [], songs1, [new NewPlaylistEdit("x", [third])])),
            ("editing a song removed in the same write", d => d.Apply([third], [new(third) { Title = "x" }], [], [])),
            ("a new-song reference past the songs being added", d => d.Apply([], [], songs1, [new NewPlaylistEdit("x", [], [1])])),
            ("an impossible edit after a valid removal", d => d.Apply([third], [new(first) { Rating = 200 }], [], [])),
            ("an invalid new song after valid edits", d => d.Apply([third], [new(first) { Title = "x" }], [songs1[0] with { SampleRateHz = 0 }], [])),
            ("changing a playlist deleted in the same write", d => d.Apply([], [], [], [new DeletePlaylistEdit(Mix), new ChangePlaylistEdit(Mix, "x", null)])),
            ("changing the master playlist after valid changes", d => d.Apply([third], [], songs1, [new ChangePlaylistEdit(0xAAAA, "x", null)])),
            ("a playlist without a name", d => d.Apply([], [], [], [new NewPlaylistEdit(" ", [first])])),
        })
        {
            var doc = ITunesDbDocument.Load(mm);
            var before = doc.Root.Serialize();
            var refused = Throws<Exception>(() => apply(doc));
            t.True($"one write: {label} is refused, nothing changed", refused && doc.Root.Serialize().AsSpan().SequenceEqual(before));
        }
    }

    /// <summary>Reports on the calling thread (unlike <see cref="Progress{T}"/>, which posts them later).</summary>
    private sealed class SyncProgress(Action<IpodCopyProgress> onReport) : IProgress<IpodCopyProgress>
    {
        public void Report(IpodCopyProgress value) => onReport(value);
    }

    private static IpodSaveResult? TrySave(Func<IpodSaveResult> save, out string? error)
    {
        try { error = null; return save(); }
        catch (Exception e) { error = $"{e.GetType().Name}: {e.Message}"; return null; }
    }

    private static byte[] Filled(uint size, byte value)
    {
        var data = new byte[size];
        Array.Fill(data, value);
        return data;
    }

    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static bool SameFiles(Dictionary<string, byte[]> a, Dictionary<string, byte[]> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && other.AsSpan().SequenceEqual(p.Value));
}
