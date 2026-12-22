// Ported from iOpenPod (src/iPodDB/library/_podcast_writing.py, _podcast_normalization.py, _browse_groups.py podcast_groups,
// _track_writing.py edit_track, _native_values.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>What a song on the iPod is: decides which menu it's in and whether it carries on where it was left.</summary>
public enum IpodMediaKind { Music, Podcast, Audiobook }

/// <summary>
/// Podcasts on the iPod: the Podcasts list (episodes grouped by show in dataset 3, flat in dataset 2), one album record per show
/// and the ids that tie them together. As iOpenPod does in every sync with podcasts, all of it is put in order whenever
/// podcasts are added, removed or renamed; other writes leave it exactly as it is.
/// </summary>
public sealed partial class ITunesDbDocument
{
    private const int OffSkipWhenShuffling = 0xA5, OffRememberPosition = 0xA6, OffPodcastFlag = 0xA7, OffSeason = 0xD4, OffEpisode = 0xD8,
        OffReleased = 0x8C, OffDbId2 = 0x24, OffSongDbId2 = 0x124;                                       // mhit, and mhbd db_id_2
    private const int OffGroupMarker = 0x11, OffGroupWord = 0x12, OffGroupId = 0x14, OffGroupRef = 0x20, OffGroupPersistentId = 0x24;  // mhip
    private const int OffKindFlags = 0x2A, OffSortOrder = 0x2C, OffListDbId2 = 0x3C, OffListPhase = 0x52;  // mhyp
    private const uint SortByTitle = 3, SortByReleaseDate = 24;
    private const uint KnownMediaTypes = 0xF1C06F, PodcastType = 4, AudiobookType = 8;

    // ---------- what kind a song is ----------

    internal static IpodMediaKind KindOf(uint mediaType, bool podcastFlag) =>
        podcastFlag || (mediaType & PodcastType) != 0 ? IpodMediaKind.Podcast
        : (mediaType & AudiobookType) != 0 ? IpodMediaKind.Audiobook : IpodMediaKind.Music;

    private static IpodMediaKind KindOf(Chunk mhit) => KindOf(mhit.U32(OffMediaTypeField), mhit.U8(OffPodcastFlag) != 0);
    private static bool IsPodcast(Chunk mhit) => KindOf(mhit) == IpodMediaKind.Podcast;

    /// <summary>The song record's fields that make it this kind. Bits nobody knows are kept.</summary>
    private static (int At, int Size, ulong Value)[] KindFields(IpodMediaKind kind, uint mediaType)
    {
        var type = kind switch { IpodMediaKind.Podcast => PodcastType, IpodMediaKind.Audiobook => AudiobookType, _ => 1u };
        var resumes = kind == IpodMediaKind.Music ? 0UL : 1;
        return
        [
            (OffMediaTypeField, 4, (mediaType & ~KnownMediaTypes) | type), (OffVideoFlag, 1, 0), (OffVideoFlag2, 1, 0),
            (OffSkipWhenShuffling, 1, resumes), (OffRememberPosition, 1, resumes), (OffPodcastFlag, 1, kind == IpodMediaKind.Podcast ? 1UL : 0),
        ];
    }

    // ---------- the plan for one write ----------

    /// <param name="Episodes">Every episode after the write, in library order.</param>
    /// <param name="Changed">Episodes come, go or change shows.</param>
    private sealed record PodcastPlan(IReadOnlyList<uint> Episodes, bool Changed)
    {
        public bool Normalize => Changed && Episodes.Count > 0;
    }

    private PodcastPlan PlanPodcasts(HashSet<uint> removing, Dictionary<uint, Chunk> edited, IReadOnlyList<Chunk> newMhits)
    {
        var before = Tracks.Where(IsPodcast).Select(t => t.U32(OffTrackId)).ToList();
        var after = Tracks.Where(t => !removing.Contains(t.U32(OffTrackId))).Select(t => edited.GetValueOrDefault(t.U32(OffTrackId)) ?? t)
            .Concat(newMhits).Where(IsPodcast).Select(t => t.U32(OffTrackId)).ToList();
        var moved = Tracks.Any(t => edited.TryGetValue(t.U32(OffTrackId), out var now) && IsPodcast(now)
            && (LastText(now, MhodType.Album) != LastText(t, MhodType.Album) || now.U32(OffReleased) != t.U32(OffReleased)));
        var plan = new PodcastPlan(after, moved || !before.SequenceEqual(after) || (ForNano && after.Count > 0));
        if (!plan.Changed) return plan;
        RequirePlaylistLayout();
        if (plan.Normalize && !Datasets(3).Any())
            throw new NotSupportedException($"This iPod's database has no place for podcasts. {NothingChanged}");
        foreach (var (kind, row) in PlaylistRows(2, 3))
            if (IsVisible(kind, row) && HasPodcastFlag(row)) CheckPodcastList(row);
        return plan;
    }

    /// <summary>reconcile_podcasts' checks: the list's groups and episodes must point at each other without doubt.</summary>
    private void CheckPodcastList(Chunk row)
    {
        NotSupportedException Unclear() => new($"The Podcasts list on this iPod is in a state Wheelhouse can't safely change. {NothingChanged}");
        var songs = new Dictionary<uint, Chunk>();
        foreach (var t in Tracks) songs.TryAdd(t.U32(OffTrackId), t);
        var items = row.ChildrenWith("mhip").ToList();
        var ids = items.Select(GroupIdOf).Where(id => id != 0).ToList();
        if (ids.Distinct().Count() != ids.Count) throw Unclear();
        var titles = new Dictionary<uint, string>();
        foreach (var group in items.Where(IsGroup))
            if (TrackIdOf(group) != 0 || GroupIdOf(group) == 0 || GroupTitle(group) is not { } title || titles.ContainsValue(title)) throw Unclear();
            else titles[GroupIdOf(group)] = title;
        foreach (var episode in items.Where(ip => !IsGroup(ip)))
        {
            if (!songs.TryGetValue(TrackIdOf(episode), out var song)) throw Unclear();
            if (GroupIdRefOf(episode) is var show and not 0
                && (GroupIdOf(episode) == 0 || !titles.TryGetValue(show, out var title) || title != (LastText(song, MhodType.Album) ?? ""))) throw Unclear();
        }
    }

    private static string? GroupTitle(Chunk group) => group.ChildrenWith("mhod").Select(m => m.StringValue()).FirstOrDefault(s => s is not null);

    // ---------- the Podcasts list ----------

    /// <summary>normalize_podcast_order and edit_playlist: every episode is in the list, show by show; a missing list is made.</summary>
    private void ListEpisodes(PodcastPlan plan, Allocator playlistIds, List<Chunk> fresh)
    {
        var songs = new Dictionary<uint, Chunk>();
        foreach (var t in Tracks) songs.TryAdd(t.U32(OffTrackId), t);
        // On the newest nanos a show's episodes go by release date, undated ones last.
        var order = plan.Episodes.GroupBy(id => LastText(songs[id], MhodType.Album) ?? "", StringComparer.Ordinal)
            .SelectMany(g => ForNano ? g.OrderBy(id => songs[id].U32(OffReleased) is var date and not 0 ? date : long.MaxValue) : g.AsEnumerable()).ToList();
        var made = new HashSet<Chunk>();
        if (plan.Normalize && !PlaylistRows(3).Any(p => IsPodcasts(p.Kind, p.Row)))
        {
            var id = playlistIds.Take();
            foreach (var (_, rows) in PlaylistLists())
            {
                var row = NewPlaylistRow(id, "Podcasts", order, songs, made);
                row.SetU16(OffKindFlags, PodcastFlag);
                row.SetU32(OffSortOrder, SortByReleaseDate);
                row.SetU16(OffListPhase, 11);
                rows.Add(row);
            }
        }
        else
            foreach (var (kind, row) in PlaylistRows(2, 3))
            {
                if (!IsVisible(kind, row) || !HasPodcastFlag(row)) continue;
                var entries = row.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).ToList();
                if (entries.Select(TrackIdOf).SequenceEqual(order) && !plan.Normalize) continue;
                if (plan.Normalize) row.SetU32(OffSortOrder, SortByReleaseDate);
                else if (row.U32(OffSortOrder) == 0) row.SetU32(OffSortOrder, SortByTitle);
                var known = new Dictionary<uint, Chunk>();
                foreach (var ip in entries) known.TryAdd(TrackIdOf(ip), ip);
                var items = new List<Chunk>();
                foreach (var id in order)
                {
                    if (!known.TryGetValue(id, out var ip)) made.Add(ip = NewMhip(id, songs[id].U64(OffPersistentId)));
                    items.Add(ip);
                }
                var rest = row.Children.Where(c => c.Marker != "mhip").Concat(items).Concat(row.ChildrenWith("mhip").Where(IsGroup)).ToList();
                row.Children.Clear();
                row.Children.AddRange(rest);
                AddPodcastSettings(row);
            }
        if (made.Count > 0)
            foreach (var (_, row) in PlaylistRows(2, 3).Where(p => IsVisible(p.Kind, p.Row) && HasPodcastFlag(p.Row))) AddPodcastSettings(row);
        fresh.AddRange(made);
    }

    /// <summary>complete_podcast_settings: the settings block every Podcasts list has (its meaning isn't known).</summary>
    private static void AddPodcastSettings(Chunk row)
    {
        if (row.ChildrenWith("mhod").Any(m => m.MhodType == MhodType.PlaylistSettings)) return;
        var m = Chunk.Create("mhod", 24);
        m.SetU32(0x0C, MhodType.PlaylistSettings);
        m.Body = new byte[332];
        foreach (var (at, value) in new[] { (0, 1u), (8, 1u), (76, 4u), (140, 120u) }) BinaryPrimitives.WriteUInt32LittleEndian(m.Body.AsSpan(at), value);
        var first = row.Children.FindIndex(c => c.Marker == "mhip");
        row.Children.Insert(first < 0 ? row.Children.Count : first, m);
    }

    /// <summary>
    /// reconcile_podcasts: a group row per show, its episodes after it, with ids that only go up. An episode's row in dataset 2 gets
    /// the same id and position. Shows left without episodes keep their (empty) group.
    /// </summary>
    private void GroupEpisodes(PodcastPlan plan, List<Chunk> fresh)
    {
        if (PlaylistRows(3).Where(p => IsPodcasts(p.Kind, p.Row)).Select(p => p.Row).FirstOrDefault() is not { } row) return;
        var albums = new Dictionary<uint, string>();
        foreach (var t in Tracks) albums.TryAdd(t.U32(OffTrackId), LastText(t, MhodType.Album) ?? "");
        var next = (ulong)Root.ChildrenWith("mhsd").SelectMany(Rows).SelectMany(r => r.ChildrenWith("mhip")).Select(GroupIdOf).DefaultIfEmpty().Max() + 1;
        ulong last = 0;
        uint Id(uint stored)
        {
            last = stored > last ? stored : next++;
            return last <= uint.MaxValue ? (uint)last : throw new NotSupportedException($"The Podcasts list on this iPod has no free numbers left. {NothingChanged}");
        }

        var groups = row.ChildrenWith("mhip").Where(IsGroup).ToList();
        var byShow = groups.ToDictionary(g => GroupTitle(g)!, StringComparer.Ordinal);
        var episodes = row.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).ToList();
        var children = row.Children.Where(c => c.Marker != "mhip").ToList();
        var flat = PlaylistRows(2).Where(p => PlaylistIdOf(p.Row) == PlaylistIdOf(row)).Select(p => p.Row).FirstOrDefault()?
            .ChildrenWith("mhip").ToDictionary(TrackIdOf);
        foreach (var show in episodes.GroupBy(e => albums[TrackIdOf(e)], StringComparer.Ordinal))
        {
            if (!byShow.Remove(show.Key, out var group))
            {
                group = Chunk.Create("mhip", 76);
                group.SetU8(OffGroupMarker, 1);
                EditText(group, MhodType.Title, show.Key);
                fresh.Add(group);
            }
            Put(group, OffGroupId, 4, Id(GroupIdOf(group)));
            children.Add(group);
            foreach (var episode in show)
            {
                var id = Id(GroupIdOf(episode));
                Put(episode, OffGroupId, 4, id);
                Put(episode, OffGroupRef, 4, GroupIdOf(group));
                SetItemPosition(episode, id);
                children.Add(episode);
                if (flat is null) continue;
                Put(flat[TrackIdOf(episode)], OffGroupId, 4, id);
                SetItemPosition(flat[TrackIdOf(episode)], id);
            }
        }
        foreach (var group in groups.Where(byShow.ContainsValue))
        {
            Put(group, OffGroupId, 4, Id(GroupIdOf(group)));
            children.Add(group);
        }
        row.Children.Clear();
        row.Children.AddRange(children);
        Put(row, OffListPhase, 2, plan.Normalize ? (row.U16(OffListPhase) & ~0x1FFu) | 0x10B : 11);
    }

    /// <summary>normalize_identities: episodes, Podcasts lists and shows carry the ids iTunes gives them.</summary>
    private void TiePodcastsTogether(PodcastPlan plan)
    {
        var ids = new Allocator(new[] { Root.U64(0x18), Root.U64(OffDbId2), Root.U64(0x48) }
            .Concat(AllMhits.SelectMany(m => new[] { m.U64(OffPersistentId), m.U64(OffPersistentId2) }))
            .Concat(Root.ChildrenWith("mhsd").SelectMany(Rows).Where(r => r.Marker == "mhyp")
                .SelectMany(r => r.ChildrenWith("mhip").SelectMany(ip => new[] { ip.U64(OffGroupPersistentId), ip.U64(OffOccurrenceId) }).Append(PlaylistIdOf(r)))), 64);
        if (Root.U64(OffDbId2) == 0) Put(Root, OffDbId2, 8, ids.Take());
        var library = Root.U64(OffDbId2);
        var episodes = plan.Episodes.ToHashSet();
        foreach (var m in AllMhits)
            if (episodes.Contains(m.U32(OffTrackId)) && m.Header.Length >= OffSongDbId2 + 8) m.SetU64(OffSongDbId2, library);
        foreach (var (kind, row) in PlaylistRows(2, 3))
        {
            if (!HasPodcastFlag(row) || IsFolder(row)) continue;
            if (kind == 3)
                foreach (var group in row.ChildrenWith("mhip").Where(IsGroup))
                {
                    if (group.U64(OffGroupPersistentId) == 0) Put(group, OffGroupPersistentId, 8, ids.Take());
                    if (group.U16(OffGroupWord) == 0) group.SetU16(OffGroupWord, 0x8001);
                }
            Put(row, OffListDbId2, 8, library);
            Put(row, OffListPhase, 2, (row.U16(OffListPhase) & ~0x1FFu) | 0x10B);
        }
    }

    // ---------- one album record per show ----------

    private static string RowText(Chunk row, int type) =>
        row.ChildrenWith("mhod").Where(m => m.MhodType == type).Select(m => m.StringValue()).FirstOrDefault(s => s is not null) ?? "";

    /// <summary>normalize_albums: shows are told apart by name and feed; records that clearly are the same show become one.</summary>
    private void NormalizeShowAlbums()
    {
        if (Datasets(AlbumTable).FirstOrDefault()?.Children.FirstOrDefault() is not { } container) return;
        var songs = Tracks.Select(m => BrowseSong.FromMhit(m, stored: true)).ToList();
        var shows = new List<((string Title, string Feed) Show, List<BrowseSong> Episodes)>();
        foreach (var title in songs.Where(s => s.Podcast).GroupBy(s => s.Album, StringComparer.Ordinal))
        {
            var feed = title.Select(s => s.PodcastFeed).Where(f => f.Length > 0).Order(StringComparer.Ordinal).FirstOrDefault() ?? "";
            foreach (var show in title.GroupBy(s => s.PodcastFeed.Length > 0 ? s.PodcastFeed : feed, StringComparer.Ordinal))
                shows.Add(((title.Key, show.Key), [.. show]));
        }
        var rows = container.ChildrenWith("mhia").ToList();
        var counts = rows.GroupBy(r => r.U32(OffRowId)).ToDictionary(g => g.Key, g => g.Count());
        var owners = songs.GroupBy(s => s.AlbumId).ToDictionary(g => g.Key, g => g.Select(s => s.TrackId).ToHashSet());
        var artists = TableRows("mhii").ToList();
        var ids = new Allocator(counts.Keys.Concat(owners.Keys).Concat(artists.Select(a => a.U32(OffRowId))).Concat(songs.Select(s => s.ComposerId))
            .Select(i => (ulong)i), 32);
        var sqlIds = new Allocator(rows.Concat(artists).Select(r => r.U64(OffRowSqlId)), 64);
        var assigned = new Dictionary<uint, uint>();
        var claimed = new HashSet<uint>();
        foreach (var ((title, feed), episodes) in shows)
        {
            var members = episodes.Select(e => e.TrackId).ToHashSet();
            var references = episodes.Select(e => e.AlbumId).Where(id => id != 0).ToHashSet();
            var usable = references.Where(id => counts.GetValueOrDefault(id) == 1 && owners[id].IsSubsetOf(members)).ToHashSet();
            bool IsThisShow(Chunk r)
            {
                var id = r.U32(OffRowId);
                if (counts[id] != 1 || id == 0 || claimed.Contains(id)) return false;
                if (usable.Contains(id)) return true;
                // A record nothing uses, with only this show's name (or its feed).
                var url = RowText(r, MhodType.AlbumItemPodcastUrl);
                return !owners.ContainsKey(id) && RowText(r, MhodType.AlbumItemAlbum) == title && (url.Length == 0 || url == feed)
                    && (url.Length > 0 || r.Children.All(c => c.MhodType == MhodType.AlbumItemAlbum)) && r.U64(OffAlbumSong) == 0;
            }
            var candidates = rows.Where(IsThisShow).OrderBy(r => RowText(r, MhodType.AlbumItemPodcastUrl).Length == 0)
                .ThenBy(r => !references.Contains(r.U32(OffRowId))).ThenBy(r => r.U32(OffRowId)).ToList();
            var persistent = episodes.Select(e => e.PersistentId).ToHashSet();
            if (persistent.Contains(0)) throw new NotSupportedException($"A podcast episode on this iPod has no id of its own. {NothingChanged}");
            Chunk album;
            if (candidates.Count > 0)
            {
                var kept = candidates[0];
                album = kept.Clone();
                foreach (var other in candidates.Skip(1))
                    if (MergeAlbum(album, other) is { } merged)
                    {
                        album = merged;
                        container.Children.Remove(other);
                    }
                container.Children[container.Children.IndexOf(kept)] = album;
                claimed.UnionWith(candidates.Select(r => r.U32(OffRowId)));
            }
            else container.Children.Add(album = NewRow("mhia", (uint)ids.Take(), sqlIds.Take()));
            EditText(album, MhodType.AlbumItemAlbum, title);
            if (feed.Length > 0) EditText(album, MhodType.AlbumItemPodcastUrl, feed);
            Put(album, OffRowContentType, 2, 3);
            if (!persistent.Contains(album.U64(OffAlbumSong))) Put(album, OffAlbumSong, 8, persistent.Min());
            foreach (var e in episodes) assigned[e.TrackId] = album.U32(OffRowId);
        }
        foreach (var m in AllMhits)
            if (assigned.TryGetValue(m.U32(OffTrackId), out var id)) Put(m, OffAlbumId, 4, id);
    }

    /// <summary>_merge_album: both records' data in one, or null when they say different things (then both stay).</summary>
    private static Chunk? MergeAlbum(Chunk album, Chunk other)
    {
        var merged = album.Clone();
        if (merged.Header.Length < other.Header.Length) merged.Header = [.. merged.Header, .. new byte[other.Header.Length - merged.Header.Length]];
        for (var at = 0x2A; at < other.Header.Length; at++)
        {
            if (at is >= OffAlbumSeason and < OffAlbumSeason + 4 || other.Header[at] == 0) continue;
            if (merged.Header[at] != 0 && merged.Header[at] != other.Header[at]) return null;
            merged.Header[at] = other.Header[at];
        }
        foreach (var (at, size) in new[] { (OffAlbumCompilation, 2), (0x28, 1), (0x29, 1), (OffAlbumSeason, 4) })
        {
            if (other.IsNew && at == OffAlbumSeason) continue;      // a new episode's season says nothing about its show
            ulong a = Read(merged, at, size), b = Read(other, at, size);
            if (a != 0 && b != 0 && a != b) return null;
            if (a == 0 && b != 0) Put(merged, at, size, b);
        }
        foreach (var child in other.Children)
        {
            if (merged.Children.Any(c => c.IsNew == child.IsNew && c.Serialize().AsSpan().SequenceEqual(child.Serialize()))) continue;
            if (child.MhodType is >= MhodType.AlbumItemAlbum and <= MhodType.AlbumItemShow
                && merged.Children.FirstOrDefault(c => c.MhodType == child.MhodType) is { } kept)
            {
                // A new episode may have another artist or season; that doesn't change its show.
                if (child.IsNew && child.MhodType is MhodType.AlbumItemArtist or MhodType.AlbumItemSortArtist or MhodType.AlbumItemShow) continue;
                if (kept.StringValue() != child.StringValue()) return null;
                if (child.IsNew && kept.Header.AsSpan(0x0C).SequenceEqual(child.Header.AsSpan(0x0C)) && SameTextFormat(kept.Body!, child.Body!)) continue;
            }
            merged.Children.Add(child.Clone());
        }
        return merged;

        static bool SameTextFormat(byte[] a, byte[] b) => a.AsSpan(0, 4).SequenceEqual(b.AsSpan(0, 4)) && a.AsSpan(8, 8).SequenceEqual(b.AsSpan(8, 8));
    }

    /// <summary>remove_empty_artists: artist records without a name that no song uses.</summary>
    private void RemoveEmptyArtists()
    {
        var used = AllMhits.Select(m => m.U32(OffArtistIdRef)).ToHashSet();
        foreach (var d in Datasets(ArtistTable))
            if (d.Children.FirstOrDefault() is { } list)
                list.Children.RemoveAll(r => r.Marker == "mhii" && !used.Contains(r.U32(OffRowId)) && r.U32(OffRowContentType) == 2
                    && r.Children.Count == 0 && r.Trailing.Length == 0 && r.Header.Skip(0x20).All(b => b == 0));
    }
}
