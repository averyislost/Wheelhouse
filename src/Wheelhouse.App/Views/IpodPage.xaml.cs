using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The iPod's page in the main content area. Layout plus the picker's mouse and keyboard wiring only:
/// <c>IpodPageViewModel</c> holds all the logic.
/// </summary>
public partial class IpodPage : UserControl
{
    /// <summary>The person has clicked or typed on this page since it was shown.</summary>
    private bool _touched;

    public IpodPage()
    {
        InitializeComponent();
        // A page (or another iPod's page) always opens at the top, with the header and picture in view.
        DataContextChanged += (_, _) => ShowTop();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) ShowTop();
        };
        PreviewMouseDown += (_, _) => _touched = true;
        PreviewKeyDown += (_, _) => _touched = true;
    }

    private void ShowTop()
    {
        _touched = false;
        PageScroll.ScrollToTop();
    }

    /// <summary>
    /// Until the person clicks or types here, a control taking focus by itself (WPF scrolls a focused control into
    /// view) mustn't scroll the page away from its top. After that, Tab and clicks scroll as usual.
    /// </summary>
    private void OnContentRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (!_touched) e.Handled = true;
    }

    // ---------- Picker rows: ticking ----------
    // The tick box in a row only shows the tick; the row itself takes the clicks. A click (plain or Ctrl) or Space
    // ticks or unticks the row; Shift+click (or Shift+Space) ticks a range. Nothing is highlighted. What a click does
    // is IpodPageViewModel.ClickRow; this only finds which row of which list was clicked.

    /// <summary>
    /// A left button press on a row: the list, the rows it showed, the row's place in them, Shift, and where on screen
    /// it started. The click happens when the button comes up without the mouse having moved (a press that scrolls a
    /// partly hidden row into view still counts; a drag over rows doesn't).
    /// </summary>
    private (ListBox List, object? Rows, int Index, bool Range, Point Start)? _press;

    private static bool ShiftDown => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    /// <summary>The place in <paramref name="list"/>'s rows of the row <paramref name="source"/> is in, or -1.</summary>
    private static int IndexAt(ListBox list, object? source) =>
        IpodFormatListInput.ItemAt(list, source) is { } item ? list.ItemContainerGenerator.IndexFromContainer(item) : -1;

    private void OnPickerMouseDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        var index = IndexAt(list, e.OriginalSource);
        _press = index < 0 ? null : (list, list.ItemsSource, index, ShiftDown, list.PointToScreen(e.GetPosition(list)));
    }

    private void OnPickerMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_press is not { } press) return;
        _press = null;
        var list = (ListBox)sender;
        // The page swaps whole lists, so the same rows object still means the place is right.
        if (!ReferenceEquals(list, press.List) || !ReferenceEquals(list.ItemsSource, press.Rows)) return;
        var moved = list.PointToScreen(e.GetPosition(list)) - press.Start;
        if (Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance) return;
        (DataContext as IpodPageViewModel)?.ClickRow(press.Rows as IReadOnlyList<IpodPickerRowViewModel>, press.Index, press.Range);
    }

    /// <summary>Space ticks or unticks the focused row; Shift+Space ticks a range like Shift+click.</summary>
    private void OnPickerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || (Keyboard.Modifiers & ~ModifierKeys.Shift) != ModifierKeys.None) return;
        var list = (ListBox)sender;
        var index = IndexAt(list, e.OriginalSource);
        if (index < 0) return;
        (DataContext as IpodPageViewModel)?.ClickRow(list.ItemsSource as IReadOnlyList<IpodPickerRowViewModel>, index, ShiftDown);
        e.Handled = true;
    }

    /// <summary>
    /// Right-click on Playlists or Albums: the Format menu for the row under the pointer (or the focused row, from the
    /// keyboard) — for every ticked row of the list when that row is ticked.
    /// </summary>
    private void OnPickerContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var list = (ListBox)sender;
        var row = IpodFormatListInput.ItemAt(list, e.OriginalSource)?.DataContext as IpodPickerRowViewModel;
        // FillMenu leaves the scroll bar alone; anywhere else without a row shows no menu.
        IpodFormatListInput.FillMenu(list, e,
            () => DataContext is IpodPageViewModel page && row is not null ? page.PickerFormatMenuFor(row) : null);
    }
}
