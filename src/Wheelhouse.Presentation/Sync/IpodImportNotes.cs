namespace Wheelhouse.Presentation.Sync;

/// <summary>What an import from the iPod adds to the notes about it (<see cref="IpodDeviceRecord"/>).</summary>
/// <param name="Songs">The copied songs with the iPod songs they came from.</param>
/// <param name="Playlists">The new library playlists that stay in step with the iPod's.</param>
/// <param name="KeptOff">New library playlists made from ones Wheelhouse can't change on the iPod (smart, Genius, in a
/// folder): a sync must not put a second copy there.</param>
public sealed record IpodImportNotes(IReadOnlyList<IpodSongLink> Songs, IReadOnlyList<IpodPlaylistLink> Playlists, IReadOnlyList<long> KeptOff)
{
    public bool Any => Songs.Count + Playlists.Count + KeptOff.Count > 0;

    public void AddTo(IpodDeviceRecord record)
    {
        // One link per iPod song and per library song: the new ones count.
        var (pids, ids) = (Songs.Select(l => l.IpodPersistentId).ToHashSet(), Songs.Select(l => l.LibraryTrackId).ToHashSet());
        record.Songs.RemoveAll(l => pids.Contains(l.IpodPersistentId) || ids.Contains(l.LibraryTrackId));
        record.Songs.AddRange(Songs);
        record.KeptUnmatched.RemoveAll(pids.Contains);   // it has a library song now
        var lists = Playlists.Select(l => l.IpodPlaylistId).ToHashSet();
        record.Playlists.RemoveAll(l => lists.Contains(l.IpodPlaylistId));
        record.Playlists.AddRange(Playlists);
        record.KeptOffPlaylists = [.. record.KeptOffPlaylists.Union(KeptOff)];
        // Nothing of the person's own is ticked yet: say so plainly, as a ticked playlist would look like a choice.
        if (IpodFirstMatch.Applies(record)) (record.Selection.ArtistsLinked, record.Selection.FollowIpod) = (true, true);
        Tick(record.Selection);
    }

    /// <summary>
    /// Ticks the new songs and playlists, also while the entire library is synced: after a change to "Selected music" a
    /// linked playlist that isn't ticked would be removed from the iPod. While the ticks follow the iPod its songs need
    /// nothing: they are worked out from what is on it.
    /// </summary>
    public void Tick(IpodSelection selection)
    {
        if (!selection.FollowIpod) selection.SongIds = [.. selection.SongIds.Union(Songs.Select(l => l.LibraryTrackId))];
        selection.PlaylistIds = [.. selection.PlaylistIds.Union(Playlists.Select(l => l.LibraryPlaylistId))];
    }
}
