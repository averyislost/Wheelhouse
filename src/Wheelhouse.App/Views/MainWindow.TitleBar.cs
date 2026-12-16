using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using Wheelhouse.App.Controls;
using Wheelhouse.App.Interop;

namespace Wheelhouse.App.Views;

/// <summary>
/// The top bar is the window's title bar too, like iTunes: the menus and the window buttons share the first line, and any
/// empty part of the bar drags the window (double-click maximizes, right-click opens the window menu). WindowChrome does
/// that part; here are the window buttons, the drag area's height and the maximized window's edges.
/// </summary>
public partial class MainWindow
{
    private CaptionButton[] _captionButtons = [];
    private bool _trackingCaptionLeave;

    private void SetUpTitleBar()
    {
        _captionButtons = [MinimizeButton, MaximizeButton, CloseButton];
        ToolbarBorder.SizeChanged += (_, _) => FitDragArea();
        StateChanged += (_, _) => FitTitleBarToState();
        DpiChanged += (_, _) => FitTitleBarToState();
        SourceInitialized += (_, _) =>
        {
            // After WindowChrome's own hook, so this one is asked first.
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(TitleBarHook);
            FitTitleBarToState();
        };
    }

    /// <summary>The whole bar drags the window. WindowChrome counts the caption from below the resize edge.</summary>
    private void FitDragArea()
    {
        var chrome = WindowChrome.GetWindowChrome(this);
        var height = Math.Max(0, ToolbarBorder.ActualHeight - chrome.ResizeBorderThickness.Top);
        if (Math.Abs(chrome.CaptionHeight - height) >= 0.5) chrome.CaptionHeight = height;
    }

    private void FitTitleBarToState()
    {
        var maximized = WindowState == WindowState.Maximized;
        // Windows lets a maximized window's frame stick out over the screen's edges; without a frame that would be our content.
        RootGrid.Margin = maximized ? NativeMethods.MaximizedOverhang(this) : default;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        var name = maximized ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, name);
        ShowCaptionState(null, down: false);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void ShowCaptionState(CaptionButton? over, bool down)
    {
        foreach (var b in _captionButtons)
        {
            b.IsOver = b == over;
            b.IsDown = b == over && down;
        }
    }

    private IntPtr TitleBarHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeMethods.WM_NCHITTEST:
                if (CaptionButtonAt(lParam) is { } hit)
                {
                    handled = true;
                    return new IntPtr(HitCode(hit));
                }
                break;

            case NativeMethods.WM_NCMOUSEMOVE:
                var over = ButtonFor(wParam);
                if (over is not null && !_trackingCaptionLeave)
                    _trackingCaptionLeave = NativeMethods.TrackNonClientLeave(hwnd);
                ShowCaptionState(over, down: over is { IsDown: true });
                break;

            case NativeMethods.WM_NCMOUSELEAVE:
                _trackingCaptionLeave = false;
                ShowCaptionState(null, down: false);
                break;

            // Windows would draw its own old-style buttons while one is held, so both halves of the click are handled here.
            case NativeMethods.WM_NCLBUTTONDOWN:
            case NativeMethods.WM_NCLBUTTONDBLCLK:
                if (ButtonFor(wParam) is { } pressed)
                {
                    ShowCaptionState(pressed, down: true);
                    handled = true;
                }
                break;

            case NativeMethods.WM_NCLBUTTONUP:
                if (ButtonFor(wParam) is { } released)
                {
                    var click = released.IsDown;
                    ShowCaptionState(released, down: false);
                    handled = true;
                    if (click) released.Press();
                }
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>The window button under a screen point; none on the window's outer edge, which resizes.</summary>
    private CaptionButton? CaptionButtonAt(IntPtr lParam)
    {
        if (PresentationSource.FromVisual(this) is null) return null;
        var screen = new Point((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF));
        if (WindowState == WindowState.Normal)
        {
            var p = PointFromScreen(screen);
            const double edge = 4;
            if (p.Y < edge || p.X >= ActualWidth - edge) return null;
        }
        foreach (var b in _captionButtons)
        {
            var p = b.PointFromScreen(screen);
            if (p.X >= 0 && p.Y >= 0 && p.X < b.ActualWidth && p.Y < b.ActualHeight) return b;
        }
        return null;
    }

    private int HitCode(CaptionButton b) =>
        b == MinimizeButton ? NativeMethods.HTMINBUTTON : b == MaximizeButton ? NativeMethods.HTMAXBUTTON : NativeMethods.HTCLOSE;

    private CaptionButton? ButtonFor(IntPtr hitCode) => _captionButtons.FirstOrDefault(b => HitCode(b) == hitCode.ToInt32());
}
