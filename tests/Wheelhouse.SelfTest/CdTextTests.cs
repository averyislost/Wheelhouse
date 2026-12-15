using System.Text;
using Wheelhouse.Cd;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.SelfTest;

/// <summary>The names on the CD itself: reading the packs, and fitting them together with MusicBrainz's answer. The packs
/// are built here as a disc has them; no drive.</summary>
internal static class CdTextTests
{
    private static readonly Encoding Latin = Encoding.Latin1;

    /// <summary>The packs of one kind: the texts (album first) end to end, each ended by a zero (two for two-byte text).</summary>
    internal static List<byte[]> Packs(byte kind, int firstSequence, Encoding encoding, string[] texts, int block = 0, int firstTrack = 0, bool wide = false)
    {
        var width = wide ? 2 : 1;
        var stream = new List<(byte Value, int Track, int Position)>();   // position: characters of this text before it
        for (var i = 0; i < texts.Length; i++)
        {
            byte[] bytes = [.. encoding.GetBytes(texts[i]), .. new byte[width]];
            for (var k = 0; k < bytes.Length; k++) stream.Add((bytes[k], firstTrack + i, k / width));
        }
        var packs = new List<byte[]>();
        for (var at = 0; at < stream.Count; at += 12)
        {
            var pack = new byte[18];
            (pack[0], pack[1], pack[2]) = (kind, (byte)stream[at].Track, (byte)(firstSequence + packs.Count));
            pack[3] = (byte)((wide ? 0x80 : 0) | block << 4 | Math.Min(15, stream[at].Position));
            for (var k = 0; k < 12 && at + k < stream.Count; k++) pack[4 + k] = stream[at + k].Value;
            packs.Add(Sealed(pack));
        }
        return packs;
    }

    private static byte[] Sealed(byte[] pack)
    {
        var crc = CdText.Checksum(pack.AsSpan(0, 16));
        (pack[16], pack[17]) = ((byte)(crc >> 8), (byte)crc);
        return pack;
    }

    private static byte[] Sizes(byte characterSet, int sequence, int block = 0)
    {
        var pack = new byte[18];
        (pack[0], pack[2], pack[3], pack[4]) = (0x8F, (byte)sequence, (byte)(block << 4), characterSet);
        return Sealed(pack);
    }

    internal static byte[] Answer(params IEnumerable<byte[]>[] packs)
    {
        var all = packs.SelectMany(p => p).SelectMany(p => p).ToArray();
        var length = all.Length + 2;
        return [(byte)(length >> 8), (byte)length, 0, 0, .. all];
    }

    private static string Show(CdText? text) => text is null ? "none"
        : $"{text.Album}/{text.Artist}: " + string.Join(" | ", text.Tracks.OrderBy(x => x.Key).Select(x => $"{x.Key} {x.Value.Title}/{x.Value.Artist}"));

    public static void Run(Check t)
    {
        Console.WriteLine("CD-Text (the names on the CD itself):");
        Parsing(t);
        Choices(t);
    }

    private static void Parsing(Check t)
    {
        t.Equal("cd-text: the checksum (CRC-16 of \"123456789\" is 0x31C3, stored inverted)", (ushort)0xCE3C,CdText.Checksum("123456789"u8));
        string[] titles = ["A Long Album Title Over Packs", "One", "The Second Song, Rather Long", "Three"];
        string[] artists = ["The Band", "The Band", "The Band feat. Guest", "The Band"];
        const string expected = "A Long Album Title Over Packs/The Band: 1 One/The Band | 2 The Second Song, Rather Long/The Band feat. Guest | 3 Three/The Band";
        var names = Packs(0x80, 0, Latin, titles);
        var performers = Packs(0x81, names.Count, Latin, artists);
        var whole = Answer(names, performers, [Sizes(0, names.Count + performers.Count)]);
        t.Equal("cd-text: titles and artists that run over several packs", expected, Show(CdText.Parse(whole)));

        t.Equal("cd-text: without checksums (zeros), as some drives give them", expected,
            Show(CdText.Parse(Answer(names.Concat(performers).Select(p => (byte[])[.. p[..16], 0, 0])))));
        t.Equal("cd-text: packs in another order", expected, Show(CdText.Parse(Answer(performers, names.AsEnumerable().Reverse()))));
        t.Equal("cd-text: the same pack twice counts once", expected, Show(CdText.Parse(Answer(names.SelectMany(p => new[] { p, p }), performers))));
        t.Equal("cd-text: bytes after the stated length are ignored", expected, Show(CdText.Parse([.. whole, .. Packs(0x80, 0, Latin, ["Wrong"])[0]])));

        // Pack 1 holds the middle of the album's title; pack 3 the middle of song 2's.
        foreach (var (lost, left) in new[]
        {
            (0, "/: 1 One/ | 2 The Second Song, Rather Long/ | 3 Three/"),
            (1, "/: 1 One/ | 2 The Second Song, Rather Long/ | 3 Three/"),
            (3, "A Long Album Title Over Packs/: 1 One/ | 3 Three/"),
        })
        {
            t.Equal($"cd-text: pack {lost} missing loses only the text it cuts", left, Show(CdText.Parse(Answer(names.Where((_, i) => i != lost)))));
            t.Equal($"cd-text: pack {lost} damaged does the same", left,
                Show(CdText.Parse(Answer(names.Select((p, i) => i == lost ? (byte[])[.. p[..6], (byte)(p[6] ^ 1), .. p[7..]] : p)))));
        }

        t.Equal("cd-text: a tab means the same as the track before", "Album/Band: 1 X/Band | 2 X/Band",
            Show(CdText.Parse(Answer(Packs(0x80, 0, Latin, ["Album", "X", "\t"]), Packs(0x81, 2, Latin, ["Band", "\t", "\t"])))));
        t.Equal("cd-text: blank texts are left out", "Album/: 2 Two/", Show(CdText.Parse(Answer(Packs(0x80, 0, Latin, ["Album", " ", "Two"])))));
        t.Equal("cd-text: control characters don't get into names", "Al bum/: 1 One/", Show(CdText.Parse(Answer(Packs(0x80, 0, Latin, ["Al\nbum", "One"])))));

        var western = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        t.Equal("cd-text: accents and curly quotes", "Björk’s/: 1 Ævin/", Show(CdText.Parse(Answer(Packs(0x80, 0, western, ["Björk’s", "Ævin"]), [Sizes(0, 1)]))));
        var japanese = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
        t.Equal("cd-text: Japanese names (two bytes a character)", "音楽の時間と空間/: 1 朝/ | 2 夜の歌/",
            Show(CdText.Parse(Answer(Packs(0x80, 0, japanese, ["音楽の時間と空間", "朝", "夜の歌"], wide: true), [Sizes(0x80, 9)]))));
        t.Equal("cd-text: the first language that has names is used", "English/: 1 One/",
            Show(CdText.Parse(Answer(Packs(0x80, 0, Latin, ["English", "One"]), Packs(0x80, 0, Latin, ["Deutsch", "Eins"], block: 1)))));
        t.Equal("cd-text: … also when that is the second", "Deutsch/: 1 Eins/",
            Show(CdText.Parse(Answer([Sizes(0, 0)], Packs(0x80, 0, Latin, ["Deutsch", "Eins"], block: 1)))));

        t.Equal("cd-text: nothing there", "none none none none", string.Join(" ",
            new byte[][] { [], [0, 2, 0, 0], [0, 2], Answer([Sizes(0, 0)]) }.Select(b => Show(CdText.Parse(b)))));
        t.Equal("cd-text: an answer cut short keeps what is whole", "Album/: 1 One/", Show(CdText.Parse(Answer(Packs(0x80, 0, Latin, ["Album", "One", "Two is a longer one"])).AsSpan(0, 4 + 18 + 9))));
        // Anything at all: never an exception.
        var random = new Random(7);
        var thrown = 0;
        for (var i = 0; i < 3000; i++)
        {
            var junk = new byte[random.Next(0, 400)];
            random.NextBytes(junk);
            if (junk.Length > 2) (junk[0], junk[1]) = (1, 200);
            for (var p = 4; p + 18 <= junk.Length; p += 18)
            {
                (junk[p], junk[p + 16], junk[p + 17]) = ((byte)(0x80 + random.Next(2)), 0, 0);
                junk[p + 2] = (byte)(p / 18);
            }
            try { CdText.Parse(junk); }
            catch (Exception) { thrown++; }
        }
        t.Equal("cd-text: random bytes never throw", 0, thrown);
    }

    // ---- with MusicBrainz ----------------------------------------------------------------------------------------

    internal static CdText Text(string album, string artist, params (string Title, string Artist)[] songs) =>
        new(album, artist, songs.Select((s, i) => (s, i)).ToDictionary(x => x.i + 1, x => new CdTextTrack(x.s.Title, x.s.Artist)));

    private static void Choices(Check t)
    {
        // Three songs and a data track.
        var toc = new CdToc([new CdTrack(1, 0, true), new CdTrack(2, 1000, true), new CdTrack(3, 2000, true), new CdTrack(4, 20000, false)], 30000);
        static string Line(ReleaseChoice? c) => c is null ? "none" : $"{c.Album}/{c.AlbumArtist}/{c.Compilation}/{CdNames.IsComplete(c)}: {string.Join(" | ", c.Tracks.Select(x => x.Title + "-" + x.Artist))}";

        t.Equal("cd names: songs without an artist have the album's; a data track needs no name", "Al/Band/False/True: A-Band | B-Guest | C-Band",
            Line(CdNames.From(Text("Al", "Band", ("A", ""), ("B", "Guest"), ("C", "")), toc)));
        t.Equal("cd names: no album artist = the one all songs have", "Al/Band/False/True: A-Band | B-Band | C-Band",
            Line(CdNames.From(Text("Al", "", ("A", "Band"), ("B", "Band"), ("C", "Band")), toc)));
        t.Equal("cd names: … different ones = Various Artists, a compilation", "Al/Various Artists/True/True: A-X | B-Y | C-Z",
            Line(CdNames.From(Text("Al", "", ("A", "X"), ("B", "Y"), ("C", "Z")), toc)));
        t.Equal("cd names: … the CD may say so itself", "Al/Various/True/True: A-X | B-Y | C-Z",
            Line(CdNames.From(Text("Al", "Various", ("A", "X"), ("B", "Y"), ("C", "Z")), toc)));
        t.Equal("cd names: without any artist, or a title, they aren't complete", "Al//False/False: A- | B- | C- ; Al/Band/False/False: A-Band | -Band | C-Band",
            Line(CdNames.From(Text("Al", "", ("A", ""), ("B", ""), ("C", "")), toc)) + " ; " + Line(CdNames.From(Text("Al", "Band", ("A", ""), ("", ""), ("C", "")), toc)));
        t.Equal("cd names: nothing but artists = no names", "none none", Line(CdNames.From(Text("", "Band", ("", "Band")), toc)) + " " + Line(CdNames.From(null, toc)));

        var names = CdNames.From(Text("It's Been Awful", "Band", ("A", ""), ("B", ""), ("C", "")), toc)!;
        t.Equal("cd names: how they show in the list", "Names on the CD: It's Been Awful", names.Description);
        ReleaseChoice Other(string id, string album, string? disc = null) => CdPageTests.Release(id, album, 3, 2026) with { DiscId = disc };
        string? Matched(params ReleaseChoice[] releases) => CdNames.Match(names, releases)?.ReleaseId;
        t.Equal("cd names: the release with the same album name fits, however it is written", "b", Matched(Other("a", "Something Else", "disc"), Other("b", "It’s been AWFUL")));
        t.Equal("cd names: … an exact one before a longer one", "b", Matched(Other("a", "It's Been Awful (Deluxe)"), Other("b", "It's Been Awful")));
        t.Equal("cd names: … a longer one if that is all", "a", Matched(Other("a", "It's Been Awful (Deluxe)")));
        t.Equal("cd names: … another name only if MusicBrainz lists this very disc", "b", Matched(Other("a", "Wrong"), Other("b", "Other Spelling", "disc")));
        t.Equal("cd names: another album of the same length doesn't fit", null, Matched(Other("a", "Wrong"), Other("b", "")));

        var release = Other("id", "IT'S BEEN AWFUL") with { DiscNumber = 1, DiscCount = 2, ReleaseGroupId = "g" };
        release = release with { Tracks = release.Tracks.Select(x => x with { RecordingId = "r" + x.Number }).ToList() };
        var both = CdNames.WithDetails(names, release);
        t.True("cd names: with MusicBrainz's year, genre, disc and ids; the names stay the CD's",
            both is { ReleaseId: "id", Album: "It's Been Awful", AlbumArtist: "Band", Year: 2026, Genre: "Rock", DiscNumber: 1, DiscCount: 2, ReleaseGroupId: "g", FromCd: true }
            && both.Tracks.Select(x => $"{x.Title}{x.Artist}{x.RecordingId}").SequenceEqual(["ABandr1", "BBandr2", "CBandr3"]), Line(both));
    }
}
