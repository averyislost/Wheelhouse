using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.ViewModels;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.Presentation.Services;

/// <summary>One line of a page. Its height is fixed, so the whole page's positions are known without drawing it.
/// <see cref="Key"/> is the same for the same line after a refresh, so what is on screen can stay there.</summary>
public abstract class PageRow(string key, double height) : ObservableObject
{
    public string Key { get; } = key;
    public double Height { get; } = height;
}

/// <summary>Tiles next to each other. Level 0 = the page's, 1 = albums inside an artist's or genre's panel.</summary>
public sealed class TileRow(string key, int level, int first, IReadOnlyList<LibraryTile> tiles, TileLayout layout)
    : PageRow(key, TileRows.TileTop + layout.TileWidth + TileRows.TileText + TileRows.TileGap)
{
    public int Level { get; } = level;
    public int First { get; } = first;
    public IReadOnlyList<LibraryTile> Tiles { get; } = tiles;
    public TileLayout Layout { get; } = layout;
}

/// <summary>A panel's first line: the title, and a notch under the tile it belongs to.</summary>
public sealed class PanelTopRow(LibraryTile owner, double pointerX) : PageRow($"top:{owner.Kind}:{owner.Key}", TileRows.PanelTop)
{
    public LibraryTile Owner { get; } = owner;
    public double PointerX { get; } = pointerX;
}

public sealed class DiscRow(LibraryTile album, int disc) : PageRow($"disc:{album.Key}:{disc}", TileRows.Disc)
{
    public int Disc { get; } = disc;
    public string Text => $"Disc {Disc}";
}

public sealed class SongRow(LibraryTile album, int index, TrackRowViewModel song) : PageRow($"song:{album.Key}:{song.Id}", TileRows.Song)
{
    private bool _isSelected;
    /// <summary>The album it is listed under, and its place there.</summary>
    public LibraryTile Album { get; } = album;
    public int Index { get; } = index;
    public TrackRowViewModel Song { get; } = song;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class PanelEndRow(LibraryTile owner) : PageRow($"end:{owner.Kind}:{owner.Key}", TileRows.PanelEnd)
{
    public LibraryTile Owner { get; } = owner;
}

/// <summary>Tiles + what is open → the page's rows. Pure.</summary>
public static class TileRows
{
    /// <summary><see cref="TileTop"/> is the room above a tile for the ring around it, also when its row is at the very top.</summary>
    public const double TileTop = 8, TileText = 44, TileGap = 14, PanelTop = 52, Disc = 30, Song = 32, PanelEnd = 18;

    /// <param name="open">The open tile of the page; null = none.</param>
    /// <param name="openAlbum">The open album inside an open artist; null = none.</param>
    /// <param name="row">A song's row view model (the shared one, so ratings and the now-playing mark follow).</param>
    public static IReadOnlyList<PageRow> Build(IReadOnlyList<LibraryTile> tiles, double width, LibraryTile? open, LibraryTile? openAlbum,
        Func<Track, TrackRowViewModel> row)
    {
        var rows = new List<PageRow>(tiles.Count / 4 + 16);
        AddTiles("page", 0, tiles, TileLayout.Page(width), open, tile =>
        {
            if (tile.Album is not null) AddSongs(tile);
            else AddTiles(tile.Key, 1, tile.AlbumTiles, TileLayout.Panel(width), openAlbum, AddSongs);
        });
        return rows;

        void AddTiles(string place, int level, IReadOnlyList<LibraryTile> all, TileLayout layout, LibraryTile? opened, Action<LibraryTile> inside)
        {
            for (var first = 0; first < all.Count; first += layout.Columns)
            {
                var line = new LibraryTile[Math.Min(layout.Columns, all.Count - first)];
                for (var i = 0; i < line.Length; i++) line[i] = all[first + i];
                rows.Add(new TileRow($"tiles:{level}:{place}:{layout.Columns}:{first}", level, first, line, layout));
                var at = opened is null ? -1 : Array.IndexOf(line, opened);
                if (at < 0) continue;
                rows.Add(new PanelTopRow(opened!, layout.LeftOf(at) + layout.TileWidth / 2));
                inside(opened!);
                rows.Add(new PanelEndRow(opened!));
            }
        }

        void AddSongs(LibraryTile album)
        {
            var songs = album.Album!.Group.Tracks;
            static int DiscOf(Track t) => Math.Max(1, t.DiscNumber);
            var severalDiscs = songs.Any(s => DiscOf(s) != DiscOf(songs[0]));
            for (var i = 0; i < songs.Count; i++)
            {
                if (severalDiscs && (i == 0 || DiscOf(songs[i]) != DiscOf(songs[i - 1]))) rows.Add(new DiscRow(album, DiscOf(songs[i])));
                rows.Add(new SongRow(album, i, row(songs[i])));
            }
        }
    }

    /// <summary>The row a tile is in, or -1. By key, so it also finds the tile in the rows of before a refresh.</summary>
    public static int RowOf(IReadOnlyList<PageRow> rows, LibraryTile tile)
    {
        for (var i = 0; i < rows.Count; i++)
            if (rows[i] is TileRow line && line.Tiles.Any(t => t.Kind == tile.Kind && t.Key == tile.Key)) return i;
        return -1;
    }

    /// <summary>The rows of a tile's panel, its first and last line included; (-1, 0) when it isn't open.</summary>
    public static (int First, int Count) PanelOf(IReadOnlyList<PageRow> rows, LibraryTile tile)
    {
        var first = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is PanelTopRow top && ReferenceEquals(top.Owner, tile)) first = i;
            else if (rows[i] is PanelEndRow end && ReferenceEquals(end.Owner, tile)) return (first, i - first + 1);
        }
        return (-1, 0);
    }
}
