using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Controls;

/// <summary>
/// A seek bar bound to <see cref="MainViewModel.PositionSeconds"/> (Now Playing's and the mini player's): while the mouse
/// button is down on it the view model is told it is seeking, so the position ticks don't snap the bead back mid-drag.
/// </summary>
public static class SeekBar
{
    public static void Attach(Slider slider, MainViewModel vm)
    {
        // The slider handles clicks on its track itself (jump-to-point) and marks them handled, so listen to handled
        // events too; otherwise IsSeeking never turns on and the next position tick snaps it back.
        slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => vm.IsSeeking = true), handledEventsToo: true);
        slider.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => vm.IsSeeking = false), handledEventsToo: true);
    }
}
