// Ported from iOpenPod (src/iPodDB/library/_browse_membership.py, _artist_groups.py), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later.

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// RetainedBrowseGroup: a group of songs whose album or artist records iTunes wrote in a way that must be kept (several
/// records for one album, or artist records named after the album artist).
/// </summary>
internal sealed record KeptBrowseGroup(Dictionary<uint, uint> Links)
{
    /// <summary>Changed album texts, by album id then MHOD type.</summary>
    public Dictionary<uint, SortedDictionary<int, string>> AlbumEdits { get; init; } = [];
    /// <summary>Songs that need a new album record: their store album id and feed (one record per pair).</summary>
    public Dictionary<uint, (uint StoreAlbum, string Feed)> NewAlbums { get; init; } = [];
}

/// <summary>retained_browse_memberships: which groups need that care, for albums and for artists.</summary>
internal sealed class BrowseMembership
{
    public Dictionary<string, KeptBrowseGroup> Albums { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, KeptBrowseGroup> Artists { get; } = new(StringComparer.Ordinal);
    /// <summary>shared_artist_changes: artist name → the record ids its songs pointed at, where a shared record has to be split.</summary>
    public Dictionary<string, HashSet<uint>> ArtistChanges { get; private set; } = [];

    public KeptBrowseGroup? For(string key, bool album) => (album ? Albums : Artists).GetValueOrDefault(key);

    private readonly Dictionary<uint, BrowseSong> _old, _new;
    private readonly Dictionary<uint, List<Chunk>> _albumRows;
    private readonly Dictionary<uint, List<BrowseSong>> _albumMembers = [];

    public static string? ArtistName(Chunk row) =>
        row.ChildrenWith("mhod").Where(m => m.MhodType == MhodType.ArtistItemArtist).Select(m => m.StringValue()).LastOrDefault(s => s is not null);

    public static string AlbumText(Chunk row, int type) =>
        row.ChildrenWith("mhod").Where(m => m.MhodType == type).Select(m => m.StringValue()).LastOrDefault(s => s is not null) ?? "";

    private static Dictionary<uint, List<Chunk>> ById(IEnumerable<Chunk> rows) =>
        rows.GroupBy(r => r.U32(0x10)).ToDictionary(g => g.Key, g => g.ToList());

    public BrowseMembership(IEnumerable<Chunk> albumRows, IEnumerable<Chunk> artistRows, IReadOnlyList<BrowseSong> before, IReadOnlyList<BrowseSong> desired)
    {
        _old = before.ToDictionary(t => t.TrackId);
        _new = desired.ToDictionary(t => t.TrackId);
        _albumRows = ById(albumRows);
        var artistRowsById = ById(artistRows);
        var artistMembers = new Dictionary<uint, List<BrowseSong>>();
        foreach (var t in before)
        {
            AddTo(_albumMembers, t.AlbumId, t);
            AddTo(artistMembers, t.ArtistId, t);
        }
        var labels = artistRowsById.Where(r => r.Value.Count == 1).ToDictionary(r => r.Key, r => ArtistName(r.Value[0]));
        // Artist records named after the album artist (iTunes does this for compilations and "feat." songs).
        var albumArtistIds = artistMembers.Where(g => labels.TryGetValue(g.Key, out var label)
                && g.Value.All(t => label == t.EffectiveAlbumArtist)
                && g.Value.Any(t => label != t.Artist)
                && g.Value.All(t => !_new.TryGetValue(t.TrackId, out var n) || SameBrowseValues(t, n, null)))
            .Select(g => g.Key).ToHashSet();
        ArtistChanges = SharedArtistChanges(before, desired, albumArtistIds);
        var albumContext = new Dictionary<uint, uint>();
        AlbumPlans(BrowseGroups.Of(before, true), BrowseGroups.Of(desired, true), albumContext);
        ArtistPlans(BrowseGroups.Of(before, false), BrowseGroups.Of(desired, false), albumContext, labels, albumArtistIds);
    }

    private static void AddTo<K>(Dictionary<K, List<BrowseSong>> to, K key, BrowseSong song) where K : notnull
    {
        if (!to.TryGetValue(key, out var list)) to[key] = list = [];
        list.Add(song);
    }

    private static bool SameBrowseValues(BrowseSong old, BrowseSong now, string? artistLabel) =>
        old.Artist == now.Artist && (artistLabel == old.Artist || old.EffectiveAlbumArtist == now.EffectiveAlbumArtist);

    // ---------- albums ----------

    private void AlbumPlans(BrowseGroups priorGroups, BrowseGroups groups, Dictionary<uint, uint> albumContext)
    {
        foreach (var (key, members) in groups.All)
        {
            var prior = priorGroups.Members(key);
            var priorIds = prior.Select(t => t.TrackId).ToHashSet();
            var memberIds = members.Select(t => t.TrackId).ToHashSet();
            var candidates = prior.Select(t => t.AlbumId).Where(i => i != 0).ToHashSet();
            var incoming = members.Where(t => !_old.ContainsKey(t.TrackId)).ToList();
            var pureMembershipChange = !priorIds.SetEquals(memberIds)
                && !priorIds.Any(i => !memberIds.Contains(i) && _new.ContainsKey(i))
                && members.All(t => !_old.TryGetValue(t.TrackId, out var o)
                    || (priorIds.Contains(t.TrackId) && AlbumValues.Of([o]) == AlbumValues.Of([t])));
            if (candidates.Count == 1 && pureMembershipChange)
                foreach (var t in incoming) albumContext[t.TrackId] = candidates.First();
            if (incoming.Count == 0 && pureMembershipChange && !BrowseGroups.IsPodcastKey(key))
            {
                Albums[key] = new KeptBrowseGroup(members.ToDictionary(t => t.TrackId, t => _old[t.TrackId].AlbumId));
                continue;
            }
            if (candidates.Count > 1 && !prior.Concat(members).Any(t => t.Podcast)
                && DuplicateAlbums(prior, members, candidates) is { } plan)
            {
                Albums[key] = plan;
                foreach (var t in incoming) albumContext[t.TrackId] = plan.Links[t.TrackId];
            }
        }
    }

    /// <summary>_duplicate_album_membership: several album records with the same details (say, two releases of one album).</summary>
    private KeptBrowseGroup? DuplicateAlbums(IReadOnlyList<BrowseSong> prior, IReadOnlyList<BrowseSong> members, HashSet<uint> candidates)
    {
        var priorIds = prior.Select(t => t.TrackId).ToHashSet();
        if (priorIds.SetEquals(members.Select(t => t.TrackId)) && AlbumValues.Of(prior) == AlbumValues.Of(members)
            && members.All(t => AlbumValues.Of([_old[t.TrackId]]) == AlbumValues.Of([t]))) return null;
        var usable = candidates.Where(i => _albumRows.TryGetValue(i, out var rows) && rows.Count == 1
            && _albumMembers[i].All(t => priorIds.Contains(t.TrackId))).ToHashSet();

        var links = new Dictionary<uint, uint>();
        var staying = new Dictionary<uint, List<BrowseSong>>();
        foreach (var t in members)
        {
            if (!priorIds.Contains(t.TrackId)) continue;
            var id = _old[t.TrackId].AlbumId;
            if (!usable.Contains(id) && id != 0) continue;
            links[t.TrackId] = id;
            AddTo(staying, id, t);
        }
        var joining = members.Where(t => !links.ContainsKey(t.TrackId)).ToList();
        var destinations = joining.Count > 0 ? AlbumDestinations(joining, usable) : [];
        var newAlbums = new Dictionary<uint, (uint, string)>();
        foreach (var t in joining)
        {
            var options = destinations[t.TrackId];
            if (options.Count > 0) links[t.TrackId] = options.OrderByDescending(i => staying.GetValueOrDefault(i)?.Count ?? 0).ThenBy(i => i).First();
            else
            {
                links[t.TrackId] = 0;
                newAlbums[t.TrackId] = (_old.GetValueOrDefault(t.TrackId)?.StoreAlbumId ?? 0, t.PodcastFeed);
            }
        }
        var edits = new Dictionary<uint, SortedDictionary<int, string>>();
        foreach (var id in usable)
        {
            if (!staying.TryGetValue(id, out var survivors)) continue;
            var ids = survivors.Select(t => t.TrackId).ToHashSet();
            AlbumValues before = AlbumValues.Of(_albumMembers[id].Where(t => ids.Contains(t.TrackId)).ToList()), after = AlbumValues.Of(survivors);
            var changes = new SortedDictionary<int, string>();
            if (before.SortArtist != after.SortArtist) changes[MhodType.AlbumItemSortArtist] = after.SortArtist;
            if (before.PodcastFeed != after.PodcastFeed) changes[MhodType.AlbumItemPodcastUrl] = after.PodcastFeed;
            if (changes.Count > 0) edits[id] = changes;
        }
        if (edits.Count == 0 && joining.Count == 0 && priorIds.SetEquals(links.Keys)) return null;
        return new KeptBrowseGroup(links) { AlbumEdits = edits, NewAlbums = newAlbums };
    }

    /// <summary>_album_destinations: which of the albums each joining song may go to.</summary>
    private Dictionary<uint, HashSet<uint>> AlbumDestinations(List<BrowseSong> joining, HashSet<uint> candidates)
    {
        var values = AlbumValues.Of(joining);
        var compatible = new Dictionary<uint, HashSet<uint>>();
        foreach (var id in candidates.Order())
        {
            var row = _albumRows[id][0];
            if (row.U16(0x1C) == values.ContentType && row.U16(0x1E) == (values.Compilation ? 1 : 0) && row.U32(0x2C) == values.Season
                && AlbumText(row, MhodType.AlbumItemAlbum) == values.Title && AlbumText(row, MhodType.AlbumItemArtist) == values.Artist
                && AlbumText(row, MhodType.AlbumItemShow) == values.Show)
                compatible[id] = _albumMembers[id].Select(m => m.StoreAlbumId).Where(r => r != 0).ToHashSet();
        }
        uint Release(BrowseSong t) => _old.GetValueOrDefault(t.TrackId)?.StoreAlbumId ?? 0;
        var newReleases = joining.Select(Release).Where(r => r != 0).ToHashSet();
        var anyKnown = compatible.Values.Any(r => r.Count > 0);
        var result = new Dictionary<uint, HashSet<uint>>();
        foreach (var t in joining)
        {
            var release = Release(t);
            var eligible = compatible.Where(c => c.Value.Count <= 1
                    && (t.PodcastFeed.Length == 0 || AlbumText(_albumRows[c.Key][0], MhodType.AlbumItemPodcastUrl) is var feed && (feed.Length == 0 || feed == t.PodcastFeed)))
                .Select(c => c.Key).ToHashSet();
            if (release != 0 && anyKnown) result[t.TrackId] = eligible.Where(i => compatible[i].SetEquals([release])).ToHashSet();
            else if (anyKnown)
            {
                var known = eligible.Where(i => compatible[i].Count > 0).ToHashSet();
                result[t.TrackId] = known.Count > 0 ? known : eligible;
            }
            else result[t.TrackId] = newReleases.Count <= 1 ? eligible : [];
        }
        return result;
    }

    // ---------- artists ----------

    private void ArtistPlans(BrowseGroups priorGroups, BrowseGroups groups, Dictionary<uint, uint> albumContext, Dictionary<uint, string?> labels,
        HashSet<uint> albumArtistIds)
    {
        foreach (var (key, members) in groups.All)
        {
            var prior = priorGroups.Members(key);
            var priorIds = prior.Select(t => t.TrackId).ToHashSet();
            var memberIds = members.Select(t => t.TrackId).ToHashSet();
            var candidates = prior.Select(t => t.ArtistId).Where(i => i != 0).ToHashSet();
            var moved = priorIds.Any(i => !memberIds.Contains(i) && _new.ContainsKey(i)) || memberIds.Any(i => !priorIds.Contains(i) && _old.ContainsKey(i));
            var split = ArtistChanges.GetValueOrDefault(members[0].Artist);
            if (prior.Count > 0 && (split is not null || moved))
            {
                var sources = split ?? candidates;
                if (!sources.Overlaps(albumArtistIds) && ExactArtists(prior, members, sources, labels, split is not null) is { } plan)
                {
                    Artists[key] = plan;
                    continue;
                }
            }
            var incoming = members.Where(t => !_old.ContainsKey(t.TrackId)).ToList();
            if (priorIds.SetEquals(memberIds) || moved
                || members.Any(t => _old.TryGetValue(t.TrackId, out var o) && !SameBrowseValues(o, t, labels.GetValueOrDefault(o.ArtistId)))) continue;
            var context = incoming.ToDictionary(t => t.TrackId, t => albumContext.TryGetValue(t.TrackId, out var album) && album != 0
                ? _albumMembers.GetValueOrDefault(album, []).Where(m => (m.Artist == t.Artist || albumArtistIds.Contains(m.ArtistId))
                        && labels.GetValueOrDefault(m.ArtistId) is { } label && (label == t.Artist || label == t.EffectiveAlbumArtist))
                    .Select(m => m.ArtistId).ToHashSet()
                : []);
            if (split is not null || !(incoming.Count == 0 || candidates.Count > 1 || candidates.Overlaps(albumArtistIds)
                || context.Values.Any(ids => ids.Overlaps(albumArtistIds)))) continue;

            var links = members.Where(t => _old.ContainsKey(t.TrackId)).ToDictionary(t => t.TrackId, t => _old[t.TrackId].ArtistId);
            var surviving = links.Values.GroupBy(i => i).ToDictionary(g => g.Key, g => g.Count());
            foreach (var t in incoming)
            {
                IEnumerable<uint> options = context[t.TrackId].Count > 0 ? context[t.TrackId] : candidates.Where(i => labels.GetValueOrDefault(i) == t.Artist);
                if (context[t.TrackId].Count > 0)
                {
                    var exact = options.Where(i => labels[i] == t.Artist).ToList();
                    if (exact.Count > 0) options = exact;
                }
                links[t.TrackId] = options.OrderByDescending(i => surviving.GetValueOrDefault(i)).ThenBy(i => i).FirstOrDefault();
            }
            Artists[key] = new KeptBrowseGroup(links);
        }
    }

    /// <summary>_exact_artist_membership: several records, some with exactly this artist's name: those are kept.</summary>
    private static KeptBrowseGroup? ExactArtists(IReadOnlyList<BrowseSong> prior, IReadOnlyList<BrowseSong> members, HashSet<uint> sources,
        Dictionary<uint, string?> labels, bool splitting)
    {
        if (sources.Count < 2 || !sources.All(labels.ContainsKey)) return null;
        var exact = sources.Where(i => labels[i] == members[0].Artist).ToHashSet();
        if (exact.Count == 0 || (!splitting && !exact.SetEquals(sources))) return null;
        var memberIds = members.Select(t => t.TrackId).ToHashSet();
        var links = prior.Where(t => memberIds.Contains(t.TrackId) && (exact.Contains(t.ArtistId) || (t.ArtistId == 0 && !splitting)))
            .ToDictionary(t => t.TrackId, t => t.ArtistId);
        var winner = exact.OrderByDescending(i => links.Values.Count(v => v == i)).ThenBy(i => i).First();
        foreach (var id in memberIds) links.TryAdd(id, winner);
        return new KeptBrowseGroup(links);
    }

    private static Dictionary<string, HashSet<uint>> SharedArtistChanges(IReadOnlyList<BrowseSong> before, IReadOnlyList<BrowseSong> desired, HashSet<uint> preserved)
    {
        var prior = before.GroupBy(t => t.Artist).ToDictionary(g => g.Key, g => g.Select(t => t.TrackId).ToHashSet());
        var current = desired.GroupBy(t => t.Artist).ToDictionary(g => g.Key, g => g.Select(t => t.TrackId).ToHashSet());
        var linked = before.Where(t => t.ArtistId != 0).ToList();
        var references = linked.GroupBy(t => t.Artist).ToDictionary(g => g.Key, g => g.Select(t => t.ArtistId).ToHashSet());
        var names = linked.GroupBy(t => t.ArtistId).ToDictionary(g => g.Key, g => g.Select(t => t.Artist).Distinct().Count());
        var trackRefs = linked.ToDictionary(t => t.TrackId, t => t.ArtistId);
        var touched = prior.Where(p => !(current.TryGetValue(p.Key, out var now) && now.SetEquals(p.Value)) && references.ContainsKey(p.Key))
            .SelectMany(p => references[p.Key]).Where(id => names[id] > 1 && !preserved.Contains(id)).ToHashSet();
        var affected = new Dictionary<string, HashSet<uint>>();
        foreach (var (name, members) in current)
        {
            var candidates = references.GetValueOrDefault(name) ?? members.Where(trackRefs.ContainsKey).Select(i => trackRefs[i]).ToHashSet();
            if (candidates.Overlaps(touched)) affected[name] = candidates;
        }
        return affected;
    }
}
