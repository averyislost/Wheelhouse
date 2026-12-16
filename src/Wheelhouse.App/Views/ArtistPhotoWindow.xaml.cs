using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Wheelhouse.App.Views;

/// <summary>"Choose Artist Photo" for an artist (layout only; the logic is in ArtistPhotoViewModel). "Use This Photo" or a double-click
/// on a photo answers true.</summary>
public partial class ArtistPhotoWindow : Window
{
    public ArtistPhotoWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    /// <summary>A picture from a file is put first, which may be scrolled away.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } chosen } list) list.ScrollIntoView(chosen);
    }

    private void OnUse(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnPhotoDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DialogResult = true;   // the first click selected it
    }
}
