using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Choices saved before artists and albums were linked (Dec 2026). Then a ticked artist also meant songs they only
/// appear on, and artists and albums were ticked apart. Converted once, without changing which songs are chosen.
/// </summary>
public static class IpodSelectionUpgrade
{
    /// <summary>
    /// <paramref name="old"/> in today's form; the same object when it already is, or while the library is empty (there
    /// is nothing to compare with yet).
    /// </summary>
    public static IpodSelection Upgrade(IReadOnlyList<Track> tracks, IpodSelection old)
    {
        if (old.ArtistsLinked || tracks.Count == 0) return old;
        var tree = new IpodSelectionTree(tracks);
        var before = OldSongs(tracks, old);

        var result = old.Clone();
        result.ArtistsLinked = true;
        var albums = new HashSet<string>(old.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        if (tree.AlbumKeys.All(albums.Contains)) result = tree.SetEverything(result, on: true);
        var after = tree.Songs(result);
        // What only the old rule chose: songs an artist is a guest on.
        result.SongIds = [.. result.SongIds, .. before.Where(id => !after.Contains(id))];
        return tree.Normalise(result);
    }

    /// <summary>The songs the old rule chose by artist and album (playlists and genres work as they did).</summary>
    private static HashSet<long> OldSongs(IReadOnlyList<Track> tracks, IpodSelection old)
    {
        var artists = new HashSet<string>(old.Artists, StringComparer.OrdinalIgnoreCase);
        var albums = new HashSet<string>(old.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        var songs = old.SongIds.ToHashSet();
        foreach (var t in tracks)
            if (artists.Contains(t.Artist) || artists.Contains(t.EffectiveAlbumArtist) || albums.Contains(t.AlbumKey)) songs.Add(t.Id);
        return songs;
    }
}
