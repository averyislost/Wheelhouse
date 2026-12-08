using System.Windows;

namespace Wheelhouse.App.Views;

public partial class GetInfoWindow : Window
{
    public GetInfoWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;
}
