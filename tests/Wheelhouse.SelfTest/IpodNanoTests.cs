using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;
using Wheelhouse.IPod.Nano;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The iPod nano 5th to 7th generation: signatures (against iOpenPod's and two of Apple's own), the packed song list, and the five
/// small databases, whose every row must be the same as iOpenPod's after each of a chain of random edits. Fixtures: the "nanos"
/// part of tests/tools/make_ipod_model_fixtures.py. All ids and keys in them are made up.
/// </summary>
public static class IpodNanoTests
{
    private static readonly string? DebugFolder = Environment.GetEnvironmentVariable("WHEELHOUSE_MODEL_FIXTURES_DEBUG");
    private static readonly byte[] Guid8 = Convert.FromHexString("0123456789abcdef");
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodNano");

    public static void Run(Check t)
    {
        Console.WriteLine("iPod nano, 5th to 7th generation:");
        Signatures(t);
        Packing(t);
        PlaysPlist(t);
        SimilarSongs(t);
        foreach (var file in Directory.GetFiles(Folder, "chain-*.json").Order()) Chain(t, Path.GetFileNameWithoutExtension(file), JsonNode.Parse(File.ReadAllText(file))!);
        Saves(t);
    }

    private static byte[] Hex(JsonNode? n) => Convert.FromHexString(n!.GetValue<string>());

    private static void Signatures(Check t)
    {
        var vectors = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "signatures.json")))!;
        foreach (var v in vectors["hash72"]!.AsArray())
        {
            var material = new Hash72Material(Hex(v!["iv"]), Hex(v["random"]));
            t.True("HASH72 is iOpenPod's", Hash72.Envelope(Hex(v["digest"]), material).SequenceEqual(Hex(v["signature"])));
            var found = Hash72.Recover(Hex(v["digest"]), Hex(v["signature"]));
            t.True("HASH72 gives back what it was made with", found is not null && found.Iv.SequenceEqual(material.Iv) && found.Random.SequenceEqual(material.Random));
            // Only the digest's last 4 bytes can show it: the first 16 are mixed with the IV, which the signature doesn't hold.
            // A changed file changes all 20.
            t.True("HASH72 of something else is noticed", Hash72.Recover(SHA1.HashData(Hex(v["digest"])), Hex(v["signature"])) is null);
        }
        foreach (var v in vectors["hashab"]!.AsArray())
        {
            t.True("HASHAB is iOpenPod's", HashAb.Envelope(Hex(v!["digest"]), Hex(v["guid"])).SequenceEqual(Hex(v["signature"])));
            t.True("HASHAB checks", HashAb.Verify(Hex(v["digest"]), Hex(v["guid"]), Hex(v["signature"])));
            t.True("HASHAB for another iPod is noticed", !HashAb.Verify(Hex(v["digest"]), new byte[8], Hex(v["signature"])));
        }
        var apple = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "nano6-hashab-envelopes.json")))!;
        foreach (var c in apple["cases"]!.AsArray())
        {
            var name = (c!["name"] ?? c["id"])?.GetValue<string>();
            var database = Convert.FromBase64String(c["database_base64"]!.GetValue<string>());
            t.True($"{name}: Apple's own signature checks", HashAb.Verify(database, Guid8));
            t.True($"{name}: signed again as iOpenPod does", HashAb.Sign(database, Guid8).SequenceEqual(Convert.FromBase64String(c["expected_resigned_base64"]!.GetValue<string>())));
            t.True($"{name}: the wrong signature that kept nanos from starting is noticed",
                !HashAb.Verify(Convert.FromBase64String(c["legacy_wrong_scheme_base64"]!.GetValue<string>()), Guid8));
        }

        var material2 = new Hash72Material(Enumerable.Range(1, 16).Select(i => (byte)i).ToArray(), Enumerable.Range(50, 12).Select(i => (byte)i).ToArray());
        byte[] info = [.. "HASHv0"u8, .. Guid8, .. new byte[12], .. material2.Random, .. material2.Iv];
        t.True("HashInfo is read", Hash72.FromHashInfo(info, Guid8) is { } read && read.Iv.SequenceEqual(material2.Iv) && read.Random.SequenceEqual(material2.Random));
        t.True("another iPod's HashInfo isn't used", Hash72.FromHashInfo(info, new byte[8]) is null);
        var places = RandomNumberGenerator.GetBytes(5000);
        var book = LocationsBook.Build(places, Guid8, material2);
        t.True("a checksum book checks, and gives back what it was made with",
            LocationsBook.Verify(places, book, Guid8, material2) && LocationsBook.Recover(places, book) is { } m && m.Iv.SequenceEqual(material2.Iv));
        places[4000] ^= 1;
        t.True("a changed file doesn't fit its book", !LocationsBook.Verify(places, book, Guid8, material2) && LocationsBook.Recover(places, book) is null);
    }

    private static void Packing(Check t)
    {
        var chain = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "chain-music-0.json")))!;
        var packed = Convert.FromBase64String(chain["cdb"]!.GetValue<string>());
        t.True("iOpenPod's packed song list is one", CompressedDatabase.Is(packed));
        var plain = CompressedDatabase.Unpack(packed);
        var again = CompressedDatabase.Pack(plain);
        t.True("unpack, pack, unpack: the same", CompressedDatabase.Is(again) && CompressedDatabase.Unpack(again).SequenceEqual(plain));
        t.True("an unpacked one isn't packed", !CompressedDatabase.Is(plain));
        var damaged = (byte[])packed.Clone();
        damaged[^1] ^= 1;
        t.True("a damaged one is refused", Throws<ITunesDbFormatException>(() => CompressedDatabase.Unpack(damaged)));
        t.True("a cut-off one is refused", Throws<ITunesDbFormatException>(() => CompressedDatabase.Unpack(packed[..^5])));
        t.True("the reader reads it packed", ITunesDbReader.Read(packed).Playlists.Count > 0);
    }

    private static void PlaysPlist(Check t)
    {
        const string head = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><!DOCTYPE plist PUBLIC \"-//Apple Computer//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\"><plist version=\"1.0\">";
        byte[] Plist(string tracks) => Encoding.UTF8.GetBytes($"{head}<dict><key>tracks</key><array>{tracks}</array></dict></plist>");
        string Row(string id, string more) => $"<dict><key>persistentID</key><integer>{id}</integer>{more}</dict>";
        string N(string key, long n) => $"<key>{key}</key><integer>{n}</integer>";

        var doc = ITunesDbDocument.Load(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "iTunesDB", "mm-style.itdb")));
        var (one, two) = (doc.Tracks[0], doc.Tracks[1]);
        // A signed id, as some of these files have.
        one.SetU64(0x70, 0xF000000000000001);
        one.SetU32(0x50, 2); one.SetU32(0x58, 3000); one.SetU32(0x6C, 777); one.SetU8(0x1F, 60); one.SetU32(0x98, 1);
        var before = (byte[])two.Header.Clone();
        var changed = doc.MergePlays(PlayCountsPlist.FileName, Plist(Row("-1152921504606846975", N("playCount", 3) + N("playMacOSDate", 2000) + N("skipCount", 2) + N("skipMacOSDate", 4000)
            + "<key>other</key><true/>")));
        t.Equal("PlayCounts.plist: plays and skips add up, dates keep the newest, no rating or place = as it was", "1: 5 3 3000 4000 777 60",
            $"{changed}: {one.U32(0x50)} {one.U32(0x98)} {one.U32(0x58)} {one.U32(0xA0)} {one.U32(0x6C)} {one.U8(0x1F)}");
        t.True("songs it doesn't name stay as they are", two.Header.SequenceEqual(before));
        doc.MergePlays(PlayCountsPlist.FileName, Plist(Row("17293822569102704641", N("userRating", 80) + N("bookmarkTimeInMS", 5) + N("playMacOSDate", 9000))));
        t.Equal("a rating and a place are taken, by the unsigned id too", "80 5 9000", $"{one.U8(0x1F)} {one.U32(0x6C)} {one.U32(0x58)}");

        bool Refused(byte[] data) => Throws<ITunesDbFormatException>(() => doc.MergePlays(PlayCountsPlist.FileName, data));
        t.True("a song that isn't on the iPod is refused", Refused(Plist(Row("12345678", ""))));
        t.True("a song listed twice is refused", Refused(Plist(Row("17293822569102704641", "") + Row("-1152921504606846975", ""))));
        t.True("no id is refused", Refused(Plist("<dict></dict>")));
        t.True("a bad count is refused", Refused(Plist(Row("17293822569102704641", N("playCount", -1)))));
        t.True("no list is refused", Refused(Encoding.UTF8.GetBytes(head + "<dict/></plist>")) && Refused([1, 2, 3]));
        t.True("entities are refused", Refused(Encoding.UTF8.GetBytes("<!DOCTYPE plist [<!ENTITY a \"b\">]><plist><dict><key>tracks</key><array/></dict></plist>")));

        // {"tracks": [{"persistentID": 0xF000000000000001, "playCount": 7}]} as Python's plistlib writes it in binary.
        var binary = Convert.FromBase64String("YnBsaXN0MDDRAQJWdHJhY2tzoQPSBAUGB1xwZXJzaXN0ZW50SURZcGxheUNvdW50FAAAAAAAAAAA8AAAAAAAAAEQBwgLEhQZJjBBAAAAAAAAAQEAAAAAAAAACAAAAAAAAAAAAAAAAAAAAEM=");
        var rows = PlayCountsPlist.Parse(binary);
        t.True("a binary one is read too", rows.Count == 1 && rows[0].PersistentId == 0xF000000000000001 && rows[0].Row.PlayCount == 7);
    }

    private static void SimilarSongs(Check t)
    {
        static byte[] List(params long[] ids) => [0, 0, 0, 0, .. BitConverter.GetBytes(4 + ids.Length * 8), .. BitConverter.GetBytes(ids.Length), .. ids.SelectMany(BitConverter.GetBytes)];
        t.True("a removed song leaves the Genius lists", NanoDatabases.WithoutSongs(List(1, 2, 3), new HashSet<long> { 2 })!.SequenceEqual(List(1, 3)));
        t.True("a list without it stays as it is", NanoDatabases.WithoutSongs(List(1, 3), new HashSet<long> { 2 }) is null);
        t.True("a list of an unknown kind is refused", Throws<NotSupportedException>(() => NanoDatabases.WithoutSongs([.. List(1), 9], new HashSet<long> { 1 })));
    }

    // ---------- chains of edits ----------

    private static void Chain(Check t, string name, JsonNode scenario)
    {
        var data = Convert.FromBase64String(scenario["cdb"]!.GetValue<string>());
        var files = scenario["files"]!.AsObject().ToDictionary(f => f.Key, f => IpodModelWriteTests.Unpack(f.Value!.GetValue<string>()));
        files.Remove(NanoDatabases.BookFile);
        var steps = scenario["steps"]!.AsArray();
        var good = 0;
        string? problem = null;
        for (var s = 0; s < steps.Count && problem is null; s++)
        {
            var step = steps[s]!;
            try
            {
                foreach (var sql in step["sql"]!.AsArray())
                {
                    var file = sql![0]!.GetValue<string>();
                    using var db = SqliteFile.Open(files[file]);
                    db.Run(sql[1]!.GetValue<string>());
                    files[file] = db.Finish();
                }
                var document = ITunesDbDocument.Load(data);
                var replaced = step["replace"]?.AsArray().Select(r => r!["id"]!.GetValue<uint>()).ToList() ?? [];
                IpodModelWriteTests.Edit(document, step, 0x30);
                // Exactly as iOpenPod's fixture run: no ArtworkDB, so no covers.
                files = NanoDatabases.Build(document.NanoView((_, _) => 0, null), files,
                    new NanoChanges(document.PersistentIds(replaced).Values.ToHashSet(), new HashSet<ulong>(), new Dictionary<ulong, string>()));
                var logical = document.Write();
                data = CompressedDatabase.Pack(logical);
                var plain = CompressedDatabase.Unpack(data);
                foreach (var (at, size) in new[] { (0x30, 2), (0x58, 20), (0x72, 46), (0xAB, 57) }) plain.AsSpan(at, size).Clear();
                if (DebugFolder is not null) File.WriteAllBytes(Path.Combine(DebugFolder, name, $"{s}.wheelhouse"), plain);
                if (!Convert.ToHexString(SHA256.HashData(plain)).Equals(step["sha"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase)) problem = $"step {s}: the song list differs{Where(plain, name, s)}";
                var tables = Dump(files);
                var want = step["tables"]!.AsObject().ToDictionary(x => x.Key, x => x.Value!.GetValue<string>());
                var wrong = want.Keys.Union(tables.Keys).Where(k => !tables.TryGetValue(k, out var rows) || want.GetValueOrDefault(k) != Digest(rows)).Order().ToList();
                if (wrong.Count > 0) problem = $"{problem} step {s}: {string.Join(", ", wrong)} differ{RowsDiffer(tables, wrong, name, s)}";
                if (problem is null) good++;
            }
            catch (Exception e) { problem = $"step {s}: {(DebugFolder is null ? $"{e.GetType().Name}: {e.Message}" : e.ToString().ReplaceLineEndings(" "))}"; }
        }
        t.True($"{name}: {good} of {steps.Count} edits match iOpenPod{(problem is null ? "" : $" ({problem})")}", problem is null && good > 0);
    }

    private static string Where(byte[] data, string name, int step)
    {
        if (DebugFolder is null || Path.Combine(DebugFolder, name, $"{step}.itdb") is var file && !File.Exists(file)) return "";
        var expected = File.ReadAllBytes(file);
        var at = data.AsSpan().CommonPrefixLength(expected);
        return $" at 0x{at:x} (sizes {data.Length} and {expected.Length})";
    }

    private static string RowsDiffer(Dictionary<string, List<string>> tables, List<string> wrong, string name, int step)
    {
        if (DebugFolder is null || Path.Combine(DebugFolder, name, $"{step}.txt") is var file && !File.Exists(file)) return "";
        var expected = File.ReadAllLines(file).ToHashSet();
        var ours = wrong.SelectMany(k => tables.GetValueOrDefault(k, []).Select(r => $"{k}: {r}")).ToHashSet();
        var extra = ours.Except(expected).Order(StringComparer.Ordinal).ToList();
        var missing = expected.Where(l => wrong.Any(k => l.StartsWith(k + ": "))).Except(ours).Order(StringComparer.Ordinal).ToList();
        if (extra.Count == 0 || missing.Count == 0) return $" (ours only: {extra.FirstOrDefault()}; iOpenPod only: {missing.FirstOrDefault()})";
        var (a, b) = (extra[0].Split('|'), missing[0].Split('|'));
        return $" ({extra.Count}/{missing.Count} rows; ours {string.Join(" ", a.Except(b).Take(8))}; iOpenPod {string.Join(" ", b.Except(a).Take(8))})";
    }

    private static Dictionary<string, List<string>> Dump(IReadOnlyDictionary<string, byte[]> files)
    {
        static string Value(object? v) => v switch
        {
            null => "null", double d => "r" + Convert.ToHexString(BitConverter.GetBytes(d).Reverse().ToArray()).ToLowerInvariant(),
            byte[] b => "b" + Convert.ToHexString(b).ToLowerInvariant(), long i => "i" + i, _ => "t" + v,
        };
        var result = new Dictionary<string, List<string>>();
        foreach (var (name, data) in files)
        {
            using var db = SqliteFile.Open(data);
            foreach (var table in db.Tables())
            {
                var columns = db.Columns(table).Select(c => c.Name).Order(StringComparer.Ordinal).ToList();
                result[$"{name}/{table}"] = db.Rows(table).Select(r => string.Join('|',
                    columns.Select(c => $"{c}={Value(table == "genius_similarities" && c == "data" ? Unzipped((byte[])r[c]!) : r[c])}"))).ToList();
            }
        }
        return result;
    }

    /// <summary>A list of similar songs with its packed part unpacked: two programs pack the same list into different bytes.</summary>
    private static byte[] Unzipped(byte[] data)
    {
        if (BitConverter.ToUInt32(data) == 0) return data;
        if (BitConverter.ToUInt32(data, 4) != data.Length - 8) throw new InvalidDataException("A packed list's size is wrong.");
        using var zip = new System.IO.Compression.ZLibStream(new MemoryStream(data[8..]), System.IO.Compression.CompressionMode.Decompress);
        using var plain = new MemoryStream();
        zip.CopyTo(plain);
        return [.. data[..4], .. plain.ToArray()];
    }

    private static string Digest(List<string> rows)
    {
        static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        return Sha(string.Concat(rows.Select(Sha).Order(StringComparer.Ordinal)))[..16];
    }

    // ---------- whole saves on a fake iPod ----------

    private static void Saves(Check t)
    {
        foreach (var (generation, file) in new[] { (IpodGeneration.Nano5, "chain-podcasts-0.json"), (IpodGeneration.Nano6, "chain-music-0.json"), (IpodGeneration.Nano7, "chain-podcasts-1.json") })
        {
            var root = Path.Combine(Path.GetTempPath(), "wheelhouse-nano-" + Guid.NewGuid().ToString("N")[..8]);
            try { Save(t, generation, JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!, root); }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }
    }

    private static void Save(Check t, IpodGeneration generation, JsonNode scenario, string root)
    {
        var capabilities = IpodModelCatalog.Capabilities(generation)! with { Supported = true };
        var itunes = Path.Combine(root, "iPod_Control", "iTunes");
        var databases = Directory.CreateDirectory(Path.Combine(itunes, "iTunes Library.itlp")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Device"));
        File.WriteAllText(Path.Combine(root, "iPod_Control", "Device", "SysInfo"), "FirewireGuid: 0x0123456789ABCDEF\n");
        File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), []);
        File.WriteAllBytes(Path.Combine(itunes, "iTunesCDB"), Convert.FromBase64String(scenario["cdb"]!.GetValue<string>()));
        foreach (var (name, data) in scenario["files"]!.AsObject()) File.WriteAllBytes(Path.Combine(databases, name), IpodModelWriteTests.Unpack(data!.GetValue<string>()));

        var device = IpodDevice.TryOpen(root)!;
        t.Equal($"{generation}: the GUID is checked against the packed song list", GuidCheck.MatchesSignature, device.ResolveFirewireGuid([])!.Check);
        var source = Path.Combine(root, "new.mp3");
        File.WriteAllBytes(source, new byte[1234]);
        var cover = Path.Combine(root, "cover.png");
        ArtworkTests.WritePng(cover, ArtworkTests.Seeded(90, 70, 1));
        NewIpodTrack Song(string title, IpodMediaKind kind = IpodMediaKind.Music) => new()
        {
            Title = title, Artist = "The Zeta", Album = "Alpha", Genre = "Pop", Encoding = IpodAudioEncoding.Mp3, SizeBytes = 1234, LengthMs = 180000, SampleRateHz = 44100,
            BitrateKbps = 256, HasLyrics = title == "One", Kind = kind, Location = "", FileFormat = "",
        };
        IpodLibrarySave.Open(root).Save(new IpodChangeSet
        {
            Add = [new IpodSongToAdd(source, Song("One"), File.ReadAllBytes(cover), "1") { ReadLyrics = () => "la größer" }, new IpodSongToAdd(source, Song("Two"), null, "2"),
                new IpodSongToAdd(source, Song("Episode", IpodMediaKind.Podcast), null, "3")],
            Playlists = [new CreateIpodPlaylist("p", "Mine", [], ["2", "1"])],
        }, Guid8, capabilities: capabilities);

        var snapshot = IpodSnapshot.Read(root);
        t.Equal($"{generation}: the songs are there after a save", "Episode, One, Two", string.Join(", ", snapshot.Database.Tracks.Select(x => x.Title).Order()));
        t.Equal($"{generation}: iTunesDB stays empty", 0L, new FileInfo(Path.Combine(itunes, "iTunesDB")).Length);
        var written = File.ReadAllBytes(device.DatabasePath);
        t.True($"{generation}: the song list is signed the way this model checks", generation == IpodGeneration.Nano5
            ? Hash58.Verify(written, Guid8) && Hash72.FromDatabase(written) is not null : HashAb.Verify(written, Guid8));
        byte[] Part(string name) => File.ReadAllBytes(Path.Combine(databases, name));
        var material = generation == IpodGeneration.Nano5 ? Hash72.FromDatabase(written) : null;
        t.True($"{generation}: so is the file with the song places", LocationsBook.Verify(Part("Locations.itdb"), Part("Locations.itdb.cbk"), Guid8, material));

        static List<object?[]> Ask(byte[] data, string sql) { using var db = SqliteFile.Open(data); return db.Query(sql); }
        var rows = Ask(Part("Library.itdb"), "SELECT title, artwork_status, has_lyrics, is_podcast, pid FROM item ORDER BY title");
        t.Equal($"{generation}: Library.itdb has cover, lyrics and kind", "Episode 0 0 1, One 1 1 0, Two 0 0 0", string.Join(", ", rows.Select(r => string.Join(' ', r.Take(4)))));
        t.Equal($"{generation}: Extras.itdb has the lyrics", "la größer", Ask(Part("Extras.itdb"), "SELECT lyrics FROM lyrics").Single()[0]);
        t.Equal($"{generation}: the playlist keeps its order", "Two, One", string.Join(", ", Ask(Part("Library.itdb"),
            "SELECT i.title FROM item_to_container m JOIN item i ON i.pid=m.item_pid JOIN container c ON c.pid=m.container_pid WHERE c.name='Mine' ORDER BY m.physical_order").Select(r => r[0])));
        t.True($"{generation}: every song file is where Locations.itdb says", Ask(Part("Locations.itdb"), "SELECT location FROM location")
            .All(r => File.Exists(Path.Combine(root, "iPod_Control", "Music", ((string)r[0]!).Replace('/', '\\')))));

        // Plays from the iPod, then a removal and a new audio file.
        var one = snapshot.Database.Tracks.Single(x => x.Title == "One");
        File.WriteAllText(Path.Combine(itunes, "PlayCounts.plist"), $"<plist><dict><key>tracks</key><array><dict><key>persistentID</key><integer>{one.DbTrackId}</integer>"
            + "<key>playCount</key><integer>4</integer></dict></array></dict></plist>");
        t.Equal($"{generation}: plays waiting on the iPod are seen", 4, (int)IpodSnapshot.Read(root).Database.Tracks.Single(x => x.Title == "One").PlayCount);
        IpodLibrarySave.Open(root).Save(new IpodChangeSet
        {
            Remove = [snapshot.Database.Tracks.Single(x => x.Title == "Two").TrackId],
            Replace = [new IpodReplaceAudio(source, new IpodTrackUpdate(one.TrackId) { Encoding = IpodAudioEncoding.Mp3, HasLyrics = false, SizeBytes = 1234 })],
        }, Guid8, capabilities: capabilities);
        t.Equal($"{generation}: plays are in both lists, the removed song and the old lyrics are gone", "Episode, One | 4 | 4 | 0 | True",
            string.Join(", ", IpodSnapshot.Read(root).Database.Tracks.Select(x => x.Title).Order()) + $" | {IpodSnapshot.Read(root).Database.Tracks.Single(x => x.Title == "One").PlayCount}"
            + $" | {Ask(Part("Dynamic.itdb"), "SELECT max(play_count_user) FROM item_stats").Single()[0]} | {Ask(Part("Extras.itdb"), "SELECT count(*) FROM lyrics").Single()[0]}"
            + $" | {!File.Exists(Path.Combine(itunes, "PlayCounts.plist")) && File.Exists(Path.Combine(itunes, "PlayCounts.plist.bak"))}");

        // Refusals leave everything alone.
        string State() => string.Join('|', Directory.GetFiles(itunes, "*", SearchOption.AllDirectories).Order().Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));
        var before = State();
        t.True($"{generation}: another iPod's GUID is refused", Throws<InvalidOperationException>(() => IpodLibrarySave.Open(root).Save(new IpodChangeSet(), new byte[8], capabilities: capabilities)));
        t.True($"{generation}: another model's values are refused", Throws<Exception>(() => IpodLibrarySave.Open(root).Save(new IpodChangeSet(), Guid8,
            capabilities: IpodModelCatalog.Capabilities(IpodGeneration.Classic7))));
        var broken = Part("Library.itdb");
        File.WriteAllBytes(Path.Combine(databases, "Library.itdb"), [.. broken[..200], .. new byte[broken.Length - 200]]);
        var damaged = State();
        t.True($"{generation}: a damaged database is refused", Throws<NotSupportedException>(() => IpodLibrarySave.Open(root).Save(new IpodChangeSet(), Guid8, capabilities: capabilities)) && State() == damaged);
        File.WriteAllBytes(Path.Combine(databases, "Library.itdb"), broken);
        t.True($"{generation}: nothing was changed", State() == before);
        var stopped = IpodLibrarySave.Open(root);
        stopped.BeforePublishStep = step => { if (step == 3) throw new IOException("unplugged"); };
        t.True($"{generation}: a save that breaks off is undone", Throws<IOException>(() => stopped.Save(new IpodChangeSet
        { Update = [new IpodTrackUpdate(one.TrackId) { Title = "Uno" }] }, Guid8, capabilities: capabilities)) && State() == before);
        t.True($"{generation}: no working copies are left in the temp folder", Directory.GetFiles(Path.GetTempPath(), "Wheelhouse-*.itdb*").Length == 0);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
