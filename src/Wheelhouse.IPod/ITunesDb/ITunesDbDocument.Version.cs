// Ported from iOpenPod (src/iPodDB/library/_track_header_expansion.py, iTunesDB/shared/chunk_defs/mhit.py
// header_size_for_version, library/_reconcile.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>Song record sizes: older iPods use shorter records, which grow only when a change doesn't fit.</summary>
public sealed partial class ITunesDbDocument
{
    private const int OffVersion = 0x10;                                                     // mhbd version
    private const int OffBookmark = 0x6C, OffPurchased = 0x93, OffVideoFlag = 0xB1, OffBookmark2 = 0xB4, OffMediaTypeField = 0xD0,
        OffVideoFlag2 = 0x194, OffPurchased2 = 0x195;

    /// <summary>
    /// The database version this iPod model uses (<see cref="Models.IpodCapabilities.DatabaseVersion"/>). It sets the size of
    /// new song records and lets short ones grow. Null = not known: full-size new records, and short ones never grow.
    /// </summary>
    public int? TargetVersion { get; set; }

    /// <summary>header_size_for_version: the record size iTunes used for a database version.</summary>
    internal static int SongRecordSize(int version) => version <= 0x12 ? 0x9C : version <= 0x19 ? 0x148 : version <= 0x2D ? 0x1F8 : 0x270;

    private int NewSongRecordSize => TargetVersion is { } v ? SongRecordSize(v) : NewMhitHeaderSize;

    /// <summary>Whether a field that ends at <paramref name="end"/> fits this record, now or after growing it.</summary>
    private bool CanHold(Chunk mhit, int end) => end <= mhit.Header.Length || (TargetVersion is { } v && end <= SongRecordSize(v));

    // The u64 fields past the shortest record: growing can't start in the middle of one.
    private static readonly int[] WideFields = [0xA8, 0xBC, 0xF8, 0x124, 0x1B0, 0x1B8, 0x1C0, 0x1C8, 0x1D0, 0x1D8, 0x1E4];

    /// <summary>
    /// Make room for a field that ends at <paramref name="end"/>. New bytes get the format's defaults and the values other
    /// fields imply. False when the record can't grow that far for this iPod.
    /// </summary>
    private bool Grow(Chunk m, int end, bool? played = null)
    {
        var old = m.Header.Length;
        if (end <= old) return true;
        if (!CanHold(m, end) || WideFields.Any(at => at < old && old < at + 8)) return false;
        var size = SongRecordSize(TargetVersion!.Value);
        var wasPlayed = played ?? m.U32(OffPlayCount) > 0;
        byte purchased = m.U8(OffPurchased), video = m.U8(OffVideoFlag);
        var hasArtwork = m.U16(ArtworkCount) > 0;
        m.Header = [.. m.Header, .. new byte[size - old]];
        void New(int at, int width, ulong value) { if (at >= old && at + width <= size) Write(m, at, width, value); }
        New(HasArtwork, 1, hasArtwork ? 1UL : 0);
        New(OffPersistentId2, 8, m.U64(OffPersistentId));
        New(OffNotPlayed, 1, wasPlayed ? 1UL : 2);
        New(OffBookmark2, 4, m.U32(OffBookmark));
        New(OffMediaTypeField, 4, 1);
        New(0x168, 4, 1);
        New(OffVideoFlag2, 1, video);
        New(OffPurchased2, 1, purchased);
        New(0x197, 1, 1);
        New(0x1EC, 4, 1);
        New(0x20C, 4, 2);
        return true;
    }

    /// <summary>Set a song record's field, growing the record for a value that needs it.</summary>
    private void PutInSong(Chunk mhit, int at, int size, ulong value)
    {
        if (value != 0) Grow(mhit, at + size);
        Put(mhit, at, size, value);
    }

    private Dictionary<uint, int>? _recordSizes;     // before the first change since the last write step

    /// <summary>Called before song records may grow (merging Play Counts, then the edits).</summary>
    private void NoteRecordSizes() => _recordSizes ??= Tracks.GroupBy(t => t.U32(OffTrackId)).ToDictionary(g => g.Key, g => g.Last().Header.Length);

    /// <summary>New or longer song records raise the database's version to the model's.</summary>
    private void RaiseVersion()
    {
        var sizesBefore = _recordSizes!;
        _recordSizes = null;
        if (TargetVersion is { } v && Root.U32(OffVersion) < v
            && Tracks.Any(t => !sizesBefore.TryGetValue(t.U32(OffTrackId), out var size) || t.Header.Length > size))
            Root.SetU32(OffVersion, (uint)v);
    }
}
