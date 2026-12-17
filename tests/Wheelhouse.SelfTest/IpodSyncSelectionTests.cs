using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>"What to sync" selection and the picker's totals, on a made-up library with no store.</summary>
public static class IpodSyncSelectionTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("iPod sync selection:");
        using var lib = new MusicLibrary(null);
        lib.AddOrUpdateFromScan(
        [
            Song("a1", "Pink Floyd", "Wish You Were Here", "Rock", 1000),
            Song("a2", "Pink Floyd", "Wish You Were Here", "Rock", 2000),
            Song("b1", "The Beatles", "Abbey Road", "Rock", 4000),
            Song("c1", "Daft Punk", "Discovery", "Electronic", 8000),
            Song("d1", "Guest", "Mix Album", "Pop", 16000, albumArtist: "Various Artists", compilation: true),
        ]);
        var ids = lib.Snapshot().ToDictionary(x => x.Title, x => x.Id);
        var all = new IpodSelection();

        t.Equal("entire library: every track", 5, IpodSyncSelection.Chosen(lib, IpodSyncMode.EntireLibrary, all).Count);
        t.Equal("selected with nothing ticked: nothing", 0, IpodSyncSelection.Chosen(lib, IpodSyncMode.Selected, all).Count);
        Lists(t, lib, ids);
        Playlists(t, lib, ids);
        Picker(t, lib);
    }

    private static Track Song(string title, string artist, string album, string genre, long size, string albumArtist = "", bool compilation = false) => new()
    {
        Path = $@"C:\fake\{title}.mp3", Title = title, Artist = artist, Album = album, Genre = genre, FileSize = size,
        AlbumArtist = albumArtist, Compilation = compilation, DurationMs = 200_000, Format = AudioFormat.Mp3,
    };

    private static IReadOnlySet<long> Pick(MusicLibrary lib, IpodSelection sel) => IpodSyncSelection.Chosen(lib, IpodSyncMode.Selected, sel);

    private static void Lists(Check t, MusicLibrary lib, Dictionary<string, long> ids)
    {
        var byArtist = Pick(lib, new IpodSelection { Artists = ["pink floyd"] });
        t.True("artist, case-insensitive", byArtist.SetEquals([ids["a1"], ids["a2"]]));
        t.True("artist also matches album artist", Pick(lib, new IpodSelection { Artists = ["Various Artists"] }).SetEquals([ids["d1"]]));
        t.Equal("an artist who is only a guest has no songs of their own", 0, Pick(lib, new IpodSelection { Artists = ["Guest"], ArtistsLinked = true }).Count);
        t.True("older choices: that guest's songs are still chosen", Pick(lib, new IpodSelection { Artists = ["Guest"] }).SetEquals([ids["d1"]]));
        t.True("single songs", Pick(lib, new IpodSelection { SongIds = [ids["a2"], 9999], ArtistsLinked = true }).SetEquals([ids["a2"]]));
        t.True("genre", Pick(lib, new IpodSelection { Genres = ["ROCK"] }).SetEquals([ids["a1"], ids["a2"], ids["b1"]]));
        var albumKey = lib.Get(ids["c1"])!.AlbumKey;
        t.True("album key", Pick(lib, new IpodSelection { AlbumKeys = [albumKey] }).SetEquals([ids["c1"]]));
        var union = Pick(lib, new IpodSelection { Artists = ["Pink Floyd"], Genres = ["Rock"], AlbumKeys = [lib.Get(ids["a1"])!.AlbumKey] });
        t.Equal("union counts a song once", 3, union.Count);
        var missing = Pick(lib, new IpodSelection { PlaylistIds = [9999], Artists = ["Nobody"], Genres = ["Polka"], AlbumKeys = ["x\u001fy"] });
        t.Equal("missing selections are ignored", 0, missing.Count);
    }

    private static void Playlists(Check t, MusicLibrary lib, Dictionary<string, long> ids)
    {
        var plain = lib.CreatePlaylist("Mine");
        lib.AddToPlaylist(plain.Id, [ids["a1"], ids["c1"]]);
        t.True("regular playlist", Pick(lib, new IpodSelection { PlaylistIds = [plain.Id] }).SetEquals([ids["a1"], ids["c1"]]));
        var smart = lib.CreatePlaylist("Pop", new SmartRules { Rules = { new SmartRule(SmartField.Genre, SmartOperator.Is, "Pop") } });
        var sel = new IpodSelection { PlaylistIds = [plain.Id, smart.Id] };
        t.Equal("playlists union counts a song once", 3, Pick(lib, sel).Count);
        lib.Update([ids["b1"]], x => x.Genre = "Pop");
        t.Equal("smart playlist is evaluated live", 4, Pick(lib, sel).Count);

        var limited = lib.CreatePlaylist("Some", new SmartRules
        {
            Rules = { new SmartRule(SmartField.Duration, SmartOperator.AtLeast, "1") }, Limit = 2, LimitOrder = SmartLimitOrder.Random,
        });
        var limitedSel = new IpodSelection { PlaylistIds = [limited.Id] };
        var first = Pick(lib, limitedSel);
        t.Equal("random-limit smart playlist keeps its limit", 2, first.Count);
        t.True("random-limit smart playlist gives the same songs twice", first.SetEquals(Pick(lib, limitedSel)));
    }

    private static void Picker(Check t, MusicLibrary lib)
    {
        var sel = new IpodSelection { Artists = ["Pink Floyd"], Genres = ["Electronic"] };
        var rows = IpodSyncSelection.PickerRows(lib, sel);
        var floyd = rows.Artists.Single(r => r.Key == "Pink Floyd");
        t.True("artist row: ticked, 2 songs, 3000 bytes", floyd.Tick.Tick == IpodTick.All && floyd.Songs == 2 && floyd.Bytes == 3000);
        t.True("artist rows sorted by label", rows.Artists.Select(r => r.Label).SequenceEqual(rows.Artists.Select(r => r.Label).Order(StringComparer.CurrentCultureIgnoreCase)));
        t.True("artist not ticked stays unticked", !rows.Artists.Single(r => r.Key == "Daft Punk").Ticked);
        t.True("genre row", rows.Genres.Single(r => r.Key == "Electronic") is { Ticked: true, Songs: 1, Bytes: 8000 });
        t.Equal("album rows", 4, rows.Albums.Count);
        t.True("playlist rows include smart flag", rows.Playlists.Any(r => r.IsSmart) && rows.Playlists.Count == lib.Playlists.Count);

        var chosen = IpodSyncSelection.Chosen(lib, IpodSyncMode.Selected, sel);
        t.Equal("totals: songs counted once", (3, 11000L), IpodSyncSelection.Totals(lib, chosen));
        t.Equal("totals: nothing", (0, 0L), IpodSyncSelection.Totals(lib, new HashSet<long>()));
    }
}
