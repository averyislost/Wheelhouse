using System.Security.Cryptography;
using Wheelhouse.IPod.ArtworkDb;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Changing or removing the cover of a song already on the iPod (<see cref="IpodChangeSet.Covers"/>), through a whole
/// save onto a fake iPod, against iOpenPod's writes of the same changes (Fixtures/ArtworkDB/covers.mm-recover-*,
/// covers.mm-uncover-1, from make_artwork_fixtures.py): song list, ArtworkDB and every .ithmb file byte for byte.
/// </summary>
public static class IpodCoverChangeTests
{
    public static void Run(Check t, string itunesDir, byte[] guid)
    {
        Console.WriteLine("iPod cover changes (fake iPod):");
        var artDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB");
        var expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(artDir, "covers.iopenpod.json")))!;
        var mm = File.ReadAllBytes(Path.Combine(itunesDir, "mm-style.itdb"));
        var song = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(itunesDir, "songs-1.json")))[0];
        var whab = (((('W' - 'A') * 26 + ('H' - 'A')) * 26 + 0) * 26 + 1) * 50 + 7;   // songs-1.json's F07/WHAB.mp3
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-covers-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            var source = Path.Combine(work, "Brand New.mp3");
            File.WriteAllBytes(source, new byte[song.SizeBytes]);
            byte[] Png(int w, int h, int seed)
            {
                var path = Path.Combine(work, $"cover-{w}x{h}-{seed}.png");
                ArtworkTests.WritePng(path, ArtworkTests.Seeded(w, h, seed));
                return File.ReadAllBytes(path);
            }
            var cover2 = Png(200, 150, 4);
            var cover5 = Png(300, 300, 5);

            var ipods = 0;
            string MakeIpod()
            {
                var root = Path.Combine(work, $"iPod{ipods++}");
                var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
                var artwork = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Artwork")).FullName;
                for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", $"F{f:00}"));
                for (var i = 1; i <= 12; i++)
                    File.WriteAllText(Path.Combine(root, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"), $"song {i}");
                File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), mm);
                File.Copy(Path.Combine(artDir, "mm-style.ArtworkDB"), Path.Combine(artwork, "ArtworkDB"));
                foreach (var f in Directory.GetFiles(artDir, "F*.ithmb")) File.Copy(f, Path.Combine(artwork, Path.GetFileName(f)));
                return root;
            }

            var scenarios = new (string Name, IpodCoverChange[] Covers, bool Add, uint[] Remove, long? MaxFile)[]
            {
                ("covers.mm-recover-2", [new(2, cover2)], false, [], null),
                ("covers.mm-uncover-1", [new(1, null)], false, [], null),
                ("covers.mm-recover-2-uncover-1-add-1", [new(2, cover2), new(1, null)], true, [], null),
                // Two songs re-covered (song 4 with the added song's picture: one shared entry), a cover taken away,
                // a song removed and one added, in one write.
                ("covers.mm-mixed", [new(4, cover5), new(1, null), new(2, cover2)], true, [5], null),
                // F1060_1.ithmb full at this limit: the new picture goes to F1060_2.ithmb, the copied record is renamed.
                ("covers.mm-recover-2-rollover", [new(2, cover2)], false, [], 409600),
            };
            foreach (var s in scenarios)
            {
                var root = MakeIpod();
                var before = Snapshot(root);
                var changes = new IpodChangeSet
                {
                    Remove = s.Remove,
                    Covers = s.Covers,
                    Add = s.Add ? [new IpodSongToAdd(source, song, Cover: cover5)] : [],
                };
                IpodSaveResult? result = null;
                string? error = null;
                try
                {
                    var save = IpodLibrarySave.Open(root);
                    if (s.MaxFile is { } max) save.MaxIthmbFileBytes = max;
                    result = save.Save(changes, guid, pathStart: whab);
                }
                catch (Exception e) { error = e.Message; }
                t.True($"{s.Name}: save succeeds", result is not null, error);
                if (result is null) continue;
                var db = File.ReadAllBytes(Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB"));
                t.True($"{s.Name}: song list matches iOpenPod", db.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(artDir, s.Name + ".itdb"))));
                var art = File.ReadAllBytes(Path.Combine(root, "iPod_Control", "Artwork", "ArtworkDB"));
                var expectedArt = File.ReadAllBytes(Path.Combine(artDir, s.Name + ".ArtworkDB"));
                t.True($"{s.Name}: ArtworkDB matches iOpenPod", art.AsSpan().SequenceEqual(expectedArt), FirstDifference(art, expectedArt));

                // Every .ithmb file: existing bytes untouched, the same pictures added in the same places.
                var got = new List<string>();
                var prefixesKept = true;
                foreach (var file in Directory.GetFiles(Path.Combine(root, "iPod_Control", "Artwork"), "*.ithmb").OrderBy(f => f, StringComparer.Ordinal))
                {
                    var name = Path.GetFileName(file);
                    var data = File.ReadAllBytes(file);
                    var old = before.TryGetValue(Path.Combine("iPod_Control", "Artwork", name), out var o) ? o : [];
                    prefixesKept &= data.AsSpan(0, Math.Min(old.Length, data.Length)).SequenceEqual(old) && data.Length >= old.Length;
                    if (data.Length > old.Length)
                        got.Add($"{name}=[{old.Length},{data.Length - old.Length},\"{Hex(data.AsSpan(old.Length))}\"]");
                }
                var want = expected[s.Name]!.AsObject().OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => p.Key + "=" + p.Value!.ToJsonString()).ToList();
                t.True($"{s.Name}: existing picture bytes untouched", prefixesKept);
                t.Equal($"{s.Name}: pictures added to the same files, places and bytes", string.Join(" ", want), string.Join(" ", got));
            }

            // The model's capabilities: an iPod classic's give exactly the bytes of no capabilities (iOpenPod's own
            // write of the same change); a model Wheelhouse can't write, or whose song list
            // is of another kind than this one (nano 5th generation and later), is refused before anything is touched.
            {
                const string name = "covers.mm-recover-2-uncover-1-add-1";
                IpodChangeSet Changes() => new()
                {
                    Covers = [new(2, cover2), new(1, null)],
                    Add = [new IpodSongToAdd(source, song, Cover: cover5)],
                };
                var root = MakeIpod();
                var plain = IpodLibrarySave.Open(root).Save(Changes(), guid, pathStart: whab, dryRun: true);
                var classic = IpodLibrarySave.Open(root).Save(Changes(), guid, pathStart: whab, dryRun: true,
                    capabilities: Wheelhouse.IPod.Models.IpodModelCatalog.Capabilities(Wheelhouse.IPod.Models.IpodGeneration.Classic7));
                t.True("capabilities: an iPod classic's give the same song list as none (and as iOpenPod)",
                    classic.Database.AsSpan().SequenceEqual(plain.Database)
                    && classic.Database.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(artDir, name + ".itdb"))));
                t.True("capabilities: an iPod classic's give the same ArtworkDB as none (and as iOpenPod)",
                    classic.Artwork is { } a && plain.Artwork is { } p && a.AsSpan().SequenceEqual(p)
                    && a.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(artDir, name + ".ArtworkDB"))));

                var tree = IpodSyncRunnerTests.TreeHash(root);
                foreach (var gen in new[] { Wheelhouse.IPod.Models.IpodGeneration.Nano6, Wheelhouse.IPod.Models.IpodGeneration.Nano5,
                             Wheelhouse.IPod.Models.IpodGeneration.Ipod2 })
                {
                    var caps = Wheelhouse.IPod.Models.IpodModelCatalog.Capabilities(gen)!;
                    string? refused = null;
                    try { IpodLibrarySave.Open(root).Save(Changes(), guid, pathStart: whab, capabilities: caps); }
                    catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { refused = e.Message; }
                    t.True($"capabilities: a save for {gen} ({caps.Checksum}) is refused before anything is touched",
                        refused is not null && refused.EndsWith("Nothing was changed.") && IpodSyncRunnerTests.TreeHash(root) == tree, refused);
                }
            }

            // A song with no cover asked to lose it: nothing to do, the ArtworkDB is left alone.
            {
                var root = MakeIpod();
                var result = IpodLibrarySave.Open(root).Save(new IpodChangeSet { Covers = [new(3, null)] }, guid);
                t.True("removing a cover a song doesn't have leaves the ArtworkDB alone", result.Artwork is null
                    && File.ReadAllBytes(Path.Combine(root, "iPod_Control", "Artwork", "ArtworkDB")).AsSpan()
                        .SequenceEqual(File.ReadAllBytes(Path.Combine(artDir, "mm-style.ArtworkDB"))));
            }

            // Alongside every other kind of change, in the same single write.
            {
                var root = MakeIpod();
                IpodSaveResult? result = null;
                string? error = null;
                try
                {
                    result = IpodLibrarySave.Open(root).Save(new IpodChangeSet
                    {
                        Remove = [5],
                        Update = [new IpodTrackUpdate(4) { Title = "Renamed With A Cover Change" }],
                        Add = [new IpodSongToAdd(source, song, Key: "n")],
                        Playlists = [new CreateIpodPlaylist("mix", "Cover Mix", [2], ["n"])],
                        Covers = [new(2, cover2), new(4, cover5), new(1, null)],
                    }, guid, pathStart: whab);
                }
                catch (Exception e) { error = e.Message; }
                t.True("cover changes in one save with removals, edits, adds and playlists", result is not null, error);
                if (result is not null)
                {
                    var db = ITunesDbReader.ReadFile(Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB"));
                    var byId = db.Tracks.ToDictionary(x => x.TrackId);
                    var art = ArtworkDbDocument.Parse(File.ReadAllBytes(Path.Combine(root, "iPod_Control", "Artwork", "ArtworkDB")));
                    var ids = art.Images.Select(i => i.ImageId).ToHashSet();
                    t.True("…songs 2 and 4 point at new cover entries, song 1 has none, song 4 renamed",
                        byId[2].ArtworkIdRef >= 105 && ids.Contains(byId[2].ArtworkIdRef) && byId[4].ArtworkIdRef >= 105
                        && ids.Contains(byId[4].ArtworkIdRef) && byId[2].ArtworkIdRef != byId[4].ArtworkIdRef
                        && byId[1] is { ArtworkIdRef: 0, HasArtwork: false, ArtworkCount: 0 } && byId[4].Title == "Renamed With A Cover Change"
                        && !byId.ContainsKey(5));
                    t.True("…old cover entries stay, unlinked from changed and removed songs",
                        art.Images.Where(i => i.ImageId is 100 or 101 or 102).All(i => i.DbTrackId == 0) && art.Images.Count == 7);
                }
            }

            // Refusals: plain words, ending "Nothing was changed.", and the iPod untouched.
            var refusals = new (string Name, IpodChangeSet Changes)[]
            {
                ("a song that isn't on the iPod", new IpodChangeSet { Covers = [new(999, cover2)] }),
                ("a song being removed in the same save", new IpodChangeSet { Remove = [2], Covers = [new(2, cover2)] }),
                ("a song being added in the same save (its cover goes in the add)", new IpodChangeSet
                    { Add = [new IpodSongToAdd(source, song)], Covers = [new(13, cover2)] }),
                ("the same song twice", new IpodChangeSet { Covers = [new(2, cover2), new(2, null)] }),
                ("an empty picture", new IpodChangeSet { Covers = [new(2, [])] }),
                ("a picture that isn't an image", new IpodChangeSet { Covers = [new(2, [1, 2, 3, 4])] }),
            };
            foreach (var (name, changes) in refusals)
            {
                var root = MakeIpod();
                var before = Snapshot(root);
                string? message = null;
                try { IpodLibrarySave.Open(root).Save(changes, guid, pathStart: whab); }
                catch (Exception e) { message = e.Message; }
                t.True($"cover change refused: {name}", message is not null && message.EndsWith(NothingChangedText) && !message.Contains("Exception"), message);
                t.True($"cover change refused: {name}: iPod untouched", SameFiles(before, Snapshot(root)));
            }
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private const string NothingChangedText = "Nothing was changed.";

    private static string Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string? FirstDifference(byte[] a, byte[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++) if (a[i] != b[i]) return $"first difference at 0x{i:x} (lengths {a.Length} vs {b.Length})";
        return a.Length == b.Length ? null : $"lengths {a.Length} vs {b.Length}";
    }

    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f), File.ReadAllBytes);

    private static bool SameFiles(Dictionary<string, byte[]> a, Dictionary<string, byte[]> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v.AsSpan().SequenceEqual(p.Value));
}
