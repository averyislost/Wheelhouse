using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Wheelhouse.Cd;
using Wheelhouse.Cd.Windows;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.App.Services;

/// <summary>
/// Notices audio CDs being put in and taken out. Listens for Windows volume notifications (WM_DEVICECHANGE) on a hidden
/// top-level window (message-only windows don't get the broadcast) and passes on which drive letters they are about; what
/// to look at and whether anything changed is <see cref="CdDriveTracker"/>, on a background thread.
/// </summary>
public sealed class CdWatcher : ICdWatcher
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVTYP_VOLUME = 2;

    private readonly CdDriveTracker _tracker;
    private HwndSource? _source;

    /// <summary>Create on the UI thread.</summary>
    public CdWatcher()
    {
        _tracker = new CdDriveTracker(
            drives: () => DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name).ToList(),
            readToc: ReadToc,
            onError: (what, e) => Log.Error(what, e));
        _tracker.Changed += (_, e) => Changed?.Invoke(this, e);
        _source = new HwndSource(new HwndSourceParameters("WheelhouseCdWatcher") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(Hook);
    }

    private static CdToc ReadToc(string drive)
    {
        using var cd = WindowsCdDrive.Open(drive);
        return cd.ReadToc();
    }

    public IReadOnlyList<CdSeen> Current => _tracker.Current;
    public event EventHandler? Changed;

    /// <summary>The first look at every CD drive (in the background), then listening.</summary>
    public void Start() => _tracker.Start();

    public void LookAgainSoon() => _tracker.LookAgainSoon();

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // DEV_BROADCAST_VOLUME: dbch_devicetype at 4, dbcv_unitmask (one bit per drive letter) at 12.
        if (msg == WM_DEVICECHANGE && wParam.ToInt64() is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE
            && lParam != IntPtr.Zero && Marshal.ReadInt32(lParam, 4) == DBT_DEVTYP_VOLUME)
        {
            _ = _tracker.VolumeEventAsync((uint)Marshal.ReadInt32(lParam, 12));
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is { } source)
        {
            _source = null;
            source.RemoveHook(Hook);
            source.Dispose();
        }
        _tracker.Dispose();
    }
}
