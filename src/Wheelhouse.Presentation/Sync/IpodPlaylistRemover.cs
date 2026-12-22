using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What an import from the iPod or a removal of playlists did. <see cref="Message"/> says it in a sentence.</summary>
/// <param name="Done">Something was changed (copied, imported, removed).</param>
public sealed record IpodWorkResult(bool Done, string Message, IReadOnlyList<string> Problems, string? BackupFolder = null)
{
    public static IpodWorkResult Refused(string message, string? backup = null) => new(false, message, [], backup);
}

/// <summary>A playlist to take off the iPod.</summary>
/// <param name="LibraryPlaylistId">The library playlist that goes with it (its link, or the same name), which is then kept
/// off this iPod; null = none.</param>
public sealed record IpodPlaylistToRemove(ulong IpodPlaylistId, string Name, long? LibraryPlaylistId);

/// <summary>A song to take off the iPod (one that isn't in the library), with its file.</summary>
/// <param name="PersistentId">Its persistent id: track ids change with every save.</param>
public sealed record IpodSongToRemove(ulong PersistentId, string Title);

/// <summary>
/// Takes playlists and songs off the iPod right away, without a sync: checks, a backup of the song list, one save that only
/// deletes those playlists and songs (with the songs' files), and a look at the result. The songs of a removed playlist stay
/// on the iPod unless they are removed too, and the library isn't touched.
/// </summary>
public sealed class IpodPlaylistRemover(IpodDeviceRecordStore records, Func<string, IpodGuid?> resolveGuid,
    Func<string, IpodModelResult> identifyModel, string? backupRoot = null)
{
    private const string NothingChanged = "Nothing was changed.";

    /// <param name="expectedIdentity">The iPod the page shows: a drive letter can change hands.</param>
    /// <param name="songs">Songs to remove with their files; none = only playlists.</param>
    public IpodWorkResult Remove(string root, string expectedIdentity, IReadOnlyList<IpodPlaylistToRemove> playlists,
        IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, IReadOnlyList<IpodSongToRemove>? songs = null)
    {
        songs ??= [];
        using var session = new IpodWriteSession(root, records, resolveGuid, identifyModel, backupRoot, progress, IpodBackupReason.Removal);
        var saved = false;
        try
        {
            if (session.Open() is { } refused) return IpodWorkResult.Refused(refused.Reason, session.Backup);
            if (session.Identity != expectedIdentity) return IpodWorkResult.Refused(session.AfterRecovery(IpodAccess.NotTheSameIpod), session.Backup);

            var onIpod = Lists(session.Snapshot);
            var gone = playlists.Where(p => !onIpod.TryGetValue(p.IpodPlaylistId, out var now) || (now.Name ?? "") != p.Name).ToList();
            if (gone.Count > 0)
                return IpodWorkResult.Refused(session.AfterRecovery($"The playlists on your iPod changed since they were listed (\"{gone[0].Name}\" isn't there any more). "
                    + "The list has been refreshed. " + NothingChanged), session.Backup);
            var tracks = session.Snapshot.Database.Tracks.GroupBy(t => t.DbTrackId).ToDictionary(g => g.Key, g => g.First());
            var missing = songs.Where(s => !tracks.ContainsKey(s.PersistentId)).ToList();
            if (missing.Count > 0)
                return IpodWorkResult.Refused(session.AfterRecovery($"The songs on your iPod changed since they were listed (\"{missing[0].Title}\" isn't there any more). "
                    + "The list has been refreshed. " + NothingChanged), session.Backup);
            var removing = songs.Select(s => tracks[s.PersistentId]).DistinctBy(t => t.DbTrackId).ToList();

            session.BackUp();
            ct.ThrowIfCancellationRequested();
            progress?.Report(new IpodSyncProgress(songs.Count > 0 ? "Removing from your iPod" : playlists.Count == 1 ? "Removing the playlist" : "Removing the playlists", 0, 0, null));
            IpodLibrarySave.Open(root).Save(new IpodChangeSet
                {
                    Remove = removing.Select(t => t.TrackId).ToList(),
                    Playlists = playlists.Select(p => (IpodPlaylistChange)new DeleteIpodPlaylist(p.IpodPlaylistId)).ToList(),
                },
                session.Guid.Bytes, TimeZoneInfo.Local, capabilities: session.Model.Capabilities);
            saved = true;

            var problems = new List<string>();
            var after = IpodSnapshot.Read(root);
            if (Lists(after) is var left && playlists.Any(p => left.ContainsKey(p.IpodPlaylistId)))
                problems.Add("The iPod still lists a playlist that should be gone. A copy of its song list from before is in " + session.Backup + ".");
            var gonePids = removing.Select(t => t.DbTrackId).ToHashSet();
            if (after.Database.Tracks.Any(t => gonePids.Contains(t.DbTrackId)))
                problems.Add("The iPod still lists a song that should be gone. A copy of its song list from before is in " + session.Backup + ".");
            if (after.Database.Tracks.Count != session.Snapshot.Database.Tracks.Count - removing.Count)
                problems.Add("The iPod's song count isn't what it should be. A copy of its song list from before is in " + session.Backup + ".");
            var leftFiles = removing.Count(t => !string.IsNullOrWhiteSpace(t.Location) && File.Exists(IpodDevice.LocationToPath(root, t.Location!)));
            if (leftFiles > 0)
                problems.Add($"{(leftFiles == 1 ? "1 song file" : $"{leftFiles:N0} song files")} couldn't be deleted from the iPod, so {(leftFiles == 1 ? "it still takes" : "they still take")} up space.");
            if (Remember(session, playlists, removing, after) is { } notSaved) problems.Add(notSaved);
            return new IpodWorkResult(true, Done(playlists, removing.Count), problems, session.Backup);
        }
        catch (OperationCanceledException)
        {
            return IpodWorkResult.Refused(session.AfterRecovery("Stopped. " + NothingChanged), session.Backup);
        }
        catch (Exception e)
        {
            var what = songs.Count == 0 ? "The playlists" : playlists.Count == 0 ? "The songs" : "The playlists and songs";
            return saved
                ? new IpodWorkResult(true, what + " were removed, but Wheelhouse hit a problem afterwards (" + e.Message + ").", [], session.Backup)
                : IpodWorkResult.Refused(what + " couldn't be removed: " + e.Message, session.Backup);
        }
    }

    /// <summary>"Removed "Gym" from your iPod. Its songs are still there." / "Removed 2 playlists and 12 songs from your iPod."</summary>
    private static string Done(IReadOnlyList<IpodPlaylistToRemove> playlists, int songs)
    {
        if (songs == 0)
            return (playlists.Count == 1 ? $"Removed \"{playlists[0].Name}\" from your iPod." : $"Removed {playlists.Count} playlists from your iPod.")
                + (playlists.Count == 1 ? " Its" : " Their") + " songs are still there.";
        var songText = songs == 1 ? "1 song" : $"{songs:N0} songs";
        return playlists.Count switch
        {
            0 => $"Removed {songText} from your iPod.",
            1 => $"Removed \"{playlists[0].Name}\" and {songText} from your iPod.",
            _ => $"Removed {playlists.Count} playlists and {songText} from your iPod.",
        };
    }

    private static Dictionary<ulong, IpodPlaylist> Lists(IpodSnapshot s) =>
        s.Database.Playlists.Where(p => !p.IsMaster).GroupBy(p => p.PlaylistId).ToDictionary(g => g.Key, g => g.First());

    /// <summary>The notes: the links go (also of removed songs), and the library playlists are kept off this iPod. Returns a problem, or null.</summary>
    private string? Remember(IpodWriteSession session, IReadOnlyList<IpodPlaylistToRemove> playlists, IReadOnlyList<IpodTrack> songs, IpodSnapshot after)
    {
        var record = session.Record;
        var removed = playlists.Select(p => p.IpodPlaylistId).ToHashSet();
        var linked = (record?.Playlists ?? []).Where(l => removed.Contains(l.IpodPlaylistId)).Select(l => l.LibraryPlaylistId);
        var stays = (record?.Playlists ?? []).Where(l => !removed.Contains(l.IpodPlaylistId)).Select(l => l.LibraryPlaylistId).ToHashSet();
        var keepOff = playlists.Select(p => p.LibraryPlaylistId).OfType<long>().Concat(linked).Where(id => !stays.Contains(id)).Distinct().ToList();
        var goneSongs = songs.Select(t => t.DbTrackId).ToHashSet();
        if (record is null && keepOff.Count == 0) return null;   // nothing to remember
        // Saving an older backup copy over the damaged file would make it look current (plays could be counted twice).
        if (record is { LoadedFromBackup: true })
            return keepOff.Count == 0 ? null : "Wheelhouse's notes about this iPod came from an older backup copy, so they weren't changed: the next sync may put the playlist back.";
        record ??= IpodDeviceRecord.ForNewIpod();
        record.Playlists.RemoveAll(l => removed.Contains(l.IpodPlaylistId));
        record.Songs.RemoveAll(l => goneSongs.Contains(l.IpodPersistentId));
        record.KeptUnmatched.RemoveAll(goneSongs.Contains);
        record.KeptOffPlaylists = [.. record.KeptOffPlaylists.Union(keepOff)];
        record.Fingerprint = after.Fingerprint;
        try { records.Save(session.Identity, record); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "Wheelhouse couldn't save its notes about your iPod (" + e.Message + "). The next sync may put the playlist back.";
        }
        return null;
    }
}
