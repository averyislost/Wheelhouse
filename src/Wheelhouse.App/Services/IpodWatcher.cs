using System.Runtime.InteropServices;
using System.Windows.Interop;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.App.Services;

/// <summary>
/// Notices iPods arriving and leaving. Listens for Windows volume notifications (WM_DEVICECHANGE) on a hidden top-level
/// window (message-only windows don't get the broadcast); the rescanning itself (0.5 s, 2 s and 5 s after each
/// notice, on a background thread, only raising Changed when the list differs) is <see cref="IpodDriveTracker"/>.
/// </summary>
public sealed class IpodWatcher : IIpodWatcher
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVTYP_VOLUME = 2;

    private readonly IpodDriveTracker _tracker;
    private HwndSource? _source;

    /// <summary>Create on the UI thread.</summary>
    public IpodWatcher()
    {
        _tracker = new IpodDriveTracker(
            scan: () => IpodDevice.FindAll().Select(d => new IpodDriveSeen(d.Root, d.VolumeLabel)).ToList(),
            onError: (what, e) => Log.Error(what, e));
        _tracker.Changed += (_, e) => Changed?.Invoke(this, e);
        _source = new HwndSource(new HwndSourceParameters("WheelhouseIpodWatcher") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(Hook);
    }

    public IReadOnlyList<IpodDriveSeen> Current => _tracker.Current;
    public event EventHandler? Changed;

    /// <summary>The first scan (in the background), then listening.</summary>
    public void Start() => _tracker.Start();

    public void LookAgainSoon() => _tracker.LookAgainSoon();

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE && wParam.ToInt64() is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE
            && lParam != IntPtr.Zero && Marshal.ReadInt32(lParam, 4) == DBT_DEVTYP_VOLUME)   // DEV_BROADCAST_HDR.dbch_devicetype
        {
            _ = _tracker.VolumeEventAsync();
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
