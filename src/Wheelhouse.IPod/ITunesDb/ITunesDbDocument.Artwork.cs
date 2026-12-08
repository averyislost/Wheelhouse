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

    /// <summary>Point a song at its cover: count of pictures, source size, has-artwork flag and the image id.</summary>
    public void SetArtwork(uint trackId, ArtworkLink link)
    {
        var mhit = Tracks.FirstOrDefault(t => t.U32(0x10) == trackId) ?? throw new ArgumentException($"No song with id {trackId}.");
        mhit.SetU16(ArtworkCount, link.Count);
        mhit.SetU32(ArtworkSize, link.SourceSize);
        mhit.SetU8(HasArtwork, (byte)(link.Count > 0 ? 1 : 0));
        if (mhit.Header.Length >= ArtworkIdRef + 4) mhit.SetU32(ArtworkIdRef, link.ImageId);
    }
}
