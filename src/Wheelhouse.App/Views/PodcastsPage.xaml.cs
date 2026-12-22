using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels.Podcasts;

namespace Wheelhouse.App.Views;

/// <summary>The Podcasts page: passes double-clicks, Enter and the right-click menu to <see cref="PodcastsViewModel"/>.</summary>
public partial class PodcastsPage : UserControl
{
    public PodcastsPage() => InitializeComponent();

    private PodcastsViewModel? Page => DataContext as PodcastsViewModel;

    private void OnEpisodeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Two quick clicks on the line's own button aren't a double-click on the line.
        if (e.ChangedButton != MouseButton.Left || IsOnButton(e.OriginalSource) || sender is not ListBoxItem { DataContext: PodcastEpisodeItem item }) return;
        Page?.Act(item);
        e.Handled = true;
    }

    private static bool IsOnButton(object source)
    {
        for (var at = source as System.Windows.DependencyObject; at is System.Windows.Media.Visual; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is Button) return true;
            if (at is ListBoxItem) return false;
        }
        return false;
    }

    /// <summary>Esc empties the search box, as in the library's.</summary>
    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Page is not { } page) return;
        page.EpisodeSearch = "";
        EpisodeList.Focus();
        e.Handled = true;
    }

    private void OnEpisodeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || EpisodeList.SelectedItems.Count != 1) return;
        Page?.Act((PodcastEpisodeItem)EpisodeList.SelectedItem);
        e.Handled = true;
    }

    private void OnEpisodeMenu(object sender, ContextMenuEventArgs e)
    {
        var chosen = EpisodeList.SelectedItems.Cast<PodcastEpisodeItem>().ToList();
        var entries = Page?.MenuFor(chosen) ?? [];
        if (entries.Count == 0)
        {
            e.Handled = true;
            return;
        }
        var menu = EpisodeList.ContextMenu!;
        menu.Items.Clear();
        foreach (var (text, run) in entries)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
    }
}
