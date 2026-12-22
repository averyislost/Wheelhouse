// Ported from iOpenPod (src/iPodDB/iTunesDB/shared/chunk_defs), Copyright (C) 2025-2026 John Gibbons,
// GPL-3.0-or-later. Field offsets and meanings follow iOpenPod's chunk definitions.

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>A parsed iTunesDB: the root header plus its tracks and playlists (read-only view).</summary>
public sealed class ITunesDatabase
{
    public required ITunesDbHeader Header { get; init; }
    /// <summary>Dataset types in file order (1 tracks, 2 playlists, 3 podcast playlists, 4 albums, 5 smart lists, …).</summary>
    public required IReadOnlyList<int> DatasetTypes { get; init; }
    public required IReadOnlyList<IpodTrack> Tracks { get; init; }
    /// <summary>Playlists from datasets 2, 3 and 5, in file order. <see cref="IpodPlaylist.Dataset"/> says which.</summary>
    public required IReadOnlyList<IpodPlaylist> Playlists { get; init; }
    public required IReadOnlyList<IpodAlbumItem> Albums { get; init; }

    /// <summary>The master playlist ("the iPod's whole library"), if present.</summary>
    public IpodPlaylist? Master => Playlists.FirstOrDefault(p => p.IsMaster && p.Dataset == 2)
                                   ?? Playlists.FirstOrDefault(p => p.IsMaster);
}

/// <summary>MHBD root header fields (offsets per iOpenPod's mhbd.py).</summary>
public sealed record ITunesDbHeader(
    int HeaderSize,
    int TotalLength,
    uint Version,
    ulong DbId,
    ushort HashingScheme,
    byte[] Hash58,
    ulong DbPersistentId,
    int TimezoneOffsetSeconds,
    string Language);

/// <summary>One MHIT track record. Calendar fields are raw 1904-based device words; see <see cref="MacTime"/>.</summary>
public sealed class IpodTrack
{
    public int SourceOffset { get; init; }
    public int HeaderSize { get; init; }
    public uint TrackId { get; init; }
    public ulong DbTrackId { get; init; }
    public uint FileTypeCode { get; init; }
    public bool Compilation { get; init; }
    /// <summary>0–100 in steps of 20 (stars × 20).</summary>
    public byte Rating { get; init; }
    public uint LastModifiedRaw { get; init; }
    public uint Size { get; init; }
    /// <summary>Length in milliseconds.</summary>
    public uint LengthMs { get; init; }
    public uint TrackNumber { get; init; }
    public uint TotalTracks { get; init; }
    public uint Year { get; init; }
    public uint Bitrate { get; init; }
    /// <summary>Sample rate in Hz (stored as Hz × 0x10000 in the file).</summary>
    public uint SampleRate { get; init; }
    public int Volume { get; init; }
    public uint SoundCheck { get; init; }
    public uint PlayCount { get; init; }
    public uint LastPlayedRaw { get; init; }
    public uint DiscNumber { get; init; }
    public uint TotalDiscs { get; init; }
    public uint DateAddedRaw { get; init; }
    public uint BookmarkMs { get; init; }
    public ushort Bpm { get; init; }
    public ushort ArtworkCount { get; init; }
    public uint SkipCount { get; init; }
    public uint LastSkippedRaw { get; init; }
    public bool HasArtwork { get; init; }
    /// <summary>MHIT lyrics flag (+0xB0) bit 0: the song file carries lyrics.</summary>
    public bool HasLyrics { get; init; }
    public uint Pregap { get; init; }
    public ulong SampleCount { get; init; }
    public uint Postgap { get; init; }
    public uint MediaType { get; init; }
    public IpodMediaKind Kind => ITunesDbDocument.KindOf(MediaType, podcastFlag: false);
    public uint GaplessTrackFlag { get; init; }
    public uint GaplessAlbumFlag { get; init; }
    public uint AlbumId { get; init; }
    public uint ArtworkIdRef { get; init; }

    /// <summary>All string MHODs on this track keyed by MHOD type (see <see cref="MhodType"/>).</summary>
    public required IReadOnlyDictionary<int, string> Strings { get; init; }

    public string? Title => Get(MhodType.Title);
    public string? Artist => Get(MhodType.Artist);
    public string? Album => Get(MhodType.Album);
    public string? AlbumArtist => Get(MhodType.AlbumArtist);
    public string? Genre => Get(MhodType.Genre);
    public string? Composer => Get(MhodType.Composer);
    public string? Comment => Get(MhodType.Comment);
    public string? FileTypeName => Get(MhodType.FileType);
    /// <summary>iPod-style path such as ":iPod_Control:Music:F01:ABCD.mp3".</summary>
    public string? Location => Get(MhodType.Location);

    public DateTime? DateAdded => MacTime.ToDateTime(DateAddedRaw);
    public DateTime? LastPlayed => MacTime.ToDateTime(LastPlayedRaw);
    public DateTime? LastSkipped => MacTime.ToDateTime(LastSkippedRaw);

    private string? Get(int type) => Strings.TryGetValue(type, out var s) ? s : null;
}

/// <summary>What a playlist on the iPod is. Wheelhouse can change only ordinary ones, and delete ordinary and smart ones.</summary>
public enum IpodPlaylistKind { Ordinary, Smart, Genius, Podcasts, Folder }

/// <summary>One MHYP playlist (regular, podcast or smart list).</summary>
public sealed class IpodPlaylist
{
    public int SourceOffset { get; init; }
    public int Dataset { get; init; }
    public bool IsMaster { get; init; }
    public ulong PlaylistId { get; init; }
    public ulong ParentFolderId { get; init; }
    public uint SortOrder { get; init; }
    public uint TimestampRaw { get; init; }
    public bool HasSmartRules { get; init; }
    public required string? Name { get; init; }
    public required IReadOnlyList<IpodPlaylistItem> Items { get; init; }
    /// <summary>MHOD types present on the playlist (50/51 = smart, 52/53 = library indexes, 100 = column data, …).</summary>
    public required IReadOnlyList<int> MhodTypes { get; init; }
    public IpodPlaylistKind Kind { get; init; }
    /// <summary>One of the iPod's own menu entries (Music, Movies, …) or Genius Mixes rather than a playlist someone made.</summary>
    public bool IsBuiltIn { get; init; }
}

/// <summary>One MHIP row: a track reference, or (podcasts) a group header.</summary>
public sealed record IpodPlaylistItem(uint TrackId, bool IsGroup, uint GroupId, uint Position);

/// <summary>One MHIA album record (dataset 4).</summary>
public sealed record IpodAlbumItem(uint AlbumId, string? Album, string? Artist, string? SortArtist);

/// <summary>Known MHOD (data object) types. Names follow iOpenPod's MHOD_DEFINITIONS.</summary>
public static class MhodType
{
    public const int Title = 1, Location = 2, Album = 3, Artist = 4, Genre = 5, FileType = 6, EqSetting = 7,
        Comment = 8, Category = 9, Lyrics = 10, Composer = 12, Grouping = 13, Description = 14,
        PodcastGuid = 15, PodcastRssUrl = 16, ChapterData = 17, Subtitle = 18, Show = 19, Episode = 20,
        TvNetwork = 21, AlbumArtist = 22, SortArtist = 23, Keywords = 24, ShowLocale = 25, StoreAssetInfo = 26,
        SortTitle = 27, SortAlbum = 28, SortAlbumArtist = 29, SortComposer = 30, SortShow = 31,
        ContentProvider = 37, Copyright = 39, EncodingQuality = 42, PurchaseAccount = 43, PurchaserName = 44,
        SmartPrefs = 50, SmartRules = 51, LibraryIndex = 52, LibraryJumpTable = 53, GeniusSeed = 54,
        PlaylistPlist = 55, PlaylistPosition = 100, PlaylistSettings = 102,
        AlbumItemAlbum = 200, AlbumItemArtist = 201, AlbumItemSortArtist = 202, AlbumItemPodcastUrl = 203,
        AlbumItemShow = 204, ArtistItemArtist = 300;

    /// <summary>MHOD types whose payload is the standard string layout (prefix + UTF-16/UTF-8 text).</summary>
    public static bool IsString(int type) => type switch
    {
        >= 1 and <= 10 => true,
        12 or 13 or 14 => true,
        >= 18 and <= 31 => true,
        37 or 39 or 42 or 43 or 44 => true,
        >= 200 and <= 204 => true,
        300 => true,
        _ => false,
    };
}

/// <summary>
/// iPod calendar words: seconds since 1904-01-01 in the device's local civil time (no time zone stored).
/// Zero means "never/unknown".
/// </summary>
public static class MacTime
{
    private static readonly DateTime Epoch = new(1904, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    public static DateTime? ToDateTime(uint raw) => raw is 0 or 0xFFFFFFFF ? null : Epoch.AddSeconds(raw);

    private const long MacEpochUnixOffset = 2082844800;

    /// <summary>
    /// The inverse of <see cref="ITunesDbDocument.UnixToMac"/> (iOpenPod's device_time.interpret_mac): the iPod's local
    /// calendar seconds → Unix seconds (0 stays 0). With a time zone, a skipped local hour uses the offset from before
    /// the jump and a repeated hour reads as its earlier instant; without one, the fixed offset is used.
    /// Known difference: for a repeated hour iOpenPod picks the later instant when its UTC offset equals the database
    /// header's offset; Wheelhouse always picks the earlier one (as planned).
    /// </summary>
    public static long ToUnix(uint raw, TimeZoneInfo? zone, TimeSpan fallbackOffset)
    {
        if (raw == 0) return 0;
        var local = (long)raw - MacEpochUnixOffset;     // the wall-clock reading, counted as if it were UTC
        if (zone is null) return local - (long)fallbackOffset.TotalSeconds;
        var wall = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddSeconds(local);
        TimeSpan offset;
        if (zone.IsInvalidTime(wall))
            offset = zone.GetUtcOffset(DateTime.SpecifyKind(wall.AddDays(-1), DateTimeKind.Utc));   // skipped hour: before the jump
        else if (zone.IsAmbiguousTime(wall))
            offset = zone.GetAmbiguousTimeOffsets(wall).Max();                                       // repeated hour: earlier instant
        else
            offset = zone.GetUtcOffset(wall);
        return local - (long)offset.TotalSeconds;
    }

    public static uint FromDateTime(DateTime? value) =>
        value is { } v ? (uint)Math.Clamp((v - Epoch).TotalSeconds, 0, uint.MaxValue) : 0;
}

/// <summary>The bytes don't follow the iTunesDB layout (truncated, wrong marker, bad length).</summary>
public sealed class ITunesDbFormatException(string message) : Exception(message);
