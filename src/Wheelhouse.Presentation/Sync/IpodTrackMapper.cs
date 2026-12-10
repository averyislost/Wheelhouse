using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Turns library songs into iPod database entries. Only files the iPod can play as-is are accepted for now.</summary>
public static class IpodTrackMapper
{
    /// <summary>
    /// Why a song can't be copied as it is, or null if it can. Conversion (FLAC → ALAC, Ogg → AAC, hi-res
    /// downsampling) isn't built yet, so those songs are refused rather than copied in a format the iPod can't play.
    /// </summary>
    public static string? WhyNotCopyable(Track t)
    {
        if (!File.Exists(t.Path)) return "the file is missing";
        var plan = FormatInfo.PlanForIpod(t);
        if (FormatInfo.IsCopyProtected(t)) return "it's copy-protected (DRM)";
        if (plan.Action == IpodAction.Unsupported) return "its format isn't supported";
        if (plan.Action != IpodAction.Copy) return $"it needs converting to {plan.Label} first (not built yet)";
        if (t.DurationMs <= 0 || t.SampleRate <= 0) return "its length or sample rate couldn't be read";
        if (t.FileSize <= 0 || t.FileSize > uint.MaxValue) return "its file size isn't supported";
        return null;
    }

    /// <summary>
    /// The database entry for a copyable song. <paramref name="addedUtc"/> becomes its "date added". With
    /// <paramref name="withCover"/>, the song's cover (embedded front cover, else a cover/folder image beside it) goes too.
    /// </summary>
    public static IpodSongToAdd ToIpodSong(Track t, DateTimeOffset addedUtc, bool withCover = true)
    {
        if (WhyNotCopyable(t) is { } reason) throw new ArgumentException($"\"{t.DisplayTitle}\" can't go on the iPod: {reason}.");
        var encoding = EncodingOf(t);
        static uint U(int v) => (uint)Math.Max(0, v);
        var modified = UnixSeconds(t.FileModifiedUtc);
        return new IpodSongToAdd(t.Path, new NewIpodTrack
        {
            Title = t.DisplayTitle,
            Artist = t.Artist,
            Album = t.Album,
            AlbumArtist = t.AlbumArtist,
            Genre = IpodSongFacts.IpodGenre(t.Genre),
            Composer = t.Composer,
            SortTitle = t.SortTitle,
            SortArtist = t.SortArtist,
            SortAlbum = t.SortAlbum,
            SortAlbumArtist = t.SortAlbumArtist,
            Location = "",   // chosen by IpodLibrarySave
            Encoding = encoding,
            LengthMs = (uint)Math.Min(t.DurationMs, uint.MaxValue),
            SizeBytes = (uint)t.FileSize,
            BitrateKbps = U(t.Bitrate),
            SampleRateHz = U(t.SampleRate),
            Year = U(t.Year),
            TrackNumber = U(t.TrackNumber),
            TotalTracks = U(t.TrackCount),
            DiscNumber = U(t.DiscNumber),
            TotalDiscs = U(t.DiscCount),
            Compilation = t.Compilation,
            Rating = (byte)Math.Clamp(t.Rating, 0, 100),
            DateAdded = addedUtc.ToUnixTimeSeconds(),
            LastModified = modified,
            // Decision 3: a new song starts in step with the library (plays, last played, rating above).
            PlayCount = U(t.PlayCount),
            LastPlayed = UnixSeconds(t.LastPlayedUtc),
            NormalizationGainDb = t.SoundCheckDb,
            HasLyrics = t.HasLyrics,
        }, Cover: withCover ? Wheelhouse.Core.Tags.ArtworkExtractor.TryGetImageBytes(t.Path) : null);
    }

    /// <summary>The iPod encoding of a song that can be copied as-is (MP3, AAC, ALAC).</summary>
    public static IpodAudioEncoding EncodingOf(Track t) => t.Format switch
    {
        AudioFormat.Mp3 => IpodAudioEncoding.Mp3,
        AudioFormat.Aac => IpodAudioEncoding.Aac,
        AudioFormat.Alac => IpodAudioEncoding.Alac,
        _ => throw new ArgumentException($"\"{t.DisplayTitle}\": {t.Format} can't be copied as-is."),
    };

    /// <summary>Unix seconds of a UTC time; null or unset = 0 ("never").</summary>
    public static long UnixSeconds(DateTime? utc) =>
        utc is not { } v || v == default ? 0 : new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
