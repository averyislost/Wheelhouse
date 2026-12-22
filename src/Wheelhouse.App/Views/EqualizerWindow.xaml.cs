using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.App.Interop;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The Equalizer window (Edit ▸ Equalizer…, Ctrl+Alt+E). Not modal; <see cref="Services.WpfUiServices.ShowEqualizer"/>
/// keeps one. View wiring only: the rules (the drop-down's lines, where it opens, saving) are the view model's.
/// </summary>
public partial class EqualizerWindow : Window
{
    // About the window's size, for the first look at the saved spot before it has its real size (checked again on Loaded).
    private const double RoughWidth = 640, RoughHeight = 380;

    private readonly EqualizerViewModel _vm;
    private bool _filling;
    private bool _placedBySavedSpot;

    public EqualizerWindow(EqualizerViewModel vm, Window? owner)
    {
        _vm = vm;
        DataContext = vm;
        // F11 is the porthole in full screen from here too.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.F11 || e.IsRepeat || Application.Current?.MainWindow?.DataContext is not Presentation.ViewModels.MainViewModel main) return;
            main.IsPortholeFullScreen = true;
            e.Handled = true;
        };
        Owner = owner;
        InitializeComponent();
        if (vm.StartPosition(Screens(owner), RoughWidth, RoughHeight) is { } spot)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = spot.Left;
            Top = spot.Top;
            _placedBySavedSpot = true;
        }
        FillPresets();
        vm.PropertyChanged += OnViewModelPropertyChanged;
        SourceInitialized += (_, _) => NativeMethods.SetDarkTitleBar(this, App.IsDark);
        Loaded += (_, _) => KeepOnScreen();
        Closed += OnClosed;
    }

    /// <summary>The screens' work areas in this app's units (the DPI of the given window, else this one's).</summary>
    private IReadOnlyList<ScreenArea> Screens(Visual? measuredBy)
    {
        var dpi = VisualTreeHelper.GetDpi(measuredBy ?? this);
        return NativeMethods.WorkAreas(dpi.DpiScaleX, dpi.DpiScaleY);
    }

    /// <summary>Now that the real size is known: all of the window on the screen its middle is on.</summary>
    private void KeepOnScreen()
    {
        if (!_placedBySavedSpot) return;
        if (_vm.StartPosition(Screens(this), ActualWidth, ActualHeight) is not { } spot) return;
        if (Math.Abs(Left - spot.Left) >= 1) Left = spot.Left;
        if (Math.Abs(Top - spot.Top) >= 1) Top = spot.Top;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EqualizerViewModel.PresetChoices) or nameof(EqualizerViewModel.SelectedPreset)) FillPresets();
    }

    /// <summary>The drop-down shows the view model's lines with its preset selected (greyed "Custom" included).</summary>
    private void FillPresets()
    {
        _filling = true;
        try
        {
            var choices = _vm.PresetChoices;
            if (PresetBox.ItemsSource is not IReadOnlyList<EqualizerPresetChoice> shown || !shown.SequenceEqual(choices))
                PresetBox.ItemsSource = choices;
            PresetBox.SelectedValue = _vm.SelectedPreset;
        }
        finally { _filling = false; }
    }

    private void OnPresetChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        // A line that can't be chosen (reached by the arrow keys while the list is closed) passes on to the next preset that way.
        if (_vm.ChoiceMovingTo(_vm.SelectedLine(), PresetBox.SelectedIndex) is { } name && name != _vm.SelectedPreset)
            _vm.SelectedPreset = name;
        if (!Equals(PresetBox.SelectedValue, _vm.SelectedPreset))
            FillPresets();   // nothing to choose that way: back to the preset in use
    }

    /// <summary>Double-click a slider: 0 dB (a drag the second press began is ended, so it can't move it again).</summary>
    private void OnSliderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider { DataContext: EqualizerBandViewModel band } slider) return;
        if (slider.Template.FindName("Thumb", slider) is Thumb { IsDragging: true } thumb) thumb.CancelDrag();
        band.Reset();
        e.Handled = true;
    }

    private void OnDone(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        _vm.WindowClosed(bounds.Left, bounds.Top);
    }
}
