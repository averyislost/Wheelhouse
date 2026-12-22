using System.Collections.Concurrent;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Turns library songs into iPod database entries: copied as they are, or from a converted file.</summary>
public static class IpodTrackMapper
{
    /// <summary>
    /// Why a song can't go on the iPod with <paramref name="plan"/>, or null if it can. Songs that need converting are
    /// fine when <paramref name="canConvert"/> (the runner converts them first).
    /// </summary>
    public static string? WhyNotSyncable(Track t, IpodPlan plan, bool canConvert)
    {
        if (!File.Exists(t.Path)) return "the file is missing";
        if (FormatInfo.IsCopyProtected(t)) return "it's copy-protected (DRM)";
        if (plan.Action == IpodAction.Unsupported) return "its format isn't supported";
        if (FormatInfo.NeedsConversion(plan) && !canConvert) return "the converter (ffmpeg) is missing";
        if (t.DurationMs <= 0 || t.SampleRate <= 0) return "its length or sample rate couldn't be read";
        if (plan.Action == IpodAction.Copy && (t.FileSize <= 0 || t.FileSize > uint.MaxValue)) return "its file size isn't supported";
        return null;
    }

    /// <summary>
    /// Why a song can't be copied as it is, or null if it can. For the test-album command, which never converts: a song
    /// that needs converting is refused rather than copied in a format the iPod can't play.
    /// </summary>
    public static string? WhyNotCopyable(Track t)
    {
        var plan = FormatInfo.PlanForIpod(t);
        var why = WhyNotSyncable(t, plan, canConvert: false);
        return why == "the converter (ffmpeg) is missing"
            ? $"it needs converting to {plan.Label} first, which the test-album command doesn't do"
            : why;
    }

    /// <summary>
    /// The database entry for a song. <paramref name="addedUtc"/> becomes its "date added". With
    /// <paramref name="withCover"/>, the song's cover (embedded front cover, else a cover/folder image beside it) goes too,
    /// always read from the library file. With <paramref name="converted"/>, the converted file is what gets copied and
    /// its audio facts are used; without it the song must be copyable as it is (else <see cref="ArgumentException"/>).
    /// </summary>
    public static IpodSongToAdd ToIpodSong(Track t, DateTimeOffset addedUtc, bool withCover = true, ConvertedAudio? converted = null)
    {
        if (converted is null && WhyNotCopyable(t) is { } reason) throw new ArgumentException($"\"{t.DisplayTitle}\" can't go on the iPod: {reason}.");
        static uint U(int v) => (uint)Math.Max(0, v);
        var modified = UnixSeconds(t.FileModifiedUtc);
        var song = new NewIpodTrack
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
            Encoding = converted is null ? EncodingOf(t) : EncodingOf(converted.Format),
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
            Kind = KindOf(t),
            BookmarkMs = (uint)Math.Clamp(ResumeOf(t), 0, Math.Clamp(t.DurationMs, 0, uint.MaxValue)),
        };
        if (song.Kind == IpodMediaKind.Podcast)
        {
            // As iOpenPod sends an episode: the show is the album, the season and episode are the disc and track numbers.
            var description = t.Episode?.Description ?? "";
            song = song with
            {
                Show = t.Album,
                SeasonNumber = U(t.DiscNumber),
                EpisodeNumber = U(t.TrackNumber),
                Description = description,
                Subtitle = Shortened(description),
                PodcastGuid = t.Episode?.Guid ?? "",
                PodcastFeed = t.Episode?.Feed ?? "",
                ReleaseDate = UnixSeconds(t.Episode?.PublishedUtc),
            };
        }
        if (converted is not null)
        {
            song = song with
            {
                SizeBytes = (uint)Math.Clamp(converted.SizeBytes, 0, uint.MaxValue),
                BitrateKbps = U(converted.BitrateKbps),
                SampleRateHz = U(converted.SampleRate),
                LengthMs = (uint)Math.Clamp(converted.DurationMs, 0, uint.MaxValue),
                Pregap = converted.Pregap,
                SampleCount = converted.SampleCount,
                Postgap = converted.Postgap,
                Gapless = converted.SampleCount > 0,
            };
        }
        return new IpodSongToAdd(converted?.Path ?? t.Path, song,
            Cover: withCover ? ArtworkExtractor.TryGetImageBytes(t.Path) : null) { ReadLyrics = LyricsOf(t) };
    }

    /// <summary>Reads a song's lyrics when the save wants them; null for a song without any.</summary>
    public static Func<string?>? LyricsOf(Track t) => t.HasLyrics ? () => TagReader.ReadLyrics(t.Path) : null;

    /// <summary>The first 255 characters, never half of an emoji.</summary>
    private static string Shortened(string text) =>
        text.Length <= 255 ? text : text[..(char.IsHighSurrogate(text[254]) ? 254 : 255)];

    public static IpodMediaKind KindOf(Track t) => t.Kind switch
    {
        MediaKind.Audiobook => IpodMediaKind.Audiobook,
        MediaKind.Podcast => IpodMediaKind.Podcast,
        _ => IpodMediaKind.Music,
    };

    /// <summary>Where an audiobook or episode carries on, in ms; music always starts at the beginning.</summary>
    public static long ResumeOf(Track t) => t.IsMusic ? 0 : Math.Max(0, t.ResumeMs);

    /// <summary>The iPod encoding of a song that can be copied as-is (MP3, AAC, ALAC).</summary>
    public static IpodAudioEncoding EncodingOf(Track t) => t.Format switch
    {
        AudioFormat.Mp3 or AudioFormat.Aac or AudioFormat.Alac => EncodingOf(t.Format),
        _ => throw new ArgumentException($"\"{t.DisplayTitle}\": {t.Format} can't be copied as-is."),
    };

    /// <summary>The iPod encoding of a converted file's format (MP3, AAC, ALAC).</summary>
    public static IpodAudioEncoding EncodingOf(AudioFormat f) => f switch
    {
        AudioFormat.Mp3 => IpodAudioEncoding.Mp3,
        AudioFormat.Aac => IpodAudioEncoding.Aac,
        AudioFormat.Alac => IpodAudioEncoding.Alac,
        _ => throw new ArgumentException($"{f} isn't a format the iPod plays."),
    };

    /// <summary>
    /// An ALAC song as its file really is: libraries scanned before Wheelhouse read the ALAC settings block may hold
    /// 0 bits and a wrong rate for hi-res files. Reads the block (read-only; remembered per path, size and date) and
    /// returns a copy with the real bits/rate, or the song itself when it isn't ALAC, the block can't be read, or the
    /// values already agree. The library is never changed.
    /// </summary>
    public static Track WithFileAlacFacts(Track t)
    {
        if (t.Format != AudioFormat.Alac || string.IsNullOrEmpty(t.Path)) return t;
        var key = (t.Path, t.FileSize, t.FileModifiedUtc);
        if (!AlacFacts.TryGetValue(key, out var facts))
        {
            facts = AlacConfig.Read(t.Path);
            if (AlacFacts.Count > 100_000) AlacFacts.Clear();
            AlacFacts[key] = facts;
        }
        if (facts.Bits <= 0 || facts.SampleRate <= 0) return t;
        if (facts.Bits == t.BitsPerSample && facts.SampleRate == t.SampleRate) return t;
        var copy = t.Clone();
        copy.BitsPerSample = facts.Bits;
        copy.SampleRate = facts.SampleRate;
        return copy;
    }

    private static readonly ConcurrentDictionary<(string, long, DateTime), (int Bits, int SampleRate)> AlacFacts = new();

    /// <summary>Unix seconds of a UTC time; null or unset = 0 ("never").</summary>
    public static long UnixSeconds(DateTime? utc) =>
        utc is not { } v || v == default ? 0 : new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
