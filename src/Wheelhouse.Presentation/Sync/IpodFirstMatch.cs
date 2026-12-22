using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What a first look at an iPod found: the ticks for what is already on it, and how many songs matched.</summary>
/// <param name="Unsure">iPod songs with more than one possible library song (they go to Review).</param>
public sealed record IpodFirstMatchResult(IpodSelection Selection, int SongsOnIpod, int Matched, int NotInLibrary, int Unsure);

/// <summary>
/// Until something is ticked by hand, the Selected lists show what is already on the iPod: albums fully on it are
/// ticked, albums partly on it are a dash, artists are a dash, playlists and genres are empty. Pure.
/// </summary>
public static class IpodFirstMatch
{
    /// <summary>
    /// Whether <paramref name="record"/> has no choices of the person's own: there is none, its ticks still follow the
    /// iPod, or it is an older one that was never synced and has nothing ticked.
    /// </summary>
    public static bool Applies(IpodDeviceRecord? record) => record is null || record.Selection.FollowIpod
        || (record.LastSyncedUtc is null && record.Selection is { ArtistsLinked: false, PlaylistIds.Count: 0, Artists.Count: 0, Genres.Count: 0, AlbumKeys.Count: 0 });

    /// <param name="links">Songs linked by earlier syncs (the entire library may have been synced already).</param>
    /// <param name="start">What is ticked besides: albums added by a CD import.</param>
    public static IpodFirstMatchResult Match(IReadOnlyList<Track> library, IReadOnlyList<IpodTrack> ipod,
        IReadOnlyList<IpodSongLink> links, IpodSelection start)
    {
        var ids = library.Select(t => t.Id).ToHashSet();
        var linked = links.Where(l => ids.Contains(l.LibraryTrackId)).GroupBy(l => l.IpodPersistentId).ToDictionary(g => g.Key, g => g.First().LibraryTrackId);
        var onIpod = ipod.Where(p => linked.ContainsKey(p.DbTrackId)).Select(p => linked[p.DbTrackId]).ToHashSet();
        var rest = ipod.Where(p => !linked.ContainsKey(p.DbTrackId)).ToList();
        var match = IpodMatcher.Match(library.Where(t => !onIpod.Contains(t.Id)).ToList(), rest);
        onIpod.UnionWith(match.Linked.Select(m => m.Track.Id));

        var selection = start.Clone();
        (selection.ArtistsLinked, selection.FollowIpod) = (true, true);
        // The ticks are about music; audiobooks and podcasts have their own check boxes.
        var music = IpodSyncSelection.Music(library);
        selection.SongIds = [.. selection.SongIds.Union(music.Where(t => onIpod.Contains(t.Id)).Select(t => t.Id))];
        selection.FoundOnIpod = match.Linked.Select(m => m.Ipod.DbTrackId).ToList();
        return new IpodFirstMatchResult(new IpodSelectionTree(music).Normalise(selection),
            ipod.Count, ipod.Count - rest.Count + match.Linked.Count, match.NotInLibrary.Count, match.Ambiguous.Count);
    }
}
