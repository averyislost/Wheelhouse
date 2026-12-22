using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Turns a plan (minus unticked items) into the one <see cref="IpodChangeSet"/> that a save
/// applies (via <see cref="IpodLibrarySave"/>). Reads the song files' covers; writes nothing.
/// </summary>
public static class IpodChangeSetBuilder
{
    /// <summary>
    /// The next batch (spec "Batches"): the ticked replace and add keys in plan order (replacements first), stopping
    /// before <paramref name="maxSongs"/> songs or <paramref name="maxBytes"/> (the items' bytes, estimates for
    /// conversions) would be exceeded, but always at least one song. <c>IsLast</c> is true when no ticked song is left out.
    /// </summary>
    public static (IReadOnlyList<string> Keys, bool IsLast) SelectBatch(IpodSyncPlan plan, IReadOnlySet<string> unticked,
        int maxSongs = 100, long maxBytes = 5L << 30)
    {
        var items = TickedSongItems(plan, unticked).ToList();
        var keys = new List<string>();
        long bytes = 0;
        foreach (var item in items)
        {
            if (keys.Count > 0 && (keys.Count + 1 > maxSongs || bytes + item.Bytes > maxBytes)) break;
            keys.Add(item.Key);
            bytes += item.Bytes;
        }
        return (keys, keys.Count == items.Count);
    }

    /// <summary>The ticked replacements, then the ticked adds, in plan order.</summary>
    private static IEnumerable<IpodPlanItem> TickedSongItems(IpodSyncPlan plan, IReadOnlySet<string> unticked) =>
        plan.Replacements.Select(r => r.Item).Concat(plan.Add.Select(a => a.Item))
            .Where(i => !i.Unticked && !unticked.Contains(i.Key));

    /// <summary>
    /// <paramref name="now"/> becomes new songs' "date added". Returns the change set and, for each added song's key
    /// ("add:" + library id), its library id. An item is skipped when its key is in <paramref name="unticked"/> or the
    /// plan marked it unticked; an unticked add's song is left out of every playlist.
    /// With <paramref name="batchKeys"/>, only those adds and replacements are included (removals, updates and covers
    /// always are), and playlist changes only when the batch holds every ticked add and replacement (the last batch).
    /// Songs whose plan needs converting use their file in <paramref name="converted"/>; one missing there (its
    /// conversion failed) is left out.
    /// </summary>
    public static (IpodChangeSet Changes, IReadOnlyDictionary<string, long> AddKeys) Build(
        IpodSyncPlan plan, IReadOnlySet<string> unticked, DateTimeOffset now, Func<Track, byte[]?>? readCover = null,
        IReadOnlyDictionary<long, ConvertedAudio>? converted = null, IReadOnlySet<string>? batchKeys = null)
    {
        bool Ticked(IpodPlanItem item) => !item.Unticked && !unticked.Contains(item.Key);
        bool InBatch(IpodPlanItem item) => Ticked(item) && (batchKeys is null || batchKeys.Contains(item.Key));
        readCover ??= t => ArtworkExtractor.TryGetImageBytes(t.Path);
        bool NeedsConverting(Track t) => plan.Formats.TryGetValue(t.Id, out var p) && FormatInfo.NeedsConversion(p);
        ConvertedAudio? ConvertedOf(Track t) => converted is not null && converted.TryGetValue(t.Id, out var c) ? c : null;
        // A song that needs converting goes only with its converted file.
        bool Ready(Track t) => !NeedsConverting(t) || ConvertedOf(t) is not null;
        var isLast = batchKeys is null || TickedSongItems(plan, unticked).All(i => batchKeys.Contains(i.Key));

        var remove = plan.Remove.Where(r => Ticked(r.Item)).Select(r => r.OnIpod.TrackId).Distinct().ToList();
        var removing = remove.ToHashSet();
        // An extra copy that goes: the song that stays takes its place in the iPod's own playlists.
        var standIns = plan.Remove.Where(r => Ticked(r.Item) && plan.ExtraCopies.TryGetValue(r.OnIpod.DbTrackId, out var id)
                && plan.OnIpod.TryGetValue(id, out var stays) && !removing.Contains(stays.TrackId))
            .ToDictionary(r => r.OnIpod.TrackId, r => plan.OnIpod[plan.ExtraCopies[r.OnIpod.DbTrackId]].TrackId);
        var plays = plan.PlaysAndRatings.Where(p => !removing.Contains(p.OnIpod.TrackId)).ToDictionary(p => p.Song.Id);
        var changed = new HashSet<long>();

        var updates = new List<IpodTrackUpdate>();
        foreach (var (item, song, onIpod) in plan.Update)
            if (Ticked(item) && changed.Add(song.Id))
                updates.Add(WithPlays(IpodSongFacts.ToUpdate(song, onIpod.TrackId), plays.GetValueOrDefault(song.Id)));

        var replace = new List<IpodReplaceAudio>();
        foreach (var (item, song, onIpod) in plan.Replacements)
            if (InBatch(item) && Ready(song) && changed.Add(song.Id))
                replace.Add(new IpodReplaceAudio(ConvertedOf(song)?.Path ?? song.Path,
                    NewAudio(song, onIpod.TrackId, plays.GetValueOrDefault(song.Id), ConvertedOf(song))) { ReadLyrics = IpodTrackMapper.LyricsOf(song) });

        // Plays and ratings for songs with no other change (or whose change was unticked): a plays-only update.
        foreach (var p in plan.PlaysAndRatings)
            if (!changed.Contains(p.Song.Id) && !removing.Contains(p.OnIpod.TrackId) && p.Outcome.Ipod != p.IpodBefore && changed.Add(p.Song.Id))
                updates.Add(WithPlays(new IpodTrackUpdate(p.OnIpod.TrackId), p));

        // Covers go only with a ticked update or replacement of that song (not with a plays-only update).
        var fileChanges = new Dictionary<long, Track>();
        foreach (var (item, song, _) in plan.Update) if (Ticked(item)) fileChanges.TryAdd(song.Id, song);
        foreach (var (item, song, _) in plan.Replacements) if (InBatch(item) && Ready(song)) fileChanges.TryAdd(song.Id, song);
        var covers = plan.NewCoverHashes
            .Where(c => changed.Contains(c.Key) && plan.OnIpod.ContainsKey(c.Key) && fileChanges.ContainsKey(c.Key))
            .Select(c => new IpodCoverChange(plan.OnIpod[c.Key].TrackId, c.Value is null ? null : NonEmpty(readCover(fileChanges[c.Key]))))
            .ToList();

        var adds = plan.Add.Where(a => InBatch(a.Item) && Ready(a.Song)).ToList();
        var addKeys = adds.ToDictionary(a => AddKey(a.Song.Id), a => a.Song.Id);
        var songsToAdd = adds.Select(a => IpodTrackMapper.ToIpodSong(a.Song, now, converted: ConvertedOf(a.Song)) with { Key = AddKey(a.Song.Id) }).ToList();

        var changes = new IpodChangeSet
        {
            Remove = remove, StandIns = standIns, Update = updates, Replace = replace, Add = songsToAdd, Covers = covers,
            Playlists = isLast ? Playlists(plan, addKeys, removing) : new List<IpodPlaylistChange>(),
        };
        return (changes, addKeys);
    }

    /// <summary>The key a new song carries in the change set and in playlists.</summary>
    public static string AddKey(long libraryId) => "add:" + libraryId;

    /// <summary>The key a new playlist carries in <see cref="IpodSaveResult.CreatedPlaylists"/>.</summary>
    public static string PlaylistKey(long libraryPlaylistId) => "pl:" + libraryPlaylistId;

    private static IpodTrackUpdate WithPlays(IpodTrackUpdate u, IpodPlaysChange? p) => p is null ? u : u with
    {
        Rating = (byte)Math.Clamp(p.Outcome.Ipod.Rating, 0, 100),
        PlayCount = (uint)Math.Max(0, p.Outcome.Ipod.PlayCount),
        LastPlayed = p.Outcome.Ipod.LastPlayedUnix > 0 ? p.Outcome.Ipod.LastPlayedUnix : null,
        BookmarkMs = p.Song.IsMusic ? null : (uint)Math.Clamp(p.Outcome.Ipod.ResumeMs, 0, uint.MaxValue),
    };

    /// <summary>A re-copied song: all its changes in one entry, as the save requires.</summary>
    private static IpodTrackUpdate NewAudio(Track song, uint trackId, IpodPlaysChange? plays, ConvertedAudio? converted) =>
        WithPlays(IpodSongFacts.ToUpdate(song, trackId), plays) with
        {
            Encoding = converted is null ? IpodTrackMapper.EncodingOf(song) : IpodTrackMapper.EncodingOf(converted.Format),
            SizeBytes = (uint)Math.Clamp(converted?.SizeBytes ?? song.FileSize, 0, uint.MaxValue),
            LengthMs = (uint)Math.Clamp(converted?.DurationMs ?? song.DurationMs, 0, uint.MaxValue),
            BitrateKbps = (uint)Math.Max(0, converted?.BitrateKbps ?? song.Bitrate),
            SampleRateHz = (uint)Math.Max(0, converted?.SampleRate ?? song.SampleRate),
            HasLyrics = song.HasLyrics,
        };

    private static byte[]? NonEmpty(byte[]? bytes) => bytes is { Length: > 0 } ? bytes : null;

    /// <summary>
    /// Create / set / delete. Members already on the iPod go first (in library order), then songs added in this save
    /// (the save can only append new songs); the next sync puts them in library order if that differs.
    /// </summary>
    private static List<IpodPlaylistChange> Playlists(IpodSyncPlan plan, IReadOnlyDictionary<string, long> addKeys, HashSet<uint> removing)
    {
        var result = new List<IpodPlaylistChange>();
        foreach (var p in plan.Playlists)
        {
            if (p.Action == IpodPlaylistAction.Delete)
            {
                if (p.IpodPlaylistId is { } gone) result.Add(new DeleteIpodPlaylist(gone));
                continue;
            }
            var existing = new List<uint>();
            var added = new List<string>();
            foreach (var id in p.MemberTrackIds)
            {
                if (addKeys.ContainsKey(AddKey(id))) added.Add(AddKey(id));
                else if (plan.OnIpod.TryGetValue(id, out var onIpod) && !removing.Contains(onIpod.TrackId)) existing.Add(onIpod.TrackId);
            }
            if (p.Action == IpodPlaylistAction.Create)
                result.Add(new CreateIpodPlaylist(PlaylistKey(p.Library!.Id), p.Name, existing, added));
            else if (p.IpodPlaylistId is { } ipodId)
                result.Add(new SetIpodPlaylist(ipodId, p.Name, existing, added));
        }
        return result;
    }
}
