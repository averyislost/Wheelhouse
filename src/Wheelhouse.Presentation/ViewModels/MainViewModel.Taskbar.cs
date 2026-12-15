using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The taskbar button (UI polish, Dec 2026): its progress bar during an iPod sync, a CD import or a big library scan, red for
/// a short time when a sync fails (<see cref="TaskbarStatus"/>). The Previous / Play-Pause / Next buttons under the thumbnail
/// use the existing commands, <see cref="IsPlaying"/>, <see cref="CanPlayPause"/> and <see cref="HasNowPlaying"/>.
/// </summary>
public sealed partial class MainViewModel
{
    private int _scanFound, _scanDone;
    private DateTime? _syncFailedAtUtc;
    private TaskbarState _taskbar = TaskbarState.Off;

    /// <summary>What the taskbar button's progress bar shows now.</summary>
    public TaskbarState Taskbar
    {
        get => _taskbar;
        private set => Set(ref _taskbar, value);
    }

    /// <summary>The clock the red bar's timing uses (tests replace it).</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private void ScanProgressed(int found, int done)
    {
        _scanFound = found;
        _scanDone = done;
        UpdateTaskbar();
    }

    /// <summary>Works out the bar again (called on scan and sync progress, and by <see cref="Tick"/>).</summary>
    internal void UpdateTaskbar()
    {
        var syncing = _devices.FirstOrDefault(d => d.Page.IsSyncing)?.Page;
        var importing = _cds.FirstOrDefault(c => c.Page.IsImporting)?.Page;
        Taskbar = TaskbarStatus.Compute(
            syncing is not null, syncing?.ProgressValue ?? 0, syncing?.ProgressIsIndeterminate ?? false,
            _isScanning, _scanFound, _scanDone, _syncFailedAtUtc, UtcNow(),
            importing is not null, importing?.ProgressValue ?? 0, importing?.ProgressIsIndeterminate ?? false);
    }
}
