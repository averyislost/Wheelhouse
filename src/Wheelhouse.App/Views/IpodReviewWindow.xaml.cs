using System.Windows;

namespace Wheelhouse.App.Views;

/// <summary>The iPod Review dialog. Layout only: <c>IpodReviewViewModel</c> holds all the logic.</summary>
public partial class IpodReviewWindow : Window
{
    public IpodReviewWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    private void OnDone(object sender, RoutedEventArgs e) => DialogResult = true;
}
