using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using Wheelhouse.IPod.ArtworkDb;

namespace Wheelhouse.SelfTest;

/// <summary>iPod cover art (ArtworkDB + .ithmb) checks and the `--ipod-art` command.</summary>
internal static class ArtworkTests
{
    /// <summary>
    /// Reader checks against Fixtures/ArtworkDB/mm-style.ArtworkDB.iopenpod.json, produced by
    /// tests/tools/make_artwork_fixtures.py with iOpenPod's own parser and decoder.
    /// </summary>
    public static void Run(Check t)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB");
        var bytes = File.ReadAllBytes(Path.Combine(dir, "mm-style.ArtworkDB"));
        var expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "mm-style.ArtworkDB.iopenpod.json")))!;
        var doc = ArtworkDbDocument.Parse(bytes);

        t.True("ArtworkDB: rewrites byte-identically", bytes.AsSpan().SequenceEqual(doc.Serialize()));
        t.Equal("ArtworkDB: next image id", (uint)expected["next_mhii_id"]!, doc.NextImageId);
        t.Equal("ArtworkDB: formats", expected["formats"]!.ToJsonString(),
            System.Text.Json.JsonSerializer.Serialize(doc.Formats.Select(f => new[] { f.FormatId, f.ImageSize })));
        var images = doc.Images.Select(i => new object[]
        {
            i.ImageId, i.DbTrackId,
            i.Thumbnails.Select(x => new object?[] { x.MhodType, x.FormatId, x.FileName, x.Offset, x.Size, x.Width, x.Height,
                x.HorizontalPadding, x.VerticalPadding, x.TimeKey, x.Size2 }),
        });
        t.Equal("ArtworkDB: cover entries match iOpenPod", expected["images"]!.ToJsonString(), System.Text.Json.JsonSerializer.Serialize(images));

        var first = doc.Images.SelectMany(i => i.Thumbnails).Where(x => x.Width > 0)
            .GroupBy(x => $"{x.FileName!.TrimStart(':')}@{x.Offset}").ToDictionary(g => g.Key, g => g.First());
        foreach (var (key, hash) in expected["decoded"]!.AsObject())
        {
            var image = Ithmb.Read(dir, first[key]);
            t.Equal($"ithmb: {key} decodes like iOpenPod", (string)hash!, Sha256Hex(image.Pixels));
        }
        var unsized = doc.Images.Single(i => i.ImageId == 101).Thumbnails;
        t.True("ithmb: 0×0 entries use the format's size", unsized.Where(x => x.FormatId != 1061).All(x =>
            Sha256Hex(Ithmb.Read(dir, x).Pixels) == (string)expected["decoded"]![$"{x.FileName!.TrimStart(':')}@{x.Offset}"]!));
        var small = Ithmb.Read(dir, unsized.Single(x => x.FormatId == 1061));
        t.True("ithmb: a 0×0 F1061 entry reads as 55×55 (the format's size)", small is { Width: 55, Height: 55 });
        t.True("ArtworkDB: rejects other files", Throws(() => ArtworkDbDocument.Parse("mhbd\0\0\0\0\0\0\0\0"u8.ToArray())));
        var cut = bytes[..^40];
        t.True("ArtworkDB: rejects a cut-off file", Throws(() => ArtworkDbDocument.Parse(cut)));
    }

    /// <summary>Shrinking/packing against iOpenPod's encode_ithmb, and opening image files with Windows.</summary>
    public static void EncodeTests(Check t)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB");
        var expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "encode.iopenpod.json")))!;
        foreach (var (key, hash) in expected["resize"]!.AsObject())
        {
            var p = key.Split("->");
            var (w, h) = Size(p[0]);
            var (ow, oh) = Size(p[1]);
            t.Equal($"Lanczos {key} like Pillow", (string)hash!, Sha256Hex(PillowResample.Lanczos(Pattern(w, h), ow, oh).Pixels));
        }
        foreach (var (key, hash) in expected["encode"]!.AsObject())
        {
            var p = key.Split('/');
            var (w, h) = Size(p[0]);
            var format = IthmbFormats.Known(uint.Parse(p[1][1..]))!;
            t.Equal($"encode {key} like iOpenPod", (string)hash!, Sha256Hex(Ithmb.EncodeRgb565(Pattern(w, h), format)));
        }
        var roundTrip = Ithmb.DecodeRgb565(Ithmb.EncodeRgb565(Pattern(320, 320), IthmbFormats.F1060), 320, 320, 640);
        t.True("encode then decode keeps the picture (within RGB565 precision)",
            roundTrip.Pixels.Zip(Pattern(320, 320).Pixels).All(z => Math.Abs(z.First - z.Second) <= 8));

        if (!OperatingSystem.IsWindows()) return;
        var png = CoverDecoder.Decode(File.ReadAllBytes(Path.Combine(dir, "cover-40x30.png")));
        t.True("PNG cover opens exactly", png is { Width: 40, Height: 30 } && png.Pixels.AsSpan().SequenceEqual(Pattern(40, 30).Pixels));
        var alpha = CoverDecoder.Decode(File.ReadAllBytes(Path.Combine(dir, "cover-alpha-8x8.png")));
        t.Equal("transparent PNG: transparency dropped like Pillow", (string)expected["alpha_png_rgb"]!, Sha256Hex(alpha.Pixels));
        var jpeg = CoverDecoder.Decode(File.ReadAllBytes(Path.Combine(dir, "cover-64x48.jpg")));
        var pillow = File.ReadAllBytes(Path.Combine(dir, "cover-64x48.jpg.pillow.rgb"));
        var diff = jpeg.Pixels.Zip(pillow).Max(z => Math.Abs(z.First - z.Second));
        t.True($"JPEG cover opens like Pillow within a shade (max difference {diff})", jpeg is { Width: 64, Height: 48 } && diff <= 4);
        t.True("not an image: refused", ThrowsDecode(() => CoverDecoder.Decode("hello, not a picture"u8.ToArray())));
    }

    private static readonly IthmbFormat[] Classic = [IthmbFormats.F1055, IthmbFormats.F1060, IthmbFormats.F1061, IthmbFormats.F1068];

    /// <summary>
    /// Adding songs with covers and removing songs that have covers, against iOpenPod's writes of the same changes
    /// (Fixtures/ArtworkDB/covers.*, from make_artwork_fixtures.py): song list, ArtworkDB and the bytes added to each
    /// .ithmb file must all match exactly.
    /// </summary>
    public static void WriteTests(Check t)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB");
        var itunesDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "iTunesDB");
        var expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "covers.iopenpod.json")))!;
        var guid = Wheelhouse.IPod.ITunesDb.Hash58.ParseGuid("0123456789abcdef");
        var scenarios = new (string Name, bool Existing, string? Songs, (int W, int H, int Seed)?[] Covers, uint[] Remove)[]
        {
            ("covers.new-db-add-1", false, "songs-1.json", [(300, 300, 1)], []),
            ("covers.mm-add-3", true, "songs-3.json", [(400, 300, 2), (400, 300, 2), (37, 53, 3)], []),
            ("covers.mm-remove-1-5", true, null, [], [1, 5]),
        };
        foreach (var s in scenarios)
        {
            var itunes = Wheelhouse.IPod.ITunesDb.ITunesDbDocument.Load(File.ReadAllBytes(Path.Combine(itunesDir, "mm-style.itdb")));
            var art = s.Existing ? ArtworkDbDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "mm-style.ArtworkDB"))) : ArtworkDbDocument.CreateEmpty();
            var onIpod = s.Existing
                ? Directory.GetFiles(dir, "F*.ithmb").ToDictionary(f => Path.GetFileName(f), f => new FileInfo(f).Length)
                : new Dictionary<string, long>();
            if (s.Remove.Length > 0)
            {
                var owners = itunes.PersistentIds(s.Remove);
                itunes.RemoveTracks(s.Remove);
                art.ClearTrackLinks(owners.Values.ToHashSet());
            }
            var appender = new IthmbAppender(onIpod, art.ReferencedExtents());
            if (s.Songs is not null)
            {
                var added = itunes.AddTracks(IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(itunesDir, s.Songs))));
                var links = new List<CoverLink>();
                var covers = new Dictionary<string, RgbImage>();
                for (var i = 0; i < added.Count; i++)
                {
                    if (s.Covers[i] is not { } c) continue;
                    var key = $"seed-{c.Seed}";
                    covers[key] = Seeded(c.W, c.H, c.Seed);
                    links.Add(new CoverLink(added[i].PersistentId, key));
                }
                var map = art.AddCovers(links, covers, Classic, appender, itunes.MaxArtworkIdRef);
                foreach (var a in added.Where(a => map.ContainsKey(a.PersistentId))) itunes.SetArtwork(a.TrackId, map[a.PersistentId]);
            }
            t.True($"{s.Name}: song list matches iOpenPod", itunes.Write(guid).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, s.Name + ".itdb"))));
            var artBytes = art.Serialize();
            var expectedArt = File.ReadAllBytes(Path.Combine(dir, s.Name + ".ArtworkDB"));
            t.True($"{s.Name}: ArtworkDB matches iOpenPod", artBytes.AsSpan().SequenceEqual(expectedArt),
                FirstDifference(artBytes, expectedArt));
            var appends = appender.Appends.ToDictionary(a => a.FileName, a => $"[{a.PrefixLength},{a.Added.Length},\"{Sha256Hex(a.Added)}\"]");
            var want = expected[s.Name]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.ToJsonString());
            t.Equal($"{s.Name}: pictures added to the same files, places and bytes",
                string.Join(" ", want.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value)),
                string.Join(" ", appends.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value)));
        }

        // A file the database points into that's missing on the iPod is never reused; a full file moves on to _2.
        var damaged = new IthmbAppender(new Dictionary<string, long>(), new Dictionary<string, long> { ["F1055_1.ithmb"] = 32768 });
        t.Equal("missing picture file: its name stays reserved", "F1055_2.ithmb", damaged.Append(1055, new byte[32768]).FileName);
        var full = new IthmbAppender(new Dictionary<string, long> { ["F1055_1.ithmb"] = 65536 }, new Dictionary<string, long>(), maxFileBytes: 98304);
        var first = full.Append(1055, new byte[32768]);
        var second = full.Append(1055, new byte[32768]);
        t.True("picture file limit: fills _1, then starts _2", first == ("F1055_1.ithmb", 65536u) && second == ("F1055_2.ithmb", 0u));
        t.Equal("aligned offset: next whole picture slot", 65536L, IthmbAppender.Aligned(40000, 32768));
    }

    private static string? FirstDifference(byte[] a, byte[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++) if (a[i] != b[i]) return $"first difference at 0x{i:x} (lengths {a.Length} vs {b.Length})";
        return a.Length == b.Length ? null : $"lengths {a.Length} vs {b.Length}";
    }

    /// <summary>Seeded test picture (make_artwork_fixtures.py seeded()).</summary>
    public static RgbImage Seeded(int w, int h, int seed)
    {
        var px = new byte[w * h * 3];
        var i = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                px[i++] = (byte)((x * 7 + y * 3 + seed) & 255);
                px[i++] = (byte)((x * y + 11 + seed) & 255);
                px[i++] = (byte)(((x ^ y) * 5 + seed) & 255);
            }
        return new RgbImage(w, h, px);
    }

    private static (int, int) Size(string s)
    {
        var p = s.Split('x');
        return (int.Parse(p[0]), int.Parse(p[1]));
    }

    /// <summary>Made-up test picture (same formula as make_artwork_fixtures.py).</summary>
    public static RgbImage Pattern(int w, int h)
    {
        var px = new byte[w * h * 3];
        var i = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                px[i++] = (byte)((x * 7 + y * 3) & 255);
                px[i++] = (byte)((x * y + 11) & 255);
                px[i++] = (byte)(((x ^ y) * 5) & 255);
            }
        return new RgbImage(w, h, px);
    }

    private static bool ThrowsDecode(Action a)
    {
        try { a(); return false; }
        catch (CoverDecodeException) { return true; }
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (ArtworkDbFormatException) { return true; }
    }

    /// <summary>
    /// `-- --ipod-art &lt;iPod root or ArtworkDB file&gt; [export folder]`: summarise the covers, check the database
    /// rewrites byte-identically, decode every distinct picture, and optionally save a few as PNG. Read-only.
    /// </summary>
    public static int Dump(string path, string? exportDir)
    {
        var dbPath = Directory.Exists(path) ? Path.Combine(path, "iPod_Control", "Artwork", "ArtworkDB") : path;
        var artworkDir = Path.GetDirectoryName(Path.GetFullPath(dbPath))!;
        var bytes = File.ReadAllBytes(dbPath);
        var doc = ArtworkDbDocument.Parse(bytes);
        var images = doc.Images;
        Console.WriteLine($"{images.Count} cover entries, next id {doc.NextImageId}, formats: " +
                          string.Join(", ", doc.Formats.Select(f => $"F{f.FormatId} ({f.ImageSize} bytes)")));
        Console.WriteLine("rewrites byte-identically: " + bytes.AsSpan().SequenceEqual(doc.Serialize()));

        var pictures = images.SelectMany(i => i.Thumbnails).GroupBy(t => (t.FileName, t.Offset, t.FormatId)).Select(g => g.First()).ToList();
        Console.WriteLine($"{pictures.Count} distinct pictures; entries with 0×0 size: {images.Count(i => i.Thumbnails.Any(t => t.Width == 0))}");
        var failed = 0;
        foreach (var t in pictures)
        {
            try { Ithmb.Read(artworkDir, t); }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidDataException) { failed++; if (failed <= 3) Console.WriteLine($"  can't read {t.FileName}@{t.Offset}: {e.Message}"); }
        }
        Console.WriteLine($"decoded {pictures.Count - failed} of {pictures.Count} pictures");

        if (exportDir is not null)
        {
            Directory.CreateDirectory(exportDir);
            foreach (var t in pictures.Where(p => p.FormatId == 1060).Take(3).Concat(pictures.Where(p => p.FormatId != 1060).Take(4)))
                WritePng(Path.Combine(exportDir, $"F{t.FormatId}-{t.Offset}.png"), Ithmb.Read(artworkDir, t));
            Console.WriteLine($"saved samples to {exportDir}");
        }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Minimal PNG writer (8-bit RGB, no filtering) so decoded pictures can be looked at.</summary>
    public static void WritePng(string path, RgbImage image)
    {
        using var f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), image.Height);
        ihdr[8] = 8; ihdr[9] = 2;
        PngChunk(f, "IHDR", ihdr);
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            for (var y = 0; y < image.Height; y++)
            {
                z.WriteByte(0);
                z.Write(image.Pixels, y * image.Width * 3, image.Width * 3);
            }
        PngChunk(f, "IDAT", raw.ToArray());
        PngChunk(f, "IEND", []);
    }

    private static void PngChunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(head, data.Length);
        System.Text.Encoding.ASCII.GetBytes(type, head.AsSpan(4));
        s.Write(head);
        s.Write(data);
        var crc = Crc32(head.AsSpan(4), data);
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        s.Write(tail);
    }

    private static uint Crc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in a) c = Step(c, x);
        foreach (var x in b) c = Step(c, x);
        return ~c;
        static uint Step(uint c, byte x)
        {
            c ^= x;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }
    }

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
