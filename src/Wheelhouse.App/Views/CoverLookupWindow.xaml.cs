using System.Windows;
using System.Windows.Input;

namespace Wheelhouse.App.Views;

/// <summary>"Look Up Cover" for a CD (layout only; the logic is in CoverLookupViewModel). "Use This Cover" or a double-click
/// on a cover answers true.</summary>
public partial class CoverLookupWindow : Window
{
    public CoverLookupWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    private void OnUse(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCoverDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DialogResult = true;   // the first click selected it
    }
}
