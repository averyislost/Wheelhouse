using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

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
/// Makes the keyboard's media keys (play/pause, next, previous, stop) work even when Wheelhouse isn't the
/// active window. If another app already owns them, the keys still work while Wheelhouse has focus.
/// </summary>
internal sealed class MediaKeys : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private readonly List<int> _registered = new();
    private readonly Action _playPause, _next, _previous, _stop;

    public MediaKeys(Window window, Action playPause, Action next, Action previous, Action stop)
    {
        _playPause = playPause;
        _next = next;
        _previous = previous;
        _stop = stop;
        _hwnd = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(Hook);

        Register(1, NativeMethods.VK_MEDIA_PLAY_PAUSE);
        Register(2, NativeMethods.VK_MEDIA_NEXT_TRACK);
        Register(3, NativeMethods.VK_MEDIA_PREV_TRACK);
        Register(4, NativeMethods.VK_MEDIA_STOP);
    }

    public bool IsGlobal => _registered.Count > 0;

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
                case 1: _playPause(); handled = true; break;
                case 2: _next(); handled = true; break;
                case 3: _previous(); handled = true; break;
                case 4: _stop(); handled = true; break;
            }
        }
        else if (msg == NativeMethods.WM_APPCOMMAND)
        {
            // Media keys on some keyboards and headsets arrive this way when the window has focus.
            var cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
            switch (cmd)
            {
                case 14: _playPause(); handled = true; break; // APPCOMMAND_MEDIA_PLAY_PAUSE
                case 46: _playPause(); handled = true; break; // APPCOMMAND_MEDIA_PLAY
                case 47: _playPause(); handled = true; break; // APPCOMMAND_MEDIA_PAUSE
                case 11: _next(); handled = true; break;      // APPCOMMAND_MEDIA_NEXTTRACK
                case 12: _previous(); handled = true; break;  // APPCOMMAND_MEDIA_PREVIOUSTRACK
                case 13: _stop(); handled = true; break;      // APPCOMMAND_MEDIA_STOP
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
