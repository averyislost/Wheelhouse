using System.Windows;

namespace Wheelhouse.App.Views;

/// <summary>The Music Folders window (layout only; the logic is in MusicFoldersViewModel). Close (or Esc) closes it.</summary>
public partial class MusicFoldersWindow : Window
{
    public MusicFoldersWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
