using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// View ▸ Smooth Scrolling, for every ScrollViewer in the app: the mouse wheel glides (<see cref="WheelGlide"/>). While on,
/// lists scroll by pixels instead of whole rows: their styles take the <c>ListScrollUnit</c> resource, which this class sets.
/// Off, the wheel is left to WPF. Dragging the scroll bar, keys and jumps to a song are never animated.
/// </summary>
public static class SmoothScrolling
{
    private const string UnitKey = "ListScrollUnit";

    private static readonly ConditionalWeakTable<ScrollViewer, WheelGlide> Glides = [];
    private static readonly List<ScrollViewer> Moving = [];
    private static TimeSpan _lastFrame;
    private static bool _on;

    /// <summary>Once, before the first window.</summary>
    public static void Start(bool on)
    {
        // A class handler for ScrollViewer runs before the ScrollViewer's own wheel handling.
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnWheel));
        // Clicking, dragging the scroll bar or a key takes over from a glide.
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => StopAll()));
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, _) => StopAll()));
        _on = on;
        SetUnit();
    }

    public static void Set(bool on)
    {
        if (_on == on) return;
        StopAll();
        _on = on;
        // The lists count their position in rows or in pixels, so each one's is converted to stay at the same row.
        var places = new List<(ScrollViewer Viewer, double Offset)>();
        foreach (Window window in Application.Current.Windows) Collect(window, places);
        SetUnit();
        foreach (var (viewer, offset) in places) viewer.ScrollToVerticalOffset(offset);
    }

    private static void SetUnit() => Application.Current.Resources[UnitKey] = _on ? ScrollUnit.Pixel : ScrollUnit.Item;

    private static void Collect(DependencyObject node, List<(ScrollViewer, double)> places)
    {
        if (node is ScrollViewer { CanContentScroll: true, TemplatedParent: ItemsControl list } viewer && viewer.VerticalOffset > 0
            && FollowsSetting(list) && RowHeight(list) is > 0 and var height)
            places.Add((viewer, _on ? viewer.VerticalOffset * height : viewer.VerticalOffset / height));
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Collect(VisualTreeHelper.GetChild(node, i), places);
    }

    /// <summary>False for the lists that always scroll by pixels: their position doesn't change meaning.</summary>
    private static bool FollowsSetting(ItemsControl list) =>
        VirtualizingPanel.GetScrollUnit(list) == (_on ? ScrollUnit.Item : ScrollUnit.Pixel)
        && list.ReadLocalValue(VirtualizingPanel.ScrollUnitProperty) is not ScrollUnit;

    /// <summary>The height of a row that has a control now (0 = none).</summary>
    private static double RowHeight(DependencyObject node)
    {
        if (node is ListBoxItem or DataGridRow) return ((FrameworkElement)node).ActualHeight;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (RowHeight(VisualTreeHelper.GetChild(node, i)) is > 0 and var height) return height;
        return 0;
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_on || e.Handled || sender is not ScrollViewer viewer || viewer.ScrollableHeight <= 0) return;
        // Text boxes scroll themselves, and a list that still counts in rows can't glide.
        if (viewer.TemplatedParent is TextBoxBase) return;
        if (viewer is { CanContentScroll: true, TemplatedParent: ItemsControl list } && VirtualizingPanel.GetScrollUnit(list) == ScrollUnit.Item) return;

        e.Handled = true;
        var glide = Glides.GetOrCreateValue(viewer);
        glide.Turn(WheelGlide.StepFor(e.Delta, SystemParameters.WheelScrollLines, viewer.ViewportHeight), viewer.VerticalOffset, viewer.ScrollableHeight);
        if (!glide.IsMoving) return;
        if (!SystemParameters.ClientAreaAnimation)   // "Animation effects" off in Windows: go there at once
        {
            glide.Stop();
            viewer.ScrollToVerticalOffset(glide.Target);
            return;
        }
        if (Moving.Contains(viewer)) return;
        if (Moving.Count == 0)
        {
            _lastFrame = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnFrame;
        }
        Moving.Add(viewer);
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;   // WPF can raise this twice for one frame
        // The first frame moves too; after a hiccup, carry on gently instead of leaping.
        var elapsed = _lastFrame == TimeSpan.MinValue ? TimeSpan.FromMilliseconds(16) : now - _lastFrame;
        if (elapsed > TimeSpan.FromMilliseconds(50)) elapsed = TimeSpan.FromMilliseconds(50);
        _lastFrame = now;

        for (var i = Moving.Count - 1; i >= 0; i--)
        {
            var viewer = Moving[i];
            var glide = Glides.GetOrCreateValue(viewer);
            if (!viewer.IsVisible) glide.Stop();
            if (glide.Next(elapsed, viewer.VerticalOffset, viewer.ScrollableHeight, 1 / VisualTreeHelper.GetDpi(viewer).DpiScaleY) is { } offset) viewer.ScrollToVerticalOffset(offset);
            if (glide.IsMoving) KeepPace(viewer);
            else Moving.RemoveAt(i);
        }
        if (Moving.Count == 0) CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>
    /// A slow glide has frames in which the list stays on the same pixel. WPF stops following the screen's refresh after a frame
    /// that changes nothing (the next comes some 17 ms later: a visible hitch at 360 Hz), so each frame changes something: the
    /// scroll bar moves sideways by a thousandth of a pixel, or back.
    /// </summary>
    private static void KeepPace(ScrollViewer viewer)
    {
        if (viewer.Template?.FindName("PART_VerticalScrollBar", viewer) is not UIElement bar) return;
        if (bar.RenderTransform is not TranslateTransform { IsFrozen: false } nudge) bar.RenderTransform = nudge = new TranslateTransform();
        nudge.X = nudge.X == 0 ? 0.001 : 0;
    }

    private static void StopAll()
    {
        if (Moving.Count == 0) return;
        foreach (var viewer in Moving) Glides.GetOrCreateValue(viewer).Stop();
        Moving.Clear();
        CompositionTarget.Rendering -= OnFrame;
    }
}
