using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// Mouse and menu wiring shared by the iPod page's Playlists/Albums lists and the Formats window: finding the row a
/// click was on, right-click highlighting (Formats window), and the right-click menu "Format ▸" made from the view
/// model's <see cref="IpodFormatMenu"/>. All the deciding (which rows the menu is for) is in the view model.
/// </summary>
internal static class IpodFormatListInput
{
    /// <summary>The row of <paramref name="list"/> that <paramref name="source"/> is in (or is), else null.</summary>
    public static ListBoxItem? ItemAt(ListBox list, object? source) =>
        source is DependencyObject element ? list.ContainerFromElement(element) as ListBoxItem : null;

    /// <summary>True when <paramref name="source"/> is part of a scroll bar (its arrows, track or thumb).</summary>
    public static bool InScrollBar(object? source)
    {
        for (var node = source as DependencyObject; node is not null; node = Parent(node))
            if (node is ScrollBar) return true;
        return false;
    }

    private static DependencyObject? Parent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    /// <summary>A right-click on a row that isn't highlighted highlights only that row, so the menu acts on what was clicked.</summary>
    public static void HighlightOnRightClick(ListBox list, MouseButtonEventArgs e)
    {
        if (ItemAt(list, e.OriginalSource) is not { } item || item.IsSelected) return;
        list.UnselectAll();
        item.IsSelected = true;
        item.Focus();
    }

    /// <summary>
    /// Fills the list's right-click menu with "Format ▸" (each format, the current one ticked, then "Use the default
    /// format (X)") for its highlighted rows; shows nothing when they can't have a format. A right-click on the scroll
    /// bar is left alone (it has its own menu).
    /// </summary>
    public static void FillMenu(ListBox list, ContextMenuEventArgs e, Func<IpodFormatMenu?> menuFor)
    {
        var menu = list.ContextMenu!;
        // Cleared first, so a scroll bar without its own menu never shows Format items aimed at earlier rows.
        menu.Items.Clear();
        if (InScrollBar(e.OriginalSource)) return;
        if (menuFor() is not { } model)
        {
            e.Handled = true;
            return;
        }
        var format = new MenuItem { Header = model.Header };
        foreach (var choice in model.Choices)
            format.Items.Add(new MenuItem { Header = choice.Label, Command = choice.Command, IsChecked = choice.IsCurrent });
        format.Items.Add(new Separator());
        format.Items.Add(new MenuItem { Header = model.UseDefaultText, Command = model.UseDefaultCommand });
        menu.Items.Add(format);
    }
}
