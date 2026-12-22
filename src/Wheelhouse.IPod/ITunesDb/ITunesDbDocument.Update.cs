// Ported from iOpenPod (src/iPodDB/library/_track_writing.py edit_track/edit_text, _resolve_write.py _values,
// _reconcile.py reconcile, _playlist_datasets.py affected_datasets, _browse_index.py resolve_indexes,
// _hidden_writing.py reconcile_hidden/ensure_master_indexes/_composers, _write_preparation.py prepared media checks),
// Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using System.Text;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// Changes to one song already on the iPod. Null = unchanged. Dates are Unix seconds.
/// To point the song at a new audio file, give <see cref="Location"/>, <see cref="SizeBytes"/> and
/// <see cref="Encoding"/> together. Lyrics live inside the song file: set <see cref="HasLyrics"/> together with the
/// re-tagged file's new <see cref="SizeBytes"/>.
/// </summary>
public sealed record IpodTrackUpdate(uint TrackId)
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? Genre { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Composer { get; init; }
    public string? Comment { get; init; }
    public string? Grouping { get; init; }
    public string? SortTitle { get; init; }
    public string? SortArtist { get; init; }
    public string? SortAlbum { get; init; }
    public string? SortAlbumArtist { get; init; }
    public string? SortComposer { get; init; }
    public uint? Year { get; init; }
    public uint? TrackNumber { get; init; }
    public uint? TotalTracks { get; init; }
    public uint? DiscNumber { get; init; }
    public uint? TotalDiscs { get; init; }
    public bool? Compilation { get; init; }
    public ushort? Bpm { get; init; }
    /// <summary>0–100 (20 per star).</summary>
    public byte? Rating { get; init; }
    public uint? PlayCount { get; init; }
    public long? LastPlayed { get; init; }
    /// <summary>Sound Check gain in dB.</summary>
    public double? NormalizationGainDb { get; init; }
    /// <summary>Remove the Sound Check value.</summary>
    public bool ClearNormalization { get; init; }
    public bool? HasLyrics { get; init; }
    /// <summary>New audio file on the iPod, e.g. "iPod_Control/Music/F03/NEWA.mp3".</summary>
    public string? Location { get; init; }
    public uint? SizeBytes { get; init; }
    public IpodAudioEncoding? Encoding { get; init; }
    public uint? LengthMs { get; init; }
    public uint? BitrateKbps { get; init; }
    public uint? SampleRateHz { get; init; }
    public IpodMediaKind? Kind { get; init; }
    /// <summary>The podcast's name.</summary>
    public string? Show { get; init; }
    /// <summary>Where the iPod carries on, in ms (0 = from the start).</summary>
    public uint? BookmarkMs { get; init; }
}

public sealed partial class ITunesDbDocument
{
    // MHIT fields (iOpenPod's mhit.py offsets).
    private const int OffFiletype = 0x18, OffMp3Flag = 0x1D, OffCompilation = 0x1E, OffRating = 0x1F, OffSize = 0x24,
        OffLength = 0x28, OffTrackNumber = 0x2C, OffTotalTracks = 0x30, OffYear = 0x34, OffBitrate = 0x38,
        OffSampleRate1 = 0x3C, OffSoundCheck = 0x4C, OffPlayCount = 0x50, OffLastPlayed = 0x58, OffDiscNumber = 0x5C,
        OffTotalDiscs = 0x60, OffBpm = 0x7A, OffAvFlag = 0x7E, OffSampleRate2 = 0x88, OffMpegAudioType = 0x90,
        OffLyricsFlag = 0xB0, OffNotPlayed = 0xB2, OffGaplessPayload = 0xF8, OffSize2 = 0x12C, OffSortIndicators = 0x134,
        OffAlbumId = 0x120, OffArtistIdRef = 0x1E0, OffComposerId = 0x1F4;

    // Sort MHODs in sort_mhod_indicators byte order: title, album, artist, album artist, composer, show.
    private const string OlderFormat =
        "This song's record on the iPod is in an older format that can't store this change. " + NothingChanged;

    private static readonly int[] SortIndicatorTypes =
        [MhodType.SortTitle, MhodType.SortAlbum, MhodType.SortArtist, MhodType.SortAlbumArtist, MhodType.SortComposer, MhodType.SortShow];

    /// <summary>
    /// Edit songs already in the database the way iOpenPod's Library write does (edit_track with a prior record):
    /// only fields that differ from what's stored are written, text goes into the last MHOD of its type (or a new
    /// one), and anything else in the record keeps its exact bytes. When text that the iPod browses by changes, the
    /// master playlist's affected browse indexes are rebuilt, a type-3-only database gains its dataset-2 companion,
    /// and changed composers get composer ids. Dates use <paramref name="deviceZone"/> (the iPod's time zone);
    /// without one, the fixed offset stored in the database header, as <see cref="AddTracks"/> does.
    /// Call <see cref="MergePlayCounts"/> first if the iPod has a Play Counts file.
    /// </summary>
    public void UpdateTracks(IReadOnlyList<IpodTrackUpdate> updates, TimeZoneInfo? deviceZone = null) =>
        Apply([], updates, [], [], deviceZone);

    private void ValidateUpdate(IpodTrackUpdate u, Dictionary<uint, Chunk> byId, HashSet<uint> seen)
    {
        if (!byId.TryGetValue(u.TrackId, out var mhit)) throw new ArgumentException($"Song {u.TrackId} isn't on the iPod. {NothingChanged}");
        if (!seen.Add(u.TrackId)) throw new ArgumentException($"Song {u.TrackId} is changed more than once in one save. {NothingChanged}");
        if (u.Rating > 100) throw new ArgumentException($"A rating must be between 0 and 100. {NothingChanged}");
        if (u.NormalizationGainDb is { } db && (!double.IsFinite(db) || EncodeSoundCheck(db) is not (> 0 and <= uint.MaxValue)))
            throw new ArgumentException($"That volume adjustment (Sound Check) is too large. {NothingChanged}");
        if (u.NormalizationGainDb is not null && u.ClearNormalization)
            throw new ArgumentException($"Give a Sound Check volume adjustment or clear it, not both. {NothingChanged}");
        foreach (var text in new[] { u.Title, u.Artist, u.Album, u.Genre, u.AlbumArtist, u.Composer, u.Comment, u.Grouping,
                     u.SortTitle, u.SortArtist, u.SortAlbum, u.SortAlbumArtist, u.SortComposer, u.Location, u.Show })
            if (text is not null && !IsValidUtf16(text))
                throw new ArgumentException($"Song {u.TrackId}'s text contains a character the iPod can't store. {NothingChanged}");

        // needs_media: the file's own facts (location, size, length, bitrate, sample rate) only change together
        // with a new file (prepared media). Lyrics are the exception for size: re-tagging changes the file size.
        var differs = (u.Location is { } loc && EncodeLocation(loc) != LastText(mhit, MhodType.Location))
            || (u.LengthMs is { } len && len != mhit.U32(OffLength))
            || (u.BitrateKbps is { } kbps && kbps != mhit.U32(OffBitrate))
            || (u.SampleRateHz is { } hz && hz != mhit.U32(OffSampleRate1) >> 16)
            || (u.SizeBytes is { } bytes && bytes != mhit.U32(OffSize) && u.HasLyrics is null);
        if (differs && u.Encoding is null)
            throw new ArgumentException($"Wheelhouse needs to know the new file's format (MP3, AAC, ALAC…). {NothingChanged}");
        if (u.Encoding is not null)
        {
            if (u.SizeBytes is null) throw new ArgumentException($"Wheelhouse needs to know the new song file's size. {NothingChanged}");
            if (u.Location is { } l && !IsValidIpodLocation(l))
                throw new ArgumentException($"\"{l}\" isn't a valid iPod file location (like iPod_Control/Music/F07/WHAB.mp3). {NothingChanged}");
            // _write_preparation: prepared audio checks against the edited track.
            if (u.SizeBytes == 0) throw new ArgumentException($"The song file is empty. {NothingChanged}");
            if ((u.LengthMs ?? mhit.U32(OffLength)) == 0) throw new ArgumentException($"The song has no length. {NothingChanged}");
            if ((u.SampleRateHz ?? mhit.U32(OffSampleRate1) >> 16) == 0) throw new ArgumentException($"The song has no sample rate. {NothingChanged}");
        }
        if (u.HasLyrics is not null)
        {
            if (u.SizeBytes is null) throw new ArgumentException($"Changing lyrics needs the re-tagged song file's size. {NothingChanged}");
            if (u.SizeBytes == 0) throw new ArgumentException($"The song file is empty. {NothingChanged}");
        }
    }

    private static bool IsValidUtf16(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
            if (char.IsSurrogate(s[i])) return false;
        }
        return true;
    }

    private static double EncodeSoundCheck(double db) => Math.Round(1000 * Math.Pow(10, -db / 10), MidpointRounding.ToEven);

    /// <summary>edit_track for an existing record: only changed values are written.</summary>
    private void EditTrack(Chunk m, IpodTrackUpdate u, TimeZoneInfo? zone, TimeSpan fallback)
    {
        // Text (TRACK_TEXT, then METADATA_TEXT order). The stored value is the last MHOD of the type.
        void Text(int type, string? value)
        {
            if (value is not null && value != (LastText(m, type) ?? "")) EditText(m, type, value);
        }
        Text(MhodType.Title, u.Title);
        Text(MhodType.Artist, u.Artist);
        Text(MhodType.Album, u.Album);
        Text(MhodType.Genre, u.Genre);
        Text(MhodType.Show, u.Show);
        Text(MhodType.AlbumArtist, u.AlbumArtist);
        var oldSorts = SortIndicatorTypes.Select(t => LastText(m, t) ?? "").ToArray();
        if (u.Location is { } location)
        {
            var stored = LastText(m, MhodType.Location);
            var encoded = EncodeLocation(location);
            if (encoded != stored) EditText(m, MhodType.Location, encoded);
        }
        Text(MhodType.Comment, u.Comment);
        Text(MhodType.Composer, u.Composer);
        Text(MhodType.Grouping, u.Grouping);
        Text(MhodType.SortArtist, u.SortArtist);
        Text(MhodType.SortTitle, u.SortTitle);
        Text(MhodType.SortAlbum, u.SortAlbum);
        Text(MhodType.SortAlbumArtist, u.SortAlbumArtist);
        Text(MhodType.SortComposer, u.SortComposer);

        // Fixed fields (TRACK_FIELDS, METADATA_FIELDS, DATE_FIELDS). Collect first: a refusal changes nothing.
        var values = new List<(int At, int Size, ulong Value, ulong Default, string Name)>();
        void Field(int at, int size, ulong? value, string name, ulong @default = 0)
        {
            if (value is { } v && v != Read(m, at, size)) values.Add((at, size, v, @default, name));
        }
        var oldPlays = m.U32(OffPlayCount);
        Field(OffLength, 4, u.LengthMs, "length");
        Field(OffYear, 4, u.Year, "year");
        Field(OffTrackNumber, 4, u.TrackNumber, "track number");
        Field(OffSize, 4, u.SizeBytes, "size");
        Field(OffBitrate, 4, u.BitrateKbps, "bitrate");
        Field(OffPlayCount, 4, u.PlayCount, "play count");
        Field(OffRating, 1, u.Rating, "rating");
        if (u.Compilation is { } compilation && compilation != (m.U8(OffCompilation) != 0))
            values.Add((OffCompilation, 1, compilation ? 1UL : 0UL, 0, "compilation"));
        Field(OffTotalTracks, 4, u.TotalTracks, "total tracks");
        Field(OffDiscNumber, 4, u.DiscNumber, "disc number");
        Field(OffTotalDiscs, 4, u.TotalDiscs, "total discs");
        Field(OffBpm, 2, u.Bpm, "BPM");
        Field(OffBookmark, 4, u.BookmarkMs is { } at ? Math.Min(at, u.LengthMs ?? m.U32(OffLength)) : null, "place to carry on");
        if (u.Kind is { } kind && kind != KindOf(m))
            foreach (var f in KindFields(kind, m.U32(OffMediaTypeField)))
                if (f.At != OffVideoFlag2 || f.At < m.Header.Length)
                    values.Add((f.At, f.Size, f.Value, f.At == OffMediaTypeField ? 1UL : 0, "media kind"));
        if (u.LastPlayed is { } lastPlayed) Field(OffLastPlayed, 4, UnixToMac(lastPlayed, zone, fallback), "last played");

        if (u.SampleRateHz is { } hz && hz != m.U32(OffSampleRate1) >> 16)
        {
            values.Add((OffSampleRate1, 4, (ulong)hz << 16, 0, "sample rate"));
            values.Add((OffSampleRate2, 4, BitConverter.SingleToUInt32Bits(hz), 0, "sample rate"));
        }

        // Played state: an explicit marker is needed when the play count alone would now say otherwise.
        var end = 0;
        var fitsNotPlayed = m.Header.Length >= OffNotPlayed + 1;
        var flag = m.U8(OffNotPlayed);
        var played = (fitsNotPlayed && flag is 1 or 2) ? flag == 1 : oldPlays > 0;
        var newPlays = u.PlayCount ?? oldPlays;
        if ((!fitsNotPlayed || flag is not (1 or 2)) && played != newPlays > 0 && newPlays != oldPlays)
        {
            if (!CanHold(m, OffNotPlayed + 1))
                throw new NotSupportedException(OlderFormat);   // iOpenPod: played state only through the play count
            if (!fitsNotPlayed) end = OffNotPlayed + 1;     // needed even for the default value
            values.Add((OffNotPlayed, 1, played ? 1UL : 2UL, 2, "played state"));
        }

        // Sound Check (_values quantizes, edit_track writes the native energy value; none = 0).
        var storedSoundCheck = m.U32(OffSoundCheck);
        if (u.NormalizationGainDb is { } db)
        {
            var encoded = (uint)EncodeSoundCheck(db);
            if (encoded != storedSoundCheck) values.Add((OffSoundCheck, 4, encoded, 0, "Sound Check"));
        }
        else if (u.ClearNormalization && storedSoundCheck != 0) values.Add((OffSoundCheck, 4, 0, 0, "Sound Check"));

        if (u.HasLyrics is { } lyrics) values.Add((OffLyricsFlag, 1, lyrics ? 1UL : 0UL, 0, "lyrics flag"));

        // sort_mhod_indicators: bit 0 = override present; other bits are kept.
        var newSorts = SortIndicatorTypes.Select(t => LastText(m, t) ?? "").ToArray();
        var indicators = new byte[8];
        var available = Math.Clamp(m.Header.Length - OffSortIndicators, 0, 8);
        if (available > 0) m.Header.AsSpan(OffSortIndicators, available).CopyTo(indicators);
        var originalIndicators = (byte[])indicators.Clone();
        for (var i = 0; i < SortIndicatorTypes.Length; i++)
            if (newSorts[i] != oldSorts[i]) indicators[i] = (byte)((indicators[i] & ~1) | (newSorts[i].Length > 0 ? 1 : 0));
        if (!indicators.AsSpan().SequenceEqual(originalIndicators))
        {
            if (!CanHold(m, OffSortIndicators + 8)) throw new NotSupportedException(OlderFormat);   // iOpenPod: can't store edited sort flags
            values.Add((OffSortIndicators, 8, BinaryPrimitives.ReadUInt64LittleEndian(indicators), 0, "sort flags"));
        }

        // prepared_audio: codec facts for a new file; size_2 mirrors the size only where it is already used.
        var size2InUse = m.U32(OffSize2) != 0;
        if (u.Encoding is { } encoding)
        {
            var (code, mp3, av, mpeg) = Codec(encoding);
            values.Add((OffFiletype, 4, code, 0, "file type"));
            values.Add((OffMp3Flag, 1, (ulong)mp3, 0, "MP3 flag"));
            values.Add((OffAvFlag, 2, (ulong)av, 0xFFFF, "audio format flag"));
            values.Add((OffMpegAudioType, 2, (ulong)mpeg, 0, "MPEG audio type"));
            values.Add((OffGaplessPayload, 8, 0, 0, "gapless payload size"));
        }
        if ((u.Encoding is not null || u.HasLyrics is not null) && u.SizeBytes is { } size && size2InUse)
            values.Add((OffSize2, 4, size, 0, "size"));

        // required_header_length: a value past the record's end makes it grow, if this iPod's records can be that long.
        end = values.Where(v => v.At + v.Size > m.Header.Length && v.Value != v.Default).Select(v => v.At + v.Size).Append(end).Max();
        var length = m.Header.Length;
        Grow(m, end, played);
        if (length < OffBookmark2 + 4 && m.Header.Length > length && u.BookmarkMs is { } resume) m.SetU32(OffBookmark2, Math.Min(resume, u.LengthMs ?? m.U32(OffLength)));
        foreach (var v in values)
            if (v.At + v.Size > m.Header.Length && v.Value != v.Default)
                throw new NotSupportedException($"This song's record on the iPod is in an older format that can't store its {v.Name}. {NothingChanged}");
        foreach (var v in values)
            if (v.At + v.Size <= m.Header.Length) Write(m, v.At, v.Size, v.Value);
    }

    private static ulong Read(Chunk m, int at, int size) => size switch
    {
        1 => m.U8(at), 2 => m.U16(at), 4 => m.U32(at), _ => m.U64(at),
    };

    private static void Write(Chunk m, int at, int size, ulong value)
    {
        switch (size)
        {
            case 1: m.SetU8(at, (byte)value); break;
            case 2: m.SetU16(at, (ushort)value); break;
            case 4: m.SetU32(at, (uint)value); break;
            default: m.SetU64(at, value); break;
        }
    }

    /// <summary>prepared_audio: filetype code, mp3 flag, audio format flag, MPEG audio type.</summary>
    private static (uint Code, int Mp3, int Av, int Mpeg) Codec(IpodAudioEncoding e)
    {
        var (code, mp3, av, mpeg) = e switch
        {
            IpodAudioEncoding.Mp3 => ("MP3 ", 1, 0xFFFF, 12),
            IpodAudioEncoding.Aac => ("M4A ", 0, 0xFFFF, 51),
            IpodAudioEncoding.Alac => ("M4A ", 0, 0xFFFF, 0),
            IpodAudioEncoding.Wav => ("WAV ", 0, 0, 0),
            IpodAudioEncoding.Aiff => ("AIFF", 0, 0, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(e)),
        };
        return (BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(code)), mp3, av, mpeg);
    }

    /// <summary>The text iOpenPod projects for an MHOD type: the last string MHOD of that type.</summary>
    private static string? LastText(Chunk mhit, int type) =>
        mhit.ChildrenWith("mhod").Where(c => c.MhodType == type).Select(c => c.StringValue()).LastOrDefault(s => s is not null);

    /// <summary>
    /// edit_text: replace the last (or with <paramref name="first"/>, the first) string MHOD of the type (keeping its
    /// encoding and trailing bytes), or insert one.
    /// </summary>
    private static void EditText(Chunk parent, int type, string value, bool first = false)
    {
        bool IsMatch(Chunk c) => c.Marker == "mhod" && c.MhodType == type && c.StringValue() is not null;
        var match = first ? parent.Children.FirstOrDefault(IsMatch) : parent.Children.LastOrDefault(IsMatch);
        if (match is not null)
        {
            var body = match.Body!;
            var utf8 = BinaryPrimitives.ReadUInt32LittleEndian(body) == 2;
            var oldLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
            var text = utf8 ? Encoding.UTF8.GetBytes(value) : Encoding.Unicode.GetBytes(value);
            var trailing = body.AsSpan(16 + oldLength);
            var nb = new byte[16 + text.Length + trailing.Length];
            body.AsSpan(0, 16).CopyTo(nb);
            BinaryPrimitives.WriteUInt32LittleEndian(nb.AsSpan(4), (uint)text.Length);
            text.CopyTo(nb, 16);
            trailing.CopyTo(nb.AsSpan(16 + text.Length));
            match.Body = nb;
            return;
        }
        // MHODs precede other children (MHIPs in playlists).
        var index = parent.Children.FindIndex(c => c.Marker != "mhod");
        parent.Children.Insert(index < 0 ? parent.Children.Count : index, Chunk.NewStringMhod(type, value));
    }

    /// <summary>The BROWSE_FIELDS of one track (affected_datasets compares these).</summary>
    private static string BrowseFields(BrowseTrack t) => string.Join("\u0001", t.Title, t.Album, t.Artist, t.AlbumArtist, t.Genre,
        t.TrackNumber, t.Show, t.SeasonNumber, t.EpisodeNumber, t.DiscNumber, t.Composer, t.SortTitle, t.SortAlbum, t.SortArtist,
        t.SortAlbumArtist, t.SortComposer, t.SortShow);
}
