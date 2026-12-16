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
            if (target is LibraryTile { Kind: not TileKind.Genre } tile) RunSongDrag(TilePage, MainViewModel.DragTile(tile));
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
            case LibraryTile { Kind: TileKind.Genre } genre:
                foreach (var (text, command) in new[] { ("Play", _vm.PlayTileCommand), ("Play Next", _vm.PlayTileNextCommand), ("Add to Up Next", _vm.AddTileToUpNextCommand) })
                {
                    var item = Item(text, command);
                    item.CommandParameter = genre;
                    menu.Items.Add(item);
                }
                break;
            case LibraryTile tile:
                AddAlbumItems(menu, _vm.PlayTileCommand, tile);
                if (!_vm.CanChoosePhoto(tile) && !_vm.HasChosenPhoto(tile)) break;
                menu.Items.Add(new Separator());
                if (_vm.CanChoosePhoto(tile)) Add("Choose Artist Photo…", _vm.ChooseArtistPhotoCommand);
                if (_vm.HasChosenPhoto(tile)) Add("Use Album Art", _vm.UseAlbumArtCommand);
                if (_vm.HasPhotoCredit(tile)) Add("Photo Credit…", _vm.PhotoCreditCommand);
                void Add(string text, System.Windows.Input.ICommand command)
                {
                    var item = Item(text, command);
                    item.CommandParameter = tile;
                    menu.Items.Add(item);
                }
                break;
        }
    }
}
