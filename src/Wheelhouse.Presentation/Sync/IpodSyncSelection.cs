using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// One line in a picker list: what it is called, how it's ticked and how much it holds. <paramref name="FormatName"/>
/// is the name a playlist's or album's own format is saved under (an album's is "Artist – Album", as the Formats window
/// shows it); null means <paramref name="Label"/>.
/// </summary>
public sealed record IpodPickerRow(string Key, string Label, bool IsSmart, IpodTickInfo Tick, int Songs, long Bytes, string? FormatName = null)
{
    /// <summary>Fully ticked (a dash isn't).</summary>
    public bool Ticked => Tick.Tick == IpodTick.All;
}

/// <summary>The four lists the picker shows.</summary>
public sealed record IpodPickerRows(
    IReadOnlyList<IpodPickerRow> Playlists,
    IReadOnlyList<IpodPickerRow> Artists,
    IReadOnlyList<IpodPickerRow> Genres,
    IReadOnlyList<IpodPickerRow> Albums)
{
    /// <summary>The library the rows were made from, for changing ticks.</summary>
    public IpodSelectionTree Tree { get; init; } = IpodSelectionTree.Empty;
    /// <summary>The selection the ticks show (older choices converted).</summary>
    public IpodSelection Selection { get; init; } = new();
}

/// <summary>Works out which library songs belong on the iPod, and the numbers the picker shows.</summary>
public static class IpodSyncSelection
{
    /// <summary>
    /// Track ids to sync. Anything ticked that no longer exists adds nothing. The picker is about music; audiobooks and podcasts
    /// go by their own check boxes in both modes, playlists included.
    /// </summary>
    /// <param name="podcasts">False for the iPods without a Podcasts menu (1st to 3rd generation): none go there.</param>
    public static IReadOnlySet<long> Chosen(MusicLibrary library, IpodSyncMode mode, IpodSelection sel, bool podcasts = true)
    {
        var all = library.Snapshot();
        var chosen = all.Where(t => t.Kind == MediaKind.Audiobook && !sel.SkipAudiobooks
            || t.Kind == MediaKind.Podcast && podcasts && !sel.SkipPodcasts).Select(t => t.Id).ToHashSet();
        var tracks = Music(all);
        if (mode == IpodSyncMode.EntireLibrary)
        {
            chosen.UnionWith(tracks.Select(t => t.Id));
            return chosen;
        }

        sel = IpodSelectionUpgrade.Upgrade(tracks, sel);
        foreach (var id in sel.PlaylistIds)
            foreach (var t in PlaylistTracks(library, id))
                if (t.IsMusic) chosen.Add(t.Id);

        var artists = new HashSet<string>(sel.Artists.Select(a => a.Trim()).Where(a => a.Length > 0), StringComparer.OrdinalIgnoreCase);
        var genres = new HashSet<string>(sel.Genres, StringComparer.OrdinalIgnoreCase);
        var albums = new HashSet<string>(sel.AlbumKeys, StringComparer.OrdinalIgnoreCase);
        var songs = sel.SongIds.ToHashSet();
        foreach (var t in tracks)
            if (artists.Contains(IpodSelectionTree.ArtistOf(t)) || (t.Genre.Length > 0 && genres.Contains(t.Genre))
                || albums.Contains(t.AlbumKey) || songs.Contains(t.Id))
                chosen.Add(t.Id);
        return chosen;
    }

    /// <summary>What the picker is about: no audiobooks or podcasts.</summary>
    public static IReadOnlyList<Track> Music(IReadOnlyList<Track> tracks) =>
        tracks.All(t => t.IsMusic) ? tracks : tracks.Where(t => t.IsMusic).ToList();

    /// <summary>A playlist's songs. Smart playlists are evaluated now, with a seed from the id so "random" limits repeat.</summary>
    private static IReadOnlyList<Track> PlaylistTracks(MusicLibrary library, long id) =>
        library.GetPlaylistTracks(id, new Random((int)id));

    /// <summary>The picker lists, each sorted by label, with ticks taken from <paramref name="sel"/>.</summary>
    public static IpodPickerRows PickerRows(MusicLibrary library, IpodSelection sel)
    {
        var tracks = Music(library.Snapshot());
        sel = IpodSelectionUpgrade.Upgrade(tracks, sel);
        var tree = new IpodSelectionTree(tracks);
        var ticks = tree.Ticks(sel);
        var playlistIds = sel.PlaylistIds.ToHashSet();
        var playlists = library.Playlists
            .Select(p => Row(p.Id.ToString(), p.Name, p.IsSmart, Whole(playlistIds.Contains(p.Id)), PlaylistTracks(library, p.Id)));

        var artistGroups = Group(tracks, IpodSelectionTree.ArtistOf);
        var genreGroups = Group(tracks, t => t.Genre);
        var albumGroups = tracks.GroupBy(t => t.AlbumKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Label: AlbumLabel(g.First()), Tracks: g.ToList(),
                Name: IpodPageText.AlbumName(g.First().EffectiveAlbumArtist, g.First().Album)));

        var genres = new HashSet<string>(sel.Genres, StringComparer.OrdinalIgnoreCase);
        return new IpodPickerRows(
            Sorted(playlists),
            Sorted(artistGroups.Select(g => Row(g.Key, g.Key, false, ticks.Artist(g.Key), g.ToList()))),
            Sorted(genreGroups.Select(g => Row(g.Key, g.Key, false, Whole(genres.Contains(g.Key)), g.ToList()))),
            Sorted(albumGroups.Select(g => Row(g.Key, g.Label, false, ticks.Album(g.Key), g.Tracks) with { FormatName = g.Name }))) { Tree = tree, Selection = sel };
    }

    private static IpodTickInfo Whole(bool ticked) => new(ticked ? IpodTick.All : IpodTick.None, 0, 0);

    /// <summary>
    /// What ticked playlists and genres add to artists and albums that aren't fully ticked: "3 songs still sync from
    /// Recently Added", "… and 2 more", by artist name and by album key.
    /// </summary>
    public static (IReadOnlyDictionary<string, string> Artists, IReadOnlyDictionary<string, string> Albums) AddedFrom(
        MusicLibrary library, IpodSelection sel, IpodSelectionTree tree)
    {
        var artists = new Dictionary<string, (HashSet<long> Songs, List<string> From)>(StringComparer.OrdinalIgnoreCase);
        var albums = new Dictionary<string, (HashSet<long> Songs, List<string> From)>(StringComparer.OrdinalIgnoreCase);
        if (sel.PlaylistIds.Count > 0 || sel.Genres.Count > 0)
        {
            var own = tree.Songs(sel);
            var names = library.Playlists.ToDictionary(p => p.Id, p => p.Name);
            foreach (var id in sel.PlaylistIds.Where(names.ContainsKey))
                foreach (var t in PlaylistTracks(library, id)) Note(t.Id, names[id]);
            var genres = new HashSet<string>(sel.Genres, StringComparer.OrdinalIgnoreCase);
            if (genres.Count > 0)
                foreach (var t in library.Snapshot())
                    if (t.IsMusic && t.Genre.Length > 0 && genres.Contains(t.Genre)) Note(t.Id, t.Genre);

            void Note(long song, string from)
            {
                if (own.Contains(song) || tree.AlbumOf(song) is not { } album) return;
                Keep(albums, album.Key, song, from);
                if (album.Artist.Length > 0) Keep(artists, album.Artist, song, from);
            }
        }
        return (Texts(artists), Texts(albums));

        static void Keep(Dictionary<string, (HashSet<long> Songs, List<string> From)> map, string key, long song, string from)
        {
            if (!map.TryGetValue(key, out var entry)) map[key] = entry = ([], []);
            entry.Songs.Add(song);
            if (!entry.From.Contains(from, StringComparer.OrdinalIgnoreCase)) entry.From.Add(from);
        }
        static Dictionary<string, string> Texts(Dictionary<string, (HashSet<long> Songs, List<string> From)> map) =>
            map.ToDictionary(e => e.Key, e => IpodPageText.StillSyncsFrom(e.Value.Songs.Count, e.Value.From), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>How many songs the chosen ids come to, each counted once, and the bytes with the audiobooks and podcasts that go too.</summary>
    public static (int Songs, long Bytes) Totals(MusicLibrary library, IReadOnlySet<long> chosen)
    {
        var songs = 0;
        long bytes = 0;
        foreach (var id in chosen)
        {
            if (library.Get(id) is not { } t) continue;
            if (t.IsMusic) songs++;
            bytes += t.FileSize;
        }
        return (songs, bytes);
    }

    private static string AlbumLabel(Track t) =>
        string.IsNullOrWhiteSpace(t.Album) ? $"(no album) - {t.EffectiveAlbumArtist}" : $"{t.Album} - {t.EffectiveAlbumArtist}";

    private static IpodPickerRow Row(string key, string label, bool smart, IpodTickInfo ticked, IReadOnlyCollection<Track> tracks)
    {
        var distinct = tracks.GroupBy(t => t.Id).Select(g => g.First()).ToList();
        return new IpodPickerRow(key, label, smart, ticked, distinct.Count, distinct.Sum(t => t.FileSize));
    }

    private static IReadOnlyList<IpodPickerRow> Sorted(IEnumerable<IpodPickerRow> rows) =>
        rows.OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();

    /// <summary>Groups songs by a name, any case; songs without one are left out.</summary>
    private static IEnumerable<IGrouping<string, Track>> Group(IReadOnlyList<Track> tracks, Func<Track, string> name) =>
        tracks.Where(t => !string.IsNullOrWhiteSpace(name(t))).GroupBy(name, StringComparer.OrdinalIgnoreCase);
}
