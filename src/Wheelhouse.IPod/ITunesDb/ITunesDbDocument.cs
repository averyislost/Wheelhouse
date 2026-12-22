// Ported from iOpenPod (src/iPodDB/library/_playlist_datasets.py is_master/is_visible/is_podcasts,
// _playlist_writing.py position_item/edit_playlist, _hidden_writing.py reconcile_hidden/ensure_master_indexes,
// _identities.py IdentityAllocator), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using Wheelhouse.IPod.Nano;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// An editable, lossless iTunesDB. Load → edit → <see cref="Write"/>. Unedited parts keep their exact bytes.
/// Supported edits follow iOpenPod's write policy, with or without iTunes' album and artist tables;
/// anything that isn't ported is refused rather than guessed.
/// </summary>
public sealed partial class ITunesDbDocument
{
    public Chunk Root { get; }

    /// <summary>
    /// This is the song list of an iPod nano (5th to 7th generation), which reads its small databases instead: a missing dataset 2
    /// or browse index isn't added, and podcasts are put in order (by release date) in every write as long as there are any.
    /// </summary>
    public bool ForNano { get; init; }
    private readonly byte[] _suffix;

    private ITunesDbDocument(Chunk root, byte[] suffix) { Root = root; _suffix = suffix; }

    /// <summary>A second signature (HASH72) some databases carry next to their HASH58 one: what it was made with, to make it again.</summary>
    private Hash72Material? SecondSignature { get; init; }

    /// <summary>Reads a song list; a packed one (iTunesCDB, <see cref="ForNano"/>) is unpacked first.</summary>
    public static ITunesDbDocument Load(byte[] data)
    {
        var packed = CompressedDatabase.Is(data);
        var root = Chunk.ParseDatabase(packed ? CompressedDatabase.Unpack(data) : data, out var suffix);
        if (root.Header.Length >= 0xAA && root.U16(0xA8) != 0)
            throw new ITunesDbFormatException("This iPod's song list says it is packed, but it isn't.");
        return new ITunesDbDocument(root, suffix) { ForNano = packed, SecondSignature = packed ? null : Hash72.FromDatabase(data) };
    }

    /// <summary>Serialize, unpacked. With a FireWire GUID the result is HASH58-signed; without one the hashing scheme is cleared (iOpenPod's "checksum none").</summary>
    public byte[] Write(byte[]? firewireGuid = null)
    {
        var bytes = Root.Serialize();
        if (_suffix.Length > 0) bytes = [.. bytes, .. _suffix];
        if (firewireGuid is not null) return Hash58.Sign(SecondSignature is null ? bytes : Hash72.Sign(bytes, SecondSignature), firewireGuid);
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

    /// <summary>The playlist list that counts: dataset 3, or dataset 2 on the oldest iPods, which have only that one.</summary>
    private int MainPlaylists => Datasets(3).Any() ? 3 : 2;

    /// <summary>Shared ending for every iPod refusal (database edits and saves): nothing was changed.</summary>
    internal const string NothingChanged = "Nothing was changed.";

    // mhyp fields
    private const ushort PodcastFlag = 0x1, FolderFlag = 0x100;     // playlist_kind_flags bits
    private static ulong PlaylistIdOf(Chunk p) => p.U64(0x1C);
    private static bool MasterFlag(Chunk p) => (p.U8(0x14) & 1) != 0;
    private static ushort Mhsd5Type(Chunk p) => p.U16(0x50);
    private static ushort KindFlags(Chunk p) => p.U16(0x2A);
    private static bool HasPodcastFlag(Chunk p) => (KindFlags(p) & PodcastFlag) != 0;
    private static bool IsFolder(Chunk p) => (KindFlags(p) & FolderFlag) != 0;
    private static bool IsGeniusMix(Chunk p) => (p.U16(0x52) & 0xFF) == 32;
    public static bool IsMaster(int kind, Chunk p) => kind is 2 or 3 && MasterFlag(p) && Mhsd5Type(p) == 0;
    private static bool IsVisible(int kind, Chunk p) => kind is 2 or 3 && !MasterFlag(p) && Mhsd5Type(p) == 0 && !IsGeniusMix(p);
    private static bool IsPodcasts(int kind, Chunk p) => kind == 3 && IsVisible(kind, p) && HasPodcastFlag(p) && !IsFolder(p);

    // mhip fields
    private static bool IsGroup(Chunk ip) => ip.U8(0x11) != 0;
    private static uint TrackIdOf(Chunk ip) => ip.U32(0x18);
    private static uint GroupIdOf(Chunk ip) => ip.U32(0x14);       // group_id (podcast group rows)
    private static uint GroupIdRefOf(Chunk ip) => ip.U32(0x20);    // group_id_ref: the group this item belongs to

    /// <summary>Refuse layouts iOpenPod refuses to edit, and the ones that aren't ported.</summary>
    private void RequireSupportedLayout()
    {
        const string LaidOut = "This iPod's library is laid out in a way Wheelhouse can't safely change yet";
        int flat = Datasets(2).Count(), grouped = Datasets(3).Count();
        if (flat > 1 || grouped > 1)
            throw new NotSupportedException($"{LaidOut} (it has two copies of its playlist list). {NothingChanged}");
        if (new[] { 1, AlbumTable, ArtistTable }.Any(kind => Datasets(kind).Count() > 1))
            throw new NotSupportedException($"{LaidOut} (it has two copies of its song, album or artist list). {NothingChanged}");
        foreach (var (kind, row) in PlaylistRows(2, 3))
            if (IsMaster(kind, row))
                foreach (var m in row.ChildrenWith("mhod").Where(m => m.MhodType is MhodType.LibraryIndex or MhodType.LibraryJumpTable))
                    if (!BrowseIndex.Kinds.Contains(m.U32Body(0)) && !IsAlbumIndex(m))   // a browse index sort type nobody understands
                        throw new NotSupportedException($"{LaidOut} (its song list is sorted for browsing in a way Wheelhouse can't rebuild). {NothingChanged}");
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

    // ---------- removing tracks ----------

    /// <summary>
    /// Remove tracks (by MHIT track id) the way iOpenPod's Library write does: the MHITs go, every playlist
    /// occurrence goes, edited playlists are renumbered, master browse indexes are rebuilt, and a type-3-only
    /// database gains its dataset-2 companion. Other records keep their exact bytes.
    /// Returns the iPod locations (":iPod_Control:Music:…") of the removed tracks, so their files can be deleted.
    /// </summary>
    public IReadOnlyList<string> RemoveTracks(IReadOnlyCollection<uint> trackIds) => Apply(trackIds, [], [], []).RemovedLocations;

    /// <summary>
    /// Drop removed tracks' occurrences from one playlist row, edited in place in every dataset (dataset 2 rows keep
    /// their own MHODs). Visible lists are renumbered 0..n (edit_playlist); hidden firmware lists keep a grouped
    /// item's group id as its position (reconcile's hidden-list branch).
    /// </summary>
    private static void RemoveOccurrences(Chunk row, HashSet<uint> remove, bool hidden)
    {
        var before = row.Children.Count;
        row.Children.RemoveAll(c => c.Marker == "mhip" && !IsGroup(c) && remove.Contains(TrackIdOf(c)));
        if (row.Children.Count == before) return;
        uint position = 0;
        foreach (var ip in row.ChildrenWith("mhip"))
        {
            if (IsGroup(ip)) continue;
            SetItemPosition(ip, hidden && GroupIdRefOf(ip) != 0 ? GroupIdOf(ip) : position);
            position++;
        }
    }

    // ---------- master browse indexes (reconcile_hidden / ensure_master_indexes) ----------

    /// <summary>
    /// The browse indexes of the masters in datasets 2 and 3, after the track list or browse text changed.
    /// <para>reconcile_hidden: index MHODs whose sort type is in <paramref name="affectedSorts"/> (null = all, as
    /// after adding/removing songs) are rewritten in place.</para>
    /// <para>ensure_master_indexes: missing standard pairs are added to every master when
    /// <paramref name="existingMasters"/> is null (songs added/removed); otherwise only to masters not in that set
    /// (ones created by this write, like a new dataset-2 companion).</para>
    /// </summary>
    private void RebuildMasterIndexes(IReadOnlySet<uint>? affectedSorts, IReadOnlySet<(int Kind, ulong Id)>? existingMasters)
    {
        var tracks = Tracks;
        var mhits = tracks.ToDictionary(t => t.U32(0x10));
        var trackOrder = tracks.Select(BrowseTrack.FromMhit).ToList();
        foreach (var (kind, row) in PlaylistRows(2, 3))
        {
            if (!IsMaster(kind, row)) continue;
            if (affectedSorts is null || affectedSorts.Count > 0)
            {
                // MHOD 52 entries address the master's MHIPs (its order), not the MHIT table. A master that doesn't
                // list every track exactly once falls back to track order, as iOpenPod does.
                var ordered = row.ChildrenWith("mhip").Select(TrackIdOf).Where(mhits.ContainsKey)
                    .Select(id => BrowseTrack.FromMhit(mhits[id])).ToList();
                if (ordered.Count != mhits.Count) ordered = trackOrder;
                var cache = new Dictionary<uint, BrowseIndexResult>();
                BrowseIndexResult Get(uint sort) => cache.TryGetValue(sort, out var r) ? r : cache[sort] = BrowseIndex.Build(ordered, sort);
                foreach (var m in row.ChildrenWith("mhod"))
                {
                    if (m.MhodType is not (MhodType.LibraryIndex or MhodType.LibraryJumpTable)) continue;
                    var sort = m.U32Body(0);
                    if (sort == AlbumIndex.SortType) continue;      // rebuilt last, by RebuildAlbumIndexes
                    if (affectedSorts is not null && !affectedSorts.Contains(sort)) continue;
                    if (m.MhodType == MhodType.LibraryIndex) WriteLibraryIndex(m, Get(sort).Order);
                    else WriteJumpTable(m, Get(sort).Jumps);
                }
            }

            if (ForNano || trackOrder.Count == 0 || existingMasters?.Contains((kind, PlaylistIdOf(row))) == true) continue;
            // New pairs use track order (iOpenPod's resolved index_map). After a structural rebuild the master lists
            // the tracks in that same order, so this equals the master's order there.
            var present = row.ChildrenWith("mhod").Where(m => m.MhodType is MhodType.LibraryIndex or MhodType.LibraryJumpTable)
                .Select(m => (m.MhodType, m.U32Body(0))).ToHashSet();
            foreach (var sort in BrowseIndex.StandardKinds)
            {
                bool needIndex = !present.Contains((MhodType.LibraryIndex, sort)), needJumps = !present.Contains((MhodType.LibraryJumpTable, sort));
                if (!needIndex && !needJumps) continue;
                var index = BrowseIndex.Build(trackOrder, sort);
                if (needIndex) row.Children.Add(NewLibraryIndex(sort, index.Order));
                if (needJumps) row.Children.Add(NewJumpTable(sort, index.Jumps));
            }
            // MHODs precede MHIPs (stable).
            var sorted = row.Children.OrderBy(c => c.Marker == "mhip").ToList();
            row.Children.Clear();
            row.Children.AddRange(sorted);
        }
    }

    // ---------- the album order iTunes writes (reconcile_album_indexes) ----------

    private static bool IsAlbumIndex(Chunk m) => m.Marker == "mhod" && m.MhodType == MhodType.LibraryIndex && m.U32Body(0) == AlbumIndex.SortType;

    /// <summary>A main list's songs in its own order.</summary>
    private static List<BrowseSong> MasterSongs(Chunk master, Dictionary<uint, BrowseSong> songs) =>
        master.ChildrenWith("mhip").Select(TrackIdOf).Where(songs.ContainsKey).Select(id => songs[id]).ToList();

    private List<(uint, ulong)> AlbumSongs() => TableRows("mhia").Select(r => (r.U32(OffRowId), r.U64(OffAlbumSong))).ToList();

    private static uint[] ReadLibraryIndex(Chunk m)
    {
        var count = (int)m.U32Body(4);
        if (count < 0 || 0x30 + (long)count * 4 > m.Body!.Length) throw new ITunesDbFormatException("A browse index runs past its end.");
        return Enumerable.Range(0, count).Select(i => m.U32Body(0x30 + i * 4)).ToArray();
    }

    /// <summary>Each main list's album order as read: null when it has none, or more than one.</summary>
    private Dictionary<(int Kind, ulong Id), (AlbumIndex.Source Source, uint[]? Order)> ReadAlbumIndexes(IReadOnlyList<BrowseSong> songs)
    {
        var byId = songs.ToDictionary(s => s.TrackId);
        var result = new Dictionary<(int, ulong), (AlbumIndex.Source, uint[]?)>();
        foreach (var (kind, row) in PlaylistRows(2, 3))
        {
            if (!IsMaster(kind, row)) continue;
            var found = row.ChildrenWith("mhod").Where(IsAlbumIndex).ToList();
            result[(kind, PlaylistIdOf(row))] = (new AlbumIndex.Source(MasterSongs(row, byId), AlbumSongs()), found.Count == 1 ? ReadLibraryIndex(found[0]) : null);
        }
        return result;
    }

    /// <param name="podcasts">Podcasts are being put in order: a main list with episodes gets an album order if it has none.</param>
    private void RebuildAlbumIndexes(Dictionary<(int Kind, ulong Id), (AlbumIndex.Source Source, uint[]? Order)> before, bool podcasts)
    {
        var masters = PlaylistRows(2, 3).Where(p => IsMaster(p.Kind, p.Row)).ToList();
        var rows = masters.Where(p => p.Row.ChildrenWith("mhod").Any(IsAlbumIndex)).ToList();
        if (rows.Count == 0 && !podcasts) return;
        var songs = Tracks.Select(m => BrowseSong.FromMhit(m, stored: true)).ToDictionary(s => s.TrackId);
        if (podcasts)
            foreach (var (_, row) in masters.Except(rows))
            {
                var listed = MasterSongs(row, songs);
                if (!listed.Any(s => s.Podcast)) continue;
                var first = row.Children.FindIndex(c => c.Marker == "mhip");
                row.Children.Insert(first < 0 ? row.Children.Count : first,
                    NewLibraryIndex(AlbumIndex.SortType, AlbumIndex.Build(new AlbumIndex.Source(listed, AlbumSongs()))));
            }
        foreach (var (kind, row) in rows)
        {
            var id = PlaylistIdOf(row);
            var targets = row.ChildrenWith("mhod").Where(IsAlbumIndex).ToList();
            if (!(before.TryGetValue((kind, id), out var was) || before.TryGetValue((3, id), out was) || before.TryGetValue((2, id), out was))
                || was.Order is null || targets.Count != 1)
                throw new NotSupportedException($"This iPod's album order is stored in a way Wheelhouse can't rebuild. {NothingChanged}");
            if (AlbumIndex.Rebuild(was.Source, new AlbumIndex.Source(MasterSongs(row, songs), AlbumSongs()), was.Order, podcasts) is { } order)
                WriteLibraryIndex(targets[0], order);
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
        m.SetU32(0x0C, MhodType.LibraryIndex);
        m.Body = new byte[0x30];
        BinaryPrimitives.WriteUInt32LittleEndian(m.Body, sort);
        WriteLibraryIndex(m, order);
        return m;
    }

    private static Chunk NewJumpTable(uint sort, (ushort, uint, uint)[] jumps)
    {
        var m = Chunk.Create("mhod", 24);
        m.SetU32(0x0C, MhodType.LibraryJumpTable);
        m.Body = new byte[0x10];
        BinaryPrimitives.WriteUInt32LittleEndian(m.Body, sort);
        WriteJumpTable(m, jumps);
        return m;
    }

}

internal static class ChunkBodyExtensions
{
    /// <summary>u32 at an offset into an MHOD body (body offset 0 = chunk offset 0x18).</summary>
    public static uint U32Body(this Chunk m, int at) =>
        m.Body is { } b && at + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at)) : 0;
}
