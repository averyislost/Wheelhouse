using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Wheelhouse.App.Controls;

/// <summary>
/// Attached behaviour for a scrolling list inside a scrolling page: once the list is scrolled to its top or bottom,
/// the mouse wheel scrolls the page instead of doing nothing. Use <c>c:ScrollChaining.PassWheelAtEnd="True"</c>.
/// </summary>
public static class ScrollChaining
{
    public static readonly DependencyProperty PassWheelAtEndProperty = DependencyProperty.RegisterAttached(
        "PassWheelAtEnd", typeof(bool), typeof(ScrollChaining), new PropertyMetadata(false, OnChanged));

    public static bool GetPassWheelAtEnd(DependencyObject d) => (bool)d.GetValue(PassWheelAtEndProperty);
    public static void SetPassWheelAtEnd(DependencyObject d, bool value) => d.SetValue(PassWheelAtEndProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (e.NewValue is true) element.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject element || FindScrollViewer(element) is not { } viewer) return;
        var atTop = viewer.VerticalOffset <= 0;
        var atBottom = viewer.VerticalOffset >= viewer.ScrollableHeight;
        if (!(e.Delta > 0 ? atTop : atBottom)) return;
        // Hand the wheel to whatever contains the list (the page's ScrollViewer picks it up as it bubbles).
        if (VisualTreeHelper.GetParent(element) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
