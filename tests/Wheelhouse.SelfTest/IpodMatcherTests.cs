using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>Match key, tag hash, audio key and the matcher (made-up songs only).</summary>
public static class IpodMatcherTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("iPod song facts and matcher:");
        Keys(t);
        Hashes(t);
        Matching(t);
        Duplicates(t);
    }

    private static Track Song(long id, string title = "Song", string artist = "Artist", string album = "Album", long ms = 200_000) =>
        new() { Id = id, Path = $@"C:\fake\{id}.mp3", Title = title, Artist = artist, Album = album, DurationMs = ms, Format = AudioFormat.Mp3, SampleRate = 44100, Bitrate = 192 };

    private static IpodTrack OnIpod(uint id, string? title = "Song", string? artist = "Artist", string? album = "Album", uint ms = 200_000)
    {
        var strings = new Dictionary<int, string>();
        if (title is not null) strings[MhodType.Title] = title;
        if (artist is not null) strings[MhodType.Artist] = artist;
        if (album is not null) strings[MhodType.Album] = album;
        return new IpodTrack { TrackId = id, LengthMs = ms, Strings = strings };
    }

    private static void Keys(Check t)
    {
        t.Equal("match key: case and spacing folded", IpodSongFacts.MatchKey("Song", "Artist", "Album"),
            IpodSongFacts.MatchKey("  SONG ", "artist", "ALBUM"));
        t.Equal("match key: inner whitespace collapsed", IpodSongFacts.MatchKey("a b", "", ""), IpodSongFacts.MatchKey("A \t  B", null, null));
        t.Equal("match key: full-width letters", IpodSongFacts.MatchKey("Song", "", ""), IpodSongFacts.MatchKey("\uFF33\uFF4F\uFF4E\uFF47", "", ""));
        t.True("match key: different parts differ", IpodSongFacts.MatchKey("a", "b", "c") != IpodSongFacts.MatchKey("a", "c", "b"));
        t.Equal("audio key", "Mp3|44100|192|200", IpodSongFacts.AudioKey(Song(1)));
        var u = IpodSongFacts.ToUpdate(new Track { Title = "T", Artist = "A", Year = 1999, TrackNumber = 2, Compilation = true, SoundCheckDb = -2.5 }, 77);
        t.True("ToUpdate: tags and Sound Check", u.TrackId == 77 && u.Title == "T" && u.Artist == "A" && u.Year == 1999
            && u.TrackNumber == 2 && u.Compilation == true && u.NormalizationGainDb == -2.5 && !u.ClearNormalization);
        t.True("ToUpdate: no Sound Check clears it", IpodSongFacts.ToUpdate(new Track { Title = "T" }, 1).ClearNormalization);
    }

    private static void Hashes(Check t)
    {
        var baseHash = IpodSongFacts.TagHash(Song(1));
        t.Equal("tag hash is stable", baseHash, IpodSongFacts.TagHash(Song(1)));
        var changes = new (string Name, Action<Track> Edit)[]
        {
            ("title", s => s.Title = "Other"), ("artist", s => s.Artist = "X"), ("album", s => s.Album = "X"),
            ("album artist", s => s.AlbumArtist = "X"), ("genre", s => s.Genre = "X"), ("composer", s => s.Composer = "X"),
            ("sort title", s => s.SortTitle = "X"), ("sort artist", s => s.SortArtist = "X"), ("sort album", s => s.SortAlbum = "X"),
            ("sort album artist", s => s.SortAlbumArtist = "X"), ("year", s => s.Year = 2000), ("track number", s => s.TrackNumber = 4),
            ("track count", s => s.TrackCount = 4), ("disc number", s => s.DiscNumber = 2), ("disc count", s => s.DiscCount = 2),
            ("compilation", s => s.Compilation = true), ("Sound Check", s => s.SoundCheckDb = -1.5),
        };
        foreach (var (name, edit) in changes)
        {
            var s = Song(1);
            edit(s);
            t.True($"tag hash changes with {name}", IpodSongFacts.TagHash(s) != baseHash);
        }
        var x = Song(1); x.Title = "a\u001fb"; x.Artist = "c";
        var y = Song(1); y.Title = "a"; y.Artist = "b\u001fc";
        t.True("tag hash: values containing the separator don't collide", IpodSongFacts.TagHash(x) != IpodSongFacts.TagHash(y));
        var unsent = Song(1);
        unsent.PlayCount = 9; unsent.Rating = 60; unsent.Path = @"C:\elsewhere\x.mp3"; unsent.SkipCount = 2; unsent.LastPlayedUtc = DateTime.UtcNow;
        t.Equal("tag hash ignores plays, rating, path", baseHash, IpodSongFacts.TagHash(unsent));
    }

    private static void Matching(Check t)
    {
        var exact = IpodMatcher.Match([Song(1)], [OnIpod(10)]);
        t.True("exact match is linked", exact.Linked.Count == 1 && exact.Linked[0].Track.Id == 1 && exact.Linked[0].Ipod.TrackId == 10
            && exact.NotInLibrary.Count == 0 && exact.Ambiguous.Count == 0);
        var loose = IpodMatcher.Match([Song(1)], [OnIpod(10, "  \uFF33\uFF4F\uFF4E\uFF47 ", "ARTIST", "album")]);
        t.Equal("case, space and width differences still match", 1, loose.Linked.Count);
        t.Equal("2.0 s apart matches", 1, IpodMatcher.Match([Song(1)], [OnIpod(10, ms: 202_000)]).Linked.Count);
        var far = IpodMatcher.Match([Song(1)], [OnIpod(10, ms: 202_500)]);
        t.True("2.5 s apart doesn't match", far.Linked.Count == 0 && far.NotInLibrary.Count == 1);
        t.Equal("different song is not in library", 1, IpodMatcher.Match([Song(1)], [OnIpod(10, "Else")]).NotInLibrary.Count);
        var none = IpodMatcher.Match([Song(1)], []);
        t.True("empty iPod gives nothing", none.Linked.Count + none.NotInLibrary.Count + none.Ambiguous.Count == 0);
        var blank = IpodMatcher.Match([Song(1, "Song", "", "")], [OnIpod(10, "Song", null, null)]);
        t.Equal("missing iPod strings count as empty", 1, blank.Linked.Count);
    }

    private static void Duplicates(Check t)
    {
        var two = IpodMatcher.Match([Song(1), Song(2, ms: 201_000)], [OnIpod(10)]);
        t.True("two library candidates: ambiguous", two.Ambiguous.Count == 1 && two.Ambiguous[0].Candidates.Count == 2 && two.Linked.Count == 0);
        var dupes = IpodMatcher.Match([Song(1)], [OnIpod(10), OnIpod(11)]);
        t.True("duplicate iPod copies: both ambiguous", dupes.Ambiguous.Count == 2 && dupes.Linked.Count == 0
            && dupes.Ambiguous.All(a => a.Candidates.Single().Id == 1));
        var mixed = IpodMatcher.Match([Song(1), Song(2, "Other")], [OnIpod(10), OnIpod(11), OnIpod(12, "Other")]);
        t.True("other songs still link beside duplicates", mixed.Linked.Count == 1 && mixed.Linked[0].Track.Id == 2 && mixed.Ambiguous.Count == 2);
    }
}
