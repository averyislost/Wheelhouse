using System.Buffers.Binary;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.Core.Conversion;

/// <summary>
/// Gapless values of an .m4a (AAC or ALAC) from its boxes, read-only. In the first sound track
/// (moov → trak with mdia/hdlr 'soun'): mdia/mdhd gives the media timescale, edts/elst's first non-empty entry gives
/// the real length (segment duration, in the movie timescale from moov/mvhd) and the encoder's delay (media time),
/// and mdia/minf/stbl/stts gives the total decoded length. SampleCount = segment duration (scaled to the media
/// timescale; without an edit list, the stts total), Pregap = media time (AAC priming, 0 for ALAC),
/// Postgap = stts total − Pregap − SampleCount (at least 0). Anything missing or malformed gives all 0.
/// (iOpenPod writes 0 for every converted song; these values are Wheelhouse's own, rules from the format-conversion plan.)
/// </summary>
public static class Mp4AudioInfo
{
    public static GaplessValues Read(string path) => ReadDetailed(path).Values;

    /// <summary>
    /// The values and the sound track's whole decoded length (the stts total, in samples; 0 when unknown). With readable
    /// values, Pregap + SampleCount + Postgap always equals that total.
    /// </summary>
    public static (GaplessValues Values, ulong Decoded) ReadDetailed(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var moov = AlacConfig.FindTopLevel(fs, "moov");
            return moov is null ? default : ParseDetailed(moov);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or IndexOutOfRangeException or OverflowException or NotSupportedException)
        {
            return default;
        }
    }

    /// <summary>The values from a moov box's contents (without its 8-byte header).</summary>
    public static GaplessValues Parse(ReadOnlySpan<byte> moov) => ParseDetailed(moov).Values;

    private static (GaplessValues Values, ulong Decoded) ParseDetailed(ReadOnlySpan<byte> moov)
    {
        try
        {
            var values = ParseChecked(moov, out var decoded);
            return (values, decoded);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return default;
        }
    }

    private static GaplessValues ParseChecked(ReadOnlySpan<byte> moov, out ulong decoded)
    {
        decoded = 0;
        var mvhd = First(moov, "mvhd");
        if (mvhd is null) return GaplessValues.None;
        var movieScale = Timescale(moov[mvhd.Value.Start..mvhd.Value.End]);
        if (movieScale == 0) return GaplessValues.None;

        foreach (var trak in AlacConfig.Boxes(moov, "trak"))
        {
            var tr = moov[trak.Start..trak.End];
            var mdiaBox = First(tr, "mdia");
            if (mdiaBox is null) continue;
            var mdia = tr[mdiaBox.Value.Start..mdiaBox.Value.End];
            if (!IsSound(mdia)) continue;
            return FromSoundTrack(tr, mdia, movieScale, out decoded); // the first sound track decides
        }
        return GaplessValues.None;
    }

    private static GaplessValues FromSoundTrack(ReadOnlySpan<byte> trak, ReadOnlySpan<byte> mdia, uint movieScale, out ulong decodedTotal)
    {
        decodedTotal = 0;
        var mdhd = First(mdia, "mdhd");
        if (mdhd is null) return GaplessValues.None;
        var mediaScale = Timescale(mdia[mdhd.Value.Start..mdhd.Value.End]);
        if (mediaScale == 0) return GaplessValues.None;

        var minf = First(mdia, "minf");
        if (minf is null) return GaplessValues.None;
        var mi = mdia[minf.Value.Start..minf.Value.End];
        var stbl = First(mi, "stbl");
        if (stbl is null) return GaplessValues.None;
        var st = mi[stbl.Value.Start..stbl.Value.End];
        var stts = First(st, "stts");
        if (stts is null) return GaplessValues.None;
        var total = SttsTotal(st[stts.Value.Start..stts.Value.End]);
        if (total is not { } decoded || decoded == 0) return GaplessValues.None;
        decodedTotal = decoded;

        ulong pregap = 0, count = decoded;
        var edts = First(trak, "edts");
        if (edts is not null)
        {
            var ed = trak[edts.Value.Start..edts.Value.End];
            var elst = First(ed, "elst");
            if (elst is null) return GaplessValues.None;
            var edit = FirstEdit(ed[elst.Value.Start..elst.Value.End]);
            if (edit is not { } e) return GaplessValues.None;
            pregap = e.MediaTime;
            // Segment duration is in the movie timescale (the same as the media's when ffmpeg is given -movie_timescale).
            count = movieScale == mediaScale ? e.Duration
                : (ulong)Math.Round((decimal)e.Duration * mediaScale / movieScale, MidpointRounding.AwayFromZero);
        }

        if (count == 0 || pregap > uint.MaxValue || pregap > decoded || count > decoded - pregap) return GaplessValues.None;
        var postgap = decoded - pregap - count;
        if (postgap > uint.MaxValue) return GaplessValues.None;
        return new GaplessValues((uint)pregap, count, (uint)postgap);
    }

    private static bool IsSound(ReadOnlySpan<byte> mdia)
    {
        var hdlr = First(mdia, "hdlr");
        if (hdlr is null) return false;
        var h = mdia[hdlr.Value.Start..hdlr.Value.End];
        return h.Length >= 12 && h.Slice(8, 4).SequenceEqual("soun"u8); // version/flags, pre_defined, handler type
    }

    /// <summary>mvhd/mdhd timescale: after version/flags and the two times (4 bytes each in v0, 8 in v1).</summary>
    private static uint Timescale(ReadOnlySpan<byte> box)
    {
        if (box.Length < 4) return 0;
        var at = box[0] == 1 ? 20 : box[0] == 0 ? 12 : -1;
        if (at < 0 || box.Length < at + 4) return 0;
        return BinaryPrimitives.ReadUInt32BigEndian(box[at..]);
    }

    /// <summary>Sum of sample count × delta over the stts entries, or null when the box is cut short or overflows.</summary>
    private static ulong? SttsTotal(ReadOnlySpan<byte> stts)
    {
        if (stts.Length < 8) return null;
        var entries = BinaryPrimitives.ReadUInt32BigEndian(stts[4..]);
        if (entries > (ulong)(stts.Length - 8) / 8) return null;
        ulong total = 0;
        for (var i = 0; i < (int)entries; i++)
        {
            var e = stts.Slice(8 + i * 8, 8);
            var n = (ulong)BinaryPrimitives.ReadUInt32BigEndian(e);
            var delta = (ulong)BinaryPrimitives.ReadUInt32BigEndian(e[4..]);
            total = checked(total + n * delta); // u32 × u32 always fits in u64; the sum may not
        }
        return total;
    }

    /// <summary>The first edit that plays media (media time ≠ −1), or null when there is none or the box is cut short.</summary>
    private static (ulong Duration, ulong MediaTime)? FirstEdit(ReadOnlySpan<byte> elst)
    {
        if (elst.Length < 8) return null;
        var version = elst[0];
        if (version > 1) return null;
        var size = version == 1 ? 20 : 12;
        var entries = BinaryPrimitives.ReadUInt32BigEndian(elst[4..]);
        if (entries > (ulong)(elst.Length - 8) / (ulong)size) return null;
        for (var i = 0; i < (int)entries; i++)
        {
            var e = elst.Slice(8 + i * size, size);
            ulong duration;
            long mediaTime;
            if (version == 1)
            {
                duration = BinaryPrimitives.ReadUInt64BigEndian(e);
                mediaTime = BinaryPrimitives.ReadInt64BigEndian(e[8..]);
            }
            else
            {
                duration = BinaryPrimitives.ReadUInt32BigEndian(e);
                mediaTime = BinaryPrimitives.ReadInt32BigEndian(e[4..]);
            }
            if (mediaTime == -1) continue; // an empty edit (a pause before the media): not the song itself
            if (mediaTime < 0) return null;
            return (duration, (ulong)mediaTime);
        }
        return null;
    }

    private static (int Start, int End)? First(ReadOnlySpan<byte> data, string type)
    {
        var found = AlacConfig.Boxes(data, type);
        return found.Count > 0 ? found[0] : null;
    }
}
