using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Wheelhouse.App.Controls;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Views;

/// <summary>
/// The song list's columns (UI polish, Dec 2026): right-click the header to show or hide them; order, widths and
/// choices are remembered in settings.json (one layout for every list). The fixed list of columns and the rules are
/// <see cref="SongColumns"/>; this applies a layout to the grid and reads it back.
/// </summary>
public partial class MainWindow
{
    private IEnumerable<(DataGridColumn Column, string Id)> IdColumns() =>
        SongGrid.Columns.Select(c => (c, ColumnId.GetId(c))).Where(x => x.Item2 is not null).Select(x => (x.c, x.Item2!));

    private DataGridColumn? ColumnFor(string id) => IdColumns().FirstOrDefault(x => x.Id == id).Column;

    private void SetUpColumns()
    {
        foreach (var (column, id) in IdColumns())
        {
            if (SongColumns.Info(id) is not { } info) continue;
            // The rule's minimum and usual width, so XAML can't drift from them. Every column is pixels: resizing one
            // pushes the columns to its right over (the grid scrolls sideways when they don't fit).
            column.MinWidth = info.MinWidth;
            column.Width = new DataGridLength(info.DefaultWidth, DataGridLengthUnitType.Pixel);
            column.CanUserResize = true;
        }
        ApplyColumnLayout(_vm.Settings.SongListColumns ?? SongColumns.Defaults());
        // Sorted by a column that is hidden: back to the list's own order.
        if (SongColumns.SortIsHidden(_vm.Settings.SongListColumns, _vm.SortColumn)) _vm.ClearSortIfBy(_vm.SortColumn);
    }

    /// <summary>Shows, hides, orders and sizes the columns as <paramref name="layout"/> says (after the now-playing mark).</summary>
    private void ApplyColumnLayout(List<SongColumnSetting> layout)
    {
        layout = SongColumns.Normalize(layout);
        var place = 1;   // 0 is the now-playing mark
        foreach (var setting in layout)
        {
            if (ColumnFor(setting.Id) is not { } column) continue;
            column.Visibility = setting.Visible ? Visibility.Visible : Visibility.Collapsed;
            column.Width = new DataGridLength(SongColumns.WidthOf(setting), DataGridLengthUnitType.Pixel);
            if (place < SongGrid.Columns.Count) column.DisplayIndex = place;
            place++;
        }
        if (SongGrid.Columns.Count > 0) SongGrid.Columns[0].DisplayIndex = 0;
    }

    /// <summary>The layout as the grid shows it now (order, shown, widths), for settings.json.</summary>
    private List<SongColumnSetting> CaptureColumnLayout() => SongColumns.Capture(IdColumns().Select(x =>
    {
        var width = x.Column.Width;
        var value = width.IsAbsolute ? width.Value : x.Column.ActualWidth;
        return (x.Id, x.Column.DisplayIndex, x.Column.Visibility == Visibility.Visible, value);
    }));

    private void SaveColumnLayout() => _vm.Settings.SongListColumns = CaptureColumnLayout();

    /// <summary>The now-playing mark stays the first column whatever is dragged in front of it.</summary>
    private void OnSongColumnReordered(object? sender, DataGridColumnEventArgs e)
    {
        if (SongGrid.Columns.Count > 0 && SongGrid.Columns[0].DisplayIndex != 0) SongGrid.Columns[0].DisplayIndex = 0;
        SaveColumnLayout();
    }

    /// <summary>Right-click on the column headers: tick the columns to show (Name always shows).</summary>
    private void FillColumnMenu(ContextMenu menu)
    {
        var layout = CaptureColumnLayout();
        foreach (var info in SongColumns.All)
        {
            var shown = layout.FirstOrDefault(c => c.Id == info.Id)?.Visible ?? info.ShownByDefault;
            var item = new MenuItem { Header = info.Name, IsChecked = shown, IsEnabled = info.CanHide, StaysOpenOnClick = true };
            var id = info.Id;
            item.Click += (_, _) =>
            {
                var now = CaptureColumnLayout();
                var show = !(now.FirstOrDefault(c => c.Id == id)?.Visible ?? false);
                if (!SongColumns.SetVisible(now, id, show)) return;
                if (ColumnFor(id) is { } column)
                {
                    column.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    // Hiding the column the list is sorted by: back to the list's own order.
                    if (!show && Enum.TryParse<TrackSortColumn>(column.SortMemberPath, out var sorted)) _vm.ClearSortIfBy(sorted);
                }
                item.IsChecked = show;
                SaveColumnLayout();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset Columns" };
        reset.Click += (_, _) =>
        {
            ApplyColumnLayout(SongColumns.Defaults());
            _vm.Settings.SongListColumns = null;
            foreach (var (column, _) in IdColumns())
                if (column.Visibility != Visibility.Visible && Enum.TryParse<TrackSortColumn>(column.SortMemberPath, out var sorted))
                    _vm.ClearSortIfBy(sorted);
        };
        menu.Items.Add(reset);
    }

    private static bool IsOnColumnHeaders(object? originalSource) =>
        FindAncestor<DataGridColumnHeader>(originalSource as DependencyObject) is not null
        || FindAncestor<DataGridColumnHeadersPresenter>(originalSource as DependencyObject) is not null;
}
