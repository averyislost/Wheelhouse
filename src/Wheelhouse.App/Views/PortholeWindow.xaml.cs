using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Wheelhouse.App.Controls;
using Wheelhouse.App.Interop;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The big porthole over the whole screen (F11), taskbar included. <see cref="MainWindow"/> opens a new one each time and closes it when
/// <see cref="MainViewModel.IsPortholeFullScreen"/> ends; closed in any other way (Alt+F4) it ends full screen too. The controls and the
/// pointer hide when the mouse rests, and the screen stays awake while a song plays.
/// </summary>
public partial class PortholeWindow : Window
{
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(3);

    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _rest = new() { Interval = Rest };
    private Point? _mouse;
    private bool _shown = true;

    public PortholeWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        SeekBar.Attach(SeekSlider, vm);
        // Only once it has its place: it then fills the screen it is on.
        SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
        SizeChanged += (_, _) => PlaceControls();
        Loaded += (_, _) =>
        {
            Root.Focus();
            _rest.Start();
        };
        _rest.Tick += (_, _) => HideControls();
        PreviewMouseMove += OnMouse;
        PreviewMouseDown += (_, _) => ShowControls();
        PreviewKeyDown += OnKey;
        _vm.PropertyChanged += OnViewModelChanged;
        SystemEvents.DisplaySettingsChanged += OnScreensChanged;
        NativeMethods.KeepScreenOn(_vm.IsPlaying);
        Closed += (_, _) =>
        {
            _rest.Stop();
            _vm.PropertyChanged -= OnViewModelChanged;
            SystemEvents.DisplaySettingsChanged -= OnScreensChanged;
            NativeMethods.KeepScreenOn(false);
            if (Mouse.LeftButton == MouseButtonState.Pressed) _vm.IsSeeking = false;   // closed in the middle of a drag
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsPlaying)) NativeMethods.KeepScreenOn(_vm.IsPlaying);
    }

    /// <summary>A screen came, went or changed: back to the window, which Windows keeps in sight.</summary>
    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => _vm.IsPortholeFullScreen = false);

    private void PlaceControls()
    {
        if (PortholeSceneLayout.Fit(ActualWidth, ActualHeight) is not { } fit) return;
        Controls.Margin = new Thickness(0, 0, fit.Width - fit.SongX - fit.SongWidth, fit.Height - fit.SongBottom);
        View.KeepFree = Controls.Width + 24;
    }

    // ---------- The controls ----------

    private void OnMouse(object sender, MouseEventArgs e)
    {
        // WPF also reports a "move" when something under a resting mouse changes.
        var at = e.GetPosition(this);
        if (_mouse is { } last && (at - last).Length < 1) return;
        var first = _mouse is null;
        _mouse = at;
        if (!first) ShowControls();
    }

    private void ShowControls()
    {
        _rest.Stop();
        _rest.Start();
        if (_shown) return;
        _shown = true;
        Cursor = null;
        Controls.IsHitTestVisible = true;
        Fade(1, 0.15);
    }

    private void HideControls()
    {
        if (!_shown) return;
        var byKeyboard = Controls.IsKeyboardFocusWithin && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        if (Controls.IsMouseOver || byKeyboard || ContextMenu is { IsOpen: true }) return;   // looks again in 3 seconds
        _rest.Stop();
        _shown = false;
        if (Controls.IsKeyboardFocusWithin) Root.Focus();
        Cursor = Cursors.None;
        Controls.IsHitTestVisible = false;
        Fade(0, 0.5);
    }

    private void Fade(double to, double seconds) => Controls.BeginAnimation(OpacityProperty,
        new DoubleAnimation(to, TimeSpan.FromSeconds(SystemParameters.ClientAreaAnimation ? seconds : 0)));

    // ---------- Keys, as in the main window ----------

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is MenuItem) return;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        var plain = Keyboard.Modifiers == ModifierKeys.None;
        switch (e.Key)
        {
            case Key.Escape or Key.F11 when plain:
                if (!e.IsRepeat) _vm.IsPortholeFullScreen = false;
                break;
            case Key.Space when plain: _vm.PlayPause(); break;
            case Key.Left or Key.Right when plain && _vm.HasNowPlaying:
                if (!e.IsRepeat) _vm.SkipSeconds(e.Key == Key.Right ? MiniPlayerKeys.JumpSeconds : -MiniPlayerKeys.JumpSeconds);
                break;
            case Key.Right when ctrl: _vm.Next(); break;
            case Key.Left when ctrl: _vm.Previous(); break;
            case Key.Up when ctrl: _vm.Volume += MainWindow.VolumeStep; break;
            case Key.Down when ctrl: _vm.Volume -= MainWindow.VolumeStep; break;
            case Key.Tab: ShowControls(); return;   // and on to the next button
            default: return;
        }
        e.Handled = true;
    }
}
