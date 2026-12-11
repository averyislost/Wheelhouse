using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// One line in a picker list: what it is called, whether it's ticked and how much it holds. <paramref name="FormatName"/>
/// is the name a playlist's or album's own format is saved under (an album's is "Artist – Album", as the Formats window
/// shows it); null means <paramref name="Label"/>.
/// </summary>
public sealed record IpodPickerRow(string Key, string Label, bool IsSmart, bool Ticked, int Songs, long Bytes, string? FormatName = null);

/// <summary>The four lists the picker shows.</summary>
public sealed record IpodPickerRows(
    IReadOnlyList<IpodPickerRow> Playlists,
    IReadOnlyList<IpodPickerRow> Artists,
    IReadOnlyList<IpodPickerRow> Genres,
    IReadOnlyList<IpodPickerRow> Albums);

/// <summary>Works out which library songs belong on the iPod, and the numbers the picker shows.</summary>
public static class IpodSyncSelection
{
    /// <summary>Track ids to sync. Anything ticked that no longer exists adds nothing.</summary>
    public static IReadOnlySet<long> Chosen(MusicLibrary library, IpodSyncMode mode, IpodSelection sel)
    {
        var tracks = library.Snapshot();
        if (mode == IpodSyncMode.EntireLibrary) return tracks.Select(t => t.Id).ToHashSet();

        var chosen = new HashSet<long>();
        foreach (var id in sel.PlaylistIds)
            foreach (var t in PlaylistTracks(library, id)) chosen.Add(t.Id);

        var artists = new HashSet<string>(sel.Artists, StringComparer.OrdinalIgnoreCase);
        var genres = new HashSet<string>(sel.Genres, StringComparer.OrdinalIgnoreCase);
        var albums = new HashSet<string>(sel.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
            if (artists.Contains(t.Artist) || artists.Contains(t.EffectiveAlbumArtist)
                || (t.Genre.Length > 0 && genres.Contains(t.Genre)) || albums.Contains(t.AlbumKey))
                chosen.Add(t.Id);
        return chosen;
    }

    /// <summary>A playlist's songs. Smart playlists are evaluated now, with a seed from the id so "random" limits repeat.</summary>
    private static IReadOnlyList<Track> PlaylistTracks(MusicLibrary library, long id) =>
        library.GetPlaylistTracks(id, new Random((int)id));

    /// <summary>The picker lists, each sorted by label, with ticks taken from <paramref name="sel"/>.</summary>
    public static IpodPickerRows PickerRows(MusicLibrary library, IpodSelection sel)
    {
        var tracks = library.Snapshot();
        var playlistIds = sel.PlaylistIds.ToHashSet();
        var playlists = library.Playlists
            .Select(p => Row(p.Id.ToString(), p.Name, p.IsSmart, playlistIds.Contains(p.Id), PlaylistTracks(library, p.Id)));

        var artistGroups = Group(tracks, t => [t.Artist, t.EffectiveAlbumArtist], StringComparer.OrdinalIgnoreCase);
        var genreGroups = Group(tracks, t => [t.Genre], StringComparer.OrdinalIgnoreCase);
        var albumGroups = tracks.GroupBy(t => t.AlbumKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Label: AlbumLabel(g.First()), Tracks: g.ToList(),
                Name: IpodPageText.AlbumName(g.First().EffectiveAlbumArtist, g.First().Album)));

        var artists = new HashSet<string>(sel.Artists, StringComparer.OrdinalIgnoreCase);
        var genres = new HashSet<string>(sel.Genres, StringComparer.OrdinalIgnoreCase);
        var albums = new HashSet<string>(sel.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        return new IpodPickerRows(
            Sorted(playlists),
            Sorted(artistGroups.Select(g => Row(g.Key, g.Key, false, artists.Contains(g.Key), g.Tracks))),
            Sorted(genreGroups.Select(g => Row(g.Key, g.Key, false, genres.Contains(g.Key), g.Tracks))),
            Sorted(albumGroups.Select(g => Row(g.Key, g.Label, false, albums.Contains(g.Key), g.Tracks) with { FormatName = g.Name })));
    }

    /// <summary>How many songs and bytes the chosen ids come to, each song counted once.</summary>
    public static (int Songs, long Bytes) Totals(MusicLibrary library, IReadOnlySet<long> chosen)
    {
        var songs = 0;
        long bytes = 0;
        foreach (var id in chosen)
        {
            if (library.Get(id) is not { } t) continue;
            songs++;
            bytes += t.FileSize;
        }
        return (songs, bytes);
    }

    private static string AlbumLabel(Track t) =>
        string.IsNullOrWhiteSpace(t.Album) ? $"(no album) - {t.EffectiveAlbumArtist}" : $"{t.Album} - {t.EffectiveAlbumArtist}";

    private static IpodPickerRow Row(string key, string label, bool smart, bool ticked, IReadOnlyCollection<Track> tracks)
    {
        var distinct = tracks.GroupBy(t => t.Id).Select(g => g.First()).ToList();
        return new IpodPickerRow(key, label, smart, ticked, distinct.Count, distinct.Sum(t => t.FileSize));
    }

    private static IReadOnlyList<IpodPickerRow> Sorted(IEnumerable<IpodPickerRow> rows) =>
        rows.OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();

    /// <summary>Groups songs under each non-blank name returned by <paramref name="names"/> (a song can appear in several groups).</summary>
    private static IEnumerable<(string Key, List<Track> Tracks)> Group(
        IReadOnlyList<Track> tracks, Func<Track, string[]> names, StringComparer comparer)
    {
        var groups = new Dictionary<string, List<Track>>(comparer);
        foreach (var t in tracks)
            foreach (var name in names(t).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(comparer))
            {
                if (!groups.TryGetValue(name, out var list)) groups[name] = list = [];
                list.Add(t);
            }
        return groups.Select(g => (g.Key, g.Value));
    }
}
