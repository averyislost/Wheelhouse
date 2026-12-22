using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The views under Music: Artists, Albums and Genres (pages of tiles) and Recently Added (a song list).</summary>
public sealed partial class MainViewModel
{
    // Recently Added opens in its own order. A column click sorts it until another page is chosen; Music's saved sort stays.
    private TrackSortColumn _recentSort = TrackSortColumn.None;
    private bool _recentAscending = true;

    public bool IsRecentSource => _selectedSource?.Kind == SourceKind.RecentlyAdded;

    /// <summary>The title above the song list: playlists and Recently Added.</summary>
    public bool ShowSourceTitle => IsPlaylistSource || IsRecentSource;

    /// <summary>Delete and "Remove from Library…" mean the library here (in a playlist Delete means the playlist).</summary>
    public bool DeleteMeansLibrary => _selectedSource is { Group: "Library" };

    /// <summary>The first-run screen, on every page but a device's.</summary>
    public bool ShowWelcome => IsLibraryEmpty && _selectedSource?.IsDevice != true && !IsPodcastsSource;

    private void OnSelectedSourceChangedForViews()
    {
        _recentSort = TrackSortColumn.None;
        _recentAscending = true;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortAscending));
        OnPropertyChanged(nameof(IsRecentSource));
        OnPropertyChanged(nameof(ShowSourceTitle));
        OnPropertyChanged(nameof(DeleteMeansLibrary));
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(CurrentTilePage));
        OnPropertyChanged(nameof(IsTilePage));
        OnPropertyChanged(nameof(IsPodcastsSource));
        OnPropertyChanged(nameof(ShowsSongs));
        // The song list and the pages share one selection, and the list's rows are let go while a page is in front.
        // Between the list and a device's page nothing changes: Music's selection is still there afterwards.
        if (CurrentTilePage is { } page)
        {
            Tracks = [];
            SelectedRows = page.SelectedSongs.ToList();
        }
        else if (_wasTilePage) SelectedRows = new List<object>();
        _wasTilePage = IsTilePage;
    }

    // ---------- The pages of tiles ----------

    public LibraryPageViewModel ArtistsPage { get; private set; } = null!;
    public LibraryPageViewModel AlbumsPage { get; private set; } = null!;
    public LibraryPageViewModel GenresPage { get; private set; } = null!;
    public LibraryPageViewModel AudiobooksPage { get; private set; } = null!;

    /// <summary>The library's files of the kind the page in front is about: an album's menu on Audiobooks means the book,
    /// everywhere else the music.</summary>
    private Func<IReadOnlyList<Track>> SongsOfThisPage()
    {
        var kind = CurrentTilePage is { } page ? LibraryPageData.KindOf(page.Kind) : MediaKind.Music;
        return () => LibraryQuery.OfKind(_library.Snapshot(), kind);
    }

    /// <summary>The page in front, or null.</summary>
    public LibraryPageViewModel? CurrentTilePage => _selectedSource?.Kind switch
    {
        SourceKind.Artists => ArtistsPage,
        SourceKind.Albums => AlbumsPage,
        SourceKind.Genres => GenresPage,
        SourceKind.Audiobooks => AudiobooksPage,
        _ => null,
    };

    public bool IsTilePage => CurrentTilePage is not null;
    private bool _wasTilePage;

    /// <summary>Library songs can be selected here: in the song list or in a page's open album.</summary>
    public bool ShowsSongs => ShowSongList || IsTilePage;

    /// <summary>A drag of an album's, artist's or genre's songs.</summary>
    public static SongDrag DragTile(LibraryTile tile) => new(SongDragOrigin.Album, tile.Songs().Select(s => s.Id).ToList());

    /// <summary>Called by the constructor.</summary>
    private void InitTilePages()
    {
        ChooseArtistPhotoCommand = new RelayCommand(p => { if (p is LibraryTile tile) PhotoChange = ChooseArtistPhoto(tile); });
        UseAlbumArtCommand = new RelayCommand(p =>
        {
            if (p is LibraryTile tile && _photos is { } photos) PhotoChange = ChangePhoto(tile.Key, () => photos.Remove(tile.Key));
        });
        PhotoCreditCommand = new RelayCommand(p =>
        {
            if (p is not LibraryTile tile || _photos?.CreditOf(tile.Key) is not { } credit) return;
            _ui.ShowPhotoCredit("Photo Credit", $"The photo of {tile.Title} is from Wikimedia Commons.\n\n"
                + $"Author: {(credit.Author.Length > 0 ? credit.Author : "not stated")}\nLicence: {(credit.License.Length > 0 ? credit.License : "see the file page")}", credit.Page);
        });

        ArtistsPage = Make(LibraryPageKind.Artists, "Artists");
        AlbumsPage = Make(LibraryPageKind.Albums, "Albums");
        GenresPage = Make(LibraryPageKind.Genres, "Genres");
        AudiobooksPage = Make(LibraryPageKind.Audiobooks, "Audiobooks");

        LibraryPageViewModel Make(LibraryPageKind kind, string title)
        {
            var page = new LibraryPageViewModel(kind, title, Row, PlayFrom);
            page.SelectionChanged += (_, _) => { if (ReferenceEquals(page, CurrentTilePage)) SelectedRows = page.SelectedSongs.ToList(); };
            page.StatusChanged += (_, _) => { if (ReferenceEquals(page, CurrentTilePage)) UpdateStatus(); };
            return page;
        }
    }

    private async Task RefreshTilePage(LibraryPageViewModel page, int version)
    {
        var search = _searchText;
        LibraryPageData data;
        try
        {
            data = await Task.Run(() =>
            {
                var made = LibraryPageData.Build(page.Kind, _library.Snapshot(), search);
                // The saved photos: a file check each, so not on the UI thread.
                foreach (var tile in made.Tiles)
                    if (tile.Kind == TileKind.Artist) tile.Photo = _photos?.PathOf(tile.Key);
                return made;
            });
        }
        catch (Exception ex)
        {
            Activity = "Something went wrong updating the page: " + ex.Message;
            return;
        }
        if (version != _refreshVersion) return;   // a newer refresh is on its way
        RaiseLibraryEmptyChanged();
        page.Show(data);
        if (_artistToOpen is { } artist)
        {
            _artistToOpen = null;
            if (page.Kind == LibraryPageKind.Artists) page.OpenAtTop(artist);
        }
        UpdateStatus();
    }

    // ---------- Artist photos ----------

    private IArtistPhotoSearch? _photoSearch;
    private ArtistPhotoStore? _photos;
    private Action<string, Exception>? _onPhotoError;

    public RelayCommand ChooseArtistPhotoCommand { get; private set; } = null!;
    public RelayCommand UseAlbumArtCommand { get; private set; } = null!;
    public RelayCommand PhotoCreditCommand { get; private set; } = null!;

    /// <summary>The last photo being saved or removed, for the tests.</summary>
    internal Task PhotoChange { get; private set; } = Task.CompletedTask;

    /// <summary>Hooks up the photos. Artists shows album art, except where a photo was chosen; nothing is looked up by itself.</summary>
    public void AttachArtistPhotos(IArtistPhotoSearch search, ArtistPhotoStore store, Action<string, Exception> onError) =>
        (_photoSearch, _photos, _onPhotoError) = (search, store, onError);

    /// <summary>A photo can be chosen for this tile (not for "Various Artists" and the like).</summary>
    public bool CanChoosePhoto(LibraryTile tile) => tile.Kind == TileKind.Artist && _photoSearch is not null && ArtistNames.IsOne(tile.Title);

    /// <summary>The tile shows a chosen photo.</summary>
    public bool HasChosenPhoto(LibraryTile tile) => tile.Kind == TileKind.Artist && tile.Photo is not null;

    /// <summary>… and it came from Wikimedia Commons, not from the person's own files.</summary>
    public bool HasPhotoCredit(LibraryTile tile) => HasChosenPhoto(tile) && _photos?.CreditOf(tile.Key) is { Page.Length: > 0 };

    private Task ChooseArtistPhoto(LibraryTile tile)
    {
        if (!CanChoosePhoto(tile) || _photos is not { } photos) return Task.CompletedTask;
        using var choice = new ArtistPhotoViewModel(_photoSearch!, _ui, new ArtistPhotoQuestion(tile.Title, tile.Groups.Select(g => g.Title).ToList()), _onPhotoError);
        _ = choice.SearchAsync();
        return _ui.ShowArtistPhotos(choice) && choice.Selected is { } chosen ? ChangePhoto(tile.Key, () => photos.Save(tile.Key, chosen)) : Task.CompletedTask;
    }

    /// <summary>Changes the files in the background, then the tile.</summary>
    private async Task ChangePhoto(string artistKey, Action change)
    {
        try
        {
            var path = await Task.Run(() => { change(); return _photos?.PathOf(artistKey); });
            if (ArtistsPage.Tiles.FirstOrDefault(a => a.Key == artistKey) is { } tile) tile.Photo = path;
        }
        catch (Exception e)   // a full disk, say
        {
            _onPhotoError?.Invoke("Changing an artist's photo failed", e);
            _ui.ShowError("Couldn't change the photo", e.Message);
        }
    }
}
