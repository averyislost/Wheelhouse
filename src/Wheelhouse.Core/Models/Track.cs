using System.Text.Json.Serialization;

namespace Wheelhouse.Core.Models;

/// <summary>The audio container/codec of a file, as far as the iPod cares.</summary>
public enum AudioFormat
{
    Unknown = 0,
    Mp3,
    Aac,
    Alac,
    Flac,
    Wav,
    Aiff,
    Ogg,
    Opus,
    Wma,
}

/// <summary>What a file is for: music, or something to listen to in pieces, which has a page of its own, carries on where it
/// was left and doesn't take part in shuffle.</summary>
public enum MediaKind
{
    Music = 0,
    Audiobook,
    Podcast,
}

/// <summary>What a downloaded podcast episode's feed said about it.</summary>
public sealed class EpisodeInfo
{
    /// <summary>The show's feed address.</summary>
    public string Feed { get; set; } = "";
    /// <summary>The episode's own id in the feed.</summary>
    public string Guid { get; set; } = "";
    public DateTime? PublishedUtc { get; set; }
    public string Description { get; set; } = "";
}

/// <summary>One song in the library. Everything here is persisted except members marked [JsonIgnore].</summary>
public sealed class Track
{
    public long Id { get; set; }

    // File identity: used by the incremental scanner to skip files that haven't changed.
    public string Path { get; set; } = "";
    public long FileSize { get; set; }
    public DateTime FileModifiedUtc { get; set; }

    // Tags
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Composer { get; set; } = "";
    public int Year { get; set; }
    public int TrackNumber { get; set; }
    public int TrackCount { get; set; }
    public int DiscNumber { get; set; }
    public int DiscCount { get; set; }
    public bool Compilation { get; set; }
    public string SortTitle { get; set; } = "";
    public string SortArtist { get; set; } = "";
    public string SortAlbumArtist { get; set; } = "";
    public string SortAlbum { get; set; } = "";
    public bool HasEmbeddedArtwork { get; set; }

    // Audio properties
    public long DurationMs { get; set; }
    public int Bitrate { get; set; }        // kbps
    public int SampleRate { get; set; }     // Hz
    public int BitsPerSample { get; set; }  // 0 for lossy formats
    public int Channels { get; set; }
    public AudioFormat Format { get; set; }

    /// <summary>Volume-levelling gain in dB from ReplayGain or iTunNORM tags; null when the file has none.</summary>
    public double? SoundCheckDb { get; set; }

    /// <summary>ReplayGain album gain in dB (REPLAYGAIN_ALBUM_GAIN); null when the file has none. Used by
    /// "Volume levelling: By album".</summary>
    public double? AlbumGainDb { get; set; }

    /// <summary>Loudest sample of the song from REPLAYGAIN_TRACK_PEAK (1.0 = full scale); null when unknown.
    /// Limits how much volume levelling may turn a quiet song up without clipping.</summary>
    public double? TrackPeak { get; set; }

    /// <summary>Loudest sample of the whole album from REPLAYGAIN_ALBUM_PEAK; null when unknown.</summary>
    public double? AlbumPeak { get; set; }

    /// <summary>Lowercase SHA-256 hex of the lyrics text exactly as stored in the file; null when there are none.</summary>
    public string? LyricsHash { get; set; }

    // Library-only data (kept even if the file's tags change)
    public int Rating { get; set; }         // 0-100, 20 per star
    public int PlayCount { get; set; }
    public int SkipCount { get; set; }
    public DateTime? LastPlayedUtc { get; set; }
    public DateTime? LastSkippedUtc { get; set; }
    public DateTime DateAddedUtc { get; set; }

    /// <summary>The song's own equalizer preset (a preset name), or null = none. Library only: never written to the file
    /// or sent to the iPod.</summary>
    public string? EqPreset { get; set; }

    /// <summary>The media kind chosen by hand (or given to a downloaded episode); null = worked out from the file. Library only.</summary>
    public MediaKind? KindChoice { get; set; }

    /// <summary>Set on episodes Wheelhouse downloaded: their names come from the feed, not from the file's tags.</summary>
    public EpisodeInfo? Episode { get; set; }

    /// <summary>Where an audiobook or episode was left (milliseconds); 0 = play it from the start.</summary>
    public long ResumeMs { get; set; }

    [JsonIgnore]
    public MediaKind Kind => KindChoice ?? FileKind;

    /// <summary>The kind the file itself says: .m4b and the genre Audiobook are audiobooks, the genre Podcast an episode.</summary>
    [JsonIgnore]
    public MediaKind FileKind =>
        Path.EndsWith(".m4b", StringComparison.OrdinalIgnoreCase) ? MediaKind.Audiobook
        : Genre.Length is < 7 or > 20 ? MediaKind.Music
        : Genre.Trim().ToLowerInvariant() switch
        {
            "audiobook" or "audiobooks" or "audio book" or "audio books" => MediaKind.Audiobook,
            "podcast" or "podcasts" => MediaKind.Podcast,
            _ => MediaKind.Music,
        };

    [JsonIgnore]
    public bool IsMusic => Kind == MediaKind.Music;

    [JsonIgnore]
    public TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);

    /// <summary>Set by <see cref="Tags.TagReader"/> when the file couldn't be read (locked, damaged). Not saved.
    /// A rescan keeps a known song's existing data instead of replacing it with blanks.</summary>
    [JsonIgnore]
    public bool ReadFailed { get; set; }

    [JsonIgnore]
    public bool HasLyrics => LyricsHash is not null;

    [JsonIgnore]
    public int Stars => (Rating + 10) / 20;

    /// <summary>Album artist if set, otherwise "Various Artists" for compilations, otherwise the track artist.</summary>
    [JsonIgnore]
    public string EffectiveAlbumArtist =>
        !string.IsNullOrWhiteSpace(AlbumArtist) ? AlbumArtist
        : Compilation ? "Various Artists"
        : Artist;

    [JsonIgnore]
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Title) ? Title : System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>The album; for an audiobook without one its title, as each such file is a book of its own.</summary>
    [JsonIgnore]
    public string AlbumOrBook => string.IsNullOrWhiteSpace(Album) && Kind == MediaKind.Audiobook ? DisplayTitle : Album;

    /// <summary>Groups tracks into albums: same (effective) album artist + same album name.</summary>
    [JsonIgnore]
    public string AlbumKey => (EffectiveAlbumArtist.Trim() + "\u001f" + AlbumOrBook.Trim()).ToLowerInvariant();

    private string? _searchText;

    /// <summary>Lower-cased text used by search. Cached; call <see cref="InvalidateCaches"/> after editing tags.</summary>
    [JsonIgnore]
    public string SearchText => _searchText ??= string.Join('\u001f', DisplayTitle, Artist, AlbumArtist, Album, Genre, Composer).ToLowerInvariant();

    /// <summary>Cached sort keys owned by LibraryQuery. Cleared with the other caches.</summary>
    [JsonIgnore]
    internal object? SortCache { get; set; }

    public void InvalidateCaches()
    {
        _searchText = null;
        SortCache = null;
    }

    public Track Clone()
    {
        var copy = (Track)MemberwiseClone();
        copy._searchText = null;
        copy.SortCache = null;
        return copy;
    }

    /// <summary>Copies the tag fields (not stats, not identity) from another track.</summary>
    public void CopyTagsFrom(Track other)
    {
        Title = other.Title;
        Artist = other.Artist;
        AlbumArtist = other.AlbumArtist;
        Album = other.Album;
        Genre = other.Genre;
        Composer = other.Composer;
        Year = other.Year;
        TrackNumber = other.TrackNumber;
        TrackCount = other.TrackCount;
        DiscNumber = other.DiscNumber;
        DiscCount = other.DiscCount;
        Compilation = other.Compilation;
        SortTitle = other.SortTitle;
        SortArtist = other.SortArtist;
        SortAlbumArtist = other.SortAlbumArtist;
        SortAlbum = other.SortAlbum;
        InvalidateCaches();
    }

    /// <summary>Copies what a re-scan of the file learns: tags and audio properties, but not ratings or play counts.</summary>
    public void CopyFileDataFrom(Track scanned)
    {
        if (Episode is null) CopyTagsFrom(scanned);   // an episode's names come from its feed
        FileSize = scanned.FileSize;
        FileModifiedUtc = scanned.FileModifiedUtc;
        HasEmbeddedArtwork = scanned.HasEmbeddedArtwork;
        DurationMs = scanned.DurationMs;
        Bitrate = scanned.Bitrate;
        SampleRate = scanned.SampleRate;
        BitsPerSample = scanned.BitsPerSample;
        Channels = scanned.Channels;
        Format = scanned.Format;
        SoundCheckDb = scanned.SoundCheckDb;
        AlbumGainDb = scanned.AlbumGainDb;
        TrackPeak = scanned.TrackPeak;
        AlbumPeak = scanned.AlbumPeak;
        LyricsHash = scanned.LyricsHash;
        // Ratings are never imported from the file here: a file's rating is read only for songs newly added to the library.
    }
}
