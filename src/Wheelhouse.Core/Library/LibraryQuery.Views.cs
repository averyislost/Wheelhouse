using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Library;

/// <summary>The groupings behind Artists, Genres and Recently Added. Pure, as the rest of <see cref="LibraryQuery"/>.</summary>
public static partial class LibraryQuery
{
    public const int RecentlyAddedCount = 200;

    /// <summary>The files of one kind. Everything called "music" in the app shows only <see cref="MediaKind.Music"/>.</summary>
    public static List<Track> OfKind(IEnumerable<Track> tracks, MediaKind kind) => tracks.Where(t => t.Kind == kind).ToList();

    /// <summary>The newest songs, grouped by album: the album with the newest song first, songs in album order.</summary>
    public static List<Track> RecentlyAdded(IEnumerable<Track> tracks, int count = RecentlyAddedCount)
    {
        var newest = tracks.OrderByDescending(t => t.DateAddedUtc).ThenByDescending(t => t.Id).Take(count);
        return Albums(newest).OrderByDescending(a => a.Tracks.Max(t => t.DateAddedUtc)).SelectMany(a => a.Tracks).ToList();
    }

    /// <param name="Key">The album artist, trimmed and lower case ("" = none); the first part of its albums' keys.</param>
    public sealed record ArtistGroup(string Key, string Name, IReadOnlyList<AlbumGroup> Albums);

    /// <summary>The album artists of <see cref="Albums"/>, in the same order, each with its albums by year.</summary>
    public static List<ArtistGroup> Artists(IReadOnlyList<AlbumGroup> albums)
    {
        // Dictionary order = first seen; the albums are sorted by artist, so the artists come out sorted.
        var artists = new Dictionary<string, List<AlbumGroup>>();
        foreach (var album in albums)
        {
            var key = album.Key[..album.Key.IndexOf('\u001f')];
            if (!artists.TryGetValue(key, out var list)) artists[key] = list = [];
            list.Add(album);
        }
        return artists.Select(a => new ArtistGroup(a.Key, a.Value[0].Artist, a.Value.OrderBy(g => g.Year).ToList())).ToList();
    }

    /// <param name="Key">The genre in lower case; "" = none of its songs has one.</param>
    public sealed record GenreGroup(string Key, string Name, IReadOnlyList<AlbumGroup> Albums);

    /// <summary>An album's one genre: the first-listed genre most of its songs have; a tie goes to the earliest song's.
    /// Songs without a genre don't count; "" when none has one.</summary>
    public static string GenreOf(AlbumGroup album)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in album.Tracks)
            if (GenreText.First(song.Genre) is { Length: > 0 } genre) counts[genre] = counts.GetValueOrDefault(genre) + 1;
        var best = "";
        foreach (var (genre, count) in counts)   // in the order first seen
            if (best.Length == 0 || count > counts[best]) best = genre;
        return best;
    }

    /// <summary>The genres of these albums, A–Z, albums without one last. <paramref name="genreOf"/> is given when the albums
    /// are only part of the library (a search), so that an album stays in the genre all its songs give it.</summary>
    public static List<GenreGroup> Genres(IReadOnlyList<AlbumGroup> albums, Func<AlbumGroup, string>? genreOf = null)
    {
        var genres = new Dictionary<string, List<AlbumGroup>>(StringComparer.OrdinalIgnoreCase);
        foreach (var album in albums)
        {
            var genre = (genreOf ?? GenreOf)(album);
            if (!genres.TryGetValue(genre, out var list)) genres[genre] = list = [];
            list.Add(album);
        }
        var result = genres.Select(g => new GenreGroup(g.Key.ToLowerInvariant(), g.Key.Length == 0 ? "No Genre" : g.Key, g.Value)).ToList();
        result.Sort((a, b) => a.Key.Length == 0 || b.Key.Length == 0 ? (a.Key.Length == 0).CompareTo(b.Key.Length == 0) : CompareText(a.Name, b.Name));
        return result;
    }
}
