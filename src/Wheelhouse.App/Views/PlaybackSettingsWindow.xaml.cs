using System.Windows;

namespace Wheelhouse.App.Views;

/// <summary>Playback settings. Changes apply as you make them; Done (or Esc) just closes the window.</summary>
public partial class PlaybackSettingsWindow : Window
{
    public PlaybackSettingsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    private void OnDone(object sender, RoutedEventArgs e) => Close();
}
