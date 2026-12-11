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
    private readonly object _choicesLock = new();

    /// <param name="resolveGuid">Usually root => IpodDevice.TryOpen(root)?.ResolveFirewireGuid() (the same one the runner gets).</param>
    /// <param name="identifyModel">Usually root => IpodDevice.TryOpen(root)?.IdentifyModel() (the same one the runner gets).</param>
    /// <param name="eject">The App's DriveEject.Eject; tests pass a fake.</param>
    public IpodAccess(IpodDeviceRecordStore records, IIpodSyncRunner runner,
        Func<string, IpodGuid?> resolveGuid, Func<string, IpodModelResult> identifyModel, Func<string, string?> eject)
    {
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

    public IpodDeviceRecord? LoadRecord(string identity) => _records.Load(identity);

    public void SaveChoices(string identity, IpodSyncMode mode, IpodSelection selection, bool ejectWhenDone, IpodFormatSettings? format = null)
    {
        lock (_choicesLock)
        {
            var record = _records.Load(identity) ?? new IpodDeviceRecord();
            // Saving now would replace the damaged main file with the older backup copy (and lose the care taken with plays).
            if (record.LoadedFromBackup) return;
            record.Mode = mode;
            record.Selection = selection.Clone();
            record.EjectWhenDone = ejectWhenDone;
            format?.ApplyTo(record);
            _records.Save(identity, record);
        }
    }

    public IpodSyncResult Sync(string root, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct, bool startFresh) =>
        // Same lock as SaveChoices: a choices save during a sync waits, then reloads the record the sync wrote.
        WithChoicesLock(() => _runner.Run(root, plan, input, progress, ct, startFresh));

    private T WithChoicesLock<T>(Func<T> work)
    {
        lock (_choicesLock) return work();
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
