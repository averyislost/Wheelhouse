using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>Linked artists and albums: what a tick means, what it changes, and converting choices saved before they were linked.</summary>
public static class IpodSelectionTreeTests
{
    private static long _id;

    public static void Run(Check t)
    {
        Console.WriteLine("iPod selection: linked artists and albums:");
        Ticking(t);
        NewAlbums(t);
        AddedOnTop(t);
        Upgrades(t);
    }

    private static Track Song(string title, string artist, string album, string albumArtist = "", bool compilation = false, string genre = "Rock") => new()
    {
        Id = ++_id, Path = $@"C:\fake\{title}.mp3", Title = title, Artist = artist, Album = album, AlbumArtist = albumArtist,
        Compilation = compilation, Genre = genre, FileSize = 1000, DurationMs = 200_000, Format = AudioFormat.Mp3,
    };

    /// <summary>Two albums by Ann (one with Guest), one by Bob, a compilation, and an album naming nobody.</summary>
    private static List<Track> Songs() =>
    [
        Song("a1", "Ann", "One"), Song("a2", "Ann", "One"),
        Song("a3", "Ann", "Two"), Song("a4", "Guest", "Two", albumArtist: "Ann"),
        Song("b1", "Bob", "Solo"),
        Song("m1", "Guest", "Mix", compilation: true), Song("m2", "Bob", "Mix", compilation: true),
    ];

    private static string Key(List<Track> songs, string album) => songs.First(s => s.Album == album).AlbumKey;
    private static IpodSelection Linked() => new() { ArtistsLinked = true };

    private static void Ticking(Check t)
    {
        var songs = Songs();
        var tree = new IpodSelectionTree(songs);
        var (one, two, solo) = (Key(songs, "One"), Key(songs, "Two"), Key(songs, "Solo"));

        var ann = tree.SetArtists(Linked(), ["ann"], on: true);
        var ticks = tree.Ticks(ann);
        t.True("ticking an artist ticks all their albums", ticks.Artist("Ann") == new IpodTickInfo(IpodTick.All, 2, 2)
            && ticks.Album(one).Tick == IpodTick.All && ticks.Album(two).Tick == IpodTick.All && ticks.Album(solo).Tick == IpodTick.None);
        t.True("ticking an artist chooses their albums' songs, guests included", tree.Songs(ann).SetEquals(songs.Take(4).Select(s => s.Id)));
        var none = tree.SetArtists(ann, ["Ann"], on: false);
        t.True("unticking an artist unticks all their albums", tree.Songs(none).Count == 0 && tree.Ticks(none).Artist("Ann").Tick == IpodTick.None);

        var byAlbum = tree.SetAlbums(Linked(), [one], on: true);
        t.True("ticking an album ticks only it; the artist is a dash", tree.Songs(byAlbum).SetEquals(songs.Take(2).Select(s => s.Id))
            && tree.Ticks(byAlbum).Artist("Ann") == new IpodTickInfo(IpodTick.Some, 1, 2));
        var cleared = tree.SetArtists(byAlbum, ["Ann"], on: false);
        t.True("unticking an artist takes albums ticked one by one away too", tree.Songs(cleared).Count == 0 && cleared.AlbumKeys.Count == 0);
        var only = tree.SetAlbums(Linked(), [solo], on: true);
        t.Equal("an artist's only album, ticked as an album: still a dash", new IpodTickInfo(IpodTick.Some, 1, 1), tree.Ticks(only).Artist("Bob"));

        var less = tree.SetAlbums(ann, [two], on: false);
        t.True("unticking one album of a ticked artist keeps the others, one by one", less.Artists.Count == 0
            && less.AlbumKeys.SequenceEqual([one]) && tree.Ticks(less).Artist("Ann").Tick == IpodTick.Some);

        var part = Linked();
        part.SongIds = [songs[0].Id];
        t.True("an album with one of two songs chosen is a dash", tree.Ticks(part).Album(one) == new IpodTickInfo(IpodTick.Some, 1, 2)
            && tree.Ticks(part).Artist("Ann").Tick == IpodTick.Some);
        var whole = tree.SetAlbums(part, [one], on: true);
        t.True("ticking a dashed album takes the whole album", whole.SongIds.Count == 0 && whole.AlbumKeys.SequenceEqual([one]));
        t.True("unticking a dashed album clears its songs", tree.SetAlbums(part, [one], on: false).SongIds.Count == 0);

        var all = tree.SetEverything(Linked(), on: true);
        t.True("everything: every artist and every song", tree.Songs(all).Count == songs.Count && all.Artists.Count == 3 && all.AlbumKeys.Count == 0,
            string.Join(", ", all.Artists));
        t.True("everything off: nothing", tree.Songs(tree.SetEverything(all, on: false)).Count == 0);
    }

    private static void NewAlbums(Check t)
    {
        var songs = Songs();
        var tree = new IpodSelectionTree(songs);
        var byArtist = tree.SetArtists(Linked(), ["Ann"], on: true);
        var byAlbums = tree.SetAlbums(Linked(), [Key(songs, "One"), Key(songs, "Two")], on: true);
        var added = Song("a9", "Ann", "Three");
        var later = new IpodSelectionTree([.. songs, added]);
        t.True("a new album comes along only when its artist is ticked", later.Songs(byArtist).Contains(added.Id) && !later.Songs(byAlbums).Contains(added.Id)
            && later.Ticks(byAlbums).Artist("Ann") == new IpodTickInfo(IpodTick.Some, 2, 3));
    }

    private static void AddedOnTop(Check t)
    {
        using var lib = new MusicLibrary(null);
        lib.AddOrUpdateFromScan(Songs().Select(s => { s.Id = 0; return s; }).ToList());
        var songs = lib.Snapshot().ToList();
        var tree = new IpodSelectionTree(songs);
        var list = lib.CreatePlaylist("Road trip");
        lib.AddToPlaylist(list.Id, songs.Where(s => s.Title is "a1" or "a3").Select(s => s.Id));
        var selection = tree.SetArtists(Linked(), ["Ann"], on: true);
        selection.PlaylistIds = [list.Id];
        var off = tree.SetArtists(selection, ["Ann"], on: false);
        t.True("playlist songs survive an unticked artist", off.PlaylistIds.SequenceEqual([list.Id])
            && IpodSyncSelection.Chosen(lib, IpodSyncMode.Selected, off).Count == 2);
        var (artists, albums) = IpodSyncSelection.AddedFrom(lib, off, tree);
        t.True("…and the artist and albums say where they come from", artists["Ann"] == "2 songs still sync from Road trip"
            && albums[Key(songs, "One")] == "1 song still syncs from Road trip" && artists.Count == 1 && albums.Count == 2, string.Join(" | ", artists.Values.Concat(albums.Values)));
        off.Genres = ["Rock"];
        t.Equal("several sources: the first and how many more", "4 songs still sync from Road trip and 1 more", IpodSyncSelection.AddedFrom(lib, off, tree).Artists["Ann"]);
        t.Equal("a ticked artist has no such line", 0, IpodSyncSelection.AddedFrom(lib, selection, tree).Artists.Count);
    }

    /// <summary>What the old rule chose: an artist also meant songs they are only a guest on.</summary>
    private static HashSet<long> OldRule(List<Track> songs, IpodSelection s) => songs.Where(x =>
        s.Artists.Contains(x.Artist, StringComparer.OrdinalIgnoreCase) || s.Artists.Contains(x.EffectiveAlbumArtist, StringComparer.OrdinalIgnoreCase)
        || s.AlbumKeys.Contains(x.AlbumKey, StringComparer.OrdinalIgnoreCase)).Select(x => x.Id).ToHashSet();

    private static void Upgrades(Check t)
    {
        var songs = Songs();
        var tree = new IpodSelectionTree(songs);
        var keys = tree.AlbumKeys.ToList();
        var same = 0;
        var tried = 0;
        // Every combination of ticked artists (album artists and a guest) and albums.
        string[] names = ["ANN", "Bob", "Guest"];
        for (var bits = 0; bits < 1 << (names.Length + keys.Count); bits++)
        {
            var old = new IpodSelection
            {
                Artists = names.Where((_, i) => (bits >> i & 1) == 1).ToList(),
                AlbumKeys = keys.Where((_, i) => (bits >> (names.Length + i) & 1) == 1).ToList(),
            };
            var now = IpodSelectionUpgrade.Upgrade(songs, old);
            tried++;
            if (now.ArtistsLinked && tree.Songs(now).SetEquals(OldRule(songs, old))) same++;
        }
        t.Equal("older choices: converting never changes which songs are chosen", tried, same);

        var everyAlbum = IpodSelectionUpgrade.Upgrade(songs, new IpodSelection { AlbumKeys = keys });
        t.True("older choices: every album ticked becomes every artist ticked", everyAlbum.AlbumKeys.Count == 0
            && tree.Artists.All(a => tree.Ticks(everyAlbum).Artist(a).Tick == IpodTick.All));
        var guest = IpodSelectionUpgrade.Upgrade(songs, new IpodSelection { Artists = ["Guest"] });
        t.True("older choices: a guest's songs become a dash on those albums", tree.Ticks(guest).Album(Key(songs, "Two")).Tick == IpodTick.Some
            && guest.SongIds.Count == 2);
        t.True("converting twice changes nothing, and an empty library waits", ReferenceEquals(guest, IpodSelectionUpgrade.Upgrade(songs, guest))
            && !IpodSelectionUpgrade.Upgrade([], new IpodSelection { Artists = ["Ann"] }).ArtistsLinked);
    }
}
