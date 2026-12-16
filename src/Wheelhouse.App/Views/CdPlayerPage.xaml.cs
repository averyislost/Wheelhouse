using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>The page that plays an audio CD. Layout only: <see cref="CdPlayerViewModel"/> holds the logic and
/// <see cref="CdPanelLayout"/> works out the sizes.</summary>
public partial class CdPlayerPage : UserControl
{
    public CdPlayerPage()
    {
        InitializeComponent();
        DataContextChanged += OnCdChanged;
    }

    private CdPlayerViewModel? Cd => DataContext as CdPlayerViewModel;

    private void OnCdChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is CdPlayerViewModel old)
        {
            old.FocusRequested -= OnFocusRequested;
            old.SelectedSongs = [];
        }
        if (e.NewValue is CdPlayerViewModel cd) cd.FocusRequested += OnFocusRequested;
        PanelScroll.ScrollToTop();
    }

    // ---------- Sizes ----------

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var fit = CdPanelLayout.Fit(e.NewSize.Width, e.NewSize.Height);
        PanelColumn.Width = new GridLength(fit.PanelWidth);
        PanelContent.Margin = new Thickness(fit.Margin, fit.Margin, 0, fit.Margin);
        PanelContent.Width = Cover.Width = Cover.Height = fit.CoverSize;

        // Narrow: Import CD… and Eject under each other.
        Grid.SetColumnSpan(ImportButton, fit.NarrowButtons ? 3 : 1);
        Grid.SetRow(EjectButton, fit.NarrowButtons ? 3 : 2);
        Grid.SetColumn(EjectButton, fit.NarrowButtons ? 0 : 2);
        Grid.SetColumnSpan(EjectButton, fit.NarrowButtons ? 3 : 1);
        EjectButton.Margin = new Thickness(0, fit.NarrowButtons ? CdPanelLayout.ButtonGap : 0, 0, 0);
        PlayIcon.Visibility = ShuffleIcon.Visibility = fit.NarrowButtons ? Visibility.Collapsed : Visibility.Visible;

        SetWidth(NameColumn, fit.NameWidth);
        SetWidth(ArtistColumn, fit.ArtistWidth);
        SetWidth(GenreColumn, fit.GenreWidth);
        SetWidth(YearColumn, fit.YearWidth);
    }

    private static void SetWidth(DataGridColumn column, double width)
    {
        column.Visibility = width > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (width > 0) column.Width = new DataGridLength(width);
    }

    // ---------- Songs ----------

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Cd is { } cd) cd.SelectedSongs = SongList.SelectedItems.OfType<CdPlayerSongViewModel>().ToList();
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || RowAt(e.OriginalSource) is not { DataContext: CdPlayerSongViewModel song }) return;
        Cd?.PlaySong(song);
        e.Handled = true;
    }

    private void OnSongListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (Cd is { } cd && cd.PlaySelectedCommand.CanExecute(null)) cd.PlaySelectedCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>The menu is for songs: not on the headings or the empty part of the list (the menu key has no place).</summary>
    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (SongList.SelectedItems.Count == 0 || (e.CursorLeft >= 0 && RowAt(e.OriginalSource) is null)) e.Handled = true;
    }

    private void OnFocusRequested(object? sender, CdPlayerSongViewModel song)
    {
        SongList.SelectedItem = song;
        SongList.ScrollIntoView(song);
    }

    private static DataGridRow? RowAt(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is DataGridRow row) return row;
        return null;
    }
}
