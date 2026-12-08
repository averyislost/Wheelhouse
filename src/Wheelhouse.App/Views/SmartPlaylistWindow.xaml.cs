using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>Create or edit a smart playlist. The view model holds all the logic.</summary>
public partial class SmartPlaylistWindow : Window
{
    public SmartPlaylistWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;

    // ---------- Autocomplete keys: Up/Down choose, Enter/Tab accept, Esc closes the list ----------

    private void OnValueKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not SmartRuleRowViewModel row) return;
        switch (e.Key)
        {
            case Key.Down:
                row.MoveSuggestion(1);
                e.Handled = row.Suggestions.Count > 0;
                break;
            case Key.Up:
                row.MoveSuggestion(-1);
                e.Handled = row.Suggestions.Count > 0;
                break;
            case Key.Enter or Key.Tab when row.ShowSuggestions:
                Accept(box, row, null);
                e.Handled = e.Key == Key.Enter; // Tab still moves on to the next box
                break;
            case Key.Escape when row.ShowSuggestions:
                row.ShowSuggestions = false;
                e.Handled = true; // don't close the window
                break;
        }
    }

    private void OnValueLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: SmartRuleRowViewModel row }) row.ShowSuggestions = false;
    }

    private void OnSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || list.DataContext is not SmartRuleRowViewModel row) return;
        if ((e.OriginalSource as DependencyObject) is { } hit && ItemsControl.ContainerFromElement(list, hit) is ListBoxItem { Content: string value })
        {
            var box = FindValueBox(list);
            Accept(box, row, value);
            e.Handled = true;
        }
    }

    private static void Accept(TextBox? box, SmartRuleRowViewModel row, string? value)
    {
        row.AcceptSuggestion(value);
        if (box is null) return;
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    /// <summary>The value box of the row a suggestion list belongs to (the popup's placement target).</summary>
    private static TextBox? FindValueBox(DependencyObject start)
    {
        DependencyObject? d = start;
        while (d is not null and not System.Windows.Controls.Primitives.Popup)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        return (d as System.Windows.Controls.Primitives.Popup)?.PlacementTarget as TextBox;
    }
}
