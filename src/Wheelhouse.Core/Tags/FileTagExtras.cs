using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Wheelhouse.Core.Tags;

/// <summary>
/// Tag values beyond the basic fields: ReplayGain / iTunNORM text, lyrics fingerprint, and the star rating
/// stored in the file. Rating convention (see docs/DECISIONS.md): ID3v2 POPM (0-255, owner
/// "Windows Media Player 9 Series", star steps 1/64/128/196/255), MP4 and Xiph comments a 0-100 RATING text.
/// </summary>
public static class FileTagExtras
{
    public const string PopmOwner = "Windows Media Player 9 Series";
    private const string ITunes = "com.apple.iTunes";
    private static readonly byte[] PopmByStars = { 0, 1, 64, 128, 196, 255 };

    public const string TrackGainField = "replaygain_track_gain";
    public const string AlbumGainField = "replaygain_album_gain";
    public const string TrackPeakField = "replaygain_track_peak";
    public const string AlbumPeakField = "replaygain_album_peak";

    /// <summary>The text of a ReplayGain field (the track gain unless another field is named), or null.</summary>
    public static string? ReadReplayGainText(TagLib.File file, string field = TrackGainField)
    {
        var lower = field.ToLowerInvariant();
        var upper = field.ToUpperInvariant();
        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            foreach (var frame in id3.GetFrames<TagLib.Id3v2.UserTextInformationFrame>())
                if (string.Equals(frame.Description, lower, StringComparison.OrdinalIgnoreCase) && frame.Text.Length > 0)
                    return frame.Text[0];
        }
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            return DashText(apple, lower);
        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
            return xiph.GetFirstField(upper);
        if (file.GetTag(TagLib.TagTypes.Ape, false) is TagLib.Ape.Tag ape)
            return ape.GetItem(upper)?.ToString();
        return null;
    }

    public static string? ReadITunNorm(TagLib.File file)
    {
        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            foreach (var frame in id3.GetFrames<TagLib.Id3v2.CommentsFrame>())
                if (string.Equals(frame.Description, "iTunNORM", StringComparison.OrdinalIgnoreCase))
                    return frame.ToString();
        }
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            return DashText(apple, "iTunNORM");
        return null;
    }

    private static string? DashText(TagLib.Mpeg4.AppleTag apple, string name)
    {
        var text = apple.GetDashBox(ITunes, name);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>Lowercase SHA-256 hex of the lyrics exactly as stored; null when there are none.</summary>
    public static string? LyricsHash(string? lyrics) =>
        string.IsNullOrWhiteSpace(lyrics) ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lyrics))).ToLowerInvariant();

    // ---------- Ratings ----------

    /// <summary>The file's rating as 0-100 in whole stars (0 when it has none).</summary>
    public static int ReadRating(TagLib.File file)
    {
        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            var frames = id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>().OrderBy(f => f.User, StringComparer.Ordinal).ToList();
            var frame = frames.FirstOrDefault(f => f.User == PopmOwner && f.Rating > 0) ?? frames.FirstOrDefault(f => f.Rating > 0);
            return frame is null ? 0 : StarsFromPopm(frame.Rating) * 20;
        }
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            return FromText(DashText(apple, "RATING"));
        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
            return FromText(xiph.GetFirstField("RATING"));
        return 0;
    }

    public static int StarsFromPopm(int value) => value switch
    {
        <= 0 => 0, <= 31 => 1, <= 95 => 2, <= 159 => 3, <= 223 => 4, _ => 5,
    };

    private static int FromText(string? raw)
    {
        if (!double.TryParse(raw?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v) || v <= 0) return 0;
        var stars = v <= 5 ? (int)(v + 0.5) : v <= 100 ? (int)(v / 20 + 0.5) : StarsFromPopm((int)Math.Min(v, 255));
        return Math.Clamp(stars, 1, 5) * 20;
    }

    /// <summary>Writes the rating (0-100) into the open file's rating tag. Formats without one are left alone.</summary>
    public static bool WriteRating(TagLib.File file, int rating)
    {
        var stars = Math.Clamp((rating + 10) / 20, 0, 5);
        var text = (stars * 20).ToString(CultureInfo.InvariantCulture);
        if (file.TagTypes.HasFlag(TagLib.TagTypes.Id3v2) || file is TagLib.Mpeg.AudioFile)
        {
            if (file.GetTag(TagLib.TagTypes.Id3v2, stars > 0) is not TagLib.Id3v2.Tag id3) return false;
            var existing = id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>().ToList();
            if (existing.Count == 0 && stars == 0) return false;
            var changed = existing.Count == 0;
            if (changed) existing.Add(TagLib.Id3v2.PopularimeterFrame.Get(id3, PopmOwner, true));
            foreach (var f in existing)
                if (f.Rating != PopmByStars[stars]) { f.Rating = PopmByStars[stars]; changed = true; }
            return changed;
        }
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
        {
            var current = DashText(apple, "RATING");
            if (current is null ? stars == 0 : current == text) return false;
            apple.SetDashBox(ITunes, "RATING", text);
            return true;
        }
        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
        {
            var current = xiph.GetFirstField("RATING");
            if (current is null ? stars == 0 : current == text) return false;
            xiph.SetField("RATING", text);
            return true;
        }
        return false;
    }
}
