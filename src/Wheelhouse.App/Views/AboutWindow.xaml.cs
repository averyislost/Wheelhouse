using System.Windows;

namespace Wheelhouse.App.Views;

/// <summary>Help ▸ About Wheelhouse: the logo, the version and where the library is kept.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        VersionText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        FolderText.Text = App.DataFolder;
    }
}
