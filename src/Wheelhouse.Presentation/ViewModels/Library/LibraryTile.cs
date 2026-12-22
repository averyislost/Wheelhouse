using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using AlbumGroup = Wheelhouse.Core.Library.LibraryQuery.AlbumGroup;

namespace Wheelhouse.Presentation.ViewModels.Library;

public enum LibraryPageKind { Artists, Albums, Genres, Audiobooks }

public enum TileKind { Artist, Album, Genre }

/// <summary>One tile. Made off the UI thread; only <see cref="IsOpen"/>, <see cref="IsCursor"/> and the photo change later.</summary>
public sealed class LibraryTile : ObservableObject
{
    /// <summary>How many albums are tried for a picture. Albums whose songs have a cover inside go first, so more than
    /// this is only needed when the first dozen have none.</summary>
    public const int MaxCovers = 12;

    private bool _isOpen, _isCursor;
    private IReadOnlyList<LibraryTile>? _albumTiles;

    public required TileKind Kind { get; init; }
    /// <summary>The same for the same artist, album or genre after a refresh.</summary>
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    /// <summary>What typing looks at: first this of every tile, then <see cref="JumpThen"/>.</summary>
    public required string JumpFirst { get; init; }
    public string JumpThen { get; init; } = "";
    public required IReadOnlyList<AlbumGroup> Groups { get; init; }
    /// <summary>An album tile's album; null for artists and genres.</summary>
    public AlbumViewModel? Album { get; init; }

    public string Initials => TileText.Initials(Title);
    public bool IsRound => Kind == TileKind.Artist;
    /// <summary>A genre's picture is made of four covers when there are four.</summary>
    public int CoversWanted => Kind == TileKind.Genre ? 4 : 1;
    /// <summary>Songs whose covers may be the picture, best first.</summary>
    public IReadOnlyList<string> Covers => _covers ??= Groups.OrderBy(g => g.FirstTrack.HasEmbeddedArtwork ? 0 : 1)
        .Take(MaxCovers).Select(g => g.FirstTrack.Path).ToList();
    private IReadOnlyList<string>? _covers;

    /// <summary>The albums inside an artist or genre, made when first needed.</summary>
    public IReadOnlyList<LibraryTile> AlbumTiles => _albumTiles ??= Groups.Select(OfAlbum).ToList();

    /// <summary>Every song, in order, for Play, the queue and drags.</summary>
    public IReadOnlyList<Track> Songs() => Groups.SelectMany(g => g.Tracks).ToList();

    private string? _photo;
    /// <summary>The artist's photo file; null = album art.</summary>
    public string? Photo { get => _photo; set => Set(ref _photo, value); }

    public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
    /// <summary>Where the arrow keys are.</summary>
    public bool IsCursor { get => _isCursor; set => Set(ref _isCursor, value); }

    public static LibraryTile OfAlbum(AlbumGroup group) => new()
    {
        Kind = TileKind.Album, Key = group.Key, Title = group.Title, Subtitle = group.Artist, Groups = [group],
        Album = new AlbumViewModel(group),
        JumpFirst = LibraryQuery.AlbumArtistSortKey(group.Tracks[0]), JumpThen = LibraryQuery.AlbumSortKey(group.Tracks[0]),
    };

    /// <summary>The tile typing goes to, or -1: the first whose <see cref="JumpFirst"/> starts with the text, else the first
    /// whose <see cref="JumpThen"/> does.</summary>
    public static int Find(IReadOnlyList<LibraryTile> tiles, string prefix)
    {
        for (var i = 0; i < tiles.Count; i++) if (LibraryQuery.StartsWithText(tiles[i].JumpFirst, prefix)) return i;
        for (var i = 0; i < tiles.Count; i++) if (LibraryQuery.StartsWithText(tiles[i].JumpThen, prefix)) return i;
        return -1;
    }
}

/// <summary>A page's tiles and status line, worked out off the UI thread.</summary>
public sealed record LibraryPageData(IReadOnlyList<LibraryTile> Tiles, string Status)
{
    public static LibraryPageData Build(LibraryPageKind kind, IReadOnlyList<Track> library, string search)
    {
        library = LibraryQuery.OfKind(library, KindOf(kind));
        var songs = LibraryQuery.Search(library, search);
        var albums = LibraryQuery.Albums(songs);
        var counts = Counts(albums.Count, songs.Count);
        return kind switch
        {
            LibraryPageKind.Audiobooks => new(albums.Select(LibraryTile.OfAlbum).ToList(),
                $"{TimeFormat.Count(albums.Count, "audiobook", "audiobooks")}, {TimeFormat.Total(TimeSpan.FromMilliseconds(songs.Sum(t => t.DurationMs)))} total"),
            LibraryPageKind.Artists when LibraryQuery.Artists(albums) is var artists => new(
                artists.Select(a => new LibraryTile
                {
                    Kind = TileKind.Artist, Key = a.Key, Title = a.Name, Subtitle = Counts(a.Albums.Count, a.Albums.Sum(g => g.TrackCount)),
                    JumpFirst = LibraryQuery.AlbumArtistSortKey(a.Albums[0].Tracks[0]), Groups = a.Albums,
                }).ToList(),
                $"{TimeFormat.Count(artists.Count, "artist", "artists")}, {counts}"),
            LibraryPageKind.Genres when Genres(library, albums, search) is var genres => new(
                genres.Select(g => new LibraryTile
                {
                    Kind = TileKind.Genre, Key = g.Key, Title = g.Name, Subtitle = TimeFormat.Count(g.Albums.Count, "album", "albums"),
                    JumpFirst = g.Name, Groups = g.Albums,
                }).ToList(),
                $"{TimeFormat.Count(genres.Count, "genre", "genres")}, {counts}"),
            _ => new(albums.Select(LibraryTile.OfAlbum).ToList(), counts),
        };
    }

    /// <summary>What a page shows: only one of them has audiobooks.</summary>
    public static MediaKind KindOf(LibraryPageKind page) => page == LibraryPageKind.Audiobooks ? MediaKind.Audiobook : MediaKind.Music;

    public static string Counts(int albums, int songs) =>
        $"{TimeFormat.Count(albums, "album", "albums")}, {TimeFormat.Count(songs, "song", "songs")}";

    private static List<LibraryQuery.GenreGroup> Genres(IReadOnlyList<Track> library, IReadOnlyList<AlbumGroup> shown, string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return LibraryQuery.Genres(shown);
        var whole = LibraryQuery.Albums(library).ToDictionary(a => a.Key, LibraryQuery.GenreOf);
        return LibraryQuery.Genres(shown, a => whole[a.Key]);
    }
}
