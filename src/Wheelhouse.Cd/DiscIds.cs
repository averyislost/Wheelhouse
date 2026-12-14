using System.Security.Cryptography;
using System.Text;

namespace Wheelhouse.Cd;

/// <summary>
/// The fingerprints online services know a CD by, all worked out from its TOC alone (nothing else is ever sent).
/// Checked against tests/tools/make_cd_fixtures.py, a separate Python implementation, and MusicBrainz's own worked
/// example. Each service has its own rule for data tracks:
/// <list type="bullet">
/// <item>MusicBrainz: a trailing data track (enhanced CD) is left out and the lead-out is its start − 11400; a
/// leading data track (mixed mode) stays in (as libdiscid).</item>
/// <item>CDDB (as in AccurateRip's file names): every track, data included, and the real lead-out.</item>
/// <item>AccurateRip: audio tracks only, but the real lead-out (the data track still sets it).</item>
/// </list>
/// </summary>
public static class DiscIds
{
    /// <summary>The MusicBrainz disc id: SHA-1 of the hex text of first track, last track, lead-out and 99 track
    /// offsets (each + 150), in base64 with MusicBrainz's alphabet (+ / = → . _ -). As libdiscid, only a trailing
    /// data track (enhanced CD) is dropped, with the lead-out moved to its start − 11400; a leading data track
    /// (mixed mode) stays in.</summary>
    public static string MusicBrainz(CdToc toc)
    {
        if (toc.AudioTracks.Count == 0) throw new ArgumentException("The disc has no audio tracks.", nameof(toc));
        var kept = toc.IsEnhanced ? toc.Tracks.Take(toc.Tracks.Count - 1).ToList() : toc.Tracks.ToList();
        var text = new StringBuilder(4 + 100 * 8);
        text.Append(kept[0].Number.ToString("X2")).Append(kept[^1].Number.ToString("X2"));
        var offsets = new int[100];
        offsets[0] = toc.AudioLeadOutLba + CdAudio.PregapSectors;
        foreach (var t in kept)
            if (t.Number is >= 1 and <= 99) offsets[t.Number] = t.StartLba + CdAudio.PregapSectors;
        foreach (var o in offsets) text.Append(o.ToString("X8"));
        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(text.ToString()));
        return Convert.ToBase64String(hash).Replace('+', '.').Replace('/', '_').Replace('=', '-');
    }

    /// <summary>The TOC as MusicBrainz's fuzzy look-up takes it (<c>?toc=</c>, spaces become +): first track, last
    /// track, lead-out, then each track's offset, all + 150, with the same tracks and lead-out as
    /// <see cref="MusicBrainz"/>.</summary>
    public static string MusicBrainzToc(CdToc toc)
    {
        if (toc.AudioTracks.Count == 0) throw new ArgumentException("The disc has no audio tracks.", nameof(toc));
        var kept = toc.IsEnhanced ? toc.Tracks.Take(toc.Tracks.Count - 1).ToList() : toc.Tracks.ToList();
        var parts = new List<int> { kept[0].Number, kept[^1].Number, toc.AudioLeadOutLba + CdAudio.PregapSectors };
        parts.AddRange(kept.Select(t => t.StartLba + CdAudio.PregapSectors));
        return string.Join(' ', parts);
    }

    /// <summary>The CDDB-style disc id as AccurateRip uses it in its file names (the full TOC: every track, data
    /// included, and the real lead-out): (digit sums of the tracks' start seconds mod 255) &lt;&lt; 24 | disc length in
    /// seconds &lt;&lt; 8 | track count. This is not libdiscid's freedb id, which on an enhanced CD leaves the data
    /// track out.</summary>
    public static uint Cddb(CdToc toc)
    {
        if (toc.Tracks.Count == 0) throw new ArgumentException("The disc has no tracks.", nameof(toc));
        var n = 0;
        foreach (var t in toc.Tracks) n += DigitSum((t.StartLba + CdAudio.PregapSectors) / 75);
        var seconds = (toc.LeadOutLba + CdAudio.PregapSectors) / 75 - (toc.Tracks[0].StartLba + CdAudio.PregapSectors) / 75;
        return (uint)(n % 255) << 24 | (uint)seconds << 8 | (uint)toc.Tracks.Count;
    }

    private static int DigitSum(int n)
    {
        var sum = 0;
        for (; n > 0; n /= 10) sum += n % 10;
        return sum;
    }

    /// <summary>AccurateRip's two disc ids and its audio track count. id1 = sum of the audio tracks' LBAs + lead-out;
    /// id2 = sum of max(LBA, 1) × track number + lead-out × (audio track count + 1). The lead-out is the real one.</summary>
    public static (uint Id1, uint Id2, int AudioCount) AccurateRip(CdToc toc)
    {
        uint id1 = 0, id2 = 0;
        var count = 0;
        unchecked
        {
            foreach (var t in toc.Tracks)
            {
                if (!t.IsAudio) continue;
                count++;
                id1 += (uint)t.StartLba;
                id2 += (uint)Math.Max(t.StartLba, 1) * (uint)t.Number;
            }
            id1 += (uint)toc.LeadOutLba;
            id2 += (uint)Math.Max(toc.LeadOutLba, 1) * (uint)(count + 1);
        }
        return (id1, id2, count);
    }

    /// <summary>Where AccurateRip keeps this disc's results (a 404 there means "not in AccurateRip").</summary>
    public static string AccurateRipUrl(CdToc toc)
    {
        var (id1, id2, count) = AccurateRip(toc);
        return $"http://www.accuraterip.com/accuraterip/{id1 & 0xF:x}/{id1 >> 4 & 0xF:x}/{id1 >> 8 & 0xF:x}/" +
               $"dBAR-{count:000}-{id1:x8}-{id2:x8}-{Cddb(toc):x8}.bin";
    }
}
