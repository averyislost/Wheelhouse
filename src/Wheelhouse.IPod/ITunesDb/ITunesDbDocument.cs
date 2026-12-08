// Ported from iOpenPod (src/iPodDB/library/_playlist_datasets.py ensure_companion/_flat_playlist,
// _playlist_writing.py position_item/edit_playlist, _hidden_writing.py reconcile_hidden/ensure_master_indexes,
// _playlist_mirroring.py synchronize_counterparts, _identities.py IdentityAllocator), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// An editable, lossless iTunesDB. Load → edit → <see cref="Write"/>. Unedited parts keep their exact bytes.
/// Supported edits follow iOpenPod's write policy for databases without album/artist tables
/// (the layout MediaMonkey writes); anything else is refused rather than guessed.
/// </summary>
public sealed partial class ITunesDbDocument
{
    public Chunk Root { get; }
    private readonly byte[] _suffix;

    private ITunesDbDocument(Chunk root, byte[] suffix) { Root = root; _suffix = suffix; }

    public static ITunesDbDocument Load(byte[] data)
    {
        var root = Chunk.ParseDatabase(data, out var suffix);
        if (root.Header.Length >= 0xAA && root.U16(0xA8) != 0)
            throw new ITunesDbFormatException("This is a compressed iTunesCDB (newer iPod nanos), which isn't supported yet.");
        return new ITunesDbDocument(root, suffix);
    }

    /// <summary>Serialize. With a FireWire GUID the result is HASH58-signed; without one the hashing scheme is cleared (iOpenPod's "checksum none").</summary>
    public byte[] Write(byte[]? firewireGuid = null)
    {
        var bytes = Root.Serialize();
        if (_suffix.Length > 0) bytes = [.. bytes, .. _suffix];
        if (firewireGuid is not null) return Hash58.Sign(bytes, firewireGuid);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x30), 0);
        return bytes;
    }

    // ---------- structure helpers ----------

    public IEnumerable<Chunk> Datasets(int type) => Root.ChildrenWith("mhsd").Where(d => d.U32(0x0C) == type);
    private static List<Chunk> Rows(Chunk dataset) => dataset.Children.Count > 0 ? dataset.Children[0].Children : [];

    public IReadOnlyList<Chunk> Tracks => Datasets(1).SelectMany(Rows).Where(c => c.Marker == "mhit").ToList();
    /// <summary>All MHITs in document order (iOpenPod's find_chunks(MhitHeader) also sees datasets 6 and 10).</summary>
    private IEnumerable<Chunk> AllMhits => Root.ChildrenWith("mhsd").SelectMany(Rows).Where(c => c.Marker == "mhit");

    private IEnumerable<(int Kind, Chunk Row)> PlaylistRows(params int[] kinds) =>
        Root.ChildrenWith("mhsd").Where(d => kinds.Contains((int)d.U32(0x0C)))
            .SelectMany(d => Rows(d).Where(r => r.Marker == "mhyp").Select(r => ((int)d.U32(0x0C), r)));

    // mhyp fields
    private static bool MasterFlag(Chunk p) => (p.U8(0x14) & 1) != 0;
    private static ushort Mhsd5Type(Chunk p) => p.U16(0x50);
    private static ushort KindFlags(Chunk p) => p.U16(0x2A);
    private static bool IsGeniusMix(Chunk p) => (p.U16(0x52) & 0xFF) == 32;
    public static bool IsMaster(int kind, Chunk p) => kind is 2 or 3 && MasterFlag(p) && Mhsd5Type(p) == 0;
    private static bool IsVisible(int kind, Chunk p) => kind is 2 or 3 && !MasterFlag(p) && Mhsd5Type(p) == 0 && !IsGeniusMix(p);
    private static bool IsPodcasts(int kind, Chunk p) => kind == 3 && IsVisible(kind, p) && (KindFlags(p) & 1) != 0 && (KindFlags(p) & 0x100) == 0;

    // mhip fields
    private static bool IsGroup(Chunk ip) => ip.U8(0x11) != 0;
    private static uint TrackIdOf(Chunk ip) => ip.U32(0x18);

    /// <summary>Refuse structural edits iOpenPod's simple path doesn't cover (album/artist tables, extra track lists).</summary>
    private void RequireSupportedLayout()
    {
        foreach (var d in Root.ChildrenWith("mhsd"))
        {
            var type = d.U32(0x0C);
            if (type is 4 or 6 or 8 or 10)
                throw new NotSupportedException($"Editing databases with dataset {type} (album/artist/extra track lists) isn't ported from iOpenPod yet.");
        }
        foreach (var (kind, row) in PlaylistRows(2, 3))
            if (IsMaster(kind, row))
                foreach (var m in row.ChildrenWith("mhod").Where(m => m.MhodType is 52 or 53))
                    if (!BrowseIndex.Kinds.Contains(m.U32Body(0)))
                        throw new NotSupportedException($"The master playlist has a browse index (sort type {m.U32Body(0)}) that can't be rebuilt yet.");
    }

    // ---------- identity allocation (IdentityAllocator) ----------

    private sealed class Allocator
    {
        private readonly HashSet<ulong> _used;
        private readonly ulong _limit;
        private ulong _cursor;

        public Allocator(IEnumerable<ulong> existing, int bits)
        {
            _used = existing.ToHashSet();
            _limit = bits >= 64 ? ulong.MaxValue : 1UL << bits;
            _cursor = (_used.Count == 0 ? 0 : _used.Max()) + 1;
        }

        public ulong Take()
        {
            if (_cursor >= _limit) _cursor = 1;
            var start = _cursor;
            while (_used.Contains(_cursor))
            {
                _cursor++;
                if (_cursor >= _limit) _cursor = 1;
                if (_cursor == start) throw new InvalidOperationException("No unused identities remain.");
            }
            var result = _cursor;
            _used.Add(result);
            _cursor++;
            return result;
        }
    }

    private Allocator OccurrenceAllocator() =>
        new(Root.ChildrenWith("mhsd").SelectMany(Rows).SelectMany(r => r.ChildrenWith("mhip")).Select(ip => ip.U64(0x3C)), 64);

    // ---------- playlist items ----------

    /// <summary>position_item: set (or add) the MHOD 100 position on an MHIP.</summary>
    private static void SetItemPosition(Chunk ip, uint position)
    {
        var found = false;
        foreach (var m in ip.ChildrenWith("mhod"))
            if (m.Position is not null) { m.SetPosition(position); found = true; }
        if (!found) ip.Children.Add(Chunk.NewPositionMhod(position));
    }

    private static uint? ItemPosition(Chunk ip) => ip.ChildrenWith("mhod").Select(m => m.Position).FirstOrDefault(p => p is not null);

    private static Chunk NewMhip(uint trackId, ulong trackPersistentId)
    {
        var ip = Chunk.Create("mhip", 76);
        ip.SetU32(0x18, trackId);
        ip.SetU64(0x2C, trackPersistentId);
        return ip;
    }

    // ---------- companion dataset 2 (ensure_companion / _flat_playlist) ----------

    /// <summary>A database with only dataset 3 gets a flat dataset-2 copy, inserted right after it.</summary>
    private void EnsureCompanion(Allocator allocator)
    {
        if (Datasets(2).Any() || Datasets(3).FirstOrDefault() is not { } source) return;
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
                throw new InvalidOperationException("Cannot create a standard companion from an ambiguous Master Playlist.");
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

    // ---------- removing tracks ----------

    /// <summary>
    /// Remove tracks (by MHIT track id) the way iOpenPod's Library write does: the MHITs go, every playlist
    /// occurrence goes, edited playlists are renumbered, master browse indexes are rebuilt, and a type-3-only
    /// database gains its dataset-2 companion. Other records keep their exact bytes.
    /// Returns the iPod locations (":iPod_Control:Music:…") of the removed tracks, so their files can be deleted.
    /// </summary>
    public IReadOnlyList<string> RemoveTracks(IReadOnlyCollection<uint> trackIds)
    {
        RequireSupportedLayout();
        var remove = trackIds.ToHashSet();
        var locations = new List<string>();
        var found = Tracks.Where(t => remove.Contains(t.U32(0x10))).ToList();
        if (found.Count != remove.Count) throw new ArgumentException("Some track ids aren't in the database.");

        EnsureCompanion(OccurrenceAllocator());

        foreach (var t in found)
            if (t.ChildrenWith("mhod").FirstOrDefault(m => m.MhodType == MhodType.Location)?.StringValue() is { } loc) locations.Add(loc);
        var originalIds = Tracks.Select(t => t.U32(0x10)).ToHashSet();
        foreach (var d in Datasets(1)) Rows(d).RemoveAll(t => t.Marker == "mhit" && remove.Contains(t.U32(0x10)));

        // Dataset 3 owns playlist relationships: the master is rebuilt in track order; other lists drop the
        // removed entries and renumber (edit_playlist).
        foreach (var (kind, row) in PlaylistRows(3, 5))
            if (IsMaster(kind, row)) RebuildMaster(row, originalIds, []);
            else RemoveOccurrences(row, remove);

        RebuildMasterIndexes(3);
        SynchronizeCompanion();
        return locations;
    }

    private static void RemoveOccurrences(Chunk row, HashSet<uint> remove)
    {
        var before = row.Children.Count;
        row.Children.RemoveAll(c => c.Marker == "mhip" && !IsGroup(c) && remove.Contains(TrackIdOf(c)));
        if (row.Children.Count == before) return;
        uint position = 0;
        foreach (var ip in row.ChildrenWith("mhip"))
            if (!IsGroup(ip)) SetItemPosition(ip, position++);
    }

    // ---------- master browse indexes (reconcile_hidden / ensure_master_indexes) ----------

    private void RebuildMasterIndexes(params int[] kinds)
    {
        var mhits = Tracks.ToDictionary(t => t.U32(0x10));
        foreach (var (kind, row) in PlaylistRows(kinds))
        {
            if (!IsMaster(kind, row)) continue;
            // MHOD 52 entries address the master's MHIPs (its order), not the MHIT table.
            var ordered = row.ChildrenWith("mhip").Select(ip => TrackIdOf(ip)).Where(mhits.ContainsKey)
                .Select(id => BrowseTrack.FromMhit(mhits[id])).ToList();
            if (ordered.Count != mhits.Count) ordered = mhits.Values.Select(BrowseTrack.FromMhit).ToList();
            if (ordered.Count == 0) continue;
            var cache = new Dictionary<uint, BrowseIndexResult>();
            BrowseIndexResult Get(uint sort) => cache.TryGetValue(sort, out var r) ? r : cache[sort] = BrowseIndex.Build(ordered, sort);

            foreach (var m in row.ChildrenWith("mhod").ToList())
            {
                if (m.MhodType == 52) WriteLibraryIndex(m, Get(m.U32Body(0)).Order);
                else if (m.MhodType == 53) WriteJumpTable(m, Get(m.U32Body(0)).Jumps);
            }

            var present = row.ChildrenWith("mhod").Where(m => m.MhodType is 52 or 53).Select(m => (m.MhodType, m.U32Body(0))).ToHashSet();
            foreach (var sort in BrowseIndex.StandardKinds)
            {
                if (!present.Contains((52, sort))) row.Children.Add(NewLibraryIndex(sort, Get(sort).Order));
                if (!present.Contains((53, sort))) row.Children.Add(NewJumpTable(sort, Get(sort).Jumps));
            }
            // MHODs precede MHIPs (stable).
            var sorted = row.Children.OrderBy(c => c.Marker == "mhip").ToList();
            row.Children.Clear();
            row.Children.AddRange(sorted);
        }
    }

    // MHOD 52: prefix to 0x48 (sort type 0x18, count 0x1C, 40 bytes), then u32 entries, then retained suffix.
    private static void WriteLibraryIndex(Chunk m, uint[] order)
    {
        var body = m.Body!;
        var oldCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
        var suffix = body.AsSpan(0x30 + oldCount * 4).ToArray();
        var nb = new byte[0x30 + order.Length * 4 + suffix.Length];
        body.AsSpan(0, 0x30).CopyTo(nb);
        BinaryPrimitives.WriteUInt32LittleEndian(nb.AsSpan(4), (uint)order.Length);
        for (var i = 0; i < order.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(nb.AsSpan(0x30 + i * 4), order[i]);
        suffix.CopyTo(nb, 0x30 + order.Length * 4);
        m.Body = nb;
    }

    // MHOD 53: prefix to 0x28 (sort type 0x18, count 0x1C, 8 bytes), then 12-byte entries, then retained suffix.
    private static void WriteJumpTable(Chunk m, (ushort Letter, uint Start, uint Count)[] jumps)
    {
        var body = m.Body!;
        var oldCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
        var suffix = body.AsSpan(0x10 + oldCount * 12).ToArray();
        var nb = new byte[0x10 + jumps.Length * 12 + suffix.Length];
        body.AsSpan(0, 0x10).CopyTo(nb);
        BinaryPrimitives.WriteUInt32LittleEndian(nb.AsSpan(4), (uint)jumps.Length);
        for (var i = 0; i < jumps.Length; i++)
        {
            var at = 0x10 + i * 12;
            BinaryPrimitives.WriteUInt16LittleEndian(nb.AsSpan(at), jumps[i].Letter);
            BinaryPrimitives.WriteUInt32LittleEndian(nb.AsSpan(at + 4), jumps[i].Start);
            BinaryPrimitives.WriteUInt32LittleEndian(nb.AsSpan(at + 8), jumps[i].Count);
        }
        suffix.CopyTo(nb, 0x10 + jumps.Length * 12);
        m.Body = nb;
    }

    private static Chunk NewLibraryIndex(uint sort, uint[] order)
    {
        var m = Chunk.Create("mhod", 24);
        m.SetU32(0x0C, 52);
        m.Body = new byte[0x30];
        BinaryPrimitives.WriteUInt32LittleEndian(m.Body, sort);
        WriteLibraryIndex(m, order);
        return m;
    }

    private static Chunk NewJumpTable(uint sort, (ushort, uint, uint)[] jumps)
    {
        var m = Chunk.Create("mhod", 24);
        m.SetU32(0x0C, 53);
        m.Body = new byte[0x10];
        BinaryPrimitives.WriteUInt32LittleEndian(m.Body, sort);
        WriteJumpTable(m, jumps);
        return m;
    }

    // ---------- dataset 2 mirrors dataset 3 (synchronize_counterparts) ----------

    /// <summary>
    /// Make each dataset-2 row match its dataset-3 source: matching rows stay as they are; others are rebuilt from
    /// the source, reusing the companion's prior occurrences (their persistent ids) track by track.
    /// </summary>
    private void SynchronizeCompanion()
    {
        var source = Datasets(3).SingleOrDefault();
        var target = Datasets(2).SingleOrDefault();
        if (source is null || target is null) return;

        var allocator = OccurrenceAllocator();
        var targetRows = Rows(target).Where(r => r.Marker == "mhyp").ToList();
        var existing = targetRows.GroupBy(r => r.U64(0x1C)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var rows = new List<Chunk>();
        foreach (var row in Rows(source).Where(r => r.Marker == "mhyp"))
        {
            var retained = existing.GetValueOrDefault(row.U64(0x1C));
            if (retained is not null && Matches(row, retained)) { rows.Add(retained); continue; }

            var occurrences = new Dictionary<uint, Queue<Chunk>>();
            if (retained is not null)
                foreach (var ip in retained.ChildrenWith("mhip").Where(ip => !IsGroup(ip)))
                {
                    if (!occurrences.TryGetValue(TrackIdOf(ip), out var q)) occurrences[TrackIdOf(ip)] = q = new();
                    q.Enqueue(ip);
                }
            var podcastRow = (KindFlags(row) & 1) != 0;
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
        container.Children.Clear();
        container.Children.AddRange(children);
    }

    /// <summary>Same playlist header essentials, same metadata MHODs, same track occurrences in the same order and positions.</summary>
    private static bool Matches(Chunk source, Chunk target)
    {
        if (MasterFlag(source) != MasterFlag(target) || KindFlags(source) != KindFlags(target)
            || source.U16(0x52) != target.U16(0x52) || source.U32(0x2C) != target.U32(0x2C)
            || Mhsd5Type(source) != Mhsd5Type(target) || source.U64(0x30) != target.U64(0x30)) return false;
        var sm = source.ChildrenWith("mhod").Select(m => Convert.ToHexString(m.Serialize())).ToList();
        var tm = target.ChildrenWith("mhod").Select(m => Convert.ToHexString(m.Serialize())).ToList();
        if (!sm.SequenceEqual(tm)) return false;
        var si = source.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(ip => (TrackIdOf(ip), ItemPosition(ip))).ToList();
        var ti = target.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(ip => (TrackIdOf(ip), ItemPosition(ip))).ToList();
        if (si.Count != ti.Count) return false;
        for (var i = 0; i < si.Count; i++)
            if (si[i].Item1 != ti[i].Item1 || (si[i].Item2 is not null && si[i].Item2 != ti[i].Item2)) return false;
        return !target.ChildrenWith("mhip").Any(ip => IsGroup(ip) || ip.U32(0x20) != 0);
    }
}

internal static class ChunkBodyExtensions
{
    /// <summary>u32 at an offset into an MHOD body (body offset 0 = chunk offset 0x18).</summary>
    public static uint U32Body(this Chunk m, int at) =>
        m.Body is { } b && at + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at)) : 0;
}
