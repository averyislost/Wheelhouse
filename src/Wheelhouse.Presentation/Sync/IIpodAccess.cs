using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What the page reads when it opens (or re-reads) an iPod.</summary>
/// <param name="Name">The iPod's name: the master playlist's name, else the volume label, else "iPod".</param>
/// <param name="Format">The drive's file system ("FAT32"), or "" if Windows won't say.</param>
/// <param name="Identity">IpodIdentity.For(...) as the runner works it out, or null with <paramref name="IdentityProblem"/>.</param>
public sealed record IpodLook(IpodSnapshot Snapshot, string Name, string Format, long MusicBytes,
    string? Identity, string? IdentityProblem)
{
    /// <summary>Which iPod model this is, or null if it wasn't worked out (then Sync stays off).</summary>
    public Wheelhouse.IPod.Models.IpodModelResult? Model { get; init; }
}

/// <summary>Everything the iPod page needs from outside. Every member may block: call them off the UI thread.</summary>
public interface IIpodAccess
{
    /// <summary>Reads the iPod (IpodSnapshot.Read). Throws IOException / UnauthorizedAccessException /
    /// ITunesDbFormatException when it's gone or unreadable.</summary>
    IpodLook Look(string root);
    /// <summary>As IpodDeviceRecordStore.Load: null = none yet; InvalidDataException = damaged (offer start fresh);
    /// IOException = busy right now.</summary>
    IpodDeviceRecord? LoadRecord(string identity);
    /// <summary>Stores Sync music mode, selection, "Eject when done" and (when given) the format settings in the record,
    /// keeping everything else. Does nothing if the stored record came from a backup. Calls are serialised.</summary>
    void SaveChoices(string identity, IpodSyncMode mode, IpodSelection selection, bool ejectWhenDone, IpodFormatSettings? format = null);
    IpodSyncResult Sync(string root, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct, bool startFresh);
    /// <summary>Safely ejects. Null = done; otherwise a plain message saying what to do.</summary>
    string? Eject(string root);
    /// <summary>For IpodSyncInput.CoverHash (IpodSyncRunner.CoverHashOf in the real app).</summary>
    string? CoverHash(Track track);
    /// <summary>Whether the iPod is still there (its iPod_Control folder exists).</summary>
    bool IsPresent(string root);
}
