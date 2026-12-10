using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Where a sync is up to. <see cref="Done"/> of <see cref="Total"/> counts files while copying.</summary>
public sealed record IpodSyncProgress(string Step, int Done, int Total, string? Current);

/// <summary>
/// What a sync did. <see cref="Synced"/> false means the iPod's songs were not changed (see <see cref="Message"/>).
/// <see cref="NewPlan"/> is set when the iPod changed (a sync, or a refreshed preview after the iPod changed under us).
/// </summary>
public sealed record IpodSyncResult(bool Synced, string Message, int Added, int Updated, int Removed,
    IReadOnlyList<string> Problems, string? BackupFolder, IpodSyncPlan? NewPlan, bool NeedsStartFresh = false);

/// <summary>What the page calls to sync (the real runner, or a scripted one in tests and the debug page).</summary>
public interface IIpodSyncRunner
{
    IpodSyncResult Run(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, bool startFresh = false);
}

/// <summary>
/// Runs one sync of a previewed plan (spec "Runner"): lock the iPod, check it is still as previewed, back it up, save
/// every change in one go, then update Wheelhouse's notes about the iPod and the library's plays and ratings.
/// Ejecting is left to the caller.
/// </summary>
public sealed class IpodSyncRunner : IIpodSyncRunner
{
    private const string NothingChanged = "Nothing was changed.";

    private readonly MusicLibrary _library;
    private readonly IpodDeviceRecordStore _records;
    private readonly TagEditor _tags;
    private readonly Func<string, IpodGuid?> _resolveGuid;
    private readonly Func<string, IpodModelResult> _identifyModel;
    private readonly string? _backupRoot;

    /// <param name="resolveGuid">Finds the iPod's FireWire GUID from its root folder (usually <c>root =&gt; IpodDevice.TryOpen(root)?.ResolveFirewireGuid()</c>).</param>
    /// <param name="identifyModel">Which iPod model is at a root folder (usually <c>root =&gt; IpodDevice.TryOpen(root)?.IdentifyModel()</c>).
    /// Checked again just before anything is written: only models Wheelhouse supports are synced.</param>
    /// <param name="backupRoot">Where backups go; null = the usual place in %LOCALAPPDATA%.</param>
    public IpodSyncRunner(MusicLibrary library, IpodDeviceRecordStore records, TagEditor tags,
        Func<string, IpodGuid?> resolveGuid, Func<string, IpodModelResult> identifyModel, string? backupRoot = null)
    {
        _library = library;
        _records = records;
        _tags = tags;
        _resolveGuid = resolveGuid;
        _identifyModel = identifyModel;
        _backupRoot = backupRoot;
    }

    /// <param name="startFresh">Use after the saved notes about this iPod were found damaged (the result said so): ignores them
    /// and keeps new ones, so the next sync re-matches the songs. Plan with <c>Record = null</c> in that case.</param>
    public IpodSyncResult Run(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, bool startFresh = false)
    {
        IpodWriterLock? writerLock = null;
        string? backup = null;
        var recovered = false;
        try
        {
            progress?.Report(new IpodSyncProgress("Checking your iPod", 0, 0, null));
            var device = IpodDevice.TryOpen(ipodRoot);
            if (device is null) return Refused("Wheelhouse can't find an iPod there. " + NothingChanged);
            // Second guard (the page checks first): only a model Wheelhouse supports is written to.
            var model = _identifyModel(ipodRoot);
            if (IpodSyncEligibility.WhyNot(model) is { } notAllowed) return Refused(notAllowed + " " + NothingChanged);
            var guid = _resolveGuid(ipodRoot);
            if (guid is null)
                return Refused("Wheelhouse couldn't work out this iPod's ID, which it needs to write to it safely. " + NothingChanged);
            if (guid.Check == GuidCheck.Mismatch)
                return Refused("This iPod's ID doesn't match the signature on its song list, so Wheelhouse won't write to it. " + NothingChanged);

            string identity;
            try { identity = IpodIdentity.For(guid.Hex, IpodIdentity.VolumeSerial(ipodRoot)); }
            catch (InvalidOperationException e) { return Refused(e.Message); }

            try { writerLock = IpodWriterLock.Acquire(identity); }
            catch (InvalidOperationException e)
            {
                return Refused(e.Message.EndsWith(NothingChanged) ? e.Message : e.Message + " " + NothingChanged);
            }

            IpodDeviceRecord? loaded = null;
            if (!startFresh)
            {
                try { loaded = _records.Load(identity); }
                catch (InvalidDataException e) { return Refused(e.Message + " " + NothingChanged) with { NeedsStartFresh = true }; }
                catch (IOException e) { return Refused(e.Message); }
            }

            // Finishing an interrupted sync writes to the iPod, so it gets a backup first, and from then on "Nothing was changed" is not true.
            var recovery = Path.Combine(ipodRoot, IpodTransaction.RecoveryFolder);
            if (Directory.Exists(recovery) && Directory.EnumerateFileSystemEntries(recovery).Any())
            {
                progress?.Report(new IpodSyncProgress("Backing up your iPod's song list", 0, 0, null));
                backup = IpodBackup.Create(device, _backupRoot);
                progress?.Report(new IpodSyncProgress("Finishing an earlier sync that was interrupted", 0, 0, null));
                IpodTransaction.Recover(ipodRoot);
                recovered = true;
            }
            string AfterRecovery(string message) => !recovered ? message
                : message.Replace(" " + NothingChanged, "").Replace(NothingChanged, "").TrimEnd()
                  + " Wheelhouse first finished an earlier sync that had been interrupted, so the iPod was repaired.";

            var snapshot = IpodSnapshot.Read(ipodRoot);
            if (snapshot.Blocker is { } blocker) return Refused(AfterRecovery(blocker)) with { BackupFolder = backup };
            if (snapshot.Fingerprint != plan.SnapshotFingerprint)
            {
                var fresh = IpodSyncPlanner.Plan(input with { Library = _library.Snapshot(), Ipod = snapshot, Record = input.Record ?? loaded });
                return new IpodSyncResult(false,
                    AfterRecovery("Your iPod changed since the preview (another app may have synced it). The preview has been refreshed."),
                    0, 0, 0, [], backup, fresh);
            }

            progress?.Report(new IpodSyncProgress("Backing up your iPod's song list", 0, 0, null));
            backup = IpodBackup.Create(device, _backupRoot);
            ct.ThrowIfCancellationRequested();

            var (changes, _) = IpodChangeSetBuilder.Build(plan, input.Unticked, DateTimeOffset.UtcNow);
            progress?.Report(new IpodSyncProgress("Copying to your iPod", 0, changes.Add.Count + changes.Replace.Count, null));
            var copyProgress = new Inline<IpodCopyProgress>(c => progress?.Report(new IpodSyncProgress(
                "Copying to your iPod", c.FilesDone, c.FilesTotal, c.CurrentSource is null ? null : Path.GetFileName(c.CurrentSource))));
            IpodSaveResult saved;
            try
            {
                saved = IpodLibrarySave.Open(ipodRoot).Save(changes, guid.Bytes, input.DeviceZone, progress: copyProgress, ct: ct,
                    capabilities: model.Capabilities);
            }
            catch (OperationCanceledException)
            {
                return new IpodSyncResult(false, AfterRecovery("The sync was cancelled. " + NothingChanged), 0, 0, 0, [], backup, null);
            }

            // From here on the iPod HAS changed: nothing below may report "nothing was changed".
            var problems = new List<string>();
            var updatedCount = changes.Update.Count + changes.Replace.Count;
            try
            {
                var after = IpodSnapshot.Read(ipodRoot);
                var baseRecord = input.Record ?? loaded;
                var record = BuildRecord(plan, input, baseRecord, changes, saved, after);
                record.ModelNumber = model.Model?.ModelNumber ?? baseRecord?.ModelNumber;
                if (loaded?.LoadedFromBackup == true)
                    problems.Add("Wheelhouse's saved notes about this iPod came from an older backup copy, so play counts were worked out cautiously.");

                progress?.Report(new IpodSyncProgress("Saving Wheelhouse's notes about your iPod", 0, 0, null));
                var recordSaved = false;
                try { _records.Save(identity, record); recordSaved = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    problems.Add("Your iPod was updated, but Wheelhouse couldn't save its notes about it (" + e.Message
                        + "). The next sync will need to re-match the songs.");
                }

                var message = SuccessMessage(changes.Add.Count, updatedCount, changes.Remove.Count);
                if (recordSaved)
                {
                    progress?.Report(new IpodSyncProgress("Updating plays and ratings", 0, 0, null));
                    var wroteFiles = ApplyPlaysAndRatings(plan, changes, record, baseRecord, identity, problems);
                    if (wroteFiles)
                    {
                        try { _records.Save(identity, record); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            problems.Add("Wheelhouse couldn't refresh its notes after writing ratings to your song files (" + e.Message + ").");
                        }
                    }
                }
                else
                {
                    // Without the saved notes the next sync can't tell which plays are new, so adding them now could count them twice.
                    problems.Add("Plays and ratings from the iPod were not added to your library this time.");
                    message += " Wheelhouse couldn't save its notes about your iPod, so plays and ratings from the iPod weren't added to your library.";
                }

                IpodSyncPlan? newPlan = null;
                try
                {
                    newPlan = IpodSyncPlanner.Plan(input with
                    {
                        Library = _library.Snapshot(), Ipod = after, Record = recordSaved ? record : null,
                        Unticked = new HashSet<string>(), Ticked = new HashSet<string>(),
                        ReviewChoices = new Dictionary<ulong, ReviewChoice>(), ReviewPairs = new Dictionary<ulong, long>(),
                    });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    problems.Add("The sync worked, but Wheelhouse couldn't refresh the preview (" + e.Message + ").");
                }
                return new IpodSyncResult(true, message, changes.Add.Count, updatedCount, changes.Remove.Count, problems, backup, newPlan);
            }
            catch (Exception e)
            {
                return new IpodSyncResult(true,
                    "Your iPod was updated, but Wheelhouse hit a problem afterwards (" + e.Message + "). Its notes about the iPod may be out of date, "
                    + "so run the sync preview again before the next sync. A copy of the iPod's song list from before the sync is in " + backup + ".",
                    changes.Add.Count, updatedCount, changes.Remove.Count, problems, backup, null);
            }
        }
        catch (OperationCanceledException)
        {
            return new IpodSyncResult(false, recovered ? "The sync was cancelled after Wheelhouse finished an earlier interrupted sync." : "The sync was cancelled. " + NothingChanged,
                0, 0, 0, [], backup, null);
        }
        catch (Exception e)
        {
            return new IpodSyncResult(false, "The sync stopped: " + e.Message, 0, 0, 0, [], backup, null);
        }
        finally
        {
            writerLock?.Dispose();
        }
    }

    /// <summary>A fingerprint of a song's embedded cover (SHA-256 of its bytes), or null for none. Reads the file; pass as <see cref="IpodSyncInput.CoverHash"/>.</summary>
    public static string? CoverHashOf(Track t) =>
        ArtworkExtractor.TryGetImageBytes(t.Path) is { Length: > 0 } bytes
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) : null;

    /// <summary>The message of a sync that went entirely to plan. Anything else after <c>Synced = true</c> needs showing.</summary>
    public static string SuccessMessage(int added, int updated, int removed) =>
        $"Synced: {added} added, {updated} updated, {removed} removed.";

    private static IpodSyncResult Refused(string message) => new(false, message, 0, 0, 0, [], null, null);

    /// <summary>The device record after the sync: the plan's links with new songs' persistent ids filled in, playlist links, kept songs.</summary>
    private static IpodDeviceRecord BuildRecord(IpodSyncPlan plan, IpodSyncInput input, IpodDeviceRecord? baseRecord,
        IpodChangeSet changes, IpodSaveResult saved, IpodSnapshot after)
    {
        var record = new IpodDeviceRecord
        {
            Mode = input.Mode,
            Selection = (input.Selection ?? baseRecord?.Selection)?.Clone() ?? new IpodSelection(),
            EjectWhenDone = input.EjectWhenDone ?? baseRecord?.EjectWhenDone ?? false,
            KeptUnmatched = [.. (baseRecord?.KeptUnmatched ?? []), .. input.ReviewChoices.Where(c => c.Value == ReviewChoice.Keep).Select(c => c.Key)],
            Fingerprint = after.Fingerprint,
            LastSyncedUtc = DateTime.UtcNow,
        };
        record.KeptUnmatched = record.KeptUnmatched.Distinct().ToList();

        // The save returns its adds in the order given (the writer can't carry our keys without changing its output),
        // so check the counts line up before trusting the order.
        if (saved.Added.Count != changes.Add.Count)
            throw new InvalidOperationException($"the iPod reported {saved.Added.Count} added songs but {changes.Add.Count} were sent");
        var persistentIds = new Dictionary<string, ulong>();
        for (var i = 0; i < changes.Add.Count; i++)
            if (changes.Add[i].Key is { } key) persistentIds[key] = saved.Added[i].PersistentId;
        foreach (var link in plan.LinksAfter)
        {
            if (link.IpodPersistentId == 0)
            {
                if (!persistentIds.TryGetValue(IpodChangeSetBuilder.AddKey(link.LibraryTrackId), out var pid)) continue;   // that add didn't happen
                link.IpodPersistentId = pid;
            }
            record.Songs.Add(link);
        }

        var deleted = plan.Playlists.Where(p => p.Action == IpodPlaylistAction.Delete && p.IpodPlaylistId is not null)
            .Select(p => p.IpodPlaylistId!.Value).ToHashSet();
        record.Playlists.AddRange((baseRecord?.Playlists ?? []).Where(p => !deleted.Contains(p.IpodPlaylistId))
            .Select(p => new IpodPlaylistLink { IpodPlaylistId = p.IpodPlaylistId, LibraryPlaylistId = p.LibraryPlaylistId }));
        foreach (var p in plan.Playlists.Where(p => p.Action == IpodPlaylistAction.Create && p.Library is not null))
            if (saved.CreatedPlaylists.TryGetValue(IpodChangeSetBuilder.PlaylistKey(p.Library!.Id), out var id))
                record.Playlists.Add(new IpodPlaylistLink { IpodPlaylistId = id, LibraryPlaylistId = p.Library.Id });
        return record;
    }

    /// <summary>
    /// Plays and ratings go into the library; ratings that came from the iPod are written to the song files too (a file
    /// that can't be written is listed in <paramref name="problems"/>). Returns true if any file was rewritten, which
    /// changes its size or date, so the record's file facts for those songs are refreshed.
    /// </summary>
    private bool ApplyPlaysAndRatings(IpodSyncPlan plan, IpodChangeSet changes, IpodDeviceRecord record, IpodDeviceRecord? oldRecord,
        string identity, List<string> problems)
    {
        var removed = changes.Remove.ToHashSet();
        var changed = plan.PlaysAndRatings.Where(p => !removed.Contains(p.OnIpod.TrackId)).GroupBy(p => p.Song.Id).Select(g => g.First()).ToList();
        var byId = changed.ToDictionary(p => p.Song.Id);
        var before = changed.Select(p => _library.Get(p.Song.Id)).OfType<Track>()
            .ToDictionary(t => t.Id, t => (t.PlayCount, t.LastPlayedUtc, t.Rating));
        try
        {
            // One batched update. Only the difference the sync made is applied, so plays made in Wheelhouse since the
            // preview are kept; last played is the later of the two.
            _library.Update(byId.Keys, t =>
            {
                var p = byId[t.Id];
                var outcome = p.Outcome.Library;
                var delta = p.LibraryBefore is { } seen ? outcome.PlayCount - seen.PlayCount : 0;
                t.PlayCount = p.LibraryBefore is null ? Math.Max(t.PlayCount, outcome.PlayCount) : Math.Max(0, t.PlayCount + delta);
                var played = outcome.LastPlayedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(outcome.LastPlayedUnix).UtcDateTime : (DateTime?)null;
                if (played is not null && (t.LastPlayedUtc is null || played > t.LastPlayedUtc)) t.LastPlayedUtc = played;
                // A rating that came from the iPod goes into the library here too (the file is written separately below),
                // so the library and the saved notes agree even if writing the file fails.
                if (p.Outcome.RatingFromIpod || p.LibraryBefore is null || t.Rating == p.LibraryBefore.Rating) t.Rating = outcome.Rating;
            }, LibraryChangeKind.StatsUpdated);
            _library.SaveNow();
        }
        catch (Exception e)
        {
            // Put the library back and roll the record's baselines back to match, so the next sync adds these plays once.
            try
            {
                _library.Update(before.Keys, t =>
                {
                    var (plays, last, rating) = before[t.Id];
                    t.PlayCount = plays; t.LastPlayedUtc = last; t.Rating = rating;
                }, LibraryChangeKind.StatsUpdated);
            }
            catch (Exception) { /* the original failure is the one reported */ }
            var oldLinks = (oldRecord?.Songs ?? []).GroupBy(l => l.IpodPersistentId).ToDictionary(g => g.Key, g => g.First());
            var linkByLibraryId = record.Songs.GroupBy(l => l.LibraryTrackId).ToDictionary(g => g.Key, g => g.First());
            foreach (var p in changed)
            {
                if (!linkByLibraryId.TryGetValue(p.Song.Id, out var link)) continue;
                if (!oldLinks.TryGetValue(link.IpodPersistentId, out var old)) { record.Songs.Remove(link); continue; }   // no baseline: matched again next time
                var delta = p.LibraryBefore is { } seen ? p.Outcome.Library.PlayCount - seen.PlayCount : 0;
                link.PlayCount = Math.Max(0, p.Outcome.Ipod.PlayCount - delta);
                link.Rating = old.Rating;
                link.LastPlayedUnix = old.LastPlayedUnix;
            }
            try { _records.Save(identity, record); }
            catch (Exception) { problems.Add("Wheelhouse couldn't undo its notes either; the next sync may count some plays twice."); }
            problems.Add("Wheelhouse couldn't update the library's play counts (" + e.Message + "). They'll be added at the next sync.");
            return false;
        }

        var wroteFile = false;
        foreach (var group in changed.Where(p => p.Outcome.RatingFromIpod).GroupBy(p => (p.Outcome.Library.Rating + 10) / 20))
        {
            var ids = group.Select(p => p.Song.Id).ToList();
            try
            {
                var result = _tags.Apply(ids, new TagEdit { Stars = group.Key }, recordUndo: false);
                foreach (var (path, error) in result.Failures)
                    problems.Add($"Couldn't save the new rating into \"{Path.GetFileName(path)}\" ({error}). The library has the rating.");
                wroteFile |= result.Succeeded > 0;
            }
            catch (Exception e)
            {
                problems.Add("Couldn't save new ratings into the song files (" + e.Message + "). The library has the ratings.");
            }
        }

        if (!wroteFile) return false;
        var ratedFromIpod = changed.Where(p => p.Outcome.RatingFromIpod).Select(p => p.Song.Id).ToHashSet();
        foreach (var link in record.Songs)
            if (ratedFromIpod.Contains(link.LibraryTrackId) && _library.Get(link.LibraryTrackId) is { } t)
            {
                link.FileSize = t.FileSize;
                link.FileModifiedUtc = t.FileModifiedUtc;
            }
        return true;
    }

    private sealed class Inline<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
