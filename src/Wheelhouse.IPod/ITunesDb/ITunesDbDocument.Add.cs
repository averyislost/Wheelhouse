// Ported from iOpenPod (src/iPodDB/library/_track_writing.py edit_track, _reconcile.py reconcile,
// _resolve_write.py identity allocation, _hidden_writing.py _composers, media.py prepared_audio,
// device_time.py unix_to_mac), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>How a song's audio is encoded (iOpenPod's AudioEncoding). Sets the MHIT codec fields.</summary>
public enum IpodAudioEncoding { Mp3, Aac, Alac, Wav, Aiff }

/// <summary>iOpenPod's app/media/audio_formats.py: file extension and the iPod's "kind" text per encoding.</summary>
public static class IpodAudioFormats
{
    public static string Extension(IpodAudioEncoding e) => e switch
    {
        IpodAudioEncoding.Mp3 => "mp3", IpodAudioEncoding.Aac or IpodAudioEncoding.Alac => "m4a",
        IpodAudioEncoding.Wav => "wav", IpodAudioEncoding.Aiff => "aiff", _ => throw new ArgumentOutOfRangeException(nameof(e)),
    };

    public static string Kind(IpodAudioEncoding e) => e switch
    {
        IpodAudioEncoding.Mp3 => "MPEG audio file", IpodAudioEncoding.Aac => "AAC audio file",
        IpodAudioEncoding.Alac => "Apple Lossless audio file", IpodAudioEncoding.Wav => "WAV audio file",
        IpodAudioEncoding.Aiff => "AIFF audio file", _ => throw new ArgumentOutOfRangeException(nameof(e)),
    };
}

/// <summary>
/// A song to add to the iPod. Field meanings follow iOpenPod's Track/TrackMetadata. Dates are Unix seconds
/// (0 = not set). <see cref="Location"/> is the file's path on the iPod, e.g. "iPod_Control/Music/F07/WHAB.mp3".
/// <see cref="Playlists"/> are persistent playlist ids (mhyp @0x1C) the song should also be appended to.
/// </summary>
public sealed record NewIpodTrack
{
    public required string Title { get; init; }
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string Genre { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Composer { get; init; } = "";
    public string Comment { get; init; } = "";
    public string Grouping { get; init; } = "";
    public string SortTitle { get; init; } = "";
    public string SortArtist { get; init; } = "";
    public string SortAlbum { get; init; } = "";
    public string SortAlbumArtist { get; init; } = "";
    public string SortComposer { get; init; } = "";
    /// <summary>Kind text shown by the iPod, e.g. "MPEG audio file". Empty = <see cref="IpodAudioFormats.Kind"/>.</summary>
    public string FileFormat { get; init; } = "";
    public required string Location { get; init; }
    public required IpodAudioEncoding Encoding { get; init; }

    public uint LengthMs { get; init; }
    public uint SizeBytes { get; init; }
    public uint BitrateKbps { get; init; }
    public uint SampleRateHz { get; init; }
    public bool VariableBitrate { get; init; }
    public uint Year { get; init; }
    public uint TrackNumber { get; init; }
    public uint TotalTracks { get; init; }
    public uint DiscNumber { get; init; }
    public uint TotalDiscs { get; init; }
    public bool Compilation { get; init; }
    /// <summary>0–100 (20 per star).</summary>
    public byte Rating { get; init; }
    public ushort Bpm { get; init; }
    /// <summary>Sound Check gain in dB (null = none).</summary>
    public double? NormalizationGainDb { get; init; }
    public long DateAdded { get; init; }
    public long LastModified { get; init; }
    public long ReleaseDate { get; init; }
    public uint Pregap { get; init; }
    public ulong SampleCount { get; init; }
    public uint Postgap { get; init; }
    public bool Gapless { get; init; }
    public bool GaplessAlbum { get; init; }
    public IReadOnlyList<ulong> Playlists { get; init; } = [];
    /// <summary>Plays already counted for this song (a song carried over from another library). 0 = none.</summary>
    public uint PlayCount { get; init; }
    /// <summary>Unix seconds of the last play; 0 = never.</summary>
    public long LastPlayed { get; init; }
    public uint SkipCount { get; init; }
    /// <summary>Unix seconds of the last skip; 0 = never.</summary>
    public long LastSkipped { get; init; }
    /// <summary>The song file carries lyrics (MHIT lyrics flag).</summary>
    public bool HasLyrics { get; init; }

    /// <summary>Audiobooks and podcasts carry on where they were left and stay out of Shuffle; podcasts go in the Podcasts menu.</summary>
    public IpodMediaKind Kind { get; init; }
    /// <summary>Where to carry on, in ms (0 = from the start).</summary>
    public uint BookmarkMs { get; init; }
    /// <summary>The podcast's name (<see cref="Album"/> is the same).</summary>
    public string Show { get; init; } = "";
    public string Description { get; init; } = "";
    public string Subtitle { get; init; } = "";
    /// <summary>What the feed calls this episode for good.</summary>
    public string PodcastGuid { get; init; } = "";
    /// <summary>The podcast's feed address.</summary>
    public string PodcastFeed { get; init; } = "";
    public uint SeasonNumber { get; init; }
    public uint EpisodeNumber { get; init; }
}

/// <summary>What <see cref="ITunesDbDocument.AddTracks"/> assigned to one new song.</summary>
public sealed record AddedIpodTrack(uint TrackId, ulong PersistentId, string Location);

public sealed partial class ITunesDbDocument
{
    private const int NewMhitHeaderSize = 0x270;            // MHIT default header size (database_version unknown)
    private const long MacEpochUnixOffset = 2082844800;
    private const int OffSkipCount = 0x98, OffLastSkipped = 0xA0;

    /// <summary>
    /// Add songs the way iOpenPod's Library write does: each gets a new MHIT (appended to the track list), the
    /// master playlist is rebuilt in track order, requested playlists get a new entry at the end, master browse
    /// indexes are rebuilt, and a type-3-only database gains its dataset-2 companion. The audio files themselves
    /// must be copied to <see cref="NewIpodTrack.Location"/> separately (before the database is swapped in).
    /// Dates use <paramref name="deviceZone"/> (the iPod's time zone); without one, the fixed offset stored in the
    /// database header (mhbd @0x6C), as iOpenPod does when it has no better evidence.
    /// </summary>
    public IReadOnlyList<AddedIpodTrack> AddTracks(IReadOnlyList<NewIpodTrack> tracks, TimeZoneInfo? deviceZone = null) =>
        Apply([], [], tracks, [], deviceZone).Added;

    /// <summary>
    /// structural_tracks: the master lists every track in MHIT order (keeping each track's existing MHIP), then any
    /// retained items for tracks the database doesn't know, with positions renumbered.
    /// </summary>
    private void RebuildMaster(Chunk row, HashSet<uint> originalIds, List<Chunk> newItems)
    {
        var source = row.ChildrenWith("mhip").ToList();
        var ids = source.Select(TrackIdOf).ToList();
        if (ids.Distinct().Count() != ids.Count || source.Any(IsGroup))
            throw new InvalidOperationException("The master playlist has duplicate or grouped entries that can't be safely rebuilt.");
        var byTrack = source.ToDictionary(TrackIdOf);
        var items = new List<Chunk>();
        foreach (var t in Tracks)
        {
            if (!byTrack.TryGetValue(t.U32(0x10), out var ip))
            {
                ip = NewMhip(t.U32(0x10), t.U64(0x70));
                newItems.Add(ip);
            }
            items.Add(ip);
        }
        items.AddRange(source.Where(ip => !originalIds.Contains(TrackIdOf(ip))));
        for (var i = 0; i < items.Count; i++) SetItemPosition(items[i], (uint)i);
        var metadata = row.Children.Where(c => c.Marker != "mhip").ToList();
        row.Children.Clear();
        row.Children.AddRange(metadata);
        row.Children.AddRange(items);
    }

    // ---------- MHIT creation (edit_track with no prior record) ----------

    private static readonly (int Type, Func<NewIpodTrack, string> Get)[] TrackText =
    [
        (MhodType.Title, t => t.Title), (MhodType.Artist, t => t.Artist), (MhodType.Album, t => t.Album),
        (MhodType.Genre, t => t.Genre), (MhodType.Show, t => t.Show), (MhodType.Episode, _ => ""),
        (MhodType.AlbumArtist, t => t.AlbumArtist),
    ];

    // METADATA_TEXT order; written only when not empty.
    private static readonly (int Type, Func<NewIpodTrack, string> Get)[] MetadataText =
    [
        (MhodType.Location, t => EncodeLocation(t.Location)), (MhodType.Comment, t => t.Comment),
        (MhodType.Composer, t => t.Composer), (MhodType.Grouping, t => t.Grouping),
        (MhodType.Description, t => t.Description), (MhodType.PodcastGuid, t => t.PodcastGuid),
        (MhodType.PodcastRssUrl, t => t.PodcastFeed), (MhodType.Subtitle, t => t.Subtitle),
        (MhodType.SortArtist, t => t.SortArtist), (MhodType.SortTitle, t => t.SortTitle),
        (MhodType.SortAlbum, t => t.SortAlbum), (MhodType.SortAlbumArtist, t => t.SortAlbumArtist),
        (MhodType.SortComposer, t => t.SortComposer),
        (MhodType.FileType, t => t.FileFormat.Length > 0 ? t.FileFormat : IpodAudioFormats.Kind(t.Encoding)),
    ];

    private Chunk NewMhit(NewIpodTrack t, uint trackId, ulong persistentId, TimeZoneInfo? zone, TimeSpan fallback)
    {
        var m = Chunk.Create("mhit", NewSongRecordSize);
        // MhitHeader defaults
        m.SetU32(0x14, 1);          // record_class
        m.SetU16(0x7E, 0xFFFF);     // av_flag
        void Default(int at, int size, ulong value) { if (at + size <= m.Header.Length) Write(m, at, size, value); }   // newer records only
        Default(0xB2, 1, 2);            // not_played_flag
        Default(0xD0, 4, 1);            // media_type: audio
        Default(0x168, 4, 1);
        Default(0x197, 1, 1);
        Default(0x1EC, 4, 1);
        Default(0x20C, 4, 2);

        m.SetU32(0x10, trackId);
        m.SetU64(0x70, persistentId);
        Default(0xA8, 8, persistentId);   // db_track_id_2

        foreach (var (type, get) in TrackText) m.Children.Add(Chunk.NewStringMhod(type, get(t)));
        foreach (var (type, get) in MetadataText)
        {
            var value = get(t);
            if (value.Length > 0 && (type != MhodType.Location || t.Location.Length > 0))
                m.Children.Add(type is MhodType.PodcastGuid or MhodType.PodcastRssUrl ? Chunk.NewUrlMhod(type, value) : Chunk.NewStringMhod(type, value));
        }
        Put(m, OffSeason, 4, t.SeasonNumber);
        Put(m, OffEpisode, 4, t.EpisodeNumber);
        m.SetU32(OffBookmark, t.BookmarkMs);
        if (t.Kind != IpodMediaKind.Music)
            foreach (var (at, size, value) in KindFields(t.Kind, 0)) Put(m, at, size, value);

        m.SetU32(0x28, t.LengthMs);
        m.SetU32(0x34, t.Year);
        m.SetU32(0x2C, t.TrackNumber);
        m.SetU32(0x24, t.SizeBytes);
        m.SetU32(0x38, t.BitrateKbps);
        m.SetU8(0x1F, t.Rating);
        m.SetU8(0x1C, (byte)(t.VariableBitrate ? 1 : 0));
        m.SetU8(0x1E, (byte)(t.Compilation ? 1 : 0));
        m.SetU32(0x30, t.TotalTracks);
        m.SetU32(0x5C, t.DiscNumber);
        m.SetU32(0x60, t.TotalDiscs);
        m.SetU16(0x7A, t.Bpm);
        Put(m, 0xB8, 4, t.Pregap);
        Put(m, 0xBC, 8, t.SampleCount);
        Put(m, 0xC8, 4, t.Postgap);
        Put(m, 0x100, 2, t.Gapless ? 1UL : 0);
        Put(m, 0x102, 2, t.GaplessAlbum ? 1UL : 0);

        m.SetU32(0x20, UnixToMac(t.LastModified, zone, fallback));
        m.SetU32(0x68, UnixToMac(t.DateAdded, zone, fallback));
        m.SetU32(0x8C, UnixToMac(t.ReleaseDate, null, TimeSpan.Zero));     // release dates are UTC

        if (t.SampleRateHz != 0)
        {
            m.SetU32(0x3C, t.SampleRateHz << 16);
            BinaryPrimitives.WriteSingleLittleEndian(m.Header.AsSpan(0x88), t.SampleRateHz);
        }
        if (t.PlayCount > 0)
        {
            // Deliberate: iOpenPod takes this from metadata.played; Wheelhouse has no separate "played" fact, so a song
            // with plays counts as played.
            m.SetU32(OffPlayCount, t.PlayCount);
            Default(OffNotPlayed, 1, 1);   // played (the default 2 means not played)
        }
        if (t.LastPlayed != 0) m.SetU32(OffLastPlayed, UnixToMac(t.LastPlayed, zone, fallback));
        if (t.SkipCount > 0) m.SetU32(OffSkipCount, t.SkipCount);
        if (t.LastSkipped != 0) Put(m, OffLastSkipped, 4, UnixToMac(t.LastSkipped, zone, fallback));
        if (t.HasLyrics) Put(m, OffLyricsFlag, 1, 1);
        m.SetU8(0x78, 0);   // checked_flag: 0 = checked
        if (t.NormalizationGainDb is { } db)
        {
            var encoded = Math.Round(1000 * Math.Pow(10, -db / 10));
            if (!(encoded > 0 && encoded <= uint.MaxValue)) throw new ArgumentException("Sound Check gain is out of range.");
            m.SetU32(0x4C, (uint)encoded);
        }

        // sort_mhod_indicators: bit 0 = sort override present (title, album, artist, album artist, composer, show).
        string[] sorts = [t.SortTitle, t.SortAlbum, t.SortArtist, t.SortAlbumArtist, t.SortComposer, ""];
        for (var i = 0; i < sorts.Length; i++) Put(m, 0x134 + i, 1, sorts[i].Length > 0 ? 1UL : 0);

        // prepared_audio
        var (code, mp3, av, mpeg) = Codec(t.Encoding);
        m.SetU32(0x18, code);
        m.SetU8(0x1D, (byte)mp3);
        m.SetU16(0x7E, (ushort)av);
        m.SetU16(0x90, (ushort)mpeg);
        // 0xF8, gapless_audio_payload_size, stays 0: not measured
        Default(0x12C, 4, t.SizeBytes);   // size_2
        return m;
    }

    /// <summary>A relative song path on the iPod like "iPod_Control/Music/F07/WHAB.mp3" ('/' separators, no "." or "..").</summary>
    private static bool IsValidIpodLocation(string? location) =>
        !string.IsNullOrEmpty(location) && !location.Contains(':') && !location.Contains('\\') && !location.StartsWith('/')
        && !location.Split('/').Any(p => p is "" or "." or "..");

    /// <summary>How the iTunesDB stores a location: ":" + path with '/' → ':' (":iPod_Control:Music:F07:WHAB.mp3").</summary>
    private static string EncodeLocation(string location) => ":" + location.Replace('/', ':');

    /// <summary>
    /// Without the iPod's time zone, dates use the fixed UTC offset stored in the database header (mhbd @0x6C), as
    /// iOpenPod does when it has no better evidence; an implausible value counts as UTC.
    /// </summary>
    public TimeSpan HeaderTimeZoneOffset
    {
        get
        {
            var headerOffset = (int)Root.U32(0x6C);
            return TimeSpan.FromSeconds(headerOffset is > -86400 and < 86400 ? headerOffset : 0);
        }
    }

    /// <summary>unix_to_mac: Unix seconds → the iPod's 1904-based local calendar seconds (0 stays 0).</summary>
    public static uint UnixToMac(long unix, TimeZoneInfo? zone, TimeSpan fallbackOffset)
    {
        if (unix == 0) return 0;
        // MIN/MAX_LOCAL_UNIX_TIME keep the local calendar value inside the 32-bit Mac range.
        var bounded = Math.Clamp(unix, 1 - MacEpochUnixOffset - 86399, uint.MaxValue - MacEpochUnixOffset + 86399);
        var instant = DateTimeOffset.FromUnixTimeSeconds(bounded);
        var offset = zone?.GetUtcOffset(instant) ?? fallbackOffset;
        var encoded = bounded + (long)offset.TotalSeconds + MacEpochUnixOffset;
        return (uint)Math.Clamp(encoded, 1, uint.MaxValue);
    }
}
