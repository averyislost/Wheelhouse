// Ported from iOpenPod (src/iPodDB/library/_playlist_datasets.py ensure_companion/missing_podcast_companion/
// _flat_playlist, _playlist_mirroring.py synchronize_counterparts/_matches, _resolve_write.py mirror_repair,
// _playlist_projection.py project_playlist), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>The dataset-2 companion: the flat copy of dataset 3's playlists that older firmware reads.</summary>
public sealed partial class ITunesDbDocument
{
    // ---------- companion dataset 2 (ensure_companion / _flat_playlist) ----------

    /// <summary>
    /// A database with only dataset 3 gets a flat dataset-2 copy, inserted right after it. When dataset 2 already
    /// exists, a missing flat Podcasts row is filled in from dataset 3, and the dataset-2/3 slots are re-sorted so
    /// dataset 3 comes first (each MHSD keeps its bytes; only their order changes).
    /// </summary>
    private void EnsureCompanion(Allocator allocator)
    {
        if (Datasets(2).Any())
        {
            if (MissingPodcastCompanion() is { } podcast)
                Datasets(2).First().Children[0].Children.Add(FlatPlaylist(podcast, allocator));
            var slots = Root.Children.Select((c, i) => (c, i)).Where(x => x.c.Marker == "mhsd" && x.c.U32(0x0C) is 2 or 3)
                .Select(x => x.i).ToList();
            var ordered = slots.Select(i => Root.Children[i]).OrderByDescending(c => c.U32(0x0C)).ToList();
            for (var k = 0; k < slots.Count; k++) Root.Children[slots[k]] = ordered[k];
            return;
        }
        if (ForNano || Datasets(3).FirstOrDefault() is not { } source) return;
        var list = source.Children[0];
        var copy = new Chunk(list.Marker, (byte[])list.Header.Clone());
        foreach (var row in list.Children)
        {
            if (row.Marker != "mhyp") { copy.Children.Add(row.Clone()); continue; }
            if (!IsVisible(3, row) && !IsMaster(3, row) && !IsGeniusMix(row)) continue;
            copy.Children.Add(FlatPlaylist(row, allocator));
        }
        var companion = Chunk.Create("mhsd", 96);
        companion.SetU32(0x0C, 2);
        companion.Children.Add(copy);
        Root.Children.Insert(Root.Children.IndexOf(source) + 1, companion);
    }


    /// <summary>missing_podcast_companion: dataset 3's one Podcasts row, when dataset 2 has no counterpart for it.</summary>
    private Chunk? MissingPodcastCompanion()
    {
        var standard = Datasets(2).ToList();
        var grouped = Datasets(3).ToList();
        if (standard.Count != 1 || grouped.Count != 1) return null;
        var podcasts = Rows(grouped[0]).Where(r => r.Marker == "mhyp" && IsPodcasts(3, r)).ToList();
        if (podcasts.Count != 1) return null;
        var source = podcasts[0];
        foreach (var row in Rows(standard[0]).Where(r => r.Marker == "mhyp"))
            if (PlaylistIdOf(row) == PlaylistIdOf(source) || (IsVisible(2, row) && HasPodcastFlag(row))) return null;
        return source;
    }

    private Chunk FlatPlaylist(Chunk playlist, Allocator allocator)
    {
        var result = new Chunk(playlist.Marker, (byte[])playlist.Header.Clone()) { Trailing = (byte[])playlist.Trailing.Clone() };
        foreach (var c in playlist.Children.Where(c => c.Marker != "mhip")) result.Children.Add(c.Clone());
        var members = playlist.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).ToList();
        if (IsMaster(3, playlist))
        {
            var byTrack = new Dictionary<uint, Chunk>();
            foreach (var ip in members) byTrack.TryAdd(TrackIdOf(ip), ip);
            if (byTrack.Count != members.Count || playlist.ChildrenWith("mhip").Any(IsGroup))
                throw new InvalidOperationException(
                    $"The iPod's main song list lists a song twice or has grouped entries, so Wheelhouse can't safely change it. {NothingChanged}");
            members = AllMhits.Select(t => byTrack.GetValueOrDefault(t.U32(0x10)) ?? NewMhip(t.U32(0x10), t.U64(0x70))).ToList();
        }
        var podcasts = IsPodcasts(3, playlist);
        for (var position = 0; position < members.Count; position++)
        {
            var item = members[position].Clone();
            if (!podcasts) item.SetU32(0x14, 0);    // group_id
            item.SetU32(0x20, 0);                   // group_id_ref
            item.SetU64(0x3C, allocator.Take());    // mhip_persistent_id
            var retained = ItemPosition(item) ?? (uint)position;
            SetItemPosition(item, podcasts ? retained : (uint)position);
            result.Children.Add(item);
        }
        return result;
    }

    // ---------- dataset 2 mirrors dataset 3 (synchronize_counterparts) ----------

    /// <summary>
    /// Make each dataset-2 row match its dataset-3 source: matching rows stay as they are; others are rebuilt from
    /// the source, reusing the companion's prior occurrences (their persistent ids) track by track.
    /// Returns true when dataset 2 changed (iOpenPod's "mirror repair", which makes datasets 2 and 3 affected).
    /// </summary>
    private bool SynchronizeCompanion()
    {
        // Duplicate datasets are ambiguous; iOpenPod refuses to write those, so leave them alone here.
        var sources = Datasets(3).ToList();
        var targets = Datasets(2).ToList();
        if (sources.Count != 1 || targets.Count != 1) return false;
        var (source, target) = (sources[0], targets[0]);

        var allocator = OccurrenceAllocator();
        var targetRows = Rows(target).Where(r => r.Marker == "mhyp").ToList();
        var existing = targetRows.GroupBy(PlaylistIdOf).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var rows = new List<Chunk>();
        foreach (var row in Rows(source).Where(r => r.Marker == "mhyp"))
        {
            var retained = existing.GetValueOrDefault(PlaylistIdOf(row));
            if (retained is not null && Matches(row, retained)) { rows.Add(retained); continue; }

            var occurrences = new Dictionary<uint, Queue<Chunk>>();
            if (retained is not null)
                foreach (var ip in retained.ChildrenWith("mhip").Where(ip => !IsGroup(ip)))
                {
                    if (!occurrences.TryGetValue(TrackIdOf(ip), out var q)) occurrences[TrackIdOf(ip)] = q = new();
                    q.Enqueue(ip);
                }
            var podcastRow = HasPodcastFlag(row);
            var rebuilt = new Chunk(row.Marker, (byte[])row.Header.Clone()) { Trailing = (byte[])row.Trailing.Clone() };
            foreach (var child in row.Children)
            {
                if (child.Marker != "mhip") { rebuilt.Children.Add(child.Clone()); continue; }
                if (IsGroup(child)) continue;
                Chunk item;
                if (occurrences.TryGetValue(TrackIdOf(child), out var q) && q.Count > 0)
                {
                    item = q.Dequeue().Clone();
                    item.SetU32(0x20, 0);
                    if (podcastRow) item.SetU32(0x14, child.U32(0x14));
                    if (ItemPosition(child) is { } pos) SetItemPosition(item, pos);
                }
                else
                {
                    item = child.Clone();
                    item.SetU32(0x20, 0);
                    item.SetU64(0x3C, allocator.Take());
                }
                rebuilt.Children.Add(item);
            }
            rows.Add(rebuilt);
        }
        var container = target.Children[0];
        using var pending = rows.GetEnumerator();
        var children = new List<Chunk>();
        foreach (var child in container.Children)
        {
            if (child.Marker != "mhyp") { children.Add(child); continue; }
            if (pending.MoveNext()) children.Add(pending.Current);
        }
        while (pending.MoveNext()) children.Add(pending.Current);
        var changed = !children.SequenceEqual(container.Children);  // same row objects = nothing rebuilt or dropped
        container.Children.Clear();
        container.Children.AddRange(children);
        return changed;
    }

    /// <summary>
    /// _matches: the same semantic playlist (name, description, kind, parent, sort order; not its browse indexes or
    /// other private MHODs), the same header essentials, the same track occurrences in the same order and positions,
    /// and the same Smart/Genius definition MHODs.
    /// </summary>
    private static bool Matches(Chunk source, Chunk target)
    {
        // project_playlist without entries (playlist id is the lookup key; kind follows from the flags and definitions).
        if (PlaylistName(source) != PlaylistName(target) || !PlaylistDescription(source).SequenceEqual(PlaylistDescription(target)))
            return false;
        if (source.U8(0x14) != target.U8(0x14) || KindFlags(source) != KindFlags(target)
            || source.U16(0x52) != target.U16(0x52) || source.U32(0x2C) != target.U32(0x2C)
            || Mhsd5Type(source) != Mhsd5Type(target) || source.U64(0x30) != target.U64(0x30)) return false;
        var si = source.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(ip => (TrackIdOf(ip), ItemPosition(ip))).ToList();
        var ti = target.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(ip => (TrackIdOf(ip), ItemPosition(ip))).ToList();
        if (si.Count != ti.Count) return false;
        for (var i = 0; i < si.Count; i++)
            if (si[i].Item1 != ti[i].Item1 || (si[i].Item2 is not null && si[i].Item2 != ti[i].Item2)) return false;
        static List<string> Definitions(Chunk row) => row.ChildrenWith("mhod")
            .Where(m => m.MhodType is MhodType.SmartPrefs or MhodType.SmartRules or MhodType.GeniusSeed)
            .Select(m => Convert.ToHexString(m.Serialize())).ToList();
        if (!Definitions(source).SequenceEqual(Definitions(target))) return false;
        if (target.ChildrenWith("mhip").Any(ip => IsGroup(ip) || GroupIdRefOf(ip) != 0)) return false;
        if (HasPodcastFlag(source))
            return source.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(GroupIdOf)
                .SequenceEqual(target.ChildrenWith("mhip").Select(GroupIdOf));
        return true;
    }

    /// <summary>The playlist name: the first string MHOD 1.</summary>
    private static string PlaylistName(Chunk row) =>
        row.ChildrenWith("mhod").Where(m => m.MhodType == MhodType.Title).Select(m => m.StringValue()).FirstOrDefault(s => s is not null) ?? "";

    /// <summary>
    /// _description: a plist MHOD's "description", otherwise the first string MHOD 3. Plist MHODs are compared by
    /// their bytes (stricter than iOpenPod, which compares only the parsed description).
    /// </summary>
    private static IEnumerable<string> PlaylistDescription(Chunk row) =>
        row.ChildrenWith("mhod").Where(m => m.MhodType == MhodType.PlaylistPlist).Select(m => Convert.ToHexString(m.Serialize()))
            .Append(row.ChildrenWith("mhod").Where(m => m.MhodType == MhodType.Album).Select(m => m.StringValue()).FirstOrDefault(s => s is not null) ?? "");
}
