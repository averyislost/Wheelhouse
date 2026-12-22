using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>The real <see cref="IIpodAccess"/>: reads the iPod, keeps its device record, syncs through the runner and ejects.</summary>
public sealed class IpodAccess : IIpodAccess
{
    private const string NothingChanged = "Nothing was changed.";

    private readonly IpodDeviceRecordStore _records;
    private readonly IIpodSyncRunner _runner;
    private readonly Func<string, IpodGuid?> _resolveGuid;
    private readonly Func<string, IpodModelResult> _identifyModel;
    private readonly Func<string, string?> _eject;
    private readonly IpodPlaylistRemover? _remover;
    private readonly object _choicesLock = new();

    public IIpodBackups? Backups { get; }

    /// <param name="resolveGuid">Usually root => IpodDevice.TryOpen(root)?.ResolveFirewireGuid() (the same one the runner gets).</param>
    /// <param name="identifyModel">Usually root => IpodDevice.TryOpen(root)?.IdentifyModel() (the same one the runner gets).</param>
    /// <param name="eject">The App's DriveEject.Eject; tests pass a fake.</param>
    /// <param name="backups">The Backups tab's work; null = not offered.</param>
    /// <param name="remover">Takes playlists off the iPod; null = not offered (it answers so).</param>
    public IpodAccess(IpodDeviceRecordStore records, IIpodSyncRunner runner,
        Func<string, IpodGuid?> resolveGuid, Func<string, IpodModelResult> identifyModel, Func<string, string?> eject, IpodPlaylistRemover? remover = null,
        IpodBackups? backups = null)
    {
        Backups = backups;
        // A restore changes the notes, so it waits its turn like a sync.
        if (backups is not null) backups.OneAtATime = work => WithChoicesLock(work);
        _remover = remover;
        _records = records;
        _runner = runner;
        _resolveGuid = resolveGuid;
        _identifyModel = identifyModel;
        _eject = eject;
    }

    public IpodLook Look(string root)
    {
        var snapshot = IpodSnapshot.Read(root);
        var (identity, problem) = Identify(root);
        _shown[Key(root)] = identity;
        IpodModelResult model;
        try { model = _identifyModel(root); }
        // Any trouble telling the model (odd SysInfo, USB query failing) leaves it unknown: the page still loads and
        // Sync stays off with the "doesn't recognise" reason.
        catch (Exception e) when (e is not OperationCanceledException) { model = IpodModelResult.Unknown; }
        return new IpodLook(snapshot, NameOf(snapshot, root), FormatOf(root), IpodCapacity.MusicBytes(snapshot.Database), identity, problem)
        {
            Model = model,
        };
    }

    /// <summary>The identity by the runner's rules. The identity itself is never put in a message.</summary>
    private (string? Identity, string? Problem) Identify(string root)
    {
        var guid = _resolveGuid(root);
        if (guid is null)
            return (null, "Wheelhouse couldn't work out this iPod's ID, which it needs to write to it safely. You can still look at the preview.");
        if (guid.Check == GuidCheck.Mismatch)
            return (null, "This iPod's ID doesn't match the signature on its song list, so Wheelhouse won't write to it.");
        try { return (IpodIdentity.For(guid.Hex, IpodIdentity.VolumeSerial(root)), null); }
        catch (InvalidOperationException e) { return (null, e.Message.Replace(NothingChanged, "").Trim()); }
    }

    private static string NameOf(IpodSnapshot snapshot, string root)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.Database.Master?.Name)) return snapshot.Database.Master!.Name!.Trim();
        try
        {
            var label = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).VolumeLabel;
            if (!string.IsNullOrWhiteSpace(label)) return label.Trim();
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { }
        return "iPod";
    }

    private static string FormatOf(string root)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).DriveFormat; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { return ""; }
    }

    /// <summary>The iPod's record, with the albums still waiting to be ticked in it (<see cref="AddAlbums"/> during a
    /// sync): a page opened meanwhile would otherwise save its choices without them.</summary>
    public IpodDeviceRecord? LoadRecord(string identity)
    {
        List<string> waiting;
        lock (_albumsToAdd) waiting = [.. _albumsToAdd];   // before the record: they leave this list once the records have them
        var record = _records.Load(identity);
        if (record is { LoadedFromBackup: false }) record.Selection.AlbumKeys.AddRange(Lacks(record, waiting));
        return record;
    }

    public void SaveChoices(string identity, IpodSyncMode mode, IpodSelection selection, bool ejectWhenDone, IpodFormatSettings? format = null)
    {
        WithChoicesLock(() =>
        {
            var record = _records.Load(identity) ?? new IpodDeviceRecord();
            // Saving now would replace the damaged main file with the older backup copy (and lose the care taken with plays).
            if (record.LoadedFromBackup) return false;
            record.Mode = mode;
            record.Selection = selection.Clone();
            record.EjectWhenDone = ejectWhenDone;
            format?.ApplyTo(record);
            _records.Save(identity, record);
            return true;
        });
    }

    public event EventHandler<IReadOnlyList<string>>? AlbumsAdded;

    /// <summary>Albums still to be ticked in the records (guarded by itself).</summary>
    private readonly List<string> _albumsToAdd = [];

    public int AddAlbums(IReadOnlyList<string> albumKeys)
    {
        if (albumKeys.Count == 0) return 0;
        // Counted first: a page may save them before the records are edited here.
        var iPods = 0;
        _records.EditAll(record =>
        {
            if (Lacks(record, albumKeys).Count > 0) iPods++;
            return false;   // only looking
        });
        lock (_albumsToAdd) _albumsToAdd.AddRange(albumKeys);
        AlbumsAdded?.Invoke(this, albumKeys);
        AddWaitingAlbums();
        return iPods;
    }

    private static List<string> Lacks(IpodDeviceRecord record, IReadOnlyList<string> albumKeys) =>
        record.Mode == IpodSyncMode.Selected ? record.Selection.MissingAlbums(albumKeys) : [];

    /// <summary>Ticks the waiting albums, unless a sync or a choices save is running: that one does it when it ends (it
    /// calls this after letting go of the lock, so none is ever left behind).</summary>
    private void AddWaitingAlbums()
    {
        while (true)
        {
            lock (_albumsToAdd) if (_albumsToAdd.Count == 0) return;
            if (!Monitor.TryEnter(_choicesLock)) return;
            try
            {
                List<string> keys;
                lock (_albumsToAdd) keys = [.. _albumsToAdd];
                try
                {
                    _records.EditAll(record =>
                    {
                        var missing = Lacks(record, keys);
                        record.Selection.AlbumKeys.AddRange(missing);
                        return missing.Count > 0;
                    });
                }
                // Only now: until the records have them, LoadRecord adds them itself. Others only add at the end.
                finally { lock (_albumsToAdd) _albumsToAdd.RemoveRange(0, keys.Count); }
            }
            // The folder can't be read: a page that is open still saves them. Never spoils the sync or save that just ended.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally { Monitor.Exit(_choicesLock); }
        }
    }

    public IpodSyncResult Sync(string root, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct, bool startFresh) =>
        // Same lock as SaveChoices: a choices save during a sync waits, then reloads the record the sync wrote.
        WithChoicesLock(() => _runner.Run(root, plan, input, progress, ct, startFresh));

    public IpodWorkResult RemoveFromIpod(string root, string identity, IReadOnlyList<IpodPlaylistToRemove> playlists, IReadOnlyList<IpodSongToRemove> songs,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct) => _remover is null
            ? IpodWorkResult.Refused("Nothing can be removed from the iPod here. " + NothingChanged)
            : WithChoicesLock(() => _remover.Remove(root, identity, playlists, progress, ct, songs));

    public bool AllowPlaylist(string identity, long libraryPlaylistId) => WithChoicesLock(() =>
    {
        if (_records.Load(identity) is not { LoadedFromBackup: false } record) return false;
        if (record.KeptOffPlaylists.RemoveAll(id => id == libraryPlaylistId) > 0) _records.Save(identity, record);
        return true;
    });

    public bool SaveImported(string identity, IpodImportNotes notes) => WithChoicesLock(() =>
    {
        var record = _records.Load(identity) ?? IpodDeviceRecord.ForNewIpod();
        if (record.LoadedFromBackup) return false;
        notes.AddTo(record);
        _records.Save(identity, record);
        return true;
    });

    private T WithChoicesLock<T>(Func<T> work)
    {
        try { lock (_choicesLock) return work(); }
        finally { AddWaitingAlbums(); }
    }

    public const string NotTheSameIpod = "The drive isn't the iPod Wheelhouse was showing any more (it may have been unplugged, or another drive may have taken its letter). Nothing was changed.";

    public string? Eject(string root)
    {
        // Same iPod as the page loaded? A drive letter can change hands between loading and pressing Eject.
        if (_shown.TryGetValue(Key(root), out var expected) && expected is not null)
        {
            string? now;
            try { now = IsPresent(root) ? Identify(root).Identity : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { now = null; }
            if (now != expected) return NotTheSameIpod;
        }
        else if (!IsPresent(root)) return NotTheSameIpod;
        return _eject(root);
    }

    /// <summary>The identity <see cref="Look"/> found for each root last time.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _shown = new();

    private static string Key(string root) => root.ToUpperInvariant();

    public string? CoverHash(Track track) => IpodSyncRunner.CoverHashOf(track);

    public bool IsPresent(string root) => Directory.Exists(Path.Combine(root, "iPod_Control"));
}
