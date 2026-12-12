using System.Windows;

namespace Wheelhouse.App.Controls;

/// <summary>
/// "This row is selected in the list that has the keyboard focus" (strong blue, white text). The row and list item
/// styles in Controls.xaml set it when <c>IsSelected</c> and <c>Selector.IsSelectionActive</c> are both true; it is
/// inherited, so text, icons and stars inside the row can switch to their "on blue" colours with a simple trigger.
/// </summary>
public static class SelectionState
{
    public static readonly DependencyProperty IsHighlightedProperty = DependencyProperty.RegisterAttached(
        "IsHighlighted", typeof(bool), typeof(SelectionState),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsHighlighted(DependencyObject d) => (bool)d.GetValue(IsHighlightedProperty);

    public static void SetIsHighlighted(DependencyObject d, bool value) => d.SetValue(IsHighlightedProperty, value);
}
