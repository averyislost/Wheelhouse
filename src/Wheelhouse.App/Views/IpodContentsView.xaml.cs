using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>The iPod page's On This iPod tab: layout, mouse and keyboard wiring only (the logic is in IpodContentsViewModel).</summary>
public partial class IpodContentsView : UserControl
{
    public IpodContentsView() => InitializeComponent();

    /// <summary>A click anywhere on a playlist ticks it (its tick box handles its own clicks).</summary>
    private void OnPlaylistClick(object sender, MouseButtonEventArgs e)
    {
        if (IpodFormatListInput.ItemAt(PlaylistLines, e.OriginalSource)?.DataContext is IpodContentsPlaylistViewModel row) row.IsTicked = !row.IsTicked;
    }

    private void OnPlaylistKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None
            || IpodFormatListInput.ItemAt(PlaylistLines, e.OriginalSource)?.DataContext is not IpodContentsPlaylistViewModel row) return;
        row.IsTicked = !row.IsTicked;
        e.Handled = true;
    }

    /// <summary>A click opens or closes an artist or album, and ticks a song.</summary>
    private void OnSongClick(object sender, MouseButtonEventArgs e)
    {
        if (IpodFormatListInput.ItemAt(SongLines, e.OriginalSource)?.DataContext is not IpodOverviewRowViewModel row) return;
        if (row.HasChildren) row.IsExpanded = !row.IsExpanded;
        else row.IsTicked = null;
    }

    /// <summary>Right opens, Left closes, Space ticks or unticks the focused line.</summary>
    private void OnSongKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None
            || IpodFormatListInput.ItemAt(SongLines, e.OriginalSource)?.DataContext is not IpodOverviewRowViewModel row) return;
        switch (e.Key)
        {
            case Key.Right: row.IsExpanded = true; break;
            case Key.Left: row.IsExpanded = false; break;
            case Key.Space: row.IsTicked = null; break;
            default: return;
        }
        e.Handled = true;
    }
}
