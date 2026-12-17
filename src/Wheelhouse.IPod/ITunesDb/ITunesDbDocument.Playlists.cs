// Ported from iOpenPod (src/iPodDB/library/_playlist_writing.py playlist_preferences/position_item/edit_playlist,
// _reconcile.py reconcile, _resolve_write.py playlist identity allocation, _write_analysis.py playlist checks,
// _playlist_datasets.py structure_issues, playlists.py playlist_entries,
// iTunesDB/shared/chunk_defs/mhod_payloads/contextual_100_mhod.py DEFAULT_PLAYLIST_PREFERENCES),
// Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

namespace Wheelhouse.IPod.ITunesDb;

public sealed partial class ITunesDbDocument
{
    private const int NewMhypHeaderSize = 0xB8;
    private const string Deleted = "deleted";

    /// <summary>
    /// New ordinary playlist with these songs in this order (a song may appear more than once). Returns its persistent
    /// id (mhyp @0x1C). As in iOpenPod, the id is chosen here: one more than the largest playlist id in the database.
    /// The playlist is added at the end of dataset 3 and of its dataset-2 copy, which a type-3-only database gains.
    /// </summary>
    public ulong CreatePlaylist(string name, IReadOnlyList<uint> trackIds) =>
        Apply([], [], [], [new NewPlaylistEdit(name, trackIds)]).CreatedPlaylists[0];

    /// <summary>
    /// Rename (name not null) and/or replace the song list (trackIds not null) of an ordinary playlist. Songs that stay
    /// keep their existing playlist entries (the first unused entry for that song, in order); others get new entries.
    /// Edited in place in dataset 3 and in its dataset-2 copy, which keeps its own private data.
    /// </summary>
    public void SetPlaylist(ulong persistentId, string? name, IReadOnlyList<uint>? trackIds) =>
        Apply([], [], [], [new ChangePlaylistEdit(persistentId, name, trackIds)]);

    /// <summary>
    /// Delete an ordinary or smart playlist (never the master, podcast, Genius or folder playlists). Only its own rows go:
    /// the songs and the other playlists stay as they are.
    /// </summary>
    public void DeletePlaylist(ulong persistentId) => Apply([], [], [], [new DeletePlaylistEdit(persistentId)]);

    /// <summary>edit_playlist with no prior record: header defaults, playlist preferences, title, then the songs.</summary>
    private Chunk NewPlaylistRow(ulong id, string name, IReadOnlyList<uint> trackIds, Dictionary<uint, Chunk> mhits, HashSet<Chunk> fresh)
    {
        var row = Chunk.Create("mhyp", NewMhypHeaderSize);
        row.SetU16(0x28, 1);                    // serialized_repeat_override default
        row.SetU64(0x1C, id);                   // playlist_id
        row.SetU64(0x44, id);                   // playlist_id_2
        row.SetU64(0x3C, Root.U64(0x24));       // db_id_2 from the database header
        row.Children.Add(PlaylistPreferences());
        EditText(row, MhodType.Title, name, first: true);
        for (var i = 0; i < trackIds.Count; i++)
        {
            var ip = NewMhip(trackIds[i], mhits[trackIds[i]].U64(0x70));
            SetItemPosition(ip, (uint)i);
            fresh.Add(ip);
            row.Children.Add(ip);
        }
        return row;
    }

    /// <summary>
    /// edit_playlist's item rebuild with playlist_entries' identity rule: each song reuses the first unused existing
    /// entry for that song; others get a new MHIP. All items are renumbered 0..n; MHODs stay before them.
    /// </summary>
    private static void ReplacePlaylistItems(Chunk row, IReadOnlyList<uint> trackIds, Dictionary<uint, Chunk> mhits, HashSet<Chunk> fresh)
    {
        var available = new Dictionary<uint, Queue<Chunk>>();
        foreach (var ip in row.ChildrenWith("mhip"))
        {
            if (!available.TryGetValue(TrackIdOf(ip), out var q)) available[TrackIdOf(ip)] = q = new();
            q.Enqueue(ip);
        }
        var items = new List<Chunk>();
        foreach (var tid in trackIds)
        {
            if (available.TryGetValue(tid, out var q) && q.Count > 0) { items.Add(q.Dequeue()); continue; }
            var ip = NewMhip(tid, mhits[tid].U64(0x70));
            fresh.Add(ip);
            items.Add(ip);
        }
        for (var i = 0; i < items.Count; i++) SetItemPosition(items[i], (uint)i);
        var metadata = row.Children.Where(c => c.Marker != "mhip").ToList();
        row.Children.Clear();
        row.Children.AddRange(metadata);
        row.Children.AddRange(items);
    }

    /// <summary>playlist_preferences(): MHOD 100 with iOpenPod's default playlist view preferences.</summary>
    private static Chunk PlaylistPreferences()
    {
        var m = Chunk.Create("mhod", 24);
        m.SetU32(0x0C, MhodType.PlaylistPosition);  // type 100 (under an MHYP it holds view preferences)
        m.Body = [.. DefaultPlaylistPreferences, .. new byte[500]];
        return m;
    }

    private static readonly byte[] DefaultPlaylistPreferences = Convert.FromHexString(
        "000000000000000000000000000000000000000000000000"
        + "84000100050000000900000003000000010012000000000000000000"
        + "1400640001000000000000000000000014003200010000000000000000000000"
        + "14005a0001000000000000000000000014005000010000000000000000000000"
        + "15007d0001000000");

    // ---------- checks (all before anything changes) ----------

    /// <summary>The supported layout plus the playlist structure iOpenPod requires before editing playlists.</summary>
    private void RequirePlaylistLayout()
    {
        RequireSupportedLayout();
        var datasets = Root.ChildrenWith("mhsd").Where(d => d.U32(0x0C) is 2 or 3).ToList();
        if (datasets.Count == 0)
            throw new NotSupportedException($"This iPod's database has no playlist list yet, which Wheelhouse can't create. {NothingChanged}");
        // RequireSupportedLayout has already refused duplicate playlist datasets and a dataset 2 without dataset 3.
        foreach (var d in datasets)
        {
            var kind = (int)d.U32(0x0C);
            var rows = Rows(d).Where(r => r.Marker == "mhyp").ToList();
            // structure_issues: unique ids, exactly one master which comes first, at most one Podcasts list, no podcast folder.
            if (rows.Select(PlaylistIdOf).Distinct().Count() != rows.Count)
                throw new NotSupportedException($"Two playlists on this iPod share the same id. {NothingChanged}");
            var masters = rows.Where(r => IsMaster(kind, r)).ToList();
            if (masters.Count != 1 || rows[0] != masters[0])
                throw new NotSupportedException($"This iPod's playlist list doesn't start with exactly one main library list. {NothingChanged}");
            var podcasts = rows.Where(r => IsVisible(kind, r) && HasPodcastFlag(r)).ToList();
            if (podcasts.Count > 1 || podcasts.Any(IsFolder))
                throw new NotSupportedException($"This iPod's Podcasts list is set up in a way Wheelhouse can't safely edit around. {NothingChanged}");
        }
    }

    /// <summary>
    /// The playlist's row in dataset 3 (the authority; RequireSupportedLayout guarantees exactly one), refused unless
    /// it's an ordinary playlist (a smart one, or one with entries Wheelhouse can't rebuild, may still be deleted whole).
    /// </summary>
    private Chunk EditablePlaylist(ulong persistentId, string verb)
    {
        var deleting = verb == Deleted;
        var all = PlaylistRows(2, 3).Where(p => PlaylistIdOf(p.Row) == persistentId).ToList();
        if (all.Any(p => IsMaster(p.Kind, p.Row)))
            throw new InvalidOperationException($"The iPod's main library list (master playlist) can't be {verb}. {NothingChanged}");
        var row = all.FirstOrDefault(p => p.Kind == 3 && IsVisible(p.Kind, p.Row)).Row
            ?? throw new ArgumentException($"There's no playlist with id {persistentId:X16} on this iPod. {NothingChanged}");
        string? special =
            IsFolder(row) ? "a folder"
            : HasPodcastFlag(row) ? "the Podcasts list"
            : row.ChildrenWith("mhod").Any(m => m.MhodType == MhodType.GeniusSeed) ? "a Genius playlist"
            : !deleting && row.ChildrenWith("mhod").Any(m => m.MhodType is MhodType.SmartPrefs or MhodType.SmartRules) ? "a smart playlist"
            : null;
        if (special is not null)
            throw new NotSupportedException($"\"{PlaylistName(row)}\" is {special}; Wheelhouse can only change ordinary playlists. {NothingChanged}");
        if (row.U64(0x30) != 0)
            throw new NotSupportedException($"\"{PlaylistName(row)}\" is inside a playlist folder, which Wheelhouse can't edit yet. {NothingChanged}");
        if (deleting) return row;
        // edit_playlist moves entries it can't place (podcast groups, songs missing from the database) to the end; not
        // ported, so refuse when any copy of the playlist has them.
        var known = Tracks.Select(t => t.U32(0x10)).ToHashSet();
        if (all.Any(p => p.Row.ChildrenWith("mhip").Any(ip => IsGroup(ip) || !known.Contains(TrackIdOf(ip)))))
            throw new NotSupportedException($"This playlist has entries Wheelhouse can't handle yet. {NothingChanged}");
        return row;
    }

    /// <summary>
    /// The edits that put each stand-in where the removed song (<paramref name="standIns"/>: removed → stays) was, in every
    /// ordinary playlist that lists it; a song the playlist already has isn't listed again. Playlists Wheelhouse can't edit
    /// are left out (they just lose the removed song), as are those in <paramref name="except"/>, which are changed anyway.
    /// </summary>
    internal List<PlaylistEdit> StandInEdits(IReadOnlyDictionary<uint, uint> standIns, IReadOnlySet<uint> removing, IReadOnlySet<ulong> except)
    {
        var result = new List<PlaylistEdit>();
        foreach (var (_, row) in PlaylistRows(3))
        {
            var id = PlaylistIdOf(row);
            var songs = row.ChildrenWith("mhip").Select(TrackIdOf).ToList();
            if (except.Contains(id) || !songs.Any(standIns.ContainsKey)) continue;
            try { EditablePlaylist(id, "changed"); }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException) { continue; }
            var listed = songs.ToHashSet();
            var after = new List<uint>();
            foreach (var song in songs)
                if (standIns.TryGetValue(song, out var stays)) { if (listed.Add(stays)) after.Add(stays); }
                else if (!removing.Contains(song)) after.Add(song);
            result.Add(new ChangePlaylistEdit(id, null, after));
        }
        return result;
    }

    private static void ValidatePlaylistName(string name)
    {
        // Python's str.strip() also treats U+001C..U+001F as whitespace.
        if (name.All(c => char.IsWhiteSpace(c) || c is >= '\u001C' and <= '\u001F')) throw new ArgumentException($"Give the playlist a name. {NothingChanged}");
        if (!IsValidUtf16(name)) throw new ArgumentException($"The playlist name contains an invalid Unicode character. {NothingChanged}");
    }
}
