// Ported from iOpenPod (https://github.com/TheRealSavi/iOpenPod), GPL-3.0-or-later:
// src/iPodDB/library/_artwork_writing.py (track_edits) and iTunesDB/shared/chunk_defs/mhit.py (artwork fields).
using Wheelhouse.IPod.ArtworkDb;

namespace Wheelhouse.IPod.ITunesDb;

public sealed partial class ITunesDbDocument
{
    private const int ArtworkCount = 0x7C, ArtworkSize = 0x80, HasArtwork = 0xA4, ArtworkIdRef = 0x160;

    /// <summary>Highest ArtworkDB image id any song points at directly (MHIT 0x160).</summary>
    public uint MaxArtworkIdRef => Tracks.Where(t => t.Header.Length >= ArtworkIdRef + 4)
        .Select(t => t.U32(ArtworkIdRef)).DefaultIfEmpty(0u).Max();

    /// <summary>The persistent ids (MHIT 0x70) of these songs, for linking covers.</summary>
    public IReadOnlyDictionary<uint, ulong> PersistentIds(IReadOnlyCollection<uint> trackIds) =>
        Tracks.Where(t => trackIds.Contains(t.U32(0x10))).ToDictionary(t => t.U32(0x10), t => t.U64(0x70));

    /// <summary>The ArtworkDB image id a song points at directly (MHIT 0x160; 0 for none or an older, shorter header).</summary>
    public uint DirectArtworkId(uint trackId) =>
        Tracks.FirstOrDefault(t => t.U32(0x10) == trackId) is { } mhit && mhit.Header.Length >= ArtworkIdRef + 4 ? mhit.U32(ArtworkIdRef) : 0;

    /// <summary>Whether a song's record has room to name its cover entry (short records on older iPods don't; the entry names the song).</summary>
    public bool CanPointAtArtwork(uint trackId) =>
        Tracks.FirstOrDefault(t => t.U32(0x10) == trackId) is { } mhit && mhit.Header.Length >= ArtworkIdRef + 4;

    /// <summary>Take a song's cover away (iOpenPod zeroes the image id, picture count, source size and has-artwork flag).</summary>
    public void ClearArtwork(uint trackId) => SetArtwork(trackId, new ArtworkLink(0, 0, 0));

    /// <summary>Point a song at its cover: count of pictures, source size, has-artwork flag and the image id.</summary>
    public void SetArtwork(uint trackId, ArtworkLink link)
    {
        var mhit = Tracks.FirstOrDefault(t => t.U32(0x10) == trackId) ?? throw new ArgumentException($"No song with id {trackId}.");
        if (link.Count > 0) Grow(mhit, HasArtwork + 1);
        mhit.SetU16(ArtworkCount, link.Count);
        mhit.SetU32(ArtworkSize, link.SourceSize);
        Put(mhit, HasArtwork, 1, link.Count > 0 ? 1UL : 0);
        if (mhit.Header.Length >= ArtworkIdRef + 4) mhit.SetU32(ArtworkIdRef, link.ImageId);
    }
}
