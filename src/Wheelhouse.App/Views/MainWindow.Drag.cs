using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.App.Controls;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// Drag and drop of songs (UI polish, Dec 2026): from the song list, Cover Flow and the column browser onto sidebar
/// playlists and Up Next, within a regular playlist to reorder it, and out to File Explorer as a copy of the files. The
/// rules and the work are the view model's (<see cref="MainViewModel"/>.Drag, <see cref="DropRules"/>); this only
/// starts drags after the system's drag distance, finds what is under the mouse and draws the drop marks.
/// </summary>
public partial class MainWindow
{
    /// <summary>The DataObject format a <see cref="SongDrag"/> travels under (inside Wheelhouse only).</summary>
    private const string SongDragFormat = "Wheelhouse.SongDrag";

    private static bool PastDragDistance(Point start, Point now) =>
        Math.Abs(now.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance
        || Math.Abs(now.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private static SongDrag? SongDragOf(DragEventArgs e) =>
        e.Data.GetDataPresent(SongDragFormat) ? e.Data.GetData(SongDragFormat) as SongDrag : null;

    /// <summary>
    /// Runs the drag. Only Copy is ever offered: File Explorer copies the files (never moves them), and drops inside
    /// Wheelhouse decide for themselves what happens.
    /// </summary>
    private void RunSongDrag(DependencyObject source, SongDrag drag)
    {
        var data = new DataObject();
        data.SetData(SongDragFormat, drag);
        if (_vm.FilesForDrag(drag) is { } files)
        {
            var list = new StringCollection();
            list.AddRange(files);
            data.SetFileDropList(list);
            // Tell the shell plainly that this is a copy (some shell targets read this rather than the allowed effects).
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));
        }
        try
        {
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Services.Log.Error("Drag songs", ex);
        }
        finally
        {
            ClearDropMarks();
        }
    }

    private void ClearDropMarks()
    {
        SetPlaylistDropTarget(null);
        SongDropLine.Visibility = Visibility.Collapsed;
        UpNextDropLine.Visibility = Visibility.Collapsed;
    }

    // ---------- From the song list ----------

    private Point _songPressPoint;
    private bool _songPressArmed;
    /// <summary>A plain press on a row of a multi-row selection: the others stay selected (so they can be dragged)
    /// until the button comes up without a drag, then only this row is selected, as a normal click does.</summary>
    private DataGridCell? _songPendingSingleSelect;
    /// <summary>The song row the held-back press was on; a recycled cell shows another one.</summary>
    private object? _songPendingRow;

    private void OnSongGridDragPress(object sender, MouseButtonEventArgs e)
    {
        _songPressArmed = false;
        _songPendingSingleSelect = null;
        if (e.ClickCount > 1 || _selectionBeforeStarPress is not null) return;   // double-click, or a press on the stars
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<StarRating>(source) is not null || FindAncestor<DataGridRow>(source) is not { } row) return;
        _songPressPoint = e.GetPosition(SongGrid);
        _songPressArmed = true;
        if (row.IsSelected && Keyboard.Modifiers == ModifierKeys.None && SongGrid.SelectedItems.Count > 1
            && FindAncestor<DataGridCell>(source) is { } cell)
        {
            e.Handled = true;   // keep the selection for the drag; the click happens on release (OnSongGridMouseUp)
            _songPendingSingleSelect = cell;
            _songPendingRow = cell.DataContext;
            cell.Focus();
        }
    }

    private void OnSongGridMouseMove(object sender, MouseEventArgs e)
    {
        if (!_songPressArmed) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _songPressArmed = false;
            return;
        }
        if (!PastDragDistance(_songPressPoint, e.GetPosition(SongGrid))) return;
        _songPressArmed = false;
        _songPendingSingleSelect = null;
        if (_vm.DragSelection() is not { } drag) return;
        // The grid began a drag-select with the press; end it so the selection stays as it is.
        if (Mouse.Captured is DependencyObject captured && (ReferenceEquals(captured, SongGrid) || FindAncestor<DataGrid>(captured) == SongGrid))
            Mouse.Capture(null);
        RunSongDrag(SongGrid, drag);
    }

    private void OnSongGridMouseUp(object sender, MouseButtonEventArgs e)
    {
        _songPressArmed = false;
        if (_songPendingSingleSelect is not { } cell) return;
        _songPendingSingleSelect = null;
        var row = _songPendingRow;
        _songPendingRow = null;
        if (!ReferenceEquals(cell.DataContext, row)) return;   // the cell was recycled for another song meanwhile
        ClickCellNow(cell);
    }

    /// <summary>
    /// The plain click that was held back at the press: the cell gets the press it missed, so the grid selects that row
    /// itself, exactly as a click does (only that row, its Shift+click anchor and the current cell). The press starts
    /// the grid's drag-select, which is ended at once since the button is already up.
    /// </summary>
    private void ClickCellNow(DataGridCell cell)
    {
        if (!cell.IsLoaded || FindAncestor<DataGrid>(cell) != SongGrid) return;   // scrolled away and reused meanwhile
        cell.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = MouseLeftButtonDownEvent,
            Source = cell,
        });
        if (Mouse.Captured is DependencyObject captured && (ReferenceEquals(captured, SongGrid) || FindAncestor<DataGrid>(captured) == SongGrid))
            Mouse.Capture(null);
    }

    // ---------- From Cover Flow and the column browser ----------

    private Point _otherPressPoint;
    private object? _otherPressItem;

    private void OnCoverFlowPress(object sender, MouseButtonEventArgs e)
    {
        _otherPressItem = e.ClickCount == 1 ? CoverFlow.CoverAt(e.OriginalSource) : null;
        _otherPressPoint = e.GetPosition(CoverFlow);
    }

    private void OnCoverFlowMouseMove(object sender, MouseEventArgs e)
    {
        if (_otherPressItem is not AlbumViewModel album || e.LeftButton != MouseButtonState.Pressed)
        {
            _otherPressItem = null;
            return;
        }
        if (!PastDragDistance(_otherPressPoint, e.GetPosition(CoverFlow))) return;
        _otherPressItem = null;
        RunSongDrag(CoverFlow, MainViewModel.DragAlbum(album));
    }

    private void OnBrowserPress(object sender, MouseButtonEventArgs e)
    {
        _otherPressItem = null;
        if (sender is not ListBox list || e.ClickCount > 1) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not BrowserItem { Value: not null } item) return;
        _otherPressItem = new BrowserTarget(ReferenceEquals(list, GenreList) ? BrowserColumn.Genre : ReferenceEquals(list, ArtistList) ? BrowserColumn.Artist : BrowserColumn.Album, item);
        _otherPressPoint = e.GetPosition(list);
    }

    private void OnBrowserMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ListBox list || _otherPressItem is not BrowserTarget target || e.LeftButton != MouseButtonState.Pressed)
        {
            _otherPressItem = null;
            return;
        }
        if (!PastDragDistance(_otherPressPoint, e.GetPosition(list))) return;
        _otherPressItem = null;
        if (MainViewModel.DragBrowserItem(target) is not { } drag) return;
        if (Mouse.Captured is DependencyObject captured && (ReferenceEquals(captured, list) || FindAncestor<ListBox>(captured) == list))
            Mouse.Capture(null);   // the list follows the mouse while pressed; stop it picking other rows
        RunSongDrag(list, drag);
    }

    // ---------- Onto sidebar playlists ----------

    private ListBoxItem? _playlistDropTarget;

    private void SetPlaylistDropTarget(ListBoxItem? item)
    {
        if (ReferenceEquals(_playlistDropTarget, item)) return;
        if (_playlistDropTarget is not null) DropTarget.SetIsActive(_playlistDropTarget, false);
        _playlistDropTarget = item;
        if (item is not null) DropTarget.SetIsActive(item, true);
    }

    private (ListBoxItem? Item, SourceItem? Source) PlaylistUnder(DragEventArgs e)
    {
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        return (item, item?.DataContext as SourceItem);
    }

    private void OnPlaylistDragOver(object sender, DragEventArgs e)
    {
        if (SongDragOf(e) is not { } drag) return;   // files from Explorer: the window adds them to the library
        var (item, source) = PlaylistUnder(e);
        var ok = MainViewModel.DropActionFor(drag, source) == DropAction.AddToPlaylist;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        SetPlaylistDropTarget(ok ? item : null);
        e.Handled = true;
    }

    private void OnPlaylistDragLeave(object sender, DragEventArgs e) => SetPlaylistDropTarget(null);

    private async void OnPlaylistDrop(object sender, DragEventArgs e)
    {
        if (SongDragOf(e) is not { } drag) return;
        e.Handled = true;
        SetPlaylistDropTarget(null);
        if (PlaylistUnder(e).Source is not { } target) return;
        try { await _vm.DropOnSourceAsync(drag, target); }
        catch (Exception ex) { Services.Log.Error("Drop on playlist", ex); }
    }

    // ---------- Onto Up Next (and reordering it) ----------

    /// <summary>Where a drop on Up Next would land (an index into Up Next), and places the line there.</summary>
    private int UpNextInsertIndex(DragEventArgs e)
    {
        var count = _vm.UpNext.Count;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        var rowIndex = item is null ? -1 : UpNextList.ItemContainerGenerator.IndexFromContainer(item);   // a row, not a queue place
        int? over = rowIndex >= 0 ? rowIndex : null;
        var lower = item is not null && e.GetPosition(item).Y > item.ActualHeight / 2;
        var index = DropRules.InsertIndex(over, lower, count);

        // The line goes at the top of the row it lands before, or under the last row.
        double? y = null;
        if (index < count && UpNextList.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem before)
            y = before.TranslatePoint(new Point(0, 0), UpNextDropLine.Parent as UIElement ?? UpNextList).Y;
        else if (count > 0 && UpNextList.ItemContainerGenerator.ContainerFromIndex(count - 1) is ListBoxItem last)
            y = last.TranslatePoint(new Point(0, last.ActualHeight), UpNextDropLine.Parent as UIElement ?? UpNextList).Y;
        else if (count == 0)
            y = 4;
        PlaceLine(UpNextDropLine, y, UpNextList);
        AutoScroll(UpNextList, e);
        return index;
    }

    private void OnUpNextDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(QueueItemViewModel)))
        {
            e.Effects = DragDropEffects.Move;
            UpNextInsertIndex(e);
            e.Handled = true;
        }
        else if (SongDragOf(e) is not null)
        {
            e.Effects = DragDropEffects.Copy;
            UpNextInsertIndex(e);
            e.Handled = true;
        }
    }

    private void OnUpNextDragLeave(object sender, DragEventArgs e) => UpNextDropLine.Visibility = Visibility.Collapsed;

    private async void OnUpNextDrop(object sender, DragEventArgs e)
    {
        UpNextDropLine.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(typeof(QueueItemViewModel)) is QueueItemViewModel dragged)
        {
            e.Handled = true;
            var from = _vm.UpNext.IndexOf(dragged);
            var index = UpNextInsertIndex(e);
            UpNextDropLine.Visibility = Visibility.Collapsed;
            if (from >= 0) _vm.MoveUpNextRow(from, index);
            return;
        }
        if (SongDragOf(e) is not { } drag) return;   // files from Explorer: the window adds them to the library
        e.Handled = true;
        var at = UpNextInsertIndex(e);
        UpNextDropLine.Visibility = Visibility.Collapsed;
        try { await _vm.DropOnUpNextAsync(drag, at); }
        catch (Exception ex) { Services.Log.Error("Drop on Up Next", ex); }
    }

    // ---------- Reordering a regular playlist in the song list ----------

    /// <summary>Where a drop in the song list would land (an index into the list), with the line placed there; null when
    /// these songs can't be dropped here (not the playlist they came from, or the list is sorted or searched).</summary>
    private int? SongListInsertIndex(DragEventArgs e, SongDrag drag)
    {
        if (_vm.DropActionOnList(drag) != DropAction.ReorderPlaylist)
        {
            SongDropLine.Visibility = Visibility.Collapsed;
            return null;
        }
        var count = SongGrid.Items.Count;
        var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        int? over = row?.GetIndex();
        var lower = row is not null && e.GetPosition(row).Y > row.ActualHeight / 2;
        var index = DropRules.InsertIndex(over, lower, count);

        double? y = null;
        var canvas = SongDropLine.Parent as UIElement ?? SongGrid;
        if (row is not null)
            y = row.TranslatePoint(new Point(0, lower ? row.ActualHeight : 0), canvas).Y;
        else if (count > 0 && SongGrid.ItemContainerGenerator.ContainerFromIndex(count - 1) is DataGridRow last && last.IsVisible)
            y = last.TranslatePoint(new Point(0, last.ActualHeight), canvas).Y;
        PlaceLine(SongDropLine, y, SongGrid);
        AutoScroll(SongGrid, e);
        return index;
    }

    private void OnSongGridDragOver(object sender, DragEventArgs e)
    {
        if (SongDragOf(e) is not { } drag) return;   // files from Explorer: the window adds them to the library
        e.Effects = SongListInsertIndex(e, drag) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnSongGridDragLeave(object sender, DragEventArgs e) => SongDropLine.Visibility = Visibility.Collapsed;

    private void OnSongGridDrop(object sender, DragEventArgs e)
    {
        if (SongDragOf(e) is not { } drag) return;
        e.Handled = true;
        var index = SongListInsertIndex(e, drag);
        SongDropLine.Visibility = Visibility.Collapsed;
        if (index is { } at) _vm.DropInList(drag, at);
    }

    // ---------- Helpers ----------

    private static void PlaceLine(FrameworkElement line, double? y, FrameworkElement list)
    {
        if (y is not { } top)
        {
            line.Visibility = Visibility.Collapsed;
            return;
        }
        line.Width = Math.Max(0, list.ActualWidth - 8);
        Canvas.SetLeft(line, 4);
        Canvas.SetTop(line, Math.Max(0, top - 1));
        line.Visibility = Visibility.Visible;
    }

    /// <summary>Near the top or bottom edge of a list while dragging: scroll it a little (Windows doesn't by itself).</summary>
    /// <summary>The lists' own scroll viewers, found once (DragOver comes many times a second).</summary>
    private readonly Dictionary<FrameworkElement, ScrollViewer> _dragScrollers = new();

    private void AutoScroll(FrameworkElement list, DragEventArgs e)
    {
        if (!_dragScrollers.TryGetValue(list, out var scroller))
        {
            if (FindDescendant<ScrollViewer>(list) is not { } found) return;
            _dragScrollers[list] = scroller = found;
        }
        var y = e.GetPosition(scroller).Y;
        const double edge = 24;
        if (y < edge) scroller.LineUp();
        else if (y > scroller.ActualHeight - edge) scroller.LineDown();
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }
}
