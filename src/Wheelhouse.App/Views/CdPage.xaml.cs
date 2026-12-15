using System.Windows;
using System.Windows.Controls;

namespace Wheelhouse.App.Views;

/// <summary>An audio CD's page in the main content area. Layout only: <c>CdPageViewModel</c> holds all the logic.</summary>
public partial class CdPage : UserControl
{
    /// <summary>The room around a row's content inside the list's scroll area (the row border's padding).</summary>
    private const double RowPadding = 16;

    /// <summary>The person has clicked or typed on this page since it was shown.</summary>
    private bool _touched;

    public CdPage()
    {
        InitializeComponent();
        // A page (or another CD's page) always opens at the top.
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

    /// <summary>As on the iPod page: until the person clicks or types, a control taking focus by itself mustn't scroll
    /// the page away from its top.</summary>
    private void OnContentRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (!_touched) e.Handled = true;
    }

    /// <summary>Keeps the column headings as wide as the rows (the list's scroll bar comes and goes).</summary>
    private void OnSongsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // The boxes in the rows scroll too, and that event bubbles up here; only the list's own changes rows' width.
        if (e.OriginalSource is not ScrollViewer viewer || viewer.TemplatedParent is not ListBox || e.ViewportWidth <= RowPadding) return;
        SongHeadings.Width = e.ViewportWidth - RowPadding;
    }
}
