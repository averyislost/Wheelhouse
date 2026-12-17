using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

public static partial class IpodSyncPlanner
{
    /// <summary>
    /// Wheelhouse's own playlists: create (no link yet), update (name, members or order differ), delete (a link whose
    /// library playlist is gone or no longer synced). iPod playlists without a link are never touched, and a library
    /// playlist that is kept off this iPod isn't created.
    /// </summary>
    private static IReadOnlyList<IpodPlaylistPlan> PlanPlaylists(Work w)
    {
        var onIpodAfter = w.OnIpodAfter();
        var libraryByTrackId = w.IpodSongs.Where(p => w.Links.ContainsKey(p.DbTrackId))
            .ToDictionary(p => p.TrackId, p => w.Links[p.DbTrackId].LibraryId);
        var ipodLists = w.In.Ipod.Database.Playlists.Where(p => !p.IsMaster)
            .GroupBy(p => p.PlaylistId).ToDictionary(g => g.Key, g => g.First());
        var links = (w.In.Record?.Playlists ?? []).Where(l => ipodLists.ContainsKey(l.IpodPlaylistId))
            .GroupBy(l => l.LibraryPlaylistId).ToDictionary(g => g.Key, g => g.First().IpodPlaylistId);

        var keptOff = (w.In.Record?.KeptOffPlaylists ?? []).ToHashSet();
        var plans = new List<IpodPlaylistPlan>();
        foreach (var p in w.In.Playlists)
        {
            var source = w.In.PlaylistMembers.TryGetValue(p.Id, out var m) ? m : p.TrackIds;
            var members = source.Where(onIpodAfter.Contains).ToList();
            if (!links.TryGetValue(p.Id, out var ipodId))
            {
                if (keptOff.Contains(p.Id)) continue;
                plans.Add(new IpodPlaylistPlan(IpodPlaylistAction.Create, p, null, p.Name, members));
                continue;
            }
            var current = ipodLists[ipodId].Items.Where(i => !i.IsGroup)
                .Select(i => libraryByTrackId.TryGetValue(i.TrackId, out var id) ? id : -1);
            if (ipodLists[ipodId].Name != p.Name || !current.SequenceEqual(members))
                plans.Add(new IpodPlaylistPlan(IpodPlaylistAction.Update, p, ipodId, p.Name, members));
        }
        var synced = w.In.Playlists.Select(p => p.Id).ToHashSet();
        foreach (var (libraryId, ipodId) in links)
            if (!synced.Contains(libraryId))
                plans.Add(new IpodPlaylistPlan(IpodPlaylistAction.Delete, null, ipodId, ipodLists[ipodId].Name ?? "", []));
        return plans;
    }
}
