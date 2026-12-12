using System.Windows;
using System.Windows.Controls;

namespace Wheelhouse.App.Controls;

/// <summary>
/// "Songs being dragged would drop here": set by MainWindow on the sidebar playlist under the mouse while songs are
/// dragged; the sidebar row style shows it like a selected row.
/// </summary>
public static class DropTarget
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(DropTarget), new FrameworkPropertyMetadata(false));

    public static bool GetIsActive(DependencyObject d) => (bool)d.GetValue(IsActiveProperty);

    public static void SetIsActive(DependencyObject d, bool value) => d.SetValue(IsActiveProperty, value);
}

/// <summary>Which song-list column a DataGrid column is (a <see cref="Presentation.Services.SongColumns"/> id).</summary>
public static class ColumnId
{
    public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached(
        "Id", typeof(string), typeof(ColumnId), new PropertyMetadata(null));

    public static string? GetId(DataGridColumn d) => (string?)d.GetValue(IdProperty);

    public static void SetId(DataGridColumn d, string? value) => d.SetValue(IdProperty, value);
}
