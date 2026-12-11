using System.Buffers.Binary;
using System.Text;

namespace Wheelhouse.Core.Tags;

/// <summary>
/// The true bit depth and sample rate of an ALAC .m4a, from the 'alac' settings block inside its sample entry
/// (ALACSpecificConfig: frameLength u32, compatibleVersion u8, bitDepth u8, pb/mb/kb u8×3, numChannels u8, maxRun u16,
/// maxFrameBytes u32, avgBitRate u32, sampleRate u32; big-endian). TagLib# 2.3 reports no bit depth for ALAC and takes
/// the rate from the sample entry's 16-bit field, where 96 kHz doesn't fit (and its copy of this block is misaligned),
/// so the boxes are walked here: moov → trak → mdia → minf → stbl → stsd → 'alac' entry → 'alac' box. Read-only.
/// </summary>
public static class AlacConfig
{
    private const long MaxMoovBytes = 64L * 1024 * 1024;

    /// <summary>(bits, sample rate), or (0, 0) when the file has no readable ALAC settings block.</summary>
    public static (int Bits, int SampleRate) Read(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var moov = FindTopLevel(fs, "moov");
            return moov is null ? (0, 0) : Parse(moov);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or IndexOutOfRangeException or OverflowException or NotSupportedException)
        {
            return (0, 0);
        }
    }

    /// <summary>The settings from a moov box's contents (without its 8-byte header).</summary>
    public static (int Bits, int SampleRate) Parse(ReadOnlySpan<byte> moov)
    {
        foreach (var trak in Boxes(moov, "trak"))
        foreach (var mdia in Boxes(moov[trak.Start..trak.End], "mdia"))
        {
            var m = moov[trak.Start..trak.End][mdia.Start..mdia.End];
            foreach (var minf in Boxes(m, "minf"))
            foreach (var stbl in Boxes(m[minf.Start..minf.End], "stbl"))
            {
                var s = m[minf.Start..minf.End][stbl.Start..stbl.End];
                foreach (var stsd in Boxes(s, "stsd"))
                {
                    var d = s[stsd.Start..stsd.End];
                    if (d.Length < 8) continue;
                    var found = FromStsd(d[8..]); // after version/flags and the entry count
                    if (found.Bits > 0 || found.SampleRate > 0) return found;
                }
            }
        }
        return (0, 0);
    }

    private static (int Bits, int SampleRate) FromStsd(ReadOnlySpan<byte> entries)
    {
        foreach (var entry in Boxes(entries, "alac"))
        {
            var e = entries[entry.Start..entry.End];
            // Sound sample entry: 6 reserved + data ref index (2), then version (2); v0 = 28 bytes, v1 = 44, v2 = 64.
            if (e.Length < 28) continue;
            var version = BinaryPrimitives.ReadUInt16BigEndian(e[8..]);
            var skip = version switch { 1 => 44, 2 => 64, _ => 28 };
            if (e.Length < skip) continue;
            foreach (var cfg in Boxes(e[skip..], "alac"))
            {
                var c = e[skip..][cfg.Start..cfg.End];
                if (c.Length < 4 + 24) continue;
                var block = c[4..]; // after version/flags
                int bits = block[5];
                var rate = (long)BinaryPrimitives.ReadUInt32BigEndian(block[20..]);
                return (bits is 16 or 20 or 24 or 32 ? bits : 0, rate is > 0 and <= 384_000 ? (int)rate : 0);
            }
        }
        return (0, 0);
    }

    /// <summary>The contents (start/end within <paramref name="data"/>) of each child box of the given type.</summary>
    internal static List<(int Start, int End)> Boxes(ReadOnlySpan<byte> data, string type)
    {
        var found = new List<(int, int)>();
        var pos = 0;
        while (pos + 8 <= data.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            var name = Encoding.ASCII.GetString(data.Slice(pos + 4, 4));
            var header = 8;
            if (size == 1)
            {
                if (pos + 16 > data.Length) break;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(pos + 8)..]);
                header = 16;
            }
            else if (size == 0) break; // "to the end" is only meaningful at the top level: malformed here
            if (size < header || size > data.Length - pos) break;
            if (name == type) found.Add((pos + header, (int)(pos + size)));
            pos += (int)size;
        }
        return found;
    }

    /// <summary>Reads the contents of the first top-level box of this type, skipping others (e.g. mdat) by seeking.</summary>
    internal static byte[]? FindTopLevel(FileStream fs, string type)
    {
        var head = new byte[16];
        long pos = 0;
        while (pos + 8 <= fs.Length)
        {
            fs.Position = pos;
            if (fs.ReadAtLeast(head.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var name = Encoding.ASCII.GetString(head, 4, 4);
            var header = 8;
            if (size == 1)
            {
                if (fs.ReadAtLeast(head.AsSpan(8, 8), 8, throwOnEndOfStream: false) < 8) return null;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(8));
                header = 16;
            }
            else if (size == 0) size = fs.Length - pos;
            if (size < header || size > fs.Length - pos) return null;
            if (name == type)
            {
                var length = size - header;
                if (length > MaxMoovBytes) return null;
                var buffer = new byte[length];
                fs.Position = pos + header;
                return fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length ? buffer : null;
            }
            pos += size;
        }
        return null;
    }
}
