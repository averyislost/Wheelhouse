using System.Globalization;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>The songs only the iPod has as lines: artist → album → song, with the Sync Overview's nodes. Pure.</summary>
public static class IpodContentsTree
{
    /// <summary>The songs with every word of <paramref name="text"/> in their title, artist, album artist or album.</summary>
    public static IReadOnlyList<IpodOnlySong> Search(IReadOnlyList<IpodOnlySong> songs, string text)
    {
        var words = IpodSongFacts.Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return songs;
        return songs.Where(s =>
        {
            var all = IpodSongFacts.Fold($"{s.Song.Title} {s.Song.Artist} {s.Song.AlbumArtist} {s.Song.Album}");
            return words.All(w => all.Contains(w, StringComparison.Ordinal));
        }).ToList();
    }

    public static IReadOnlyList<IpodOverviewNode> Make(IReadOnlyList<IpodOnlySong> songs, Func<IpodOnlySong, bool> ticked) =>
        songs.GroupBy(s => ArtistOf(s.Song), StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(artist =>
        {
            var id = "artist:" + artist.Key.ToLowerInvariant();
            var albums = artist.GroupBy(s => AlbumOf(s.Song), StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(album => Line($"{id}\u001f{album.Key.ToLowerInvariant()}", album.Key, album.ToList(), album
                    .OrderBy(s => s.Song.DiscNumber).ThenBy(s => s.Song.TrackNumber).ThenBy(s => s.Song.Title, StringComparer.CurrentCultureIgnoreCase)
                    .Select(s => Song(s, artist.Key, ticked(s))).ToList())).ToList();
            return Line(id, artist.Key, artist.ToList(), albums);
        }).ToList();

    private static IpodOverviewNode Line(string id, string title, List<IpodOnlySong> songs, IReadOnlyList<IpodOverviewNode> children) =>
        new(id, IpodPreviewKind.Add, title, TimeFormat.Count(songs.Count, "song", "songs"), TimeFormat.Size(songs.Sum(s => (long)s.Song.Size)), children);

    private static IpodOverviewNode Song(IpodOnlySong s, string artist, bool ticked)
    {
        var title = Or(s.Song.Title, "Untitled song");
        if (!string.IsNullOrWhiteSpace(s.Song.Artist) && !s.Song.Artist.Equals(artist, StringComparison.CurrentCultureIgnoreCase)) title += " - " + s.Song.Artist;
        var id = s.Id.ToString("X", CultureInfo.InvariantCulture);
        return new IpodOverviewNode("song:" + id, IpodPreviewKind.Add, new IpodPreviewLine(s.CanCopy ? id : null, title, Note(s), s.Song.Size, ticked));
    }

    private static string? Note(IpodOnlySong s) => s.WhyNot is { } why ? "Can't be copied: " + why
        : s.LooksLike is { } like ? $"Looks like \"{like.DisplayTitle}\" in your library"
        : s.CopyOf != 0 ? "Another copy of a song on the iPod" : null;

    /// <summary>The song a ticked line's key stands for.</summary>
    public static ulong IdOf(string key) => ulong.Parse(key, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>The ids of the artists and albums.</summary>
    public static IReadOnlySet<string> Parents(IReadOnlyList<IpodOverviewNode> lines) =>
        lines.SelectMany(a => a.Children.Select(b => b.Id).Prepend(a.Id)).ToHashSet(StringComparer.Ordinal);

    public static string AlbumOf(IpodTrack s) => Or(s.Album, "Unknown Album");
    public static string ArtistOf(IpodTrack s) => !string.IsNullOrWhiteSpace(s.AlbumArtist) ? s.AlbumArtist.Trim() : s.Compilation ? "Various Artists" : Or(s.Artist, "Unknown Artist");
    private static string Or(string? text, string other) => string.IsNullOrWhiteSpace(text) ? other : text.Trim();
}
