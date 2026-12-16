using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.App.Controls;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.App.Views;

/// <summary>The pages of tiles: their right-click menus, drags and stars.</summary>
public partial class MainWindow
{
    /// <summary>Called by the constructor.</summary>
    private void SetUpTilePage()
    {
        TilePage.AddHandler(StarRating.StarClickedEvent, new EventHandler<StarClickedEventArgs>(OnStarClicked));
        TilePage.KeyDown += (_, e) =>   // as Delete in Music: it asks first
        {
            if (e.Key != Key.Delete || !_vm.RemoveFromLibraryCommand.CanExecute(null)) return;
            _vm.RemoveFromLibraryCommand.Execute(null);
            e.Handled = true;
        };
        TilePage.MenuOpening += (_, e) => FillTilePageMenu(e.Menu, e.Target);
        TilePage.DragStarting += (_, target) =>
        {
            if (target is LibraryTile tile) RunSongDrag(TilePage, MainViewModel.DragTile(tile));
            else if (target is SongRow && _vm.DragSelection() is { } drag) RunSongDrag(TilePage, drag);
        };
    }

    private void FillTilePageMenu(ContextMenu menu, object target)
    {
        switch (target)
        {
            case SongRow:
                FillSongMenu(menu);
                break;
            case LibraryTile tile:
                FillGroupMenu(menu, tile);
                break;
        }
    }
}
