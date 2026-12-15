using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

/// <summary>An audio CD in a drive right now (<paramref name="Drive"/> is the drive's root, "D:\").</summary>
public sealed record CdSeen(string Drive, CdToc Toc);

/// <summary>Notices audio CDs being put in and taken out. The App's CdWatcher uses Windows drive notifications; tests and
/// the practice mode use fakes. Discs without audio tracks never show up here.</summary>
public interface ICdWatcher : IDisposable
{
    /// <summary>The audio CDs in the drives now. Safe to read from any thread.</summary>
    IReadOnlyList<CdSeen> Current { get; }
    /// <summary>Raised on any thread after <see cref="Current"/> changed.</summary>
    event EventHandler? Changed;
    void Start();
    /// <summary>Looks again shortly (as after a Windows notice). Used after Eject.</summary>
    void LookAgainSoon();
}
