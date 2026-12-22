using Wheelhouse.Core.Library;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What restoring a backup will do, worked out before anything is written.</summary>
/// <param name="Problem">Why it can't be restored; then <paramref name="Plan"/> is null.</param>
/// <param name="Fingerprint">The iPod's song list as it was looked at: a restore of anything else is refused.</param>
/// <param name="FilesToDelete">Persistent ids of leaving songs whose file goes too: Wheelhouse put it there and the library has the song.</param>
public sealed record IpodRestorePreview(string? Problem, IpodRestorePlan? Plan = null, string? Fingerprint = null, IReadOnlySet<ulong>? FilesToDelete = null);

/// <summary>What deleting backups did.</summary>
public sealed record IpodBackupsDeleted(int Count, long Bytes, IReadOnlyList<string> Problems);

/// <summary>The Backups tab's work. Every member may block: call them off the UI thread.</summary>
public interface IIpodBackups
{
    /// <summary>Every backup on this PC, newest first; those of the iPod at <paramref name="root"/> are recognised.</summary>
    /// <param name="identity">null = its ID isn't known, so none can be called its own.</param>
    IReadOnlyList<IpodBackupInfo> List(string root, string? identity, string? model);
    /// <summary>Whether a backup is this iPod's.</summary>
    static bool IsOf(IpodBackupInfo backup, string? identity) => identity is not null && backup.Label.Owner == IpodIdentity.FileKey(identity);
    /// <summary>Copies the iPod's song list, playlists and covers to this PC. Only reads the iPod.</summary>
    IpodWorkResult BackUpNow(string root, string identity, IProgress<IpodSyncProgress>? progress);
    /// <summary>Throws IOException, UnauthorizedAccessException or ArgumentException when it can't be saved.</summary>
    void SetKept(string folder, bool kept);
    IpodBackupsDeleted Delete(IReadOnlyList<IpodBackupInfo> backups);
    IpodRestorePreview LookAtRestore(string root, string identity, IpodBackupInfo backup);
    IpodWorkResult Restore(string root, string identity, IpodRestorePreview preview, IProgress<IpodSyncProgress>? progress, CancellationToken ct);
}

/// <summary>The real <see cref="IIpodBackups"/>.</summary>
public sealed class IpodBackups(MusicLibrary library, IpodDeviceRecordStore records, Func<string, IpodGuid?> resolveGuid,
    Func<string, IpodModelResult> identifyModel, string? backupRoot = null) : IIpodBackups
{
    private const string NothingChanged = "Nothing was changed.";
    private readonly IpodBackupStore _store = new(backupRoot);

    /// <summary>Runs a restore while no sync and no choices save runs (set by <see cref="IpodAccess"/>).</summary>
    internal Func<Func<IpodWorkResult>, IpodWorkResult> OneAtATime { get; set; } = work => work();
    /// <summary>Tests: changes the restore just before it writes.</summary>
    internal Action<IpodRestore>? BeforeSave { get; set; }

    public IReadOnlyList<IpodBackupInfo> List(string root, string? identity, string? model)
    {
        var guid = identity is null ? null : resolveGuid(root);
        // The drive letter may have changed hands since the page was loaded: then nothing is recognised.
        if (guid is null || guid.Check == GuidCheck.Mismatch || IpodIdentity.For(guid.Hex, null) != identity) return _store.List();
        return _store.List(identity, model, songList => IsSignedFor(songList, guid.Bytes));
    }

    /// <summary>The song list carries this iPod's signature. Song lists without one can't be told apart.</summary>
    private static bool IsSignedFor(byte[] songList, byte[] guid)
    {
        try { return songList.Length > 0x32 && BitConverter.ToUInt16(songList, 0x30) == 1 && Hash58.Verify(songList, guid); }
        catch (Exception e) when (e is ITunesDbFormatException or ArgumentException) { return false; }
    }

    public IpodWorkResult BackUpNow(string root, string identity, IProgress<IpodSyncProgress>? progress)
    {
        try
        {
            progress?.Report(new IpodSyncProgress("Backing up your iPod's song list", 0, 0, null));
            var device = IpodDevice.TryOpen(root);
            var guid = device is null ? null : resolveGuid(root);
            if (device is null || guid is null || guid.Check == GuidCheck.Mismatch || IpodIdentity.For(guid.Hex, null) != identity)
                return IpodWorkResult.Refused(IpodAccess.NotTheSameIpod);
            using var alone = IpodWriterLock.Acquire(identity);     // not in the middle of someone's write
            var folder = IpodBackup.Create(device, backupRoot);
            var model = identifyModel(root);
            IpodBackupStore.LabelNew(folder, identity, model.Model is null ? null : model.DisplayName, IpodBackupReason.Manual);
            return new IpodWorkResult(true, "Backed up your iPod's song list, playlists and covers.", [], folder);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return IpodWorkResult.Refused("The backup couldn't be made: " + e.Message); }
    }

    public void SetKept(string folder, bool kept) => _store.SetKept(folder, kept);

    public IpodBackupsDeleted Delete(IReadOnlyList<IpodBackupInfo> backups)
    {
        _store.FinishDeleting();
        var (count, bytes, problems) = (0, 0L, new List<string>());
        foreach (var backup in backups)
        {
            try
            {
                _store.Delete(backup.Folder);
                count++;
                bytes += backup.Bytes;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                problems.Add($"The backup of {IpodBackupText.When(backup.Made)} couldn't be deleted: {e.Message}");
            }
        }
        return new IpodBackupsDeleted(count, bytes, problems);
    }

    public IpodRestorePreview LookAtRestore(string root, string identity, IpodBackupInfo backup)
    {
        try
        {
            if (!IIpodBackups.IsOf(backup, identity)) return new IpodRestorePreview(IpodBackupText.NotThisIpod + " " + NothingChanged);
            if (IpodRestore.WhyNot(identifyModel(root).Capabilities) is { } why) return new IpodRestorePreview(why + " " + NothingChanged);
            var fingerprint = IpodSnapshot.Read(root).Fingerprint;
            var plan = IpodRestore.Open(root, backup.Folder).Plan;
            if (plan.Songs.Count == 0) return new IpodRestorePreview("Nothing in this backup is on the iPod any more, so there is nothing to restore. " + NothingChanged);
            return new IpodRestorePreview(null, plan, fingerprint, FilesToDelete(plan, records.Load(identity)));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new IpodRestorePreview("The backup couldn't be compared with your iPod: " + e.Message); }
    }

    /// <summary>The leaving songs whose file may go: Wheelhouse copied it there, and the song's own file is still on this PC.</summary>
    private HashSet<ulong> FilesToDelete(IpodRestorePlan plan, IpodDeviceRecord? record)
    {
        var sent = (record?.Songs ?? []).Where(l => l.SentAs is not null).GroupBy(l => l.IpodPersistentId).ToDictionary(g => g.Key, g => g.First().LibraryTrackId);
        return plan.Leaves.Where(t => sent.TryGetValue(t.DbTrackId, out var id) && library.Get(id) is { } song && File.Exists(song.Path)).Select(t => t.DbTrackId).ToHashSet();
    }

    public IpodWorkResult Restore(string root, string identity, IpodRestorePreview preview, IProgress<IpodSyncProgress>? progress, CancellationToken ct) =>
        OneAtATime(() => RestoreNow(root, identity, preview, progress, ct));

    private IpodWorkResult RestoreNow(string root, string identity, IpodRestorePreview preview, IProgress<IpodSyncProgress>? progress, CancellationToken ct)
    {
        if (preview.Plan is not { } shown) return IpodWorkResult.Refused(preview.Problem ?? NothingChanged);
        using var session = new IpodWriteSession(root, records, resolveGuid, identifyModel, backupRoot, progress, IpodBackupReason.Restore);
        var saved = false;
        try
        {
            if (session.Open() is { } refused) return IpodWorkResult.Refused(refused.Reason, session.Backup);
            if (session.Identity != identity) return IpodWorkResult.Refused(session.AfterRecovery(IpodAccess.NotTheSameIpod), session.Backup);
            if (session.Snapshot.Fingerprint != preview.Fingerprint)
                return IpodWorkResult.Refused(session.AfterRecovery("Your iPod changed since Wheelhouse looked at it. Choose Restore… again. " + NothingChanged), session.Backup);

            session.BackUp();
            ct.ThrowIfCancellationRequested();
            progress?.Report(new IpodSyncProgress("Restoring the song list", 0, 0, null));
            var restore = IpodRestore.Open(root, shown.BackupFolder);
            var plan = restore.Plan;
            // Asked again: a song's file may have left the library while the window was open.
            var files = FilesToDelete(plan, session.Record);
            files.IntersectWith(preview.FilesToDelete ?? new HashSet<ulong>());
            BeforeSave?.Invoke(restore);
            restore.Save(session.Guid.Bytes, session.Model.Capabilities!, files, null, ct);
            saved = true;

            var problems = new List<string>();
            var after = IpodSnapshot.Read(root);
            if (after.Database.Tracks.Count != plan.Songs.Count)
                problems.Add("The iPod's song count isn't what it should be. The song list from before is the newest backup in this list.");
            if (Remember(session, plan, after) is { } notSaved) problems.Add(notSaved);
            return new IpodWorkResult(true, IpodBackupText.Restored(plan), problems, session.Backup);
        }
        catch (OperationCanceledException) { return IpodWorkResult.Refused(session.AfterRecovery("Stopped. " + NothingChanged), session.Backup); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return saved
                ? new IpodWorkResult(true, "The song list was restored, but Wheelhouse hit a problem afterwards (" + e.Message + ").", [], session.Backup)
                : IpodWorkResult.Refused("The backup couldn't be restored: " + e.Message, session.Backup);
        }
    }

    /// <summary>
    /// The notes: "as at the last sync" becomes what the restored list says, so that the next sync adds no old plays again and gives
    /// the iPod the library's newer plays and ratings. Songs whose tags or cover went back are sent again. The choices stay.
    /// </summary>
    private string? Remember(IpodWriteSession session, IpodRestorePlan plan, IpodSnapshot after)
    {
        // Notes from an older backup copy are used with care as they are; saving them would make them look current.
        if (session.Record is not { LoadedFromBackup: false } record) return null;
        var before = session.Snapshot.Database.Tracks.GroupBy(t => t.DbTrackId).ToDictionary(g => g.Key, g => g.First());
        var now = after.Database.Tracks.GroupBy(t => t.DbTrackId).ToDictionary(g => g.Key, g => g.First());
        record.Songs.RemoveAll(l => !now.ContainsKey(l.IpodPersistentId));
        foreach (var link in record.Songs)
        {
            var song = now[link.IpodPersistentId];
            link.PlayCount = (int)Math.Min(song.PlayCount, int.MaxValue);
            link.Rating = song.Rating;
            link.LastPlayedUnix = MacTime.ToUnix(song.LastPlayedRaw, TimeZoneInfo.Local, after.HeaderTimeZoneOffset);
            link.ResumeMs = song.Kind == IpodMediaKind.Music ? 0 : song.BookmarkMs;
            if (!before.TryGetValue(link.IpodPersistentId, out var was) || !SameTags(was, song)) link.TagHash = IpodSyncPlanner.NotSent;
            if (plan.OtherCovers.Contains(link.IpodPersistentId)) (link.CoverHash, link.FileSize) = (OldCover, 0);   // looked at again only when the file seems new
        }
        var lists = after.Database.Playlists.Select(p => p.PlaylistId).ToHashSet();
        record.Playlists.RemoveAll(l => !lists.Contains(l.IpodPlaylistId));
        record.Fingerprint = after.Fingerprint;
        try { records.Save(session.Identity, record); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "Wheelhouse couldn't save its notes about your iPod (" + e.Message + "). Some plays may not be counted right at the next sync.";
        }
    }

    /// <summary>No cover's fingerprint: whatever the library has now counts as new.</summary>
    private const string OldCover = "restored";

    private static bool SameTags(IpodTrack a, IpodTrack b) =>
        (a.Year, a.TrackNumber, a.TotalTracks, a.DiscNumber, a.TotalDiscs, a.Compilation, a.SoundCheck, a.MediaType)
            == (b.Year, b.TrackNumber, b.TotalTracks, b.DiscNumber, b.TotalDiscs, b.Compilation, b.SoundCheck, b.MediaType)
        && a.Strings.Count == b.Strings.Count && a.Strings.All(s => b.Strings.TryGetValue(s.Key, out var other) && other == s.Value);
}
