namespace Wheelhouse.Presentation.Services;

/// <summary>What the taskbar button's progress bar shows.</summary>
public enum TaskbarProgressKind
{
    None,
    /// <summary>Green bar at <see cref="TaskbarState.Value"/>.</summary>
    Normal,
    /// <summary>Moving bar: busy, amount unknown.</summary>
    Indeterminate,
    /// <summary>Red full bar: a sync failed (shown for a short time).</summary>
    Error,
}

public readonly record struct TaskbarState(TaskbarProgressKind Kind, double Value)
{
    public static readonly TaskbarState Off = new(TaskbarProgressKind.None, 0);
}

/// <summary>
/// The taskbar button's progress: an iPod sync, a CD import or a big library scan (normal), red for a short time
/// after a sync failed. Pure; the window applies it.
/// </summary>
public static class TaskbarStatus
{
    /// <summary>A scan shows on the taskbar once it has found at least this many files (small ones are over at once).</summary>
    public const int BigScanFiles = 200;

    /// <summary>How long the red "failed" bar stays.</summary>
    public static readonly TimeSpan ErrorShownFor = TimeSpan.FromSeconds(8);

    /// <param name="syncing">An iPod sync is running.</param>
    /// <param name="syncValue">Its progress, 0..1.</param>
    /// <param name="syncIndeterminate">Its current step has no count.</param>
    /// <param name="scanning">A music folder scan (add folder, check for changes) is running.</param>
    /// <param name="scanFound">Files the scan has found.</param>
    /// <param name="scanDone">Files it has read so far (0 while still looking).</param>
    /// <param name="syncFailedAt">When a sync last ended in failure (UTC), or null.</param>
    /// <param name="importing">A CD is being imported.</param>
    /// <param name="importValue">Its progress over all the ticked songs, 0..1.</param>
    /// <param name="importIndeterminate">It has only just started.</param>
    public static TaskbarState Compute(bool syncing, double syncValue, bool syncIndeterminate,
        bool scanning, int scanFound, int scanDone, DateTime? syncFailedAt, DateTime now,
        bool importing = false, double importValue = 0, bool importIndeterminate = false)
    {
        if (syncing)
            return syncIndeterminate ? new TaskbarState(TaskbarProgressKind.Indeterminate, 0) : new TaskbarState(TaskbarProgressKind.Normal, Clamp(syncValue));
        if (syncFailedAt is { } failed && now >= failed && now - failed < ErrorShownFor)
            return new TaskbarState(TaskbarProgressKind.Error, 1);
        if (importing)
            return importIndeterminate ? new TaskbarState(TaskbarProgressKind.Indeterminate, 0) : new TaskbarState(TaskbarProgressKind.Normal, Clamp(importValue));
        if (scanning && scanFound >= BigScanFiles && scanDone > 0)
            return new TaskbarState(TaskbarProgressKind.Normal, Clamp((double)scanDone / scanFound));
        return TaskbarState.Off;
    }

    private static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);
}
