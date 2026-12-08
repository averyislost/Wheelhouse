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
}

/// <summary>What <see cref="ITunesDbDocument.AddTracks"/> assigned to one new song.</summary>
public sealed record AddedIpodTrack(uint TrackId, ulong PersistentId, string Location);

public sealed partial class ITunesDbDocument
{
    private const int NewMhitHeaderSize = 0x270;            // MHIT default header size (database_version unknown)
    private const long MacEpochUnixOffset = 2082844800;

    /// <summary>
    /// Add songs the way iOpenPod's Library write does: each gets a new MHIT (appended to the track list), the
    /// master playlist is rebuilt in track order, requested playlists get a new entry at the end, master browse
    /// indexes are rebuilt, and a type-3-only database gains its dataset-2 companion. The audio files themselves
    /// must be copied to <see cref="NewIpodTrack.Location"/> separately (before the database is swapped in).
    /// Dates use <paramref name="deviceZone"/> (the iPod's time zone); without one, the fixed offset stored in the
    /// database header (mhbd @0x6C), as iOpenPod does when it has no better evidence.
    /// </summary>
    public IReadOnlyList<AddedIpodTrack> AddTracks(IReadOnlyList<NewIpodTrack> tracks, TimeZoneInfo? deviceZone = null)
    {
        RequireSupportedLayout();
        if (tracks.Count == 0) return [];
        var mhlt = Datasets(1).FirstOrDefault()?.Children.FirstOrDefault()
            ?? throw new NotSupportedException("This database has no track list.");
        var playlistRows = PlaylistRows(3).Where(p => IsVisible(p.Kind, p.Row)).ToDictionary(p => p.Row.U64(0x1C), p => p.Row);
        foreach (var t in tracks)
        {
            if (string.IsNullOrEmpty(t.Location) || t.Location.Contains(':') || t.Location.Contains('\\')
                || t.Location.StartsWith('/') || t.Location.Split('/').Any(p => p is "" or "." or ".."))
                throw new ArgumentException($"\"{t.Location}\" isn't a valid iPod file location (like iPod_Control/Music/F07/WHAB.mp3).");
            // iOpenPod's prepared-media checks.
            if (t.SizeBytes == 0) throw new ArgumentException($"\"{t.Title}\": the song file can't be empty.");
            if (t.LengthMs == 0) throw new ArgumentException($"\"{t.Title}\": songs need a positive duration.");
            if (t.SampleRateHz == 0) throw new ArgumentException($"\"{t.Title}\": songs need a positive sample rate.");
            if (t.Rating > 100) throw new ArgumentException("Rating must be between 0 and 100.");
            foreach (var pid in t.Playlists)
                if (!playlistRows.TryGetValue(pid, out var row)) throw new ArgumentException($"There's no visible playlist {pid:X16}.");
                else if (row.ChildrenWith("mhip").Any(IsGroup) || (KindFlags(row) & 0x101) != 0)
                    throw new NotSupportedException("Adding songs to podcast or folder playlists isn't ported yet.");
        }

        var originalIds = Tracks.Select(t => t.U32(0x10)).ToHashSet();
        var occurrences = OccurrenceAllocator();
        EnsureCompanion(occurrences);

        // Identities (_resolve_write): track ids max+1 over every MHIT; persistent ids over db_track_id and its copy.
        var trackIds = new Allocator(AllMhits.Select(m => (ulong)m.U32(0x10)), 32);
        var persistentIds = new Allocator(AllMhits.SelectMany(m => new[] { m.U64(0x70), m.U64(0xA8) }), 64);
        var headerOffset = (int)Root.U32(0x6C);
        var fallback = TimeSpan.FromSeconds(headerOffset is > -86400 and < 86400 ? headerOffset : 0);
        var added = new List<(NewIpodTrack Spec, Chunk Mhit)>();
        foreach (var spec in tracks)
        {
            var mhit = NewMhit(spec, (uint)trackIds.Take(), persistentIds.Take(), deviceZone, fallback);
            mhlt.Children.Add(mhit);
            added.Add((spec, mhit));
        }

        var newItems = new List<Chunk>();
        foreach (var (kind, row) in PlaylistRows(3))
            if (IsMaster(kind, row)) RebuildMaster(row, originalIds, newItems);
        foreach (var (spec, mhit) in added)
            foreach (var pid in spec.Playlists)
            {
                var ip = NewMhip(mhit.U32(0x10), mhit.U64(0x70));
                playlistRows[pid].Children.Add(ip);
                newItems.Add(ip);
            }
        foreach (var pid in added.SelectMany(a => a.Spec.Playlists).Distinct())
        {
            uint position = 0;
            foreach (var ip in playlistRows[pid].ChildrenWith("mhip")) SetItemPosition(ip, position++);
        }

        RebuildMasterIndexes(3);
        AssignComposerIds(added.Select(a => a.Mhit).ToList());
        // New occurrences get private native identities in document order.
        var fresh = newItems.ToHashSet();
        foreach (var ip in Root.ChildrenWith("mhsd").SelectMany(Rows).SelectMany(r => r.ChildrenWith("mhip")))
            if (fresh.Contains(ip)) ip.SetU64(0x3C, occurrences.Take());
        SynchronizeCompanion();
        return added.Select(a => new AddedIpodTrack(a.Mhit.U32(0x10), a.Mhit.U64(0x70), a.Spec.Location)).ToList();
    }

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
        (MhodType.Genre, t => t.Genre), (MhodType.Show, _ => ""), (MhodType.Episode, _ => ""),
        (MhodType.AlbumArtist, t => t.AlbumArtist),
    ];

    // METADATA_TEXT order; written only when not empty.
    private static readonly (int Type, Func<NewIpodTrack, string> Get)[] MetadataText =
    [
        (MhodType.Location, t => ":" + t.Location.Replace('/', ':')), (MhodType.Comment, t => t.Comment),
        (MhodType.Composer, t => t.Composer), (MhodType.Grouping, t => t.Grouping),
        (MhodType.SortArtist, t => t.SortArtist), (MhodType.SortTitle, t => t.SortTitle),
        (MhodType.SortAlbum, t => t.SortAlbum), (MhodType.SortAlbumArtist, t => t.SortAlbumArtist),
        (MhodType.SortComposer, t => t.SortComposer),
        (MhodType.FileType, t => t.FileFormat.Length > 0 ? t.FileFormat : IpodAudioFormats.Kind(t.Encoding)),
    ];

    private static Chunk NewMhit(NewIpodTrack t, uint trackId, ulong persistentId, TimeZoneInfo? zone, TimeSpan fallback)
    {
        var m = Chunk.Create("mhit", NewMhitHeaderSize);
        // MhitHeader defaults
        m.SetU32(0x14, 1);          // record_class
        m.SetU16(0x7E, 0xFFFF);     // av_flag
        m.SetU8(0xB2, 2);           // not_played_flag
        m.SetU32(0xD0, 1);          // media_type: audio
        m.SetU32(0x168, 1);
        m.SetU8(0x197, 1);
        m.SetU32(0x1EC, 1);
        m.SetU32(0x20C, 2);

        m.SetU32(0x10, trackId);
        m.SetU64(0x70, persistentId);
        m.SetU64(0xA8, persistentId);   // db_track_id_2

        foreach (var (type, get) in TrackText) m.Children.Add(Chunk.NewStringMhod(type, get(t)));
        foreach (var (type, get) in MetadataText)
        {
            var value = get(t);
            if (value.Length > 0 && (type != MhodType.Location || t.Location.Length > 0)) m.Children.Add(Chunk.NewStringMhod(type, value));
        }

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
        m.SetU32(0xB8, t.Pregap);
        m.SetU64(0xBC, t.SampleCount);
        m.SetU32(0xC8, t.Postgap);
        m.SetU16(0x100, (ushort)(t.Gapless ? 1 : 0));
        m.SetU16(0x102, (ushort)(t.GaplessAlbum ? 1 : 0));

        m.SetU32(0x20, UnixToMac(t.LastModified, zone, fallback));
        m.SetU32(0x68, UnixToMac(t.DateAdded, zone, fallback));
        m.SetU32(0x8C, UnixToMac(t.ReleaseDate, null, TimeSpan.Zero));     // release dates are UTC

        if (t.SampleRateHz != 0)
        {
            m.SetU32(0x3C, t.SampleRateHz << 16);
            BinaryPrimitives.WriteSingleLittleEndian(m.Header.AsSpan(0x88), t.SampleRateHz);
        }
        m.SetU8(0x78, 0);   // checked_flag: 0 = checked
        if (t.NormalizationGainDb is { } db)
        {
            var encoded = Math.Round(1000 * Math.Pow(10, -db / 10));
            if (!(encoded > 0 && encoded <= uint.MaxValue)) throw new ArgumentException("Sound Check gain is out of range.");
            m.SetU32(0x4C, (uint)encoded);
        }

        // sort_mhod_indicators: bit 0 = sort override present (title, album, artist, album artist, composer, show).
        string[] sorts = [t.SortTitle, t.SortAlbum, t.SortArtist, t.SortAlbumArtist, t.SortComposer, ""];
        for (var i = 0; i < sorts.Length; i++) m.SetU8(0x134 + i, (byte)(sorts[i].Length > 0 ? 1 : 0));

        // prepared_audio
        var (code, mp3, av, mpeg) = t.Encoding switch
        {
            IpodAudioEncoding.Mp3 => ("MP3 ", 1, 0xFFFF, 12),
            IpodAudioEncoding.Aac => ("M4A ", 0, 0xFFFF, 51),
            IpodAudioEncoding.Alac => ("M4A ", 0, 0xFFFF, 0),
            IpodAudioEncoding.Wav => ("WAV ", 0, 0, 0),
            IpodAudioEncoding.Aiff => ("AIFF", 0, 0, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(t)),
        };
        m.SetU32(0x18, BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(code)));
        m.SetU8(0x1D, (byte)mp3);
        m.SetU16(0x7E, (ushort)av);
        m.SetU16(0x90, (ushort)mpeg);
        m.SetU64(0xF8, 0);              // gapless_audio_payload_size: not measured
        m.SetU32(0x12C, t.SizeBytes);   // size_2
        return m;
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

    // ---------- composer ids (_hidden_writing._composers) ----------

    private void AssignComposerIds(List<Chunk> newMhits)
    {
        static string? LastString(Chunk mhit, int type) =>
            mhit.ChildrenWith("mhod").Where(m => m.MhodType == type).Select(m => m.StringValue()).LastOrDefault(s => s is not null);

        var fresh = newMhits.ToHashSet();
        var candidates = new Dictionary<string, SortedSet<uint>>();
        foreach (var t in AllMhits.Where(t => !fresh.Contains(t)))
            if (t.U32(0x1F4) is var id and not 0 && LastString(t, MhodType.Composer) is { Length: > 0 } c)
            {
                var key = BrowseIndex.CaseFold(c);
                if (!candidates.TryGetValue(key, out var set)) candidates[key] = set = new();
                set.Add(id);
            }
        var allocator = new Allocator(AllMhits.SelectMany(t => new ulong[] { t.U32(0x120), t.U32(0x1E0), t.U32(0x1F4) }), 32);
        foreach (var t in newMhits)
        {
            var key = BrowseIndex.CaseFold(LastString(t, MhodType.Composer) ?? "");
            var value = candidates.TryGetValue(key, out var options) && options.Count > 0 ? options.Min : 0u;
            if (key.Length > 0 && value == 0)
            {
                value = (uint)allocator.Take();
                candidates[key] = [value];
            }
            t.SetU32(0x1F4, value);
        }
    }
}
