// Ported from iOpenPod (src/iPodDB/sidecars/codec.py parse_positional_sidecar/parse_play_counts,
// src/iPodDB/library/_sidecar_projection.py _merge/project_sidecars, _track_writing.py edit_track),
// Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>One row of the iPod's "Play Counts" file: what happened on the iPod since the last sync.</summary>
public sealed record PlayCountsRow(
    uint PlayCount, uint LastPlayed, uint BookmarkMs, uint? Rating, uint SkipCount, uint? LastSkipped, byte? PlayedMarker);

/// <summary>
/// The iPod's "Play Counts" file (iPod_Control/iTunes/Play Counts). The firmware writes one row per song, by the
/// song's position in the database's track list, so it must be merged before songs are added, removed or reordered.
/// </summary>
public static class PlayCountsFile
{
    public const string FileName = "Play Counts";
    public const int MaxBytes = 16 * 1024 * 1024;

    public static IReadOnlyList<PlayCountsRow> Parse(byte[] data)
    {
        if (data.Length > MaxBytes) throw new ITunesDbFormatException("Play Counts is larger than the 16 MB limit.");
        if (data.Length < 16) throw new ITunesDbFormatException("Play Counts is too short.");
        var marker = System.Text.Encoding.ASCII.GetString(data, 0, 4);
        if (marker is not ("mhdp" or "pdhm")) throw new ITunesDbFormatException("Play Counts requires an mhdp header.");
        var big = marker == "pdhm";
        uint U(int at) => big ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        var header = U(4);
        var width = U(8);
        var count = U(12);
        if (header < 96 || width < 12) throw new ITunesDbFormatException("Play Counts has an invalid layout.");
        if (header + (ulong)width * count > (ulong)data.Length) throw new ITunesDbFormatException("Play Counts is truncated.");

        var rows = new List<PlayCountsRow>((int)count);
        for (var i = 0; i < count; i++)
        {
            var at = (int)(header + width * i);
            uint V(int offset) => U(at + offset);
            uint? rating = null;
            if (width >= 16)
            {
                var r = V(12);
                if (r != 0xFFFFFFFF)
                {
                    if (r > 100) throw new ITunesDbFormatException("A Play Counts rating is outside 0–100.");
                    rating = r;
                }
            }
            rows.Add(new PlayCountsRow(V(0), V(4), V(8), rating,
                width >= 28 ? V(20) : 0, width >= 28 ? V(24) : null, width >= 18 ? data[at + 17] : null));
        }
        return rows;
    }
}

public sealed partial class ITunesDbDocument
{
    /// <summary>
    /// Fold the iPod's "Play Counts" file into the songs (iOpenPod's binary Play Counts policy): plays and skips add
    /// to the totals (plays also to the not-yet-scrobbled count), dates and bookmarks are replaced by the iPod's
    /// values (except Finder's "no date" marker), a rating row replaces the rating, and the played marker sets
    /// played/unplayed. Rows match songs by position; extra rows are ignored. Call this before any other edit, then
    /// keep the original file as "Play Counts.bak" and delete "Play Counts" once the new database is in place.
    /// Returns how many songs changed.
    /// </summary>
    public int MergePlayCounts(byte[] playCounts)
    {
        var rows = PlayCountsFile.Parse(playCounts);
        var tracks = Tracks;
        var offset = (int)Root.U32(0x6C);
        // Finder's Play Counts captures write this for "no date": Mac + Core Data epochs + the database's UTC offset.
        var finderNoDate = (long)MacEpochUnixOffset + 978307200L + offset;
        bool Sentinel(uint? v) => v is { } x && x == finderNoDate;

        // Check every row first so a bad one changes nothing.
        var edits = new List<(Chunk Mhit, PlayCountsRow Row)>();
        for (var i = 0; i < Math.Min(rows.Count, tracks.Count); i++)
        {
            var (m, r) = (tracks[i], rows[i]);
            if (m.Header.Length < 0x9C) throw new NotSupportedException(OlderFormat);
            if ((ulong)m.U32(0x50) + r.PlayCount > uint.MaxValue || (ulong)m.U32(0x54) + r.PlayCount > uint.MaxValue
                || (ulong)m.U32(0x98) + r.SkipCount > uint.MaxValue)
                throw new OverflowException("Playback totals exceed the iTunesDB field range.");
            edits.Add((m, r));
        }

        NoteRecordSizes();
        var changed = 0;
        foreach (var (m, r) in edits)
        {
            var before = (byte[])m.Header.Clone();
            var priorPlays = m.U32(0x50);
            var plays = priorPlays + r.PlayCount;
            m.SetU32(0x50, plays);                                  // play_count_1
            m.SetU32(0x54, m.U32(0x54) + r.PlayCount);              // play_count_2 (unscrobbled)
            m.SetU32(0x98, m.U32(0x98) + r.SkipCount);              // skip_count
            if (r.Rating is { } rating) m.SetU8(0x1F, (byte)rating);
            m.SetU32(0x6C, r.BookmarkMs);                           // bookmark_time: zero resets
            if (!Sentinel(r.LastPlayed)) m.SetU32(0x58, r.LastPlayed);

            // Played state: MHIT +0xB2 1 = played, 2 = unplayed, otherwise derived from the play count.
            var flag = m.U8(0xB2);
            var priorPlayed = flag == 1 || (flag != 2 && priorPlays > 0);
            var played = r.PlayedMarker switch { 1 => true, 2 => false, _ => priorPlayed || plays > 0 };
            var needsExplicit = flag is not (1 or 2) && played != (plays > 0) && plays != priorPlays;
            // Short records of the oldest iPods have no room for the played mark (then the play count says it) or the skip
            // date, and grow for them if this model's records can.
            var mark = (played != priorPlayed || needsExplicit) && (m.Header.Length > 0xB2 || played != plays > 0);
            var skipDate = r.LastSkipped is { } skipped && !Sentinel(skipped) ? skipped : (uint?)null;
            if (mark && !Grow(m, 0xB3, played)) throw new NotSupportedException(OlderFormat);
            if (skipDate is > 0 && !Grow(m, 0xA4, played)) skipDate = null;
            if (mark) m.SetU8(0xB2, (byte)(played ? 1 : 2));
            if (skipDate is { } date && m.Header.Length >= 0xA4) m.SetU32(0xA0, date);

            if (!before.AsSpan().SequenceEqual(m.Header)) changed++;
        }
        return changed;
    }
}
