using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels.Library;

public enum RowSlideKind { None, Open, Close }

public enum PageMove { Left, Right, Up, Down }

/// <summary>New rows for the view. On <see cref="RowSlideKind.Open"/> the slide's rows are in <paramref name="Rows"/>; on
/// <see cref="RowSlideKind.Close"/> they are in the rows shown until now.</summary>
/// <param name="Anchor">The tile that must not move on screen; null = keep the scroll position as it is.</param>
/// <param name="ScrollTo">Go to this position instead (a genre opened or left).</param>
public sealed record RowsUpdate(IReadOnlyList<PageRow> Rows, LibraryTile? Anchor, RowSlideKind Slide = RowSlideKind.None,
    int SlideFirst = -1, int SlideCount = 0, double? ScrollTo = null);

/// <summary>One page of tiles: what is open, selected and under the keyboard cursor, and the rows that show it. UI thread only.</summary>
public sealed class LibraryPageViewModel : ObservableObject
{
    private readonly Func<Track, TrackRowViewModel> _row;
    private readonly Action<IReadOnlyList<Track>, int, string> _play;
    private readonly HashSet<long> _selected = [];
    private IReadOnlyList<LibraryTile> _all = [];
    private LibraryTile? _genre, _open, _openAlbum, _cursorTile;
    private SongRow? _cursorSong;
    private string _status = "";
    private long _selectFrom;
    private int _column;
    private double _width = 1000, _genresOffset;

    /// <param name="play">Plays a list from a place in it, under a name.</param>
    public LibraryPageViewModel(LibraryPageKind kind, string title, Func<Track, TrackRowViewModel> row, Action<IReadOnlyList<Track>, int, string> play)
    {
        Kind = kind;
        PageTitle = title;
        _row = row;
        _play = play;
        BackCommand = new RelayCommand(() => Back());
    }

    public LibraryPageKind Kind { get; }
    public string PageTitle { get; }
    public RelayCommand BackCommand { get; }

    /// <summary>The tiles shown: the page's, or the open genre's albums.</summary>
    public IReadOnlyList<LibraryTile> Tiles => _genre?.AlbumTiles ?? _all;
    public IReadOnlyList<PageRow> Rows { get; private set; } = [];
    public LibraryTile? Open => _open;
    /// <summary>The tile the keyboard is on, if any.</summary>
    public LibraryTile? CursorTile => _cursorTile;
    /// <summary>The selected songs' rows, in the album's order.</summary>
    public IReadOnlyList<SongRow> SelectedSongRows => Rows.OfType<SongRow>().Where(r => r.IsSelected).ToList();
    /// <summary>The album whose songs are listed, if any.</summary>
    public LibraryTile? OpenAlbum => _open?.Album is not null ? _open : _openAlbum;
    /// <summary>The genre whose albums replace the page; null = the genres themselves.</summary>
    public LibraryTile? Genre => _genre;
    public string Title => _genre?.Title ?? PageTitle;
    public bool IsInGenre => _genre is not null;
    public bool IsEmpty => Tiles.Count == 0;
    public string EmptyText => Kind == LibraryPageKind.Audiobooks
        ? "No audiobooks to show.\n\nFiles ending in .m4b and files with the genre Audiobook appear here by themselves. For others, choose Audiobook as the media kind in Get Info."
        : "No matches";
    /// <summary>Where the page is scrolled to; the view keeps it up to date.</summary>
    public double ScrollOffset { get; set; }

    public string StatusText => _genre is { } g ? $"{g.Title}: {LibraryPageData.Counts(g.Groups.Count, g.Groups.Sum(a => a.TrackCount))}" : _status;

    public event EventHandler<RowsUpdate>? RowsChanged;
    public event EventHandler? SelectionChanged;
    /// <summary>The status line changed without a refresh (a genre opened or left).</summary>
    public event EventHandler? StatusChanged;
    /// <summary>Scroll this row into view.</summary>
    public event EventHandler<int>? ShowRowRequested;

    // ---------- New tiles, new width ----------

    /// <summary>Shows new tiles; what was open stays open if it is still there.</summary>
    public void Show(LibraryPageData data)
    {
        LibraryTile? Again(LibraryTile? old, IReadOnlyList<LibraryTile> among) => old is null ? null : among.FirstOrDefault(n => n.Key == old.Key);
        _all = data.Tiles;
        _status = data.Status;
        var hadGenre = _genre is not null;
        _genre = Again(_genre, _all);
        var lostGenre = hadGenre && _genre is null;
        _open = lostGenre ? null : Again(_open, Tiles);
        _openAlbum = _open is { Album: null } artist ? Again(_openAlbum, artist.AlbumTiles) : null;
        if (_open is not null) _open.IsOpen = true;
        if (_openAlbum is not null) _openAlbum.IsOpen = true;
        _cursorTile = lostGenre ? null : Again(_cursorTile, Tiles) ?? Again(_cursorTile, _open is { Album: null } ? _open.AlbumTiles : []);
        if (_cursorTile is not null) _cursorTile.IsCursor = true;
        Rebuild(_open, RowSlideKind.None, null, lostGenre ? _genresOffset : null);
        RaisePage();
    }

    public void SetWidth(double width)
    {
        if (width <= 0 || Math.Abs(width - _width) < 0.5) return;
        _width = width;
        Rebuild(_open ?? _cursorTile, RowSlideKind.None, null);
    }

    private void RaisePage()
    {
        OnPropertyChanged(nameof(Tiles));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsInGenre));
        OnPropertyChanged(nameof(IsEmpty));
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- Opening ----------

    public void Toggle(LibraryTile tile)
    {
        SetCursor(tile);
        if (tile.Kind == TileKind.Genre)
        {
            _genresOffset = ScrollOffset;
            ChangeGenre(tile, 0);
            return;
        }
        var inside = _open is { Album: null } artist && artist.AlbumTiles.Contains(tile);
        var old = inside ? _openAlbum : _open;
        if (old is not null) old.IsOpen = false;
        if (!inside && _openAlbum is not null) (_openAlbum.IsOpen, _openAlbum) = (false, null);
        var closing = ReferenceEquals(old, tile);
        var now = closing ? null : tile;
        if (inside) _openAlbum = now;
        else _open = now;
        if (now is not null) now.IsOpen = true;
        ClearSelection();
        Rebuild(tile, closing ? RowSlideKind.Close : RowSlideKind.Open, tile);
    }

    /// <summary>Opens a tile and scrolls it to the top of the page. Nothing when there is no such tile.</summary>
    public void OpenAtTop(string key)
    {
        if (Tiles.FirstOrDefault(t => t.Key == key) is not { } tile) return;
        if (!ReferenceEquals(_open, tile)) Toggle(tile);
        else SetCursor(tile);
        var top = Rows.Take(TileRows.RowOf(Rows, tile)).Sum(r => r.Height);
        RowsChanged?.Invoke(this, new RowsUpdate(Rows, null, ScrollTo: top));
    }

    /// <summary>From a genre's albums to the genres, at the same spot. False when there is nothing to go back to.</summary>
    public bool Back()
    {
        if (_genre is not { } left) return false;
        ChangeGenre(null, _genresOffset);
        SetCursor(left);
        return true;
    }

    private void ChangeGenre(LibraryTile? genre, double scrollTo)
    {
        if (_open is not null) (_open.IsOpen, _open) = (false, null);
        if (_openAlbum is not null) (_openAlbum.IsOpen, _openAlbum) = (false, null);
        _genre = genre;
        SetCursor(null);
        ClearSelection();
        Rebuild(null, RowSlideKind.None, null, scrollTo);
        RaisePage();
    }

    /// <summary>Esc: closes the innermost panel, else leaves the genre. False when there was nothing to do.</summary>
    public bool Escape()
    {
        if ((_openAlbum ?? _open) is not { } tile) return Back();
        Toggle(tile);
        return true;
    }

    private void Rebuild(LibraryTile? anchor, RowSlideKind slide, LibraryTile? panel, double? scrollTo = null)
    {
        var before = Rows;
        Rows = TileRows.Build(Tiles, _width, _open, _openAlbum, _row);
        var listed = new HashSet<long>();
        _cursorSong = _cursorSong is { } was ? Rows.OfType<SongRow>().FirstOrDefault(r => r.Key == was.Key) : null;
        foreach (var song in Rows.OfType<SongRow>())
        {
            listed.Add(song.Song.Id);
            song.IsSelected = _selected.Contains(song.Song.Id);
        }
        _selected.IntersectWith(listed);
        var (first, count) = panel is null ? (-1, 0) : TileRows.PanelOf(slide == RowSlideKind.Close ? before : Rows, panel);
        if (count == 0) slide = RowSlideKind.None;
        OnPropertyChanged(nameof(Rows));
        RowsChanged?.Invoke(this, new RowsUpdate(Rows, anchor, slide, first, count, scrollTo));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- Songs ----------

    /// <summary>The selected songs' rows, in the album's order.</summary>
    public IReadOnlyList<TrackRowViewModel> SelectedSongs => Rows.OfType<SongRow>().Where(r => r.IsSelected).Select(r => r.Song).ToList();

    public void ClickSong(SongRow row, bool ctrl, bool shift)
    {
        var songs = Rows.OfType<SongRow>().ToList();
        var from = songs.FindIndex(r => r.Song.Id == _selectFrom);
        var to = songs.IndexOf(row);
        if (to < 0) return;
        if (shift && from >= 0)
        {
            _selected.Clear();
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) _selected.Add(songs[i].Song.Id);
        }
        else
        {
            if (!ctrl) _selected.Clear();
            if (!_selected.Add(row.Song.Id)) _selected.Remove(row.Song.Id);
            _selectFrom = row.Song.Id;
        }
        SetCursor(null);
        _cursorSong = row;
        ShowSelection();
    }

    /// <summary>A right-click or the start of a drag: a song outside the selection becomes the selection.</summary>
    public void SelectForMenu(SongRow row)
    {
        if (!row.IsSelected) ClickSong(row, ctrl: false, shift: false);
    }

    public void SelectAll()
    {
        foreach (var row in Rows.OfType<SongRow>()) _selected.Add(row.Song.Id);
        ShowSelection();
    }

    private void ClearSelection()
    {
        _cursorSong = null;
        if (_selected.Count == 0) return;
        _selected.Clear();
        ShowSelection();
    }

    private void ShowSelection()
    {
        foreach (var row in Rows.OfType<SongRow>()) row.IsSelected = _selected.Contains(row.Song.Id);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PlaySong(SongRow row) => _play(row.Album.Album!.Group.Tracks, row.Index, row.Album.Title);

    public void PlayTile(LibraryTile tile) => _play(tile.Songs(), 0, tile.Title);

    /// <summary>Play with nothing playing: the selected song, else what is open, else the page's first tile.</summary>
    public void PlayWhatIsHere()
    {
        if (Rows.OfType<SongRow>().FirstOrDefault(r => r.IsSelected) is { } song) PlaySong(song);
        else if ((OpenAlbum ?? _open ?? _genre ?? Tiles.FirstOrDefault()) is { } tile) PlayTile(tile);
    }

    // ---------- Keys ----------

    private void SetCursor(LibraryTile? tile)
    {
        if (_cursorTile is not null) _cursorTile.IsCursor = false;
        _cursorTile = tile;
        if (tile is not null) tile.IsCursor = true;
    }

    /// <summary>Up and Down go to the next line of tiles or songs, whatever it is; Left and Right along the tiles.</summary>
    public void Move(PageMove move)
    {
        var row = _cursorSong is not null ? IndexOf(_cursorSong) : _cursorTile is not null ? TileRows.RowOf(Rows, _cursorTile) : -1;
        if (row < 0)
        {
            if (Rows.FirstOrDefault() is TileRow top) GoTo(0, top.Tiles[0]);
            return;
        }
        if (move is PageMove.Left or PageMove.Right)
        {
            if (Rows[row] is not TileRow line) return;
            var all = line.Level == 0 ? Tiles : _open!.AlbumTiles;
            var next = line.First + line.Tiles.ToList().IndexOf(_cursorTile!) + (move == PageMove.Left ? -1 : 1);
            if (next >= 0 && next < all.Count) GoTo(TileRows.RowOf(Rows, all[next]), all[next]);
            return;
        }
        if (Rows[row] is TileRow here) _column = here.Tiles.ToList().IndexOf(_cursorTile!);
        var step = move == PageMove.Up ? -1 : 1;
        for (var i = row + step; i >= 0 && i < Rows.Count; i += step)
        {
            if (Rows[i] is SongRow song)
            {
                ClickSong(song, ctrl: false, shift: false);
                ShowRowRequested?.Invoke(this, i);
                return;
            }
            if (Rows[i] is TileRow tiles)
            {
                GoTo(i, tiles.Tiles[Math.Min(_column, tiles.Tiles.Count - 1)], keepColumn: true);
                return;
            }
        }
    }

    private int IndexOf(PageRow row)
    {
        for (var i = 0; i < Rows.Count; i++) if (ReferenceEquals(Rows[i], row)) return i;
        return -1;
    }

    private void GoTo(int row, LibraryTile tile, bool keepColumn = false)
    {
        ClearSelection();
        SetCursor(tile);
        if (!keepColumn && Rows[row] is TileRow line) _column = line.Tiles.ToList().IndexOf(tile);
        ShowRowRequested?.Invoke(this, row);
    }

    /// <summary>Enter: opens or closes the tile, or plays the album from the song.</summary>
    public void Activate()
    {
        if (_cursorSong is { } song) PlaySong(song);
        else if (_cursorTile is { } tile) Toggle(tile);
    }

    /// <summary>Type to jump; false = no tile starts with the text.</summary>
    public bool JumpTo(string prefix)
    {
        var index = LibraryTile.Find(Tiles, prefix);
        if (index < 0) return false;
        GoTo(TileRows.RowOf(Rows, Tiles[index]), Tiles[index]);
        return true;
    }
}
