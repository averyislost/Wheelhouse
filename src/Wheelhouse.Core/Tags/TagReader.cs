using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Tags;

public static class TagReader
{
    /// <summary>A file's lyrics, or null when it has none or can't be read.</summary>
    public static string? ReadLyrics(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path, TagLib.ReadStyle.None | TagLib.ReadStyle.PictureLazy);
            return string.IsNullOrWhiteSpace(file.Tag.Lyrics) ? null : file.Tag.Lyrics;
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException or UnauthorizedAccessException
            or NotImplementedException or ArgumentException or IndexOutOfRangeException or OverflowException or NullReferenceException) { return null; }
    }

    /// <summary>Reads tags and audio properties. Never throws for bad files: unreadable files still get a
    /// track (named after the file) so they show up and can be fixed.</summary>
    public static Track Read(string path)
    {
        var info = new FileInfo(path);
        var track = new Track
        {
            Path = info.FullName,
            FileSize = info.Exists ? info.Length : 0,
            FileModifiedUtc = info.Exists ? info.LastWriteTimeUtc : default,
            Format = FormatFromExtension(path),
        };

        try
        {
            using var file = TagLib.File.Create(path, TagLib.ReadStyle.Average | TagLib.ReadStyle.PictureLazy);
            var tag = file.Tag;
            track.Title = Clean(tag.Title);
            var separator = MultiValueSeparator(file);
            track.Artist = Clean(JoinAll(tag.Performers, separator));
            track.AlbumArtist = Clean(JoinAll(tag.AlbumArtists, separator));
            track.Album = Clean(tag.Album);
            track.Genre = Clean(JoinAll(tag.Genres, separator));
            track.Composer = Clean(JoinAll(tag.Composers, separator));
            track.Year = (int)Math.Min(tag.Year, 9999);
            track.TrackNumber = (int)Math.Min(tag.Track, 999);
            track.TrackCount = (int)Math.Min(tag.TrackCount, 999);
            track.DiscNumber = (int)Math.Min(tag.Disc, 99);
            track.DiscCount = (int)Math.Min(tag.DiscCount, 99);
            track.SortTitle = Clean(tag.TitleSort);
            track.SortArtist = Clean(JoinAll(tag.PerformersSort, separator));
            track.SortAlbumArtist = Clean(JoinAll(tag.AlbumArtistsSort, separator));
            track.SortAlbum = Clean(tag.AlbumSort);
            track.HasEmbeddedArtwork = tag.Pictures is { Length: > 0 };
            track.Compilation = CompilationFlag.Read(file);
            track.SoundCheckDb = SoundCheck.FromTags(FileTagExtras.ReadReplayGainText(file), FileTagExtras.ReadITunNorm(file));
            track.AlbumGainDb = SoundCheck.ParseGainDb(FileTagExtras.ReadReplayGainText(file, FileTagExtras.AlbumGainField));
            track.TrackPeak = SoundCheck.ParsePeak(FileTagExtras.ReadReplayGainText(file, FileTagExtras.TrackPeakField));
            track.AlbumPeak = SoundCheck.ParsePeak(FileTagExtras.ReadReplayGainText(file, FileTagExtras.AlbumPeakField));
            track.LyricsHash = FileTagExtras.LyricsHash(tag.Lyrics);
            track.Rating = FileTagExtras.ReadRating(file);

            var props = file.Properties;
            if (props is not null)
            {
                track.DurationMs = (long)props.Duration.TotalMilliseconds;
                track.Bitrate = props.AudioBitrate;
                track.SampleRate = props.AudioSampleRate;
                track.BitsPerSample = props.BitsPerSample;
                track.Channels = props.AudioChannels;
                track.Format = RefineFormat(track.Format, props, path);
                if (track.Format == AudioFormat.Alac)
                {
                    // The ALAC settings block is the truth: the sample entry's rate field is 16-bit (96 kHz doesn't fit).
                    var (alacBits, alacRate) = AlacConfig.Read(path);
                    if (alacBits > 0) track.BitsPerSample = alacBits;
                    else if (track.BitsPerSample <= 0) track.BitsPerSample = Mp4SampleSize(props);
                    if (alacRate > 0) track.SampleRate = alacRate;
                }
            }

            if (!FormatInfo.IsLossless(track.Format)) track.BitsPerSample = 0;

            // Some formats (Opus, some VBR files) don't report a bitrate; estimate it from size and length.
            if (track.Bitrate <= 0 && track.DurationMs > 1000 && track.FileSize > 0)
                track.Bitrate = (int)(track.FileSize * 8 / track.DurationMs);
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException or UnauthorizedAccessException or NotImplementedException or ArgumentException or IndexOutOfRangeException or OverflowException or NullReferenceException)
        {
            track.ReadFailed = true;
            // Keep the file in the library with what we know. NullReference/IndexOutOfRange cover
            // malformed tags that make TagLib# trip over itself.
        }

        return track;
    }

    public static AudioFormat FormatFromExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => AudioFormat.Mp3,
        ".m4a" or ".m4b" or ".m4p" or ".mp4" or ".aac" => AudioFormat.Aac, // refined to ALAC by codec below
        ".flac" => AudioFormat.Flac,
        ".wav" => AudioFormat.Wav,
        ".aif" or ".aiff" or ".aifc" => AudioFormat.Aiff,
        ".ogg" or ".oga" => AudioFormat.Ogg,
        ".opus" => AudioFormat.Opus,
        ".wma" => AudioFormat.Wma,
        _ => AudioFormat.Unknown,
    };

    /// <summary>
    /// The sample size in an MP4's audio sample entry: TagLib# 2.3 reports no bits per sample for ALAC in .m4a, so a
    /// 24-bit ALAC file would otherwise look like 16-bit (and be copied instead of downsampled). 0 when not there.
    /// </summary>
    public static int Mp4SampleSize(TagLib.Properties props) =>
        props.Codecs.OfType<TagLib.Mpeg4.IsoAudioSampleEntry>().FirstOrDefault()?.AudioSampleSize ?? 0;

    private static AudioFormat RefineFormat(AudioFormat byExtension, TagLib.Properties props, string path)
    {
        var description = props.Description ?? "";
        foreach (var codec in props.Codecs)
        {
            if (codec is null) continue;
            description += " " + codec.Description + " " + codec.GetType().Name;
        }

        // An .mp4 with a picture track is a video, not a song the iPod can play as music.
        if (byExtension == AudioFormat.Aac && Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            && props.MediaTypes.HasFlag(TagLib.MediaTypes.Video))
            return AudioFormat.Unknown;
        if (byExtension == AudioFormat.Aac && description.Contains("alac", StringComparison.OrdinalIgnoreCase))
            return AudioFormat.Alac;
        if (byExtension == AudioFormat.Ogg && description.Contains("opus", StringComparison.OrdinalIgnoreCase))
            return AudioFormat.Opus;
        return byExtension;
    }

    /// <summary>
    /// How to join a field that holds several names (two artists, several composers). Normally "; ", as MediaMonkey
    /// and the iPod show them. Older MP3 tags (ID3v2.3) are the exception: TagLib# splits their text at every "/",
    /// so "AC/DC" comes back as "AC" and "DC"; joining with "/" gives the original text back unchanged.
    /// </summary>
    private static string MultiValueSeparator(TagLib.File file) =>
        file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag { Version: < 4 } ? "/" : "; ";

    /// <summary>Every non-empty value, in order (not just the first one, which lost "Drake; Future"'s second artist).</summary>
    private static string JoinAll(string[]? values, string separator) =>
        values is null ? "" : string.Join(separator, values.Select(v => v?.Trim() ?? "").Where(v => v.Length > 0));

    /// <summary>
    /// Trims the value; a tag made only of invisible characters (control codes, byte-order marks, zero-width spaces —
    /// some taggers leave these in "empty" sort tags) counts as blank.
    /// </summary>
    private static string Clean(string? s)
    {
        var text = (s ?? "").Replace('\0', ' ').Trim();
        return text.All(c => char.IsWhiteSpace(c) || char.IsControl(c)
            || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ? "" : text;
    }
}
