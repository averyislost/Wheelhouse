using System.Globalization;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace Wheelhouse.Cd;

/// <summary>Where a song sits on its disc, as far as its checksum depends on it: its place among the audio tracks
/// (0-based), how many there are, and how many sectors all of them take together (<see cref="Ctdb.PlaceOf"/>).</summary>
public readonly record struct TrackPlace(int Index, int Count, int DiscSectors);

/// <summary>One entry of the CUETools Database for a disc: how many people's copies gave it, and a checksum per audio
/// track. A checksum of 0 means "nothing known" and never matches.</summary>
public sealed record CtdbEntry(int Confidence, IReadOnlyList<uint> TrackCrcs);

/// <summary>The CUETools Database's answer for one disc: every entry that has checksums per track.</summary>
public sealed record CtdbResponse(IReadOnlyList<CtdbEntry> Entries)
{
    /// <summary>Some entry has a checksum for this song (0-based among the audio tracks).</summary>
    public bool Knows(int trackIndex) => Entries.Any(e => trackIndex < e.TrackCrcs.Count && e.TrackCrcs[trackIndex] != 0);

    /// <summary>At least two copies agree on this song, so that one which differs is probably the damaged one.</summary>
    public bool IsSureOf(int trackIndex) => Entries.Where(e => trackIndex < e.TrackCrcs.Count && e.TrackCrcs[trackIndex] != 0)
        .GroupBy(e => e.TrackCrcs[trackIndex]).Any(g => g.Sum(e => e.Confidence) >= 2);
}

/// <summary>
/// The CUETools Database (CTDB, http://db.cuetools.net): its per-track checksums, its answers, and matching. The rules
/// follow CUETools' published source (https://github.com/gchudov/cuetools.net); the C# here and
/// tests/tools/make_cd_fixtures.py were written separately and must agree. Tried on a real 15-song album on Dec 22 2026:
/// every song matched, the first and the last too.
/// <para>A track's checksum is the ordinary CRC-32 of its samples. The disc's first <see cref="SkipFirst"/> samples and its
/// last <see cref="SkipLast"/> are left out, because drives can't all read them.</para>
/// <para><b>Shifted pressings.</b> The same album is often pressed with its audio some samples earlier or later. CTDB counts such
/// copies in one entry, so a perfect copy may match only when it is shifted (<see cref="OffsetFinder"/>).</para>
/// </summary>
public static class Ctdb
{
    /// <summary>Samples left out at the start of the disc's audio: 10 sectors.</summary>
    public const int SkipFirst = 10 * CdAudio.SamplesPerSector;

    /// <summary>Samples left out at the end of the disc's audio: 10 sectors, and what is over when the whole audio is
    /// divided into blocks of 10 sectors.</summary>
    public static int SkipLast(int discSectors) => (10 + discSectors % 10) * CdAudio.SamplesPerSector;

    /// <summary>The place of the audio track with this index (0-based among the audio tracks).</summary>
    public static TrackPlace PlaceOf(CdToc toc, int trackIndex)
    {
        if (toc.FirstAudio is not { } first || toc.LastAudio is not { } last) throw new ArgumentException("The disc has no audio tracks.", nameof(toc));
        return new TrackPlace(trackIndex, toc.AudioTracks.Count, last.StartLba + toc.LengthSectors(last.Number) - first.StartLba);
    }

    /// <summary>The samples that count for a track of <paramref name="sampleCount"/> samples, 1-based, both included.
    /// Empty (From &gt; To) when the track is too short.</summary>
    public static (int From, int To) CountedRange(int sampleCount, TrackPlace place) =>
        (place.Index == 0 ? SkipFirst + 1 : 1, place.Index == place.Count - 1 ? sampleCount - SkipLast(place.DiscSectors) : sampleCount);

    /// <summary>The checksum of one track's PCM (16-bit stereo, little-endian); 0 when none of its samples count.</summary>
    public static uint Crc(ReadOnlySpan<byte> samples, TrackPlace place)
    {
        if (samples.Length % CdAudio.BytesPerSample != 0) throw new ArgumentException("Not whole samples.", nameof(samples));
        var x = AsSamples(samples);
        var (from, to) = CountedRange(x.Length, place);
        return from > to ? 0 : ~Crc32Words.Run(uint.MaxValue, x[(from - 1)..to]);
    }

    /// <summary>
    /// Reads CTDB's XML answer. Entries without checksums per track (old ones), or for a disc whose songs aren't laid out like
    /// <paramref name="toc"/>'s, are left out. Anything that isn't such an answer is refused with <see cref="FormatException"/>.
    /// </summary>
    public static CtdbResponse Parse(ReadOnlySpan<byte> xml, CdToc toc)
    {
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml.ToArray()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            root = XElement.Load(reader);
        }
        catch (XmlException e) { throw new FormatException("The CUETools Database's answer can't be read.", e); }
        if (root.Name.LocalName != "ctdb") throw new FormatException("That isn't an answer from the CUETools Database.");

        var songs = AudioLayout(DiscIds.CtdbToc(toc));
        var entries = new List<CtdbEntry>();
        foreach (var e in root.Elements().Where(e => e.Name.LocalName == "entry"))
        {
            if (e.Attribute("trackcrcs")?.Value is not { } text || e.Attribute("toc")?.Value is not { } layout) continue;
            if (AudioLayout(layout) is not { } theirs || !theirs.SequenceEqual(songs!)) continue;
            if (!int.TryParse(e.Attribute("confidence")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var confidence) || confidence < 1) continue;
            var crcs = new List<uint>();
            foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!uint.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var crc)) break;
                crcs.Add(crc);
            }
            if (crcs.Count == toc.AudioTracks.Count) entries.Add(new CtdbEntry(confidence, crcs));
        }
        return new CtdbResponse(entries);
    }

    /// <summary>Where the audio tracks start, from the first one on. (Their end isn't compared: it follows from the
    /// disc CTDB was asked about.) Null when the text isn't a table of contents.</summary>
    private static List<int>? AudioLayout(string toc)
    {
        var starts = new List<int>();
        var parts = toc.Split(':');
        foreach (var part in parts.Take(parts.Length - 1))
        {
            if (!int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var start)) return null;
            if (!part.StartsWith('-')) starts.Add(start);
        }
        return starts.Select(s => s - starts[0]).ToList();
    }

    /// <summary>How many copies have this checksum for the song with this index: all entries that agree on it together
    /// (they may differ in another song). Null when none does.</summary>
    public static int? Match(uint crc, CtdbResponse response, int trackIndex)
    {
        if (crc == 0 || trackIndex < 0) return null;
        var copies = response.Entries.Where(e => trackIndex < e.TrackCrcs.Count && e.TrackCrcs[trackIndex] == crc).Sum(e => e.Confidence);
        return copies > 0 ? copies : null;
    }

    /// <summary>The samples of a span as unsigned 32-bit numbers (CD PCM is little-endian, as is every Windows PC).</summary>
    internal static ReadOnlySpan<uint> AsSamples(ReadOnlySpan<byte> bytes) =>
        BitConverter.IsLittleEndian ? MemoryMarshal.Cast<byte, uint>(bytes) : throw new PlatformNotSupportedException("Big-endian CPU.");
}

/// <summary>
/// CRC-32 (the one of ZIP and PNG) over whole samples, and over a window that moves along one sample at a time. A CRC
/// without its usual start value and final inversion is linear (over XOR): the sample that leaves the window can be taken
/// out again by XORing what it had become by then, so each step costs the same however long the window is.
/// </summary>
internal static class Crc32Words
{
    private static readonly uint[] Table = MakeTable();   // 4 × 256: a byte followed by 0, 1, 2 or 3 zero bytes

    private static uint[] MakeTable()
    {
        var t = new uint[4 * 256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var bit = 0; bit < 8; bit++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1;
            t[i] = c;
        }
        for (var i = 256; i < t.Length; i++) t[i] = t[i - 256] >> 8 ^ t[t[i - 256] & 0xFF];
        return t;
    }

    /// <summary>The CRC register after one more sample.</summary>
    public static uint Step(uint register, uint sample)
    {
        var x = register ^ sample;
        var t = Table;
        return t[768 + (x & 0xFF)] ^ t[512 + (x >> 8 & 0xFF)] ^ t[256 + (x >> 16 & 0xFF)] ^ t[x >> 24];
    }

    public static uint Run(uint register, ReadOnlySpan<uint> samples)
    {
        foreach (var s in samples) register = Step(register, s);
        return register;
    }

    /// <summary>A window of a fixed number of samples.</summary>
    public sealed class Window
    {
        private readonly uint[] _leaving = new uint[4 * 256];   // what a sample has become when it leaves, per byte of it
        private readonly uint _start;                           // what the usual start value has become at the window's end
        private uint _register;

        public Window(ReadOnlySpan<uint> samples)
        {
            var toEnd = ZeroSamples(samples.Length);
            _start = Apply(toEnd, uint.MaxValue);
            for (var place = 0; place < 4; place++)
                for (uint b = 0; b < 256; b++)
                    _leaving[place * 256 + b] = Step(Apply(toEnd, b << 8 * place), 0);
            _register = Run(0, samples);
        }

        public uint Crc => ~(_register ^ _start);

        public void Move(uint leaving, uint entering)
        {
            var t = _leaving;
            _register = Step(_register, entering) ^ t[leaving & 0xFF] ^ t[256 + (leaving >> 8 & 0xFF)] ^ t[512 + (leaving >> 16 & 0xFF)] ^ t[768 + (leaving >> 24)];
        }

        /// <summary>What <paramref name="count"/> samples of zeros do to the register, as the image of each of its bits.</summary>
        private static uint[] ZeroSamples(int count)
        {
            var result = Enumerable.Range(0, 32).Select(b => 1u << b).ToArray();
            var power = result.Select(bit => Step(bit, 0)).ToArray();
            for (; count > 0; count >>= 1)
            {
                if ((count & 1) != 0) result = result.Select(x => Apply(power, x)).ToArray();
                power = power.Select(x => Apply(power, x)).ToArray();
            }
            return result;
        }

        private static uint Apply(uint[] images, uint x)
        {
            uint y = 0;
            for (var b = 0; x != 0; b++, x >>= 1) if ((x & 1) != 0) y ^= images[b];
            return y;
        }
    }
}
