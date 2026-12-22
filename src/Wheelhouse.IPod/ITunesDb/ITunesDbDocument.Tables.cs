// Ported from iOpenPod (src/iPodDB/library/_hidden_writing.py reconcile_hidden), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later.

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>The album (dataset 4) and artist (dataset 8) tables iTunes writes, kept in step with the songs.</summary>
public sealed partial class ITunesDbDocument
{
    // mhia/mhii fields
    private const int MhiaHeaderSize = 88, MhiiHeaderSize = 80, OffRowId = 0x10, OffRowSqlId = 0x14, OffRowContentType = 0x1C,
        OffAlbumCompilation = 0x1E, OffAlbumSong = 0x20, OffAlbumSeason = 0x2C;
    private const int AlbumTable = 4, ArtistTable = 8;

    private IEnumerable<Chunk> TableRows(string marker) => Root.ChildrenWith("mhsd").SelectMany(Rows).Where(r => r.Marker == marker);

    /// <summary>Set a header field, refusing a value the record is too short for (iOpenPod's strict writer).</summary>
    private static void Put(Chunk c, int at, int size, ulong value)
    {
        if (at + size <= c.Header.Length) Write(c, at, size, value);
        else if (value != 0) throw new NotSupportedException(OlderFormat);
    }

    /// <summary>
    /// Album and artist records for the songs as they are now. Records nothing points at any more stay, as in iOpenPod.
    /// Groups whose songs and details didn't change are left alone. <paramref name="before"/> are the songs as read.
    /// Returns the allocator, because composer ids come from the same numbers.
    /// </summary>
    private Allocator ReconcileTables(IReadOnlyList<BrowseSong> before)
    {
        var storedIds = before.Select(s => s.TrackId).ToHashSet();
        var referenceOf = before.ToDictionary(s => s.TrackId);
        // A stored song keeps the references it was read with until they're reassigned below.
        var desired = Tracks.Select(m => BrowseSong.FromMhit(m, storedIds.Contains(m.U32(OffTrackId)))).ToList();
        var mhits = Tracks.ToDictionary(m => m.U32(OffTrackId));
        var ids = new Allocator(AllMhits.SelectMany(m => new ulong[] { m.U32(OffAlbumId), m.U32(OffArtistIdRef), m.U32(OffComposerId) })
            .Concat(TableRows("mhia").Concat(TableRows("mhii")).Select(r => (ulong)r.U32(OffRowId)))
            .Concat(before.SelectMany(s => new ulong[] { s.AlbumId, s.ArtistId, s.ComposerId })), 32);
        if (!Datasets(AlbumTable).Any() && !Datasets(ArtistTable).Any()) return ids;

        var sqlIds = new Allocator(TableRows("mhia").Concat(TableRows("mhii")).Select(r => r.U64(OffRowSqlId)), 64);
        var membership = new BrowseMembership(TableRows("mhia"), TableRows("mhii"), before, desired);
        foreach (var kind in new[] { AlbumTable, ArtistTable })
            if (Datasets(kind).FirstOrDefault() is { } dataset && dataset.Children.Count > 0)
                ReconcileTable(dataset.Children[0], kind == AlbumTable, before, desired, referenceOf, mhits, membership, ids, sqlIds);
        return ids;
    }

    private void ReconcileTable(Chunk container, bool album, IReadOnlyList<BrowseSong> before, IReadOnlyList<BrowseSong> desired,
        Dictionary<uint, BrowseSong> stored, Dictionary<uint, Chunk> mhits, BrowseMembership membership, Allocator ids, Allocator sqlIds)
    {
        var marker = album ? "mhia" : "mhii";
        var rowCounts = new Dictionary<uint, int>();
        var rows = new Dictionary<uint, Chunk>();       // the last record wins when an id occurs twice (those are never edited)
        foreach (var r in container.ChildrenWith(marker))
        {
            rows[r.U32(OffRowId)] = r;
            rowCounts[r.U32(OffRowId)] = rowCounts.GetValueOrDefault(r.U32(OffRowId)) + 1;
        }
        var updated = new Dictionary<uint, Chunk>(rows);
        var added = new List<uint>();
        void Store(uint id, Chunk row) { if (!updated.ContainsKey(id)) added.Add(id); updated[id] = row; }

        var priorGroups = BrowseGroups.Of(before, album);
        var originalGroups = new Dictionary<string, HashSet<uint>>(StringComparer.Ordinal);
        var nativeMembers = new Dictionary<uint, HashSet<uint>>();
        var nativeSongs = new Dictionary<uint, List<BrowseSong>>();
        foreach (var (key, members) in priorGroups.All)
        {
            var refs = originalGroups[key] = [];
            foreach (var s in members)
            {
                if (s.Reference(album) is not (var id and not 0)) continue;
                refs.Add(id);
                if (!nativeMembers.TryGetValue(id, out var set)) { nativeMembers[id] = set = []; nativeSongs[id] = []; }
                set.Add(s.TrackId);
                nativeSongs[id].Add(s);
            }
        }
        var assigned = new Dictionary<uint, uint>();
        ulong Pid(BrowseSong s) => mhits[s.TrackId].U64(OffPersistentId);

        foreach (var (key, members) in BrowseGroups.Of(desired, album).All)
        {
            if (membership.For(key, album) is { } kept)
            {
                foreach (var g in members.Where(m => kept.NewAlbums.ContainsKey(m.TrackId)).GroupBy(m => kept.NewAlbums[m.TrackId]))
                {
                    var songs = g.ToList();
                    var values = AlbumValues.Of(songs);
                    var fresh = NewRow("mhia", (uint)ids.Take(), sqlIds.Take());
                    fresh.SetU16(OffRowContentType, values.ContentType);
                    fresh.SetU16(OffAlbumCompilation, (ushort)(values.Compilation ? 1 : 0));
                    fresh.SetU32(OffAlbumSeason, values.Season);
                    fresh.SetU64(OffAlbumSong, songs.Min(Pid));
                    foreach (var (type, value) in AlbumTexts(values).Select(x => (x.Type, x.Value)))
                        if (value.Length > 0) EditText(fresh, type, value);
                    Store(fresh.U32(OffRowId), fresh);
                    foreach (var s in songs) assigned[s.TrackId] = fresh.U32(OffRowId);
                }
                foreach (var (id, changes) in kept.AlbumEdits)
                {
                    var row = updated[id].Clone();
                    foreach (var (type, value) in changes) EditText(row, type, value);
                    updated[id] = row;
                }
                uint newArtist = 0;
                foreach (var s in members)
                {
                    if (kept.NewAlbums.ContainsKey(s.TrackId)) continue;
                    var id = kept.Links[s.TrackId];
                    if (stored.TryGetValue(s.TrackId, out var was) && id == was.Reference(album)) continue;
                    if (id == 0)
                    {
                        if (newArtist == 0)
                        {
                            newArtist = (uint)ids.Take();
                            var fresh = NewRow("mhii", newArtist, sqlIds.Take());
                            EditText(fresh, MhodType.ArtistItemArtist, s.Artist);
                            Store(newArtist, fresh);
                        }
                        id = newArtist;
                    }
                    assigned[s.TrackId] = id;
                }
                continue;
            }

            var memberIds = members.Select(m => m.TrackId).ToHashSet();
            var split = album ? null : membership.ArtistChanges.GetValueOrDefault(members[0].Artist);
            var prior = priorGroups.Members(key);
            var priorIds = prior.Select(p => p.TrackId).ToHashSet();
            var candidates = originalGroups.GetValueOrDefault(key) ?? [];
            if (candidates.Count == 0)
            {
                // A whole group renamed at once keeps its record.
                var refs = members.Where(m => m.Stored).Select(m => m.Reference(album)).ToHashSet();
                if (refs.Count == 1 && nativeMembers.TryGetValue(refs.First(), out var own) && own.SetEquals(memberIds)) candidates = refs;
            }
            if (split is not null) candidates = split;
            if (split is null && priorIds.SetEquals(memberIds) && (!album || AlbumValues.Of(prior) == AlbumValues.Of(members))) continue;

            var shared = (originalGroups.GetValueOrDefault(key) ?? []).Where(id => !nativeMembers[id].IsSubsetOf(priorIds)).ToHashSet();
            var artistName = !album && candidates.Count > 1 ? members[0].Artist : null;
            var identity = (!album || candidates.Count <= 1 ? candidates : [])
                .Where(id => id != 0 && rowCounts.GetValueOrDefault(id) == 1 && !(album && shared.Contains(id))
                    && (artistName is null || BrowseMembership.ArtistName(rows[id]) == artistName))
                .OrderByDescending(id => nativeMembers.GetValueOrDefault(id)?.Count(memberIds.Contains) ?? 0).ThenBy(id => id).FirstOrDefault();
            Chunk target;
            if (identity == 0)
            {
                identity = (uint)ids.Take();
                target = NewRow(marker, identity, sqlIds.Take());
            }
            else target = rows[identity].Clone();
            if (split is not null && BrowseMembership.ArtistName(target) != members[0].Artist)
            {
                // Only the record with exactly this name keeps its id; every other name gets a copy with a new one.
                identity = (uint)ids.Take();
                Put(target, OffRowId, 4, identity);
                Put(target, OffRowSqlId, 8, sqlIds.Take());
            }
            if (album)
            {
                var values = AlbumValues.Of(members);
                var keep = AlbumValues.KeptPodcastFields(nativeSongs.GetValueOrDefault(identity) ?? [], members);
                foreach (var (name, type, value) in AlbumTexts(values))
                    if (!keep.Contains(name) && (value.Length > 0 || target.ChildrenWith("mhod").Any(m => m.MhodType == type)))
                        EditText(target, type, value);
                var songs = members.Select(Pid).ToHashSet();
                Put(target, OffRowContentType, 2, values.ContentType);
                if (!keep.Contains(nameof(AlbumValues.Compilation))) Put(target, OffAlbumCompilation, 2, values.Compilation ? 1UL : 0);
                if (!keep.Contains(nameof(AlbumValues.Season))) Put(target, OffAlbumSeason, 4, values.Season);
                if (!songs.Contains(target.U64(OffAlbumSong))) Put(target, OffAlbumSong, 8, songs.Min());
            }
            else EditText(target, MhodType.ArtistItemArtist, members[0].Artist);
            Store(identity, target);
            foreach (var m in members) assigned[m.TrackId] = identity;
        }

        if (album) FixAlbumSongs(before, desired, stored, assigned, updated, rowCounts, Pid);

        for (var i = 0; i < container.Children.Count; i++)
            if (container.Children[i] is { } c && c.Marker == marker && rowCounts[c.U32(OffRowId)] == 1) container.Children[i] = updated[c.U32(OffRowId)];
        container.Children.AddRange(added.Select(id => updated[id]));
        foreach (var (track, id) in assigned) PutInSong(mhits[track], album ? OffAlbumId : OffArtistIdRef, 4, id);
    }

    /// <summary>Each album record names one of its songs: when that song left the album, the lowest one still there takes over.</summary>
    private static void FixAlbumSongs(IReadOnlyList<BrowseSong> before, IReadOnlyList<BrowseSong> desired, Dictionary<uint, BrowseSong> stored,
        Dictionary<uint, uint> assigned, Dictionary<uint, Chunk> updated, Dictionary<uint, int> rowCounts, Func<BrowseSong, ulong> pid)
    {
        var kept = desired.Select(d => d.TrackId).ToHashSet();
        var deleted = before.Where(b => b.PersistentId != 0 && !kept.Contains(b.TrackId)).Select(b => b.PersistentId).ToHashSet();
        var prior = before.Where(b => b.PersistentId != 0).GroupBy(b => b.AlbumId).ToDictionary(g => g.Key, g => g.Select(b => b.PersistentId).ToHashSet());
        var surviving = desired.GroupBy(d => assigned.TryGetValue(d.TrackId, out var id) ? id : stored.GetValueOrDefault(d.TrackId)?.AlbumId ?? 0)
            .ToDictionary(g => g.Key, g => g.Select(pid).ToHashSet());
        foreach (var (id, row) in updated.ToList())
        {
            if (rowCounts.GetValueOrDefault(id) != 1) continue;
            var song = row.U64(OffAlbumSong);
            var now = surviving.GetValueOrDefault(id) ?? [];
            if (!deleted.Contains(song) && !(prior.GetValueOrDefault(id)?.Contains(song) == true && !now.Contains(song))) continue;
            var next = now.Count == 0 ? 0 : now.Min();
            if (next == song) continue;
            var copy = row.Clone();
            Put(copy, OffAlbumSong, 8, next);
            updated[id] = copy;
        }
    }

    private static (string Name, int Type, string Value)[] AlbumTexts(AlbumValues v) =>
    [
        (nameof(AlbumValues.Title), MhodType.AlbumItemAlbum, v.Title), (nameof(AlbumValues.Artist), MhodType.AlbumItemArtist, v.Artist),
        (nameof(AlbumValues.SortArtist), MhodType.AlbumItemSortArtist, v.SortArtist),
        (nameof(AlbumValues.PodcastFeed), MhodType.AlbumItemPodcastUrl, v.PodcastFeed), (nameof(AlbumValues.Show), MhodType.AlbumItemShow, v.Show),
    ];

    private static Chunk NewRow(string marker, uint id, ulong sqlId)
    {
        var row = Chunk.Create(marker, marker == "mhia" ? MhiaHeaderSize : MhiiHeaderSize);
        row.SetU32(OffRowId, id);
        row.SetU64(OffRowSqlId, sqlId);
        row.SetU16(OffRowContentType, 2);
        return row;
    }
}
