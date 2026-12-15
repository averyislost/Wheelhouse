using System.Buffers.Binary;
using System.Text;

namespace Wheelhouse.Cd;

/// <summary>One song's names in the CD-Text ("" = not given).</summary>
public sealed record CdTextTrack(string Title, string Artist);

/// <summary>
/// CD-Text: the names some CDs carry themselves, in the disc's lead-in. No network is involved. It has no cover and, in
/// practice, no year. <see cref="Parse"/> is pure, so it is checked without a drive.
/// <para>The answer to READ TOC/PMA/ATIP format 5 is a 4-byte header and packs of 18 bytes: the kind (0x80 titles, 0x81
/// artists, 0x8F sizes…), the track its text starts in (0 = the album), a running number, a byte with the block (language)
/// and how many characters of that text came in earlier packs, 12 bytes of text and a checksum. The texts of one kind run
/// on from pack to pack, each ended by a zero.</para>
/// </summary>
/// <param name="Tracks">By CD track number; only tracks with a title or an artist.</param>
public sealed record CdText(string Album, string Artist, IReadOnlyDictionary<int, CdTextTrack> Tracks)
{
    internal const int HeaderBytes = 4, PackBytes = 18, TextBytes = 12;
    /// <summary>The most there can be: 8 blocks of 256 packs.</summary>
    internal const int MaxBytes = HeaderBytes + 8 * 256 * PackBytes;
    private const byte Titles = 0x80, Artists = 0x81, Sizes = 0x8F;

    public CdTextTrack? Track(int number) => Tracks.GetValueOrDefault(number);

    /// <summary>The names in a drive's answer, or null when it holds none that can be used. Damaged packs are left out
    /// (with the texts they cut), never guessed.</summary>
    public static CdText? Parse(ReadOnlySpan<byte> answer)
    {
        if (answer.Length < HeaderBytes) return null;
        var end = Math.Min(answer.Length, BinaryPrimitives.ReadUInt16BigEndian(answer) + 2);
        var packs = new List<byte[]>();
        for (var at = HeaderBytes; at + PackBytes <= end; at += PackBytes)
        {
            var pack = answer.Slice(at, PackBytes);
            if (IsWhole(pack)) packs.Add(pack.ToArray());
        }
        // Each block is the same information in another language: the first that has names.
        for (var block = 0; block < 8; block++)
            if (ParseBlock(packs.Where(p => (p[3] >> 4 & 7) == block).ToList()) is { } text) return text;
        return null;
    }

    private static CdText? ParseBlock(List<byte[]> packs)
    {
        if (packs.Count == 0) return null;
        // The first "sizes" pack begins with the character set.
        var encoding = EncodingFor(packs.FirstOrDefault(p => p[0] == Sizes && p[1] == 0)?[4] ?? 0);
        var titles = Texts(packs, Titles, encoding);
        var artists = Texts(packs, Artists, encoding);
        if (titles.Count == 0 && artists.Count == 0) return null;
        var tracks = titles.Keys.Union(artists.Keys).Where(n => n > 0)
            .ToDictionary(n => n, n => new CdTextTrack(titles.GetValueOrDefault(n, ""), artists.GetValueOrDefault(n, "")));
        return new CdText(titles.GetValueOrDefault(0, ""), artists.GetValueOrDefault(0, ""), tracks);
    }

    /// <summary>The texts of one kind by track (0 = the album); blank ones are left out.</summary>
    private static Dictionary<int, string> Texts(List<byte[]> packs, byte kind, Encoding encoding)
    {
        var texts = new Dictionary<int, string>();
        var text = new List<byte>();
        var track = 0;
        var cut = false;   // the text now being read lost its beginning
        int? last = null;
        var before = "";
        foreach (var pack in packs.Where(p => p[0] == kind).OrderBy(p => p[2]))
        {
            if (last == pack[2]) continue;   // the same pack twice
            if (last is null || pack[2] != last + 1)
            {
                // The start, or packs are missing: the pack itself says which track it is in, and whether in the middle.
                text.Clear();
                track = pack[1] & 0x7F;
                cut = (pack[3] & 0x0F) != 0;
                before = "";
            }
            last = pack[2];
            var width = (pack[3] & 0x80) != 0 ? 2 : 1;   // two-byte characters end with two zeros
            for (var i = 4; i + width <= 4 + TextBytes; i += width)
            {
                if (pack[i] != 0 || width == 2 && pack[i + 1] != 0)
                {
                    text.Add(pack[i]);
                    if (width == 2) text.Add(pack[i + 1]);
                    continue;
                }
                var found = cut ? "" : Clean(encoding.GetString([.. text]), before, width);
                if (found.Length > 0) texts.TryAdd(track, found);
                (before, cut) = (found, false);
                text.Clear();
                track++;
            }
        }
        return texts;
    }

    /// <summary>A tab (two for two-byte characters) alone means "the same as the track before".</summary>
    private static string Clean(string text, string before, int width)
    {
        if (text == new string('\t', width)) return before;
        var b = new StringBuilder(text.Length);
        foreach (var c in text) b.Append(char.IsControl(c) ? ' ' : c);
        return b.ToString().Trim();
    }

    /// <summary>The checksum (CRC-16, stored inverted) fits. Some drives hand the packs out with zeros instead of it.</summary>
    private static bool IsWhole(ReadOnlySpan<byte> pack)
    {
        var stored = BinaryPrimitives.ReadUInt16BigEndian(pack[16..]);
        return stored == 0 || stored == Checksum(pack[..16]);
    }

    internal static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0;
        foreach (var b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (var bit = 0; bit < 8; bit++) crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1);
        }
        return (ushort)~crc;
    }

    /// <summary>The standard says ISO 8859-1; many discs use Windows-1252 (the same plus curly quotes and dashes).</summary>
    private static Encoding EncodingFor(byte characterSet) => CodePagesEncodingProvider.Instance.GetEncoding(characterSet switch
    {
        0x80 => 932,   // Japanese
        0x81 => 949,   // Korean
        0x82 => 936,   // Chinese
        _ => 1252,
    })!;
}
