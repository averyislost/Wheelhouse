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
/// <item>CDDB: every track, data included, and the real lead-out.</item>
/// <item>The CUETools Database: every track, data tracks marked with a minus sign, and the real lead-out.</item>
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

    /// <summary>The CDDB-style disc id (the full TOC: every track, data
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

    /// <summary>The table of contents as the CUETools Database takes it: every track's start (a data track's with a minus
    /// sign) and the real lead-out, as sectors counted from LBA 0.</summary>
    public static string CtdbToc(CdToc toc)
    {
        if (toc.AudioTracks.Count == 0) throw new ArgumentException("The disc has no audio tracks.", nameof(toc));
        return string.Join(':', toc.Tracks.Select(t => (t.IsAudio ? "" : "-") + t.StartLba).Append(toc.LeadOutLba.ToString()));
    }

    /// <summary>Where the CUETools Database is asked about this disc (a 404 there means it doesn't know it). Plain http: the
    /// server has no certificate for its name.</summary>
    public static string CtdbUrl(CdToc toc) =>
        "http://db.cuetools.net/lookup2.php?version=3&ctdb=1&fuzzy=0&metadata=none&toc=" + CtdbToc(toc);
}
