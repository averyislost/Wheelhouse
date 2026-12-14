using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Wheelhouse.Cd;

/// <summary>A track's two AccurateRip checksums.</summary>
public readonly record struct ArCrc(uint V1, uint V2);

/// <summary>A track that AccurateRip knows: the best confidence found, and whether it was the v2 checksum.</summary>
public readonly record struct ArMatch(int Confidence, bool IsV2);

/// <summary>One track of one pressing in a dBAR file. The CRC may be a v1 or a v2 checksum (AccurateRip keeps them
/// as separate entries). The frame-450 CRC is read but not used.</summary>
public sealed record DbarTrack(int Confidence, uint Crc, uint Frame450Crc);

/// <summary>One pressing (one set of results) in a dBAR file.</summary>
public sealed record DbarPressing(uint Id1, uint Id2, uint Cddb, IReadOnlyList<DbarTrack> Tracks);

/// <summary>AccurateRip's answer for one disc: every pressing it knows.</summary>
public sealed record DbarResponse(IReadOnlyList<DbarPressing> Pressings);

/// <summary>
/// AccurateRip checksums, dBAR parsing and matching. The checksums follow the public description of the algorithm as
/// implemented by well-known open-source rippers (whipper's accuraterip-checksum, CUETools); the C# here and
/// tests/tools/make_cd_fixtures.py were written separately and must agree.
/// </summary>
public static class AccurateRip
{
    /// <summary>Samples skipped at the start of a disc's first audio track: 5 sectors less one sample.</summary>
    public const int SkipFirst = 5 * CdAudio.SamplesPerSector - 1;
    /// <summary>Samples skipped at the end of a disc's last audio track: 5 sectors.</summary>
    public const int SkipLast = 5 * CdAudio.SamplesPerSector;

    /// <summary>The 1-based sample positions (multipliers) that count for a track of <paramref name="sampleCount"/>
    /// samples at <paramref name="trackIndex"/> (0-based) among <paramref name="trackCount"/> audio tracks.
    /// Empty (From &gt; To) when the track is too short.</summary>
    public static (int From, int To) CountedRange(int sampleCount, int trackIndex, int trackCount) =>
        (trackIndex == 0 ? SkipFirst + 1 : 1, trackIndex == trackCount - 1 ? sampleCount - SkipLast : sampleCount);

    /// <summary>
    /// The v1 and v2 checksums of one track. <paramref name="samples"/> is the track's PCM (16-bit stereo, little-endian;
    /// one sample = 4 bytes read as an unsigned 32-bit number). With position multiplier m = 1, 2, …:
    /// v1 = Σ sample × m (mod 2^32); v2 = Σ (low 32 bits + high 32 bits of the 64-bit sample × m) (mod 2^32).
    /// The first audio track skips its first <see cref="SkipFirst"/> samples and the last skips its last
    /// <see cref="SkipLast"/>.
    /// </summary>
    public static ArCrc Crc(ReadOnlySpan<byte> samples, int trackIndex, int trackCount)
    {
        if (samples.Length % CdAudio.BytesPerSample != 0) throw new ArgumentException("Not whole samples.", nameof(samples));
        var x = AsSamples(samples);
        var (from, to) = CountedRange(x.Length, trackIndex, trackCount);
        uint v1 = 0, v2 = 0;
        unchecked
        {
            for (var m = from; m <= to; m++)
            {
                var product = (ulong)x[m - 1] * (uint)m;
                v1 += (uint)product;
                v2 += (uint)product + (uint)(product >> 32);
            }
        }
        return new ArCrc(v1, v2);
    }

    /// <summary>
    /// Reads a dBAR file: pressings one after another, each a 13-byte header (track count byte, disc id1, disc id2,
    /// CDDB id; little-endian) and then per track 9 bytes (confidence byte, CRC, frame-450 CRC). Empty = no pressings.
    /// A file cut off part-way is refused with <see cref="FormatException"/>.
    /// </summary>
    public static DbarResponse ParseDbar(ReadOnlySpan<byte> bytes)
    {
        var pressings = new List<DbarPressing>();
        var at = 0;
        while (at < bytes.Length)
        {
            if (bytes.Length - at < 13) throw new FormatException("The AccurateRip answer is cut off (pressing header).");
            int tracks = bytes[at];
            var id1 = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 1)..]);
            var id2 = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 5)..]);
            var cddb = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 9)..]);
            at += 13;
            if (tracks == 0) throw new FormatException($"The AccurateRip answer has a pressing with no tracks (pressing {pressings.Count + 1}).");
            if (bytes.Length - at < tracks * 9) throw new FormatException("The AccurateRip answer is cut off (tracks).");
            var list = new DbarTrack[tracks];
            for (var i = 0; i < tracks; i++, at += 9)
                list[i] = new DbarTrack(bytes[at],
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 1)..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 5)..]));
            pressings.Add(new DbarPressing(id1, id2, cddb, list));
        }
        return new DbarResponse(pressings);
    }

    /// <summary>The best confidence for track <paramref name="trackIndex"/> (0-based among audio tracks) whose
    /// checksum matches v1 or v2 in any pressing; null when none does. A 0 CRC entry never matches.</summary>
    public static ArMatch? Match(ArCrc crc, DbarResponse dbar, int trackIndex)
    {
        ArMatch? best = null;
        foreach (var p in dbar.Pressings)
        {
            if (trackIndex < 0 || trackIndex >= p.Tracks.Count) continue;
            var entry = p.Tracks[trackIndex];
            if (entry.Crc == 0) continue;
            var isV1 = entry.Crc == crc.V1;
            var isV2 = entry.Crc == crc.V2;
            if (!isV1 && !isV2) continue;
            if (best is null || entry.Confidence > best.Value.Confidence)
                best = new ArMatch(entry.Confidence, !isV1);
        }
        return best;
    }

    /// <summary>The samples of a span as unsigned 32-bit numbers (CD PCM is little-endian, as is every Windows PC).</summary>
    internal static ReadOnlySpan<uint> AsSamples(ReadOnlySpan<byte> bytes) =>
        BitConverter.IsLittleEndian ? MemoryMarshal.Cast<byte, uint>(bytes) : throw new PlatformNotSupportedException("Big-endian CPU.");
}
