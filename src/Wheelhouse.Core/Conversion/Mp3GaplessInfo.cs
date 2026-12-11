using System.Buffers.Binary;

namespace Wheelhouse.Core.Conversion;

/// <summary>
/// Gapless values of an MP3 from its first frame's Xing/Info header and LAME tag, read-only. The Xing header gives the
/// number of audio frames; the LAME tag (9-byte encoder name, then 12 more bytes) gives the encoder delay (12 bits) and
/// padding (12 bits) at +21..+23. SampleCount = frames × samples per frame − delay − padding, Pregap = delay + 529
/// (the decoder's own delay), Postgap = padding − 529 (at least 0). No Xing frame first, no frame count, no LAME tag or
/// anything malformed gives all 0. (iOpenPod writes 0 for every converted song; these values are Wheelhouse's own,
/// rules from the format-conversion plan.)
/// </summary>
public static class Mp3GaplessInfo
{
    /// <summary>The MP3 decoder's own delay in samples (added to the encoder delay, taken off the padding).</summary>
    public const int DecoderDelay = 529;

    /// <summary>How far past the ID3v2 tag(s) the first frame is looked for.</summary>
    private const int ScanBytes = 64 * 1024;

    private static readonly int[] Mpeg1Kbps = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Kbps = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] Mpeg1Rates = [44100, 48000, 32000];

    public static GaplessValues Read(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Skip the ID3v2 tag(s) by seeking: a cover inside can be megabytes.
            var head = new byte[10];
            long pos = 0;
            while (true)
            {
                fs.Position = pos;
                if (fs.ReadAtLeast(head, 10, throwOnEndOfStream: false) < 10) return GaplessValues.None;
                var tag = Id3v2Length(head);
                if (tag < 0) return GaplessValues.None;
                if (tag == 0) break;
                pos += tag;
                if (pos >= fs.Length) return GaplessValues.None;
            }
            var buffer = new byte[(int)Math.Min(ScanBytes, fs.Length - pos)];
            fs.Position = pos;
            var read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return ParseFrames(buffer.AsSpan(0, read));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or IndexOutOfRangeException or OverflowException or NotSupportedException)
        {
            return GaplessValues.None;
        }
    }

    /// <summary>The values from the start of an MP3 file (ID3v2 tags, if any, are skipped).</summary>
    public static GaplessValues Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            long pos = 0;
            while (true)
            {
                if (pos + 10 > data.Length) return GaplessValues.None;
                var tag = Id3v2Length(data.Slice((int)pos, 10));
                if (tag < 0) return GaplessValues.None;
                if (tag == 0) break;
                pos += tag;
            }
            var rest = data[(int)pos..];
            return ParseFrames(rest.Length > ScanBytes ? rest[..ScanBytes] : rest);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return GaplessValues.None;
        }
    }

    /// <summary>Whole length of the ID3v2 tag starting here (header, body, footer); 0 when none, −1 when malformed.</summary>
    private static long Id3v2Length(ReadOnlySpan<byte> h)
    {
        if (h[0] != 'I' || h[1] != 'D' || h[2] != '3') return 0;
        if (h[6] >= 0x80 || h[7] >= 0x80 || h[8] >= 0x80 || h[9] >= 0x80) return -1;
        long size = (h[6] << 21) | (h[7] << 14) | (h[8] << 7) | h[9];
        return 10 + size + ((h[5] & 0x10) != 0 ? 10 : 0);
    }

    /// <summary>The first frame must be the Xing/Info frame with a frame count and a LAME tag.</summary>
    private static GaplessValues ParseFrames(ReadOnlySpan<byte> data)
    {
        for (var pos = 0; pos + 4 <= data.Length; pos++)
        {
            if (data[pos] != 0xFF || (data[pos + 1] & 0xE0) != 0xE0) continue;
            var frame = Header(data.Slice(pos, 4));
            if (frame is not { } f) continue;
            var end = (int)Math.Min(data.Length, (long)pos + f.Length);
            return FromXingFrame(data[pos..end], f);
        }
        return GaplessValues.None;
    }

    private readonly record struct FrameHeader(int Length, int SamplesPerFrame, int XingOffset);

    /// <summary>An MPEG audio Layer III frame header, or null when these 4 bytes aren't one.</summary>
    private static FrameHeader? Header(ReadOnlySpan<byte> h)
    {
        var version = (h[1] >> 3) & 3; // 3 = MPEG-1, 2 = MPEG-2, 0 = MPEG-2.5, 1 = reserved
        var layer = (h[1] >> 1) & 3;   // 1 = Layer III
        var bitrateIndex = h[2] >> 4;
        var rateIndex = (h[2] >> 2) & 3;
        if (version == 1 || layer != 1 || bitrateIndex is 0 or 15 || rateIndex == 3) return null;
        var mpeg1 = version == 3;
        var rate = Mpeg1Rates[rateIndex] >> (mpeg1 ? 0 : version == 2 ? 1 : 2);
        var kbps = (mpeg1 ? Mpeg1Kbps : Mpeg2Kbps)[bitrateIndex];
        var padding = (h[2] >> 1) & 1;
        var length = (mpeg1 ? 144_000 : 72_000) * kbps / rate + padding;
        var mono = (h[3] >> 6) == 3;
        var sideInfo = mpeg1 ? (mono ? 17 : 32) : (mono ? 9 : 17);
        return new FrameHeader(length, mpeg1 ? 1152 : 576, 4 + sideInfo);
    }

    private static GaplessValues FromXingFrame(ReadOnlySpan<byte> frame, FrameHeader f)
    {
        var x = f.XingOffset;
        if (frame.Length < x + 8) return GaplessValues.None;
        var id = frame.Slice(x, 4);
        if (!id.SequenceEqual("Xing"u8) && !id.SequenceEqual("Info"u8)) return GaplessValues.None;
        var flags = BinaryPrimitives.ReadUInt32BigEndian(frame[(x + 4)..]);
        if ((flags & 1) == 0) return GaplessValues.None; // no frame count
        var p = x + 8;
        var frames = (ulong)BinaryPrimitives.ReadUInt32BigEndian(frame[p..]);
        p += 4;
        if ((flags & 2) != 0) p += 4;   // byte count
        if ((flags & 4) != 0) p += 100; // seek table
        if ((flags & 8) != 0) p += 4;   // quality
        if (frame.Length < p + 24) return GaplessValues.None;
        var lame = frame[p..];
        for (var i = 0; i < 4; i++)
            if (!char.IsAsciiLetterOrDigit((char)lame[i])) return GaplessValues.None; // e.g. "LAME", "Lavc": no tag otherwise
        var delay = (lame[21] << 4) | (lame[22] >> 4);
        var padding = ((lame[22] & 0x0F) << 8) | lame[23];
        var total = frames * (ulong)f.SamplesPerFrame;
        if (total <= (ulong)(delay + padding)) return GaplessValues.None;
        return new GaplessValues((uint)(delay + DecoderDelay), total - (ulong)delay - (ulong)padding,
            (uint)Math.Max(0, padding - DecoderDelay));
    }
}
