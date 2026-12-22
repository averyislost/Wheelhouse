// Ported from iOpenPod (src/iPodDB/library/_resolve_write.py resolve identity allocation, _identities.py allocate,
// _reconcile.py reconcile, _hidden_writing.py reconcile_hidden/_composers/ensure_master_indexes,
// _playlist_writing.py edit_playlist), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>A change to an ordinary playlist, made as part of <see cref="ITunesDbDocument.Apply"/>.</summary>
public abstract record PlaylistEdit;

/// <summary>
/// A new playlist: <paramref name="TrackIds"/> (songs on the iPod), then the songs being added in the same write, given
/// as indexes into its list of new songs (<paramref name="NewSongs"/>).
/// </summary>
public sealed record NewPlaylistEdit(string Name, IReadOnlyList<uint> TrackIds, IReadOnlyList<int>? NewSongs = null) : PlaylistEdit;

/// <summary>
/// Rename (<paramref name="Name"/> not null) and/or set the songs of a playlist: <paramref name="TrackIds"/> then the
/// new songs (indexes, as in <see cref="NewPlaylistEdit"/>). With <paramref name="TrackIds"/> null and new songs given,
/// they are added after the playlist's current songs.
/// </summary>
public sealed record ChangePlaylistEdit(ulong PersistentId, string? Name, IReadOnlyList<uint>? TrackIds, IReadOnlyList<int>? NewSongs = null) : PlaylistEdit;

public sealed record DeletePlaylistEdit(ulong PersistentId) : PlaylistEdit;

/// <summary>
/// What <see cref="ITunesDbDocument.Apply"/> did: the removed songs' iPod locations (":iPod_Control:Music:…"), the new
/// songs' ids (in the order given), and the new playlists' persistent ids (in the order of their edits).
/// </summary>
public sealed record ApplyResult(IReadOnlyList<string> RemovedLocations, IReadOnlyList<AddedIpodTrack> Added, IReadOnlyList<ulong> CreatedPlaylists);

public sealed partial class ITunesDbDocument
{
    private const int OffTrackId = 0x10, OffPersistentId = 0x70, OffPersistentId2 = 0xA8;   // mhit track_id, db_track_id(_2)
    private const int OffOccurrenceId = 0x3C;                                                 // mhip mhip_persistent_id

    /// <summary>
    /// One iOpenPod Library write carrying every kind of change: remove songs, edit songs (see
    /// <see cref="UpdateTracks"/>), add songs (see <see cref="AddTracks"/>) and change playlists, in one resolve and one
    /// reconcile. As in iOpenPod, new track, persistent and playlist ids are chosen over the database as it was read
    /// (a removed song's or deleted playlist's ids are never reused), the dataset-2 companion is made once, master
    /// browse indexes and composer ids are worked out once, and every new playlist entry gets its private id in one
    /// pass in document order at the end. Anything refused leaves the document exactly as it was.
    /// </summary>
    public ApplyResult Apply(IReadOnlyCollection<uint> remove, IReadOnlyList<IpodTrackUpdate> updates, IReadOnlyList<NewIpodTrack> add,
        IReadOnlyList<PlaylistEdit> playlists, TimeZoneInfo? deviceZone = null)
    {
        // A full copy of the tree, once per write (not per song), so any refusal can put it back exactly.
        var backup = Root.Clone();
        try
        {
            return ApplyCore(remove, updates, add, playlists, deviceZone);
        }
        catch
        {
            // Put everything back (the checks below run first, but the companion rebuild can still refuse).
            Root.Header = backup.Header;
            Root.Body = backup.Body;
            Root.Trailing = backup.Trailing;
            Root.Children.Clear();
            Root.Children.AddRange(backup.Children);
            throw;
        }
    }

    private ApplyResult ApplyCore(IReadOnlyCollection<uint> remove, IReadOnlyList<IpodTrackUpdate> updates, IReadOnlyList<NewIpodTrack> add,
        IReadOnlyList<PlaylistEdit> playlists, TimeZoneInfo? deviceZone)
    {
        // ---------- checks (nothing changes yet) ----------
        if (playlists.Count > 0) RequirePlaylistLayout();
        else RequireSupportedLayout();
        var removing = remove.ToHashSet();
        var removedTracks = CheckRemoval(removing);
        var byId = new Dictionary<uint, Chunk>();
        foreach (var t in Tracks) byId.TryAdd(t.U32(OffTrackId), t);
        var seen = new HashSet<uint>();
        foreach (var u in updates)
        {
            if (removing.Contains(u.TrackId))
                throw new ArgumentException($"Track {u.TrackId} is being removed, so it can't also be changed. {NothingChanged}");
            ValidateUpdate(u, byId, seen);
        }
        var visibleRows = PlaylistRows(MainPlaylists).Where(p => IsVisible(p.Kind, p.Row)).ToDictionary(p => PlaylistIdOf(p.Row), p => p.Row);
        if (add.Count > 0 && Datasets(1).FirstOrDefault()?.Children.FirstOrDefault() is null)
            throw new NotSupportedException($"This iPod's database has no song list, so songs can't be added. {NothingChanged}");
        CheckNewTracks(add, visibleRows);

        // _resolve_write: identities over the database as read (removed songs and deleted playlists included).
        var trackIdAllocator = new Allocator(AllMhits.Select(m => (ulong)m.U32(OffTrackId)), 32);
        var persistentIdAllocator = new Allocator(AllMhits.SelectMany(m => new[] { m.U64(OffPersistentId), m.U64(OffPersistentId2) }), 64);
        var playlistIdAllocator = new Allocator(Root.ChildrenWith("mhsd").SelectMany(Rows).Where(r => r.Marker == "mhyp").Select(PlaylistIdOf), 64);

        // Edit copies of the songs and build the new ones first: a refusal there must leave the document as it was.
        var fallback = HeaderTimeZoneOffset;
        var edited = new Dictionary<uint, Chunk>();
        foreach (var u in updates)
        {
            var copy = byId[u.TrackId].Clone();
            EditTrack(copy, u, deviceZone, fallback);
            if (!copy.Serialize().AsSpan().SequenceEqual(byId[u.TrackId].Serialize())) edited[u.TrackId] = copy;
        }
        var newMhits = add.Select(spec => NewMhit(spec, (uint)trackIdAllocator.Take(), persistentIdAllocator.Take(), deviceZone, fallback)).ToList();

        var podcasts = PlanPodcasts(removing, edited, newMhits);
        CheckRemovalLists(removing, podcasts.Changed);
        var keptIds = Tracks.Select(t => t.U32(OffTrackId)).Where(id => !removing.Contains(id)).ToHashSet();
        keptIds.UnionWith(newMhits.Select(m => m.U32(OffTrackId)));
        var playlistChanged = CheckPlaylistEdits(playlists, add.Count, keptIds, removing, add);

        var structural = removing.Count > 0 || add.Count > 0;
        var originalTracks = Tracks.ToList();
        var before = originalTracks.Select(BrowseTrack.FromMhit).ToList();
        var after = originalTracks.Select(t => BrowseTrack.FromMhit(edited.GetValueOrDefault(t.U32(OffTrackId)) ?? t)).ToList();
        var browseChanged = Enumerable.Range(0, before.Count).Any(i => BrowseFields(before[i]) != BrowseFields(after[i]));
        var composerBefore = AllMhits.Select(t => (Track: t, Id: t.U32(OffComposerId), Composer: LastText(t, MhodType.Composer))).ToList();
        var songsBefore = originalTracks.Select(t => BrowseSong.FromMhit(t, stored: true)).ToList();
        var originalIds = originalTracks.Select(t => t.U32(OffTrackId)).ToHashSet();

        // ---------- reconcile ----------
        var repaired = SynchronizeCompanion();      // bring dataset 2 in line with dataset 3 first
        if (!structural && edited.Count == 0 && !playlistChanged && !podcasts.Changed)
        {
            // Nothing else to do: a dataset 2 that disagreed with dataset 3 was still repaired, and that repair is a
            // change of its own (resolve's mirror_repair), so the companion step (which re-sorts the datasets) follows.
            if (repaired) EnsureCompanion(OccurrenceAllocator());
            return new ApplyResult([], [], []);
        }
        var albumIndexes = ReadAlbumIndexes(songsBefore);
        var existingRows = PlaylistRows(2, 3).Select(p => (p.Kind, PlaylistIdOf(p.Row))).ToHashSet();
        var occurrences = OccurrenceAllocator();
        if (structural || browseChanged || playlistChanged || repaired || podcasts.Changed) EnsureCompanion(occurrences);

        var locations = removedTracks
            .Select(t => t.ChildrenWith("mhod").FirstOrDefault(m => m.MhodType == MhodType.Location)?.StringValue())
            .OfType<string>().ToList();
        NoteRecordSizes();
        SwapSongRecords(edited, removing, newMhits);

        // Playlists: masters list every song in order; other lists drop removed songs; new songs join their playlists.
        var fresh = new List<Chunk>();
        if (structural)
            foreach (var (kind, row) in PlaylistRows(2, 3))
                if (IsMaster(kind, row)) RebuildMaster(row, originalIds, fresh);
        if (removing.Count > 0)
            foreach (var (kind, row) in PlaylistRows(2, 3, 5))
                if (!IsMaster(kind, row) && !(podcasts.Changed && IsVisible(kind, row) && HasPodcastFlag(row)))
                    RemoveOccurrences(row, removing, hidden: !IsVisible(kind, row));
        AppendToPlaylists(add, newMhits, visibleRows, fresh);
        var created = ApplyPlaylistEdits(playlists, newMhits, playlistIdAllocator, fresh);
        if (podcasts.Changed) ListEpisodes(podcasts, playlistIdAllocator, fresh);

        // reconcile_hidden / ensure_master_indexes: every index after adding or removing songs, otherwise the ones
        // whose keys changed; standard pairs for every master after adding or removing songs, otherwise only for
        // masters this write created.
        if (structural) RebuildMasterIndexes(affectedSorts: null, existingMasters: null);
        else
        {
            var now = Tracks.Select(BrowseTrack.FromMhit).ToList();
            RebuildMasterIndexes(BrowseIndex.Kinds.Where(k => BrowseIndex.Affected(before, now, k)).ToHashSet(), existingRows);
        }
        AssignComposers(composerBefore, ReconcileTables(songsBefore));
        if (podcasts.Normalize)
        {
            NormalizeShowAlbums();
            RemoveEmptyArtists();
        }
        RebuildAlbumIndexes(albumIndexes, podcasts.Normalize && !ForNano);
        if (podcasts.Changed) GroupEpisodes(podcasts, fresh);
        if (podcasts.Normalize) TiePodcastsTogether(podcasts);
        RaiseVersion();

        // New occurrences get private native identities in document order.
        var isFresh = fresh.ToHashSet();
        foreach (var ip in Root.ChildrenWith("mhsd").SelectMany(Rows).SelectMany(r => r.ChildrenWith("mhip")))
            if (isFresh.Contains(ip)) ip.SetU64(OffOccurrenceId, occurrences.Take());
        SynchronizeCompanion();
        return new ApplyResult(locations,
            add.Select((spec, i) => new AddedIpodTrack(newMhits[i].U32(OffTrackId), newMhits[i].U64(OffPersistentId), spec.Location)).ToList(), created);
    }

    /// <summary>Songs: edited records replace the stored ones, removed ones go, new ones are appended.</summary>
    private void SwapSongRecords(Dictionary<uint, Chunk> edited, HashSet<uint> removing, List<Chunk> newMhits)
    {
        foreach (var d in Datasets(1))
        {
            var rows = Rows(d);
            for (var i = 0; i < rows.Count; i++)
                if (rows[i].Marker == "mhit" && edited.TryGetValue(rows[i].U32(OffTrackId), out var replacement)) rows[i] = replacement;
            rows.RemoveAll(t => t.Marker == "mhit" && removing.Contains(t.U32(OffTrackId)));
        }
        if (newMhits.Count > 0) Datasets(1).First().Children[0].Children.AddRange(newMhits);
    }

    /// <summary>The playlist lists (MHLPs) of datasets 2 and 3, with their dataset type.</summary>
    private IEnumerable<(int Kind, List<Chunk> Rows)> PlaylistLists() =>
        Root.ChildrenWith("mhsd").Where(d => d.U32(0x0C) is 2 or 3).Select(d => ((int)d.U32(0x0C), d.Children[0].Children)).ToList();

    /// <summary>
    /// Wheelhouse's playlist edits, already checked: new playlists go at the end of dataset 3 and of its dataset-2
    /// copy; changes are decided on dataset 3 and applied to both copies. New entries are added to
    /// <paramref name="fresh"/>. Returns the new playlists' ids in order.
    /// </summary>
    private List<ulong> ApplyPlaylistEdits(IReadOnlyList<PlaylistEdit> playlists, List<Chunk> newMhits, Allocator playlistIds, List<Chunk> fresh)
    {
        var created = new List<ulong>();
        var mhits = new Dictionary<uint, Chunk>();
        foreach (var t in Tracks) mhits.TryAdd(t.U32(OffTrackId), t);
        var freshSet = new HashSet<Chunk>();
        IReadOnlyList<uint> Members(IReadOnlyList<uint> ids, IReadOnlyList<int>? newSongs) =>
            newSongs is not { Count: > 0 } ? ids : [.. ids, .. newSongs.Select(i => newMhits[i].U32(OffTrackId))];
        foreach (var edit in playlists)
            switch (edit)
            {
                case NewPlaylistEdit n:
                {
                    var id = playlistIds.Take();
                    var members = Members(n.TrackIds, n.NewSongs);
                    foreach (var (_, rows) in PlaylistLists()) rows.Add(NewPlaylistRow(id, n.Name, members, mhits, freshSet));
                    created.Add(id);
                    break;
                }
                case ChangePlaylistEdit c:
                {
                    var targets = PlaylistRows(2, 3).Where(p => IsVisible(p.Kind, p.Row) && PlaylistIdOf(p.Row) == c.PersistentId).ToList();
                    var authority = targets.First(p => p.Kind == MainPlaylists).Row;
                    var current = authority.ChildrenWith("mhip").Select(TrackIdOf).ToList();
                    var members = c.TrackIds is not null || c.NewSongs is { Count: > 0 } ? Members(c.TrackIds ?? current, c.NewSongs) : null;
                    var rename = c.Name is not null && c.Name != PlaylistName(authority);
                    var replace = members is not null && PlaylistMembersDiffer(authority, members);
                    foreach (var (_, target) in targets)
                    {
                        if (rename) EditText(target, MhodType.Title, c.Name!, first: true);
                        if (replace) ReplacePlaylistItems(target, members!, mhits, freshSet);
                    }
                    break;
                }
                case DeletePlaylistEdit del:
                    foreach (var (kind, rows) in PlaylistLists())
                        rows.RemoveAll(r => r.Marker == "mhyp" && IsVisible(kind, r) && PlaylistIdOf(r) == del.PersistentId);
                    break;
            }
        fresh.AddRange(freshSet);
        return created;
    }

    /// <summary>The songs to remove (each must be on the iPod), refused when a playlist they're in can't be renumbered.</summary>
    private List<Chunk> CheckRemoval(HashSet<uint> remove)
    {
        if (remove.Count == 0) return [];
        var found = Tracks.Where(t => remove.Contains(t.U32(OffTrackId))).ToList();
        if (found.Count != remove.Count) throw new ArgumentException($"Some songs to remove aren't on the iPod. {NothingChanged}");
        return found;
    }

    private void CheckRemovalLists(HashSet<uint> remove, bool podcastsHandled)
    {
        if (remove.Count == 0) return;
        // iOpenPod's edit_playlist moves items it can't place (podcast groups, songs missing from the database) to
        // the end of an edited list. That isn't ported, so refuse instead of renumbering them differently. This looks at
        // the dataset-2 rows as they are, before the start sync would replace any that disagree with dataset 3; that
        // can only refuse more often than needed, which is safe.
        var known = Tracks.Select(t => t.U32(OffTrackId)).ToHashSet();
        foreach (var (kind, row) in PlaylistRows(2, 3, 5))
        {
            if (IsMaster(kind, row) || !IsVisible(kind, row) || (podcastsHandled && HasPodcastFlag(row))) continue;
            var items = row.ChildrenWith("mhip").ToList();
            if (items.Any(ip => !IsGroup(ip) && remove.Contains(TrackIdOf(ip)))
                && items.Any(ip => IsGroup(ip) || !known.Contains(TrackIdOf(ip))))
                throw new NotSupportedException("A playlist on this iPod has entries Wheelhouse can't handle yet "
                    + $"(podcast episode groups, or songs that are no longer on the iPod). {NothingChanged}");
        }
    }

    /// <summary>iOpenPod's prepared-media checks for new songs, and the playlists they ask to join.</summary>
    private static void CheckNewTracks(IReadOnlyList<NewIpodTrack> tracks, Dictionary<ulong, Chunk> visibleRows)
    {
        foreach (var t in tracks)
        {
            if (!IsValidIpodLocation(t.Location))
                throw new ArgumentException($"\"{t.Location}\" isn't a valid iPod file location (like iPod_Control/Music/F07/WHAB.mp3). {NothingChanged}");
            if (t.SizeBytes == 0) throw new ArgumentException($"\"{t.Title}\": the song file can't be empty. {NothingChanged}");
            if (t.LengthMs == 0) throw new ArgumentException($"\"{t.Title}\": the song has no length. {NothingChanged}");
            if (t.SampleRateHz == 0) throw new ArgumentException($"\"{t.Title}\": the song has no sample rate. {NothingChanged}");
            if (t.Rating > 100) throw new ArgumentException($"\"{t.Title}\": a rating must be between 0 and 100. {NothingChanged}");
            foreach (var pid in t.Playlists)
                if (!visibleRows.TryGetValue(pid, out var row))
                    throw new ArgumentException($"\"{t.Title}\" should join a playlist that isn't on the iPod. {NothingChanged}");
                else if (row.ChildrenWith("mhip").Any(IsGroup) || HasPodcastFlag(row) || IsFolder(row))
                    throw new NotSupportedException($"Wheelhouse can't add songs to podcast lists or playlist folders yet. {NothingChanged}");
        }
    }

    /// <summary>
    /// Check every playlist edit against the songs the write leaves on the iPod. Returns whether any playlist actually
    /// changes (a rename or song list that matches what's stored is no change, as in iOpenPod).
    /// </summary>
    private bool CheckPlaylistEdits(IReadOnlyList<PlaylistEdit> edits, int newSongCount, HashSet<uint> keptIds, HashSet<uint> removing,
        IReadOnlyList<NewIpodTrack> add)
    {
        var changed = false;
        var deleted = new HashSet<ulong>();
        void Songs(IReadOnlyList<uint>? ids, IReadOnlyList<int>? newSongs)
        {
            foreach (var id in ids ?? [])
                if (!keptIds.Contains(id))
                    throw new ArgumentException($"A playlist can only list songs that are on the iPod (track {id} isn't). {NothingChanged}");
            foreach (var i in newSongs ?? [])
                if (i < 0 || i >= newSongCount)
                    throw new ArgumentException($"A playlist lists a new song that isn't being added. {NothingChanged}");
        }
        Chunk Editable(ulong id, string verb)
        {
            if (deleted.Contains(id))
                throw new ArgumentException($"There's no playlist with id {id:X16} on this iPod. {NothingChanged}");
            return EditablePlaylist(id, verb);
        }
        foreach (var edit in edits)
            switch (edit)
            {
                case NewPlaylistEdit n:
                    ValidatePlaylistName(n.Name);
                    Songs(n.TrackIds, n.NewSongs);
                    changed = true;
                    break;
                case ChangePlaylistEdit c:
                {
                    var row = Editable(c.PersistentId, "changed");
                    if (c.Name is not null) ValidatePlaylistName(c.Name);
                    Songs(c.TrackIds, c.NewSongs);
                    var items = row.ChildrenWith("mhip").ToList();
                    var rename = c.Name is not null && c.Name != PlaylistName(row);
                    var members = (c.NewSongs is { Count: > 0 })
                        || (c.TrackIds is not null && (items.Any(ip => removing.Contains(TrackIdOf(ip))) || PlaylistMembersDiffer(row, c.TrackIds)));
                    changed |= rename || members;
                    break;
                }
                case DeletePlaylistEdit d:
                    Editable(d.PersistentId, Deleted);
                    CheckNotInSmartRules(d.PersistentId);
                    if (add.Any(s => s.Playlists.Contains(d.PersistentId)))
                        throw new ArgumentException($"A new song can't be added to a playlist that's being deleted. {NothingChanged}");
                    deleted.Add(d.PersistentId);
                    changed = true;
                    break;
                default:
                    throw new NotSupportedException($"Unknown playlist change. {NothingChanged}");
            }
        return changed;
    }

    /// <summary>edit_playlist rebuilds the entries when the songs differ, or when stored positions aren't 0..n.</summary>
    private static bool PlaylistMembersDiffer(Chunk row, IReadOnlyList<uint> trackIds)
    {
        var items = row.ChildrenWith("mhip").ToList();
        return !items.Select(TrackIdOf).SequenceEqual(trackIds) || items.Select((ip, i) => ItemPosition(ip) != (uint)i).Any(b => b);
    }

    /// <summary>reconcile: a retained Smart Playlist rule (field 0x28) that names a deleted playlist blocks the write.</summary>
    private void CheckNotInSmartRules(ulong persistentId)
    {
        // Rule values are big-endian u64s; looking for the id's bytes anywhere in the rules can only refuse more often.
        var pattern = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(pattern, persistentId);
        foreach (var row in Root.ChildrenWith("mhsd").SelectMany(Rows).Where(r => r.Marker == "mhyp"))
        {
            if (IsFolder(row) || PlaylistIdOf(row) == persistentId) continue;
            if (row.ChildrenWith("mhod").Any(m => m.MhodType == MhodType.SmartRules && m.Body is { } b && b.AsSpan().IndexOf(pattern) >= 0))
                throw new NotSupportedException($"The smart playlist \"{PlaylistName(row)}\" uses this playlist in its rules, so it can't be deleted. {NothingChanged}");
        }
    }

    /// <summary>
    /// New songs' <see cref="NewIpodTrack.Playlists"/>: appended in place to the dataset-3 row and its dataset-2
    /// counterparts (which keep their own MHODs), then each list is renumbered.
    /// </summary>
    private void AppendToPlaylists(IReadOnlyList<NewIpodTrack> add, List<Chunk> newMhits, Dictionary<ulong, Chunk> visibleRows, List<Chunk> fresh)
    {
        var wanted = add.SelectMany(a => a.Playlists).Distinct().ToList();
        if (wanted.Count == 0) return;
        var targets = wanted.ToDictionary(p => p, p => new List<Chunk> { visibleRows[p] });
        foreach (var (kind, row) in PlaylistRows(2))
            if (IsVisible(kind, row) && targets.TryGetValue(PlaylistIdOf(row), out var list)) list.Add(row);
        for (var i = 0; i < add.Count; i++)
            foreach (var pid in add[i].Playlists)
                foreach (var row in targets[pid])
                {
                    var ip = NewMhip(newMhits[i].U32(OffTrackId), newMhits[i].U64(OffPersistentId));
                    row.Children.Add(ip);
                    fresh.Add(ip);
                }
        foreach (var pid in wanted)
            foreach (var row in targets[pid])
            {
                uint position = 0;
                foreach (var ip in row.ChildrenWith("mhip")) SetItemPosition(ip, position++);
            }
    }

    /// <summary>
    /// _composers: songs whose composer changed, and new songs, get the lowest id already used for that name (by the
    /// songs as read, removed ones included), keeping a song's own id for case-only edits, or a new id.
    /// </summary>
    private void AssignComposers(List<(Chunk Track, uint Id, string? Composer)> before, Allocator allocator)
    {
        var candidates = new Dictionary<string, SortedSet<uint>>();
        foreach (var (_, id, composer) in before)
            if (id != 0 && !string.IsNullOrEmpty(composer))
            {
                var key = BrowseIndex.CaseFold(composer);
                if (!candidates.TryGetValue(key, out var set)) candidates[key] = set = new();
                set.Add(id);
            }
        var previous = new Dictionary<uint, (Chunk Track, uint Id, string? Composer)>();
        foreach (var b in before) previous.TryAdd(b.Track.U32(OffTrackId), b);
        foreach (var t in Tracks)
        {
            var composer = LastText(t, MhodType.Composer) ?? "";
            var known = previous.TryGetValue(t.U32(OffTrackId), out var old);
            if (known && (old.Composer ?? "") == composer) continue;
            if (composer.Length > 0) Grow(t, OffComposerId + 4);
            if (t.Header.Length < OffComposerId + 4) continue;   // MHOD 12 carries the text without an id.
            var key = BrowseIndex.CaseFold(composer);
            var options = candidates.GetValueOrDefault(key);
            var value = known && BrowseIndex.CaseFold(old.Composer ?? "") == key && options is not null && options.Contains(old.Id)
                ? old.Id
                : options is { Count: > 0 } ? options.Min : 0u;
            if (key.Length > 0 && value == 0)
            {
                // Album, artist and composer ids share one id space.
                value = (uint)allocator.Take();
                candidates[key] = [value];
            }
            t.SetU32(OffComposerId, value);
        }
    }
}
