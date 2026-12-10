namespace Wheelhouse.Presentation.Sync;

/// <summary>An iPod drive the watcher sees right now.</summary>
public sealed record IpodDriveSeen(string Root, string? VolumeLabel);

/// <summary>Notices iPods arriving and leaving (spec "iPod finder"). The App's IpodWatcher uses Windows drive
/// notifications checked with IpodDevice; tests and the debug page use fakes.</summary>
public interface IIpodWatcher : IDisposable
{
    /// <summary>The iPods plugged in now. Safe to read from any thread.</summary>
    IReadOnlyList<IpodDriveSeen> Current { get; }
    /// <summary>Raised on any thread after <see cref="Current"/> changed.</summary>
    event EventHandler? Changed;
    void Start();
}
