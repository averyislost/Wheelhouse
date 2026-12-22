using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Wheelhouse.App.Controls;
using Wheelhouse.App.Interop;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The mini player (View ▸ Mini Player, Ctrl+Shift+M), shown instead of the main window; <see cref="MainWindow"/> shows and
/// hides it. View wiring only: where it opens, its keys and the switch are <see cref="MiniPlayerLayout"/>,
/// <see cref="MiniPlayerKeys"/> and the view model's.
/// </summary>
public partial class MiniPlayerWindow : Window
{
    private const int WM_EXITSIZEMOVE = 0x0232;

    private readonly MainViewModel _vm;
    private bool _exiting;

    public MiniPlayerWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        SeekBar.Attach(SeekSlider, vm);
        PlaceOnScreen();
        PreviewKeyDown += OnKey;
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(MoveHook);
            NativeMethods.SetRoundCorners(this);
        };
        // The DPI is known for sure once it is on a screen: all of it on the screen its middle is on.
        Loaded += (_, _) => PlaceOnScreen();
    }

    /// <summary>The saved spot, fully on a screen; else near the top-right of the main screen.</summary>
    public void PlaceOnScreen()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = SystemParameters.WorkArea;
        var main = new ScreenArea(work.Left, work.Top, work.Width, work.Height);
        var (left, top) = MiniPlayerLayout.Place(_vm.Settings.MiniPlayerLeft, _vm.Settings.MiniPlayerTop,
            NativeMethods.WorkAreas(dpi.DpiScaleX, dpi.DpiScaleY), main);
        if (Math.Abs(Left - left) >= 1 || double.IsNaN(Left)) Left = left;
        if (Math.Abs(Top - top) >= 1 || double.IsNaN(Top)) Top = top;
    }

    /// <summary>A move (dragging the window) has ended: remember where it is now.</summary>
    private IntPtr MoveHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_EXITSIZEMOVE) SavePosition();
        return IntPtr.Zero;
    }

    public void SavePosition()
    {
        if (WindowState == WindowState.Normal) _vm.SaveMiniPlayerPosition(Left, Top);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var which = key switch
        {
            Key.Escape => MiniPlayerKey.Escape, Key.M => MiniPlayerKey.M, Key.Space => MiniPlayerKey.Space,
            Key.Left => MiniPlayerKey.Left, Key.Right => MiniPlayerKey.Right, Key.F11 => MiniPlayerKey.F11, _ => MiniPlayerKey.Other,
        };
        var held = Keyboard.Modifiers;
        var modifiers = (held.HasFlag(ModifierKeys.Control) ? MiniPlayerModifiers.Control : 0)
                        | (held.HasFlag(ModifierKeys.Shift) ? MiniPlayerModifiers.Shift : 0)
                        | (held.HasFlag(ModifierKeys.Alt) ? MiniPlayerModifiers.Alt : 0)
                        | (held.HasFlag(ModifierKeys.Windows) ? MiniPlayerModifiers.Windows : 0);
        var action = MiniPlayerKeys.ActionFor(which, modifiers, e.IsRepeat, _vm.HasNowPlaying, onSlider: FocusIsOnSlider());
        switch (action)
        {
            case MiniPlayerAction.None: return;
            case MiniPlayerAction.FullWindow: _vm.ShowFullWindowCommand.Execute(null); break;
            case MiniPlayerAction.PortholeFullScreen: _vm.IsPortholeFullScreen = true; break;
            case MiniPlayerAction.PlayPause: _vm.PlayPause(); break;
            case MiniPlayerAction.Back: _vm.SkipSeconds(-MiniPlayerKeys.JumpSeconds); break;
            case MiniPlayerAction.Forward: _vm.SkipSeconds(MiniPlayerKeys.JumpSeconds); break;
        }
        e.Handled = true;
    }

    /// <summary>The keyboard focus is on a slider (the volume or the seek bar), or inside one.</summary>
    private static bool FocusIsOnSlider()
    {
        for (var d = Keyboard.FocusedElement as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Slider) return true;
        return false;
    }

    private Point? _displayPress;

    /// <summary>The display: a double-click anywhere but the seek bar opens the full window; pressing and dragging moves the
    /// strip, as everywhere else on it. The move starts only once the mouse has moved (OnDisplayMouseMove): starting it at
    /// the press would swallow the second click of a double-click.</summary>
    private void OnDisplayMouseDown(object sender, MouseButtonEventArgs e)
    {
        _displayPress = null;
        if (IsInSlider(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2)
        {
            _vm.ShowFullWindowCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.ClickCount == 1)
        {
            _displayPress = e.GetPosition(this);
        }
    }

    private void OnDisplayMouseMove(object sender, MouseEventArgs e)
    {
        if (_displayPress is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _displayPress = null; return; }
        var moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _displayPress = null;
        DragMove();
    }

    private static bool IsInSlider(DependencyObject? d)
    {
        for (; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is System.Windows.Controls.Slider) return true;
        return false;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    /// <summary>Wheelhouse is quitting: close for real (see <see cref="OnClosing"/>).</summary>
    public void CloseForExit()
    {
        SavePosition();
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_exiting) return;
        // Closed from the taskbar (or Alt+F4; there is no close button): quit Wheelhouse as the main window does, staying
        // in the mini player for next time. The main window's own checks (a sync running…) bring it back if they ask.
        SavePosition();
        e.Cancel = true;
        Dispatcher.BeginInvoke(() => Application.Current?.MainWindow?.Close());
    }
}
