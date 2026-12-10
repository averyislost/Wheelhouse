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
    /// <paramref name="now"/> becomes new songs' "date added". Returns the change set and, for each added song's key
    /// ("add:" + library id), its library id. An item is skipped when its key is in <paramref name="unticked"/> or the
    /// plan marked it unticked; an unticked add's song is left out of every playlist.
    /// </summary>
    public static (IpodChangeSet Changes, IReadOnlyDictionary<string, long> AddKeys) Build(
        IpodSyncPlan plan, IReadOnlySet<string> unticked, DateTimeOffset now, Func<Track, byte[]?>? readCover = null)
    {
        bool Ticked(IpodPlanItem item) => !item.Unticked && !unticked.Contains(item.Key);
        readCover ??= t => ArtworkExtractor.TryGetImageBytes(t.Path);

        var remove = plan.Remove.Where(r => Ticked(r.Item)).Select(r => r.OnIpod.TrackId).Distinct().ToList();
        var removing = remove.ToHashSet();
        var plays = plan.PlaysAndRatings.Where(p => !removing.Contains(p.OnIpod.TrackId)).ToDictionary(p => p.Song.Id);
        var changed = new HashSet<long>();

        var updates = new List<IpodTrackUpdate>();
        foreach (var (item, song, onIpod) in plan.Update)
            if (Ticked(item) && changed.Add(song.Id))
                updates.Add(WithPlays(IpodSongFacts.ToUpdate(song, onIpod.TrackId), plays.GetValueOrDefault(song.Id)));

        var replace = new List<IpodReplaceAudio>();
        foreach (var (item, song, onIpod) in plan.ReplaceAudio)
            if (Ticked(item) && changed.Add(song.Id))
                replace.Add(new IpodReplaceAudio(song.Path, NewAudio(song, onIpod.TrackId, plays.GetValueOrDefault(song.Id))));

        // Plays and ratings for songs with no other change (or whose change was unticked): a plays-only update.
        foreach (var p in plan.PlaysAndRatings)
            if (!changed.Contains(p.Song.Id) && !removing.Contains(p.OnIpod.TrackId) && p.Outcome.Ipod != p.IpodBefore && changed.Add(p.Song.Id))
                updates.Add(WithPlays(new IpodTrackUpdate(p.OnIpod.TrackId), p));

        // Covers go only with a ticked update or replacement of that song (not with a plays-only update).
        var fileChanges = new Dictionary<long, Track>();
        foreach (var (item, song, _) in plan.Update) if (Ticked(item)) fileChanges.TryAdd(song.Id, song);
        foreach (var (item, song, _) in plan.ReplaceAudio) if (Ticked(item)) fileChanges.TryAdd(song.Id, song);
        var covers = plan.NewCoverHashes
            .Where(c => changed.Contains(c.Key) && plan.OnIpod.ContainsKey(c.Key) && fileChanges.ContainsKey(c.Key))
            .Select(c => new IpodCoverChange(plan.OnIpod[c.Key].TrackId, c.Value is null ? null : NonEmpty(readCover(fileChanges[c.Key]))))
            .ToList();

        var adds = plan.Add.Where(a => Ticked(a.Item)).ToList();
        var addKeys = adds.ToDictionary(a => AddKey(a.Song.Id), a => a.Song.Id);
        var songsToAdd = adds.Select(a => IpodTrackMapper.ToIpodSong(a.Song, now) with { Key = AddKey(a.Song.Id) }).ToList();

        var changes = new IpodChangeSet
        {
            Remove = remove, Update = updates, Replace = replace, Add = songsToAdd, Covers = covers,
            Playlists = Playlists(plan, addKeys, removing),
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
    };

    /// <summary>A re-copied song: all its changes in one entry, as the save requires.</summary>
    private static IpodTrackUpdate NewAudio(Track song, uint trackId, IpodPlaysChange? plays) =>
        WithPlays(IpodSongFacts.ToUpdate(song, trackId), plays) with
        {
            Encoding = IpodTrackMapper.EncodingOf(song),
            SizeBytes = (uint)song.FileSize,
            LengthMs = (uint)Math.Clamp(song.DurationMs, 0, uint.MaxValue),
            BitrateKbps = (uint)Math.Max(0, song.Bitrate),
            SampleRateHz = (uint)Math.Max(0, song.SampleRate),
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
