using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>How a picker row is ticked: not at all, partly (a dash) or fully.</summary>
public enum IpodTick { None, Some, All }

/// <summary>A row's tick, and how many of its parts are chosen (an artist's albums, an album's songs).</summary>
public readonly record struct IpodTickInfo(IpodTick Tick, int Chosen, int Of);

/// <summary>An album of the library with its songs. <paramref name="Artist"/> is "" when the songs name nobody.</summary>
public sealed record IpodTreeAlbum(string Key, string Artist, IReadOnlyList<long> Songs);

/// <summary>
/// The library as album artists → albums → songs, and what ticking or unticking one does to a selection. An artist in
/// <see cref="IpodSelection.Artists"/> means every album, also ones added later; <see cref="IpodSelection.AlbumKeys"/>
/// are albums ticked one by one; <see cref="IpodSelection.SongIds"/> the chosen songs of albums that are only partly
/// chosen. An album of a ticked artist is never in AlbumKeys, nor a song of a chosen album in SongIds. Immutable: every
/// change returns a new selection. Playlists and genres are never touched.
/// </summary>
public sealed class IpodSelectionTree
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, IpodTreeAlbum> _albums = new(Names);
    private readonly Dictionary<string, List<IpodTreeAlbum>> _artists = new(Names);
    private readonly Dictionary<long, IpodTreeAlbum> _bySong = [];

    public static IpodSelectionTree Empty { get; } = new([]);

    public IpodSelectionTree(IReadOnlyList<Track> tracks)
    {
        foreach (var group in tracks.GroupBy(t => t.AlbumKey, Names))
        {
            var album = new IpodTreeAlbum(group.Key, ArtistOf(group.First()), group.Select(t => t.Id).Distinct().ToList());
            _albums[album.Key] = album;
            foreach (var id in album.Songs) _bySong[id] = album;
            if (album.Artist.Length == 0) continue;
            if (!_artists.TryGetValue(album.Artist, out var list)) _artists[album.Artist] = list = [];
            list.Add(album);
        }
    }

    /// <summary>The name a song's album is listed under ("" when it has none).</summary>
    public static string ArtistOf(Track t) => t.EffectiveAlbumArtist.Trim();

    public IEnumerable<string> Artists => _artists.Keys;
    public IEnumerable<string> AlbumKeys => _albums.Keys;
    public IpodTreeAlbum? Album(string key) => _albums.GetValueOrDefault(key);
    public IpodTreeAlbum? AlbumOf(long songId) => _bySong.GetValueOrDefault(songId);
    public IReadOnlyList<IpodTreeAlbum> AlbumsOf(string artist) => _artists.TryGetValue(artist, out var list) ? list : [];

    /// <summary>A selection being changed.</summary>
    private sealed class Draft(IpodSelection from)
    {
        public readonly HashSet<string> Artists = new(from.Artists.Select(a => a.Trim()), Names);
        public readonly HashSet<string> Albums = new(from.AlbumKeys, Names);
        public readonly HashSet<long> Songs = [.. from.SongIds];

        public void Clear(IpodTreeAlbum album)
        {
            Albums.Remove(album.Key);
            if (Songs.Count > 0) foreach (var id in album.Songs) Songs.Remove(id);
        }

        public IpodSelection Done()
        {
            var result = from.Clone();
            result.Artists = [.. Artists];
            result.AlbumKeys = [.. Albums];
            result.SongIds = [.. Songs];
            return result;
        }
    }

    /// <summary>Ticks artists (every album, now and later) or unticks them (every album).</summary>
    public IpodSelection SetArtists(IpodSelection selection, IEnumerable<string> artists, bool on)
    {
        var draft = new Draft(selection);
        foreach (var name in artists.Select(a => a.Trim()).Where(a => a.Length > 0))
        {
            foreach (var album in AlbumsOf(name)) draft.Clear(album);
            if (on) draft.Artists.Add(name);
            else draft.Artists.Remove(name);
        }
        return draft.Done();
    }

    /// <summary>
    /// Ticks albums one by one (an album of a ticked artist already is), or unticks them: a ticked artist's other albums
    /// then stay ticked one by one.
    /// </summary>
    public IpodSelection SetAlbums(IpodSelection selection, IEnumerable<string> albumKeys, bool on)
    {
        var draft = new Draft(selection);
        foreach (var key in albumKeys)
        {
            if (_albums.GetValueOrDefault(key) is not { } album)
            {
                if (on) draft.Albums.Add(key);
                else draft.Albums.Remove(key);
                continue;
            }
            if (draft.Artists.Contains(album.Artist))
            {
                if (on) continue;
                draft.Artists.Remove(album.Artist);
                foreach (var other in AlbumsOf(album.Artist)) draft.Albums.Add(other.Key);
            }
            draft.Clear(album);
            if (on) draft.Albums.Add(album.Key);
        }
        return draft.Done();
    }

    /// <summary>Ticks every artist (and albums that name nobody), or unticks everything.</summary>
    public IpodSelection SetEverything(IpodSelection selection, bool on)
    {
        var result = selection.Clone();
        (result.Artists, result.AlbumKeys, result.SongIds) = ([], [], []);
        if (!on) return result;
        result = SetArtists(selection, Artists, on: true);
        return SetAlbums(result, _albums.Values.Where(a => a.Artist.Length == 0).Select(a => a.Key), on: true);
    }

    /// <summary>The same songs with nothing said twice: albums whose every song is in SongIds become ticked albums.</summary>
    public IpodSelection Normalise(IpodSelection selection)
    {
        var draft = new Draft(selection);
        foreach (var name in draft.Artists.ToList())
            foreach (var album in AlbumsOf(name)) draft.Clear(album);
        foreach (var key in draft.Albums.ToList())
            if (_albums.GetValueOrDefault(key) is { } album)
            {
                draft.Clear(album);
                draft.Albums.Add(album.Key);
            }
        foreach (var album in draft.Songs.Select(AlbumOf).OfType<IpodTreeAlbum>().Distinct().ToList())
            if (album.Songs.All(draft.Songs.Contains))
            {
                draft.Clear(album);
                draft.Albums.Add(album.Key);
            }
        return draft.Done();
    }

    /// <summary>The songs chosen by artist, album and single songs (playlists and genres add theirs on top).</summary>
    public HashSet<long> Songs(IpodSelection selection)
    {
        var songs = selection.SongIds.Where(_bySong.ContainsKey).ToHashSet();
        foreach (var name in selection.Artists)
            foreach (var album in AlbumsOf(name.Trim())) songs.UnionWith(album.Songs);
        foreach (var key in selection.AlbumKeys)
            if (_albums.GetValueOrDefault(key) is { } album) songs.UnionWith(album.Songs);
        return songs;
    }

    /// <summary>Every row's tick for <paramref name="selection"/>.</summary>
    public IpodTicks Ticks(IpodSelection selection) => new(this, selection);

    /// <summary>Looks up ticks of artists and albums for one selection.</summary>
    public sealed class IpodTicks
    {
        private readonly IpodSelectionTree _tree;
        private readonly HashSet<string> _artists;
        private readonly HashSet<string> _albums;
        private readonly Dictionary<string, int> _songs = new(Names);

        internal IpodTicks(IpodSelectionTree tree, IpodSelection selection)
        {
            _tree = tree;
            _artists = new HashSet<string>(selection.Artists.Select(a => a.Trim()), Names);
            _albums = new HashSet<string>(selection.AlbumKeys, Names);
            foreach (var id in selection.SongIds.Distinct())
                if (tree.AlbumOf(id) is { } album) _songs[album.Key] = _songs.GetValueOrDefault(album.Key) + 1;
        }

        /// <summary>An artist is fully ticked only when ticked as an artist; every album one by one is still a dash.</summary>
        public IpodTickInfo Artist(string name)
        {
            var albums = _tree.AlbumsOf(name);
            if (_artists.Contains(name)) return new IpodTickInfo(IpodTick.All, albums.Count, albums.Count);
            var chosen = albums.Count(a => Album(a.Key).Tick != IpodTick.None);
            return new IpodTickInfo(chosen > 0 ? IpodTick.Some : IpodTick.None, chosen, albums.Count);
        }

        public IpodTickInfo Album(string key)
        {
            var album = _tree.Album(key);
            var of = album?.Songs.Count ?? 0;
            if (_albums.Contains(key) || (album is { Artist.Length: > 0 } && _artists.Contains(album.Artist)))
                return new IpodTickInfo(IpodTick.All, of, of);
            var chosen = _songs.GetValueOrDefault(key);
            return new IpodTickInfo(chosen == 0 ? IpodTick.None : chosen >= of ? IpodTick.All : IpodTick.Some, chosen, of);
        }
    }
}
