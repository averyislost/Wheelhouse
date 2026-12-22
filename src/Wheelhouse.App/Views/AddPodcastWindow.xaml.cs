using System.Windows;

namespace Wheelhouse.App.Views;

/// <summary>"Add Podcast" (layout only; the logic is in AddPodcastViewModel).</summary>
public partial class AddPodcastWindow : Window
{
    public AddPodcastWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }
}
