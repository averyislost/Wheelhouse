using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Interop;

internal static class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_APPCOMMAND = 0x0319;
    public const uint MOD_NOREPEAT = 0x4000;
    public const uint VK_MEDIA_NEXT_TRACK = 0xB0;
    public const uint VK_MEDIA_PREV_TRACK = 0xB1;
    public const uint VK_MEDIA_STOP = 0xB2;
    public const uint VK_MEDIA_PLAY_PAUSE = 0xB3;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // ---------- The main window's own title bar (MainWindow.TitleBar) ----------

    public const int WM_NCHITTEST = 0x0084, WM_NCMOUSEMOVE = 0x00A0, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2,
                     WM_NCLBUTTONDBLCLK = 0x00A3, WM_NCMOUSELEAVE = 0x02A2;
    public const int HTMINBUTTON = 8, HTMAXBUTTON = 9, HTCLOSE = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public int cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    /// <summary>Asks for one WM_NCMOUSELEAVE when the mouse leaves the title bar area.</summary>
    public static bool TrackNonClientLeave(IntPtr hwnd)
    {
        const uint TME_LEAVE = 0x2, TME_NONCLIENT = 0x10;
        var e = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE | TME_NONCLIENT, hwndTrack = hwnd };
        return TrackMouseEvent(ref e);
    }

    /// <summary>How far a maximized window reaches past the screen's edges (the width of its invisible frame).</summary>
    public static Thickness MaximizedOverhang(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return default;
        const int SM_CXSIZEFRAME = 32, SM_CYSIZEFRAME = 33, SM_CXPADDEDBORDER = 92;
        var dpi = GetDpiForWindow(hwnd);
        var padded = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
        var x = (GetSystemMetricsForDpi(SM_CXSIZEFRAME, dpi) + padded) * 96.0 / dpi;
        var y = (GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi) + padded) * 96.0 / dpi;
        return new Thickness(x, y, x, y);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>Keeps the screen from turning off (and the PC from sleeping) until called with false. For the calling thread.</summary>
    public static void KeepScreenOn(bool on)
    {
        const uint ES_CONTINUOUS = 0x80000000, ES_DISPLAY_REQUIRED = 0x2, ES_SYSTEM_REQUIRED = 0x1;
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
    }

    // ---------- Screens (where a remembered window may open) ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    /// <summary>
    /// Every screen's work area (without the taskbar) in WPF units, worked out with this DPI scale (the main window's;
    /// with screens of different scales the areas are only near enough). Only the main screen's if Windows won't say.
    /// </summary>
    public static IReadOnlyList<ScreenArea> WorkAreas(double scaleX, double scaleY)
    {
        var areas = new List<ScreenArea>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var w = info.rcWork;
                    areas.Add(new ScreenArea(w.Left / scaleX, w.Top / scaleY, (w.Right - w.Left) / scaleX, (w.Bottom - w.Top) / scaleY));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { areas.Clear(); }
        if (areas.Count == 0)
        {
            var work = SystemParameters.WorkArea;
            areas.Add(new ScreenArea(work.Left, work.Top, work.Width, work.Height));
        }
        return areas;
    }

    /// <summary>Asks Windows 11 to round the window's corners (and keep its shadow); older Windows keeps square ones.</summary>
    public static void SetRoundCorners(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;
            var value = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref value, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows: square corners.
        }
    }

    /// <summary>Makes the Windows title bar dark or light to match the app (Windows 10 20H1+ / 11).</summary>
    public static void SetDarkTitleBar(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var value = dark ? 1 : 0;
            const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows: keep the default title bar.
        }
    }
}

/// <summary>
/// The keyboard's media keys (play/pause, next, previous, stop) while Wheelhouse is the active window. Normally Windows sends
/// them to the app that plays (Services/WindowsMediaControls). Without that, "global" takes them for Wheelhouse even when it
/// isn't the active window (unless another app already has them).
/// </summary>
internal sealed class MediaKeys : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly List<int> _registered = new();
    private readonly Action<MediaButton> _pressed;

    public MediaKeys(Window window, Action<MediaButton> pressed, bool global)
    {
        _pressed = pressed;
        _hwnd = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(Hook);
        if (!global) return;

        Register(1, NativeMethods.VK_MEDIA_PLAY_PAUSE);
        Register(2, NativeMethods.VK_MEDIA_NEXT_TRACK);
        Register(3, NativeMethods.VK_MEDIA_PREV_TRACK);
        Register(4, NativeMethods.VK_MEDIA_STOP);
    }

    private void Register(int id, uint vk)
    {
        if (NativeMethods.RegisterHotKey(_hwnd, id, NativeMethods.MOD_NOREPEAT, vk)) _registered.Add(id);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            switch (wParam.ToInt32())
            {
                case 1: _pressed(MediaButton.PlayPause); handled = true; break;
                case 2: _pressed(MediaButton.Next); handled = true; break;
                case 3: _pressed(MediaButton.Previous); handled = true; break;
                case 4: _pressed(MediaButton.Stop); handled = true; break;
            }
        }
        else if (msg == NativeMethods.WM_APPCOMMAND)
        {
            // Media keys on some keyboards and headsets arrive this way when the window has focus.
            var cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
            switch (cmd)
            {
                case 14: _pressed(MediaButton.PlayPause); handled = true; break; // APPCOMMAND_MEDIA_PLAY_PAUSE
                case 46: _pressed(MediaButton.Play); handled = true; break; // APPCOMMAND_MEDIA_PLAY
                case 47: _pressed(MediaButton.Pause); handled = true; break; // APPCOMMAND_MEDIA_PAUSE
                case 11: _pressed(MediaButton.Next); handled = true; break;      // APPCOMMAND_MEDIA_NEXTTRACK
                case 12: _pressed(MediaButton.Previous); handled = true; break;  // APPCOMMAND_MEDIA_PREVIOUSTRACK
                case 13: _pressed(MediaButton.Stop); handled = true; break;      // APPCOMMAND_MEDIA_STOP
            }
            if (handled) return new IntPtr(1);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _registered) NativeMethods.UnregisterHotKey(_hwnd, id);
        _registered.Clear();
        _source?.RemoveHook(Hook);
    }
}
