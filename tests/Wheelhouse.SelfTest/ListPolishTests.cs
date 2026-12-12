using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// UI polish Top 10, group B: the Now Playing texts and clicks (time, second line, scrolling text, seek hover),
/// click-to-rate stars, and "type to jump" in the song list and browser columns. Plus two playback follow-ups from
/// group A's review. Made-up songs, a fake player, a fake clock and temp folders only.
/// </summary>
public static class ListPolishTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Now Playing clicks, click-to-rate, type to jump:");
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-polish-b-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            NowPlayingRules(t);
            StarRules(t);
            TypeAheadRules(t);
            StartsWithRules(t);
            JumpRules(t);
            SettingsFile(t, folder);
            await InViewModel(t, folder);
            await PlaybackFollowUps(t, folder);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }

    // ---------- Now Playing ----------

    private static void NowPlayingRules(Check t)
    {
        t.True("time click cycles elapsed → remaining → total → elapsed",
            NowPlayingDisplay.Next(NowPlayingTimeMode.Elapsed) == NowPlayingTimeMode.Remaining
            && NowPlayingDisplay.Next(NowPlayingTimeMode.Remaining) == NowPlayingTimeMode.Total
            && NowPlayingDisplay.Next(NowPlayingTimeMode.Total) == NowPlayingTimeMode.Elapsed);
        t.True("line click cycles artist — album → album → year · genre → back",
            NowPlayingDisplay.Next(NowPlayingLineMode.ArtistAlbum) == NowPlayingLineMode.Album
            && NowPlayingDisplay.Next(NowPlayingLineMode.Album) == NowPlayingLineMode.YearGenre
            && NowPlayingDisplay.Next(NowPlayingLineMode.YearGenre) == NowPlayingLineMode.ArtistAlbum);

        t.Equal("elapsed: left time empty", "", NowPlayingDisplay.LeftTime(NowPlayingTimeMode.Elapsed, 83));
        t.Equal("elapsed: right shows the time played", "1:23", NowPlayingDisplay.RightTime(NowPlayingTimeMode.Elapsed, 83, 213));
        t.Equal("remaining: left shows the time played", "1:23", NowPlayingDisplay.LeftTime(NowPlayingTimeMode.Remaining, 83));
        t.Equal("remaining: right shows -time left", "-2:10", NowPlayingDisplay.RightTime(NowPlayingTimeMode.Remaining, 83, 213));
        t.Equal("total: right shows the whole length", "3:33", NowPlayingDisplay.RightTime(NowPlayingTimeMode.Total, 83, 213));
        t.Equal("remaining never below zero", "-0:00", NowPlayingDisplay.RightTime(NowPlayingTimeMode.Remaining, 300, 213));
        t.Equal("a bad position shows 0:00", "0:00", NowPlayingDisplay.LeftTime(NowPlayingTimeMode.Total, double.NaN));

        var song = new Track { Title = "Song", Artist = "Artist", Album = "Album", Year = 1999, Genre = "Rock" };
        t.Equal("line: artist — album", "Artist — Album", NowPlayingDisplay.Line(song, NowPlayingLineMode.ArtistAlbum));
        t.Equal("line: album", "Album", NowPlayingDisplay.Line(song, NowPlayingLineMode.Album));
        t.Equal("line: year · genre", "1999 · Rock", NowPlayingDisplay.Line(song, NowPlayingLineMode.YearGenre));
        t.Equal("line: only a genre", "Rock", NowPlayingDisplay.Line(new Track { Artist = "A", Genre = "Rock" }, NowPlayingLineMode.YearGenre));
        t.Equal("line: no year or genre falls back to artist — album", "Artist — Album",
            NowPlayingDisplay.Line(new Track { Artist = "Artist", Album = "Album" }, NowPlayingLineMode.YearGenre));
        t.Equal("line: no album falls back to the artist", "Artist", NowPlayingDisplay.Line(new Track { Artist = "Artist" }, NowPlayingLineMode.Album));

        t.True("marquee: text that fits doesn't scroll", !NowPlayingDisplay.ShouldScroll(200, 300, true));
        t.True("marquee: text 1 px too long is cut, not scrolled", !NowPlayingDisplay.ShouldScroll(301, 300, true));
        t.True("marquee: long text scrolls when animations are on", NowPlayingDisplay.ShouldScroll(450, 300, true));
        t.True("marquee: never with Windows animations off", !NowPlayingDisplay.ShouldScroll(450, 300, false));
        t.True("marquee: no room measured yet: no scrolling", !NowPlayingDisplay.ShouldScroll(450, 0, true) && !NowPlayingDisplay.ShouldScroll(double.PositiveInfinity, 300, true));
        var steps = NowPlayingDisplay.MarqueeSteps(360, 300);
        var travel = TimeSpan.FromSeconds(60 / NowPlayingDisplay.MarqueeSpeed);
        var p = NowPlayingDisplay.MarqueePause;
        t.True("marquee: pause, scroll, pause, back",
            steps.Count == 5 && steps[0] == (TimeSpan.Zero, 0) && steps[1] == (p, 0) && steps[2] == (p + travel, -60)
            && steps[3] == (p + travel + p, -60) && steps[4] == (p + travel + p + travel, 0), string.Join(" ", steps));
        t.True("marquee: slow enough to read (≤ 40 px a second), rests ≥ 1 s", NowPlayingDisplay.MarqueeSpeed <= 40 && p >= TimeSpan.FromSeconds(1));

        t.True("seek hover: middle of a 200 s song is 1:40", Math.Abs(NowPlayingDisplay.SecondsAt(0.5, 200) - 100) < 1e-9);
        t.True("seek hover: past either end is clamped", NowPlayingDisplay.SecondsAt(-0.2, 200) == 0 && NowPlayingDisplay.SecondsAt(1.4, 200) == 200);
        t.True("seek hover: no length or a bad value gives 0", NowPlayingDisplay.SecondsAt(0.5, 0) == 0 && NowPlayingDisplay.SecondsAt(double.NaN, 200) == 0);
        t.Equal("seek hover label", "1:40", NowPlayingDisplay.SeekPreview(100, 200));
        t.Equal("seek hover label clamped to the song", "3:20", NowPlayingDisplay.SeekPreview(500, 200));
        t.Equal("seek hover: no label without a song length", "", NowPlayingDisplay.SeekPreview(10, 0));
    }

    // ---------- Click-to-rate ----------

    private static void StarRules(Check t)
    {
        t.Equal("click a star on an unrated song: that many stars", 3, StarRatingClick.NewStars(0, 3));
        t.Equal("click another star: changes the rating", 5, StarRatingClick.NewStars(3, 5));
        t.Equal("click the current rating: clears it", 0, StarRatingClick.NewStars(4, 4));
        t.Equal("out-of-range clicks are clamped", 5, StarRatingClick.NewStars(0, 9));
        t.True("star under the mouse: 14 px stars", StarRatingClick.StarAt(0, 14) == 1 && StarRatingClick.StarAt(13.9, 14) == 1
                                                   && StarRatingClick.StarAt(14, 14) == 2 && StarRatingClick.StarAt(69, 14) == 5);
        t.True("star under the mouse: outside the stars is none", StarRatingClick.StarAt(70, 14) == 0 && StarRatingClick.StarAt(-1, 14) == 0
                                                                 && StarRatingClick.StarAt(double.NaN, 14) == 0 && StarRatingClick.StarAt(5, 0) == 0);
    }

    // ---------- Type to jump ----------

    private static void TypeAheadRules(Check t)
    {
        var now = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        var typing = new TypeAhead();
        t.Equal("type: first letter", "b", typing.Add("b", now));
        t.Equal("type: within a second the letters add up", "be", typing.Add("e", now.AddMilliseconds(600)));
        t.Equal("type: still adding (the second counts from the last letter)", "bea", typing.Add("a", now.AddMilliseconds(1500)));
        t.Equal("type: after a longer pause a new text starts", "z", typing.Add("z", now.AddMilliseconds(2600)));
        t.True("type: a space on its own finds nothing (Space stays play/pause)", typing.Add(" ", now.AddSeconds(10)) is null && typing.Text == "");
        t.Equal("type: a space inside a name is kept", "a b", (typing.Add("a", now.AddSeconds(20)), typing.Add(" ", now.AddSeconds(20.2)), typing.Add("b", now.AddSeconds(20.4))).Item3);
        t.True("type: control characters (Backspace, Enter, Esc) are ignored", typing.Add("\b", now.AddSeconds(20.5)) is null && typing.Add("\r", now.AddSeconds(20.5)) is null);
        t.Equal("type: a clock that goes back starts again", "q", typing.Add("q", now));
        typing.Reset();
        t.Equal("type: reset (another list) starts again", "m", typing.Add("m", now.AddMilliseconds(100)));
    }

    private static void StartsWithRules(Check t)
    {
        t.True("starts with: letter case is ignored", LibraryQuery.StartsWithText("Beatles", "bEa"));
        t.True("starts with: accents are compared as in sorting", LibraryQuery.StartsWithText("Beyoncé", "beyonce") == (LibraryQuery.CompareText("Beyoncé", "Beyonce") == 0));
        t.True("starts with: not a match", !LibraryQuery.StartsWithText("Beatles", "bee"));
        t.True("starts with: empty value or text never matches", !LibraryQuery.StartsWithText("", "a") && !LibraryQuery.StartsWithText("abc", "") && !LibraryQuery.StartsWithText(null, "a"));
        t.True("starts with: only symbols never matches", !LibraryQuery.StartsWithText("abc", "!!"));
        t.True("starts with: symbols at the start are skipped, as in sorting", LibraryQuery.StartsWithText("(Live) Song", "live") && LibraryQuery.StartsWithText("...And Justice", "and"));
    }

    private static void JumpRules(Check t)
    {
        var titles = new[] { "Alpha", "The Beach", "Beta", "Gamma", "Gamma Ray", "Zed", "the end", "Éclair", "", "42 Things" };
        var songs = titles.Select((x, i) => new Track { Id = i + 1, Title = x, Artist = i % 2 == 0 ? "The Band" : "Another", Album = "Album " + (char)('A' + i), Genre = i % 3 == 0 ? "Rock" : "Pop" }).ToList();
        string At(IReadOnlyList<Track> list, int i) => i < 0 ? "(none)" : list[i].Title;

        var up = LibraryQuery.Sort(songs, TrackSortColumn.Title, true);
        t.Equal("jump A→Z: \"bea\" finds \"The Beach\" (\"The\" skipped)", "The Beach", At(up, TypeToJump.Find(up, x => x, TrackSortColumn.Title, true, true, "bea")));
        t.Equal("jump A→Z: \"g\" finds the first G", "Gamma", At(up, TypeToJump.Find(up, x => x, TrackSortColumn.Title, true, true, "g")));
        t.Equal("jump A→Z: \"e\" finds \"the end\" or \"Éclair\", whichever sorts first",
            At(up, up.FindIndex(x => LibraryQuery.StartsWithText(LibraryQuery.TitleSortKey(x), "e"))), At(up, TypeToJump.Find(up, x => x, TrackSortColumn.Title, true, true, "e")));
        t.Equal("jump: no match: nothing moves", -1, TypeToJump.Find(up, x => x, TrackSortColumn.Title, true, true, "xyz"));
        t.Equal("jump: blank text: nothing", -1, TypeToJump.Find(up, x => x, TrackSortColumn.Title, true, true, " "));
        t.Equal("jump: empty list: nothing", -1, TypeToJump.Find(Array.Empty<Track>(), x => x, TrackSortColumn.Title, true, true, "a"));
        var down = LibraryQuery.Sort(songs, TrackSortColumn.Title, false);
        t.Equal("jump Z→A: \"g\" finds the first G in list order", "Gamma Ray", At(down, TypeToJump.Find(down, x => x, TrackSortColumn.Title, false, true, "g")));
        var byTime = LibraryQuery.Sort(songs, TrackSortColumn.Time, true);
        t.Equal("jump, sorted by a number column: matched by song name", "The Beach", At(byTime, TypeToJump.Find(byTime, x => x, TrackSortColumn.Time, true, true, "bea")));
        var byArtist = LibraryQuery.Sort(songs, TrackSortColumn.Artist, true);
        t.True("jump by artist: \"ban\" finds a song by \"The Band\"", TypeToJump.Find(byArtist, x => x, TrackSortColumn.Artist, true, true, "ban") is var ai && ai >= 0 && byArtist[ai].Artist == "The Band");

        // Fallback (averyislost typed "lil" for an artist while the list was sorted by name).
        t.Equal("fallback order, sorted by Name: Name, Artist, Album Artist, Album",
            "Title,Artist,AlbumArtist,Album", string.Join(',', TypeToJump.SearchOrder(TrackSortColumn.Title)));
        t.Equal("fallback order, sorted by Album: Album, Artist, Album Artist, Name",
            "Album,Artist,AlbumArtist,Title", string.Join(',', TypeToJump.SearchOrder(TrackSortColumn.Album)));
        t.Equal("fallback order, sorted by Genre: Genre first, then Artist, Album Artist, Album, Name",
            "Genre,Artist,AlbumArtist,Album,Title", string.Join(',', TypeToJump.SearchOrder(TrackSortColumn.Genre)));
        t.Equal("fallback order, sorted by Time (not text): Name first", "Title,Artist,AlbumArtist,Album", string.Join(',', TypeToJump.SearchOrder(TrackSortColumn.Time)));
        t.Equal("fallback order, no sort: Name first", "Title,Artist,AlbumArtist,Album", string.Join(',', TypeToJump.SearchOrder(TrackSortColumn.None)));
        var lib = new List<Track>
        {
            new() { Id = 1, Title = "Life of My Own", Artist = "3 Doors Down", Album = "Away from the Sun" },
            new() { Id = 2, Title = "Bitch I'm Lugubrious", Artist = "Lil Ugly Mane", Album = "Mista Thug Isolation" },
            new() { Id = 3, Title = "Song A", Artist = "Someone", AlbumArtist = "Liliput Band", Album = "Zebra" },
            new() { Id = 4, Title = "Song B", Artist = "Other", Album = "Lilac Days" },
        };
        var byName = LibraryQuery.Sort(lib, TrackSortColumn.Title, true);
        var li = TypeToJump.FindWithFallback(byName, x => x, TrackSortColumn.Title, true, true, "li");
        t.True("fallback: \"li\" sorted by Name still finds the title \"Life of My Own\" in Name", li.Index >= 0 && byName[li.Index].Id == 1 && li.Column == TrackSortColumn.Title);
        var lil = TypeToJump.FindWithFallback(byName, x => x, TrackSortColumn.Title, true, true, "lil");
        t.True("fallback: \"lil\" (no title) finds Lil Ugly Mane in Artist", lil.Index >= 0 && byName[lil.Index].Id == 2 && lil.Column == TrackSortColumn.Artist);
        var lilip = TypeToJump.FindWithFallback(byName, x => x, TrackSortColumn.Title, true, true, "lilip");
        t.True("fallback: no artist → Album Artist", lilip.Index >= 0 && byName[lilip.Index].Id == 3 && lilip.Column == TrackSortColumn.AlbumArtist);
        var lila = TypeToJump.FindWithFallback(byName, x => x, TrackSortColumn.Title, true, true, "lilac");
        t.True("fallback: no artist or album artist → Album", lila.Index >= 0 && byName[lila.Index].Id == 4 && lila.Column == TrackSortColumn.Album);
        var byAlbum = LibraryQuery.Sort(lib, TrackSortColumn.Album, true);
        var songB = TypeToJump.FindWithFallback(byAlbum, x => x, TrackSortColumn.Album, true, true, "song b");
        t.True("fallback: sorted by Album, a title is found last, in Name", songB.Index >= 0 && byAlbum[songB.Index].Id == 4 && songB.Column == TrackSortColumn.Title);
        var none = TypeToJump.FindWithFallback(byName, x => x, TrackSortColumn.Title, true, true, "qqq");
        t.True("fallback: nothing anywhere: no row, the first column named", none is { Index: -1, Column: TrackSortColumn.Title });
        t.Equal("column names for the note", "Name|Artist|Album Artist|Album|Genre|Composer",
            string.Join('|', new[] { TrackSortColumn.Title, TrackSortColumn.Artist, TrackSortColumn.AlbumArtist, TrackSortColumn.Album, TrackSortColumn.Genre, TrackSortColumn.Composer }.Select(TypeToJump.ColumnName)));
        t.Equal("note text", "Artist: lil", new Wheelhouse.Presentation.ViewModels.TypeJumpResult(null, "Artist", "lil").Note.Replace(" (no match)", ""));

        // The halving search agrees with checking every row, for every text column, both directions and many texts.
        var random = new Random(11);
        string Word()
        {
            var w = new string(Enumerable.Range(0, random.Next(1, 6)).Select(_ => (char)('a' + random.Next(0, 6))).ToArray());
            return random.Next(0, 5) switch { 0 => "The " + w, 1 => w.ToUpperInvariant(), 2 => "(" + w + ")", _ => w };
        }
        var many = Enumerable.Range(1, 600).Select(i => new Track { Id = i, Title = Word(), Artist = Word(), AlbumArtist = Word(), Album = Word(), Genre = random.Next(0, 8) == 0 ? "" : Word() }).ToList();
        var prefixes = Enumerable.Range(0, 60).Select(_ => Word().Replace("The ", "").Trim('(', ')')).Concat(["a", "ab", "f", "fff", "z", "the"]).ToList();
        bool agree = true;
        string? firstMismatch = null;
        foreach (var column in new[] { TrackSortColumn.Title, TrackSortColumn.Artist, TrackSortColumn.Album, TrackSortColumn.Genre })
            foreach (var ascending in new[] { true, false })
            {
                var sorted = LibraryQuery.Sort(many, column, ascending);
                foreach (var prefix in prefixes)
                {
                    var fast = TypeToJump.Find(sorted, x => x, column, ascending, true, prefix);
                    var slow = TypeToJump.Find(sorted, x => x, column, ascending, false, prefix);
                    if (fast != slow && agree) { agree = false; firstMismatch = $"{column} {(ascending ? "A→Z" : "Z→A")} \"{prefix}\": {fast} vs {slow} | " + string.Join(" ; ", sorted.Skip(Math.Max(0, slow - 12)).Take(16).Select(x => TypeToJump.KeyFor(x, column))); }
                }
            }
        t.True("jump: the halving search finds the same row as checking every row (4 columns × 2 directions × 66 texts)", agree, firstMismatch);

        var big = Enumerable.Range(0, 100_000).Select(i => new Track { Id = i + 1, Title = $"Song {i:D6}" }).ToList();
        var looks = 0;
        var index = TypeToJump.Find(big, x => { looks++; return x; }, TrackSortColumn.Title, true, true, "Song 07");
        t.True("jump: 100,000 songs sorted by name: found by halving (under 40 looks)", index == 70_000 && looks < 40, $"{index} after {looks} looks");

        var values = new string?[] { null, "The Beatles", "Beck", "Björk", "Abba" };
        t.Equal("browser: \"bea\" finds \"The Beatles\"", 1, TypeToJump.FindValue(values, "bea"));
        t.Equal("browser: \"bec\" finds \"Beck\"", 2, TypeToJump.FindValue(values, "bec"));
        t.Equal("browser: the \"All\" entry never matches", -1, TypeToJump.FindValue(values, "all"));
        t.Equal("browser: no match", -1, TypeToJump.FindValue(values, "q"));
    }

    // ---------- Settings ----------

    private static void SettingsFile(Check t, string folder)
    {
        var fresh = new AppSettings();
        t.True("defaults: remaining time, artist — album (today's look)",
            fresh.NowPlayingTime == NowPlayingTimeMode.Remaining && fresh.NowPlayingLine == NowPlayingLineMode.ArtistAlbum);
        var dir = Directory.CreateDirectory(Path.Combine(folder, "settings")).FullName;
        var store = new SettingsStore(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), """{ "Volume": 0.5 }""");
        t.True("an older settings.json loads with the usual look", store.Load() is { NowPlayingTime: NowPlayingTimeMode.Remaining, NowPlayingLine: NowPlayingLineMode.ArtistAlbum });
        File.WriteAllText(Path.Combine(dir, "settings.json"), """{ "Volume": 0.5, "NowPlayingTime": 9, "NowPlayingLine": -3 }""");
        var odd = store.Load();
        t.True("out-of-range choices in settings.json load as the usual look",
            odd.NowPlayingTime == NowPlayingTimeMode.Remaining && odd.NowPlayingLine == NowPlayingLineMode.ArtistAlbum && odd.Volume == 0.5);
        odd.NowPlayingTime = NowPlayingTimeMode.Total;
        odd.NowPlayingLine = NowPlayingLineMode.YearGenre;
        store.Save(odd);
        t.True("the choices are saved", store.Load() is { NowPlayingTime: NowPlayingTimeMode.Total, NowPlayingLine: NowPlayingLineMode.YearGenre });
    }

    // ---------- In the main view model ----------

    private static MusicLibrary MakeLibrary(string folder)
    {
        var library = new MusicLibrary(null);
        var songs = new List<Track>();
        var names = new[] { "Alpha", "The Beach", "Beta", "Gamma", "Gamma Ray", "Zed" };
        for (var i = 0; i < names.Length; i++)
        {
            var path = Path.Combine(folder, $"song{i}.mp3");
            File.WriteAllBytes(path, [1, 2, 3]);
            songs.Add(new Track
            {
                Path = path, Title = names[i], Artist = i < 3 ? "The Artist" : "Other", AlbumArtist = i < 3 ? "The Artist" : "Other",
                Album = i < 3 ? "First" : "Second", TrackNumber = i + 1, DurationMs = 200_000 + i * 1000, FileSize = 3, Year = 2001, Genre = "Rock",
            });
        }
        library.AddOrUpdateFromScan(songs);
        return library;
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20);
    }

    private static async Task InViewModel(Check t, string folder)
    {
        var media = Directory.CreateDirectory(Path.Combine(folder, "media")).FullName;
        var library = MakeLibrary(media);
        var settingsDir = Path.Combine(folder, "vm-settings");
        var store = new SettingsStore(settingsDir);
        var player = new FakePlayer();
        using var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, new FakeUi(), store.Load(), store);

        // Now Playing: click the time and the second line.
        vm.CycleLineDisplay();
        t.True("nothing playing: clicking the second line changes nothing", vm.NowPlayingLine == NowPlayingLineMode.ArtistAlbum);
        var songs = library.Snapshot().OrderBy(s => s.TrackNumber).ToList();
        vm.PlayFrom(songs, 0, "Everything");
        player.Position = TimeSpan.FromSeconds(83);
        vm.Tick();
        t.True("playing: 1:23 played, -1:57 left (the usual look)", vm.LeftTimeText == "1:23" && vm.RightTimeText == "-1:57", $"{vm.LeftTimeText} {vm.RightTimeText}");
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.CycleTimeCommand.Execute(null);
        t.True("time click: total length on the right", vm.NowPlayingTime == NowPlayingTimeMode.Total && vm.RightTimeText == "3:20" && vm.LeftTimeText == "1:23");
        t.True("time click: the texts are refreshed", changed.Contains(nameof(MainViewModel.RightTimeText)) && changed.Contains(nameof(MainViewModel.LeftTimeText)));
        vm.CycleTimeCommand.Execute(null);
        t.True("time click again: elapsed on the right, left empty", vm.RightTimeText == "1:23" && vm.LeftTimeText == "");
        t.Equal("time choice remembered in settings.json", NowPlayingTimeMode.Elapsed, new SettingsStore(settingsDir).Load().NowPlayingTime);
        player.Position = TimeSpan.FromSeconds(90);
        changed.Clear();
        vm.Tick();
        t.True("time moves on: the clickable time follows", vm.RightTimeText == "1:30" && changed.Contains(nameof(MainViewModel.RightTimeText)));

        t.Equal("second line: artist — album", "The Artist — First", vm.NowSubtitle);
        vm.CycleLineCommand.Execute(null);
        t.Equal("line click: album", "First", vm.NowSubtitle);
        vm.CycleLineCommand.Execute(null);
        t.Equal("line click: year · genre", "2001 · Rock", vm.NowSubtitle);
        t.Equal("line choice remembered in settings.json", NowPlayingLineMode.YearGenre, new SettingsStore(settingsDir).Load().NowPlayingLine);
        vm.CycleLineCommand.Execute(null);
        t.Equal("line click: back to artist — album", "The Artist — First", vm.NowSubtitle);

        // Type to jump in the song list (browser view, all songs).
        vm.ShowBrowserCommand.Execute(null);
        await WaitFor(() => vm.Tracks.Count == 6);
        await vm.WhenRefreshed;
        vm.SortBy(TrackSortColumn.Title);
        await WaitFor(() => vm.Tracks.Count == 6 && vm.Tracks[0].Title == "Alpha");
        await vm.WhenRefreshed;
        t.Equal("song list jump: \"bea\" finds \"The Beach\"", "The Beach", (await vm.FindRowAsync("bea"))?.Title);
        t.Equal("song list jump: \"g\" finds the first G", "Gamma", (await vm.FindRowAsync("g"))?.Title);
        t.True("song list jump: no match finds nothing", await vm.FindRowAsync("q") is null);
        // A sort change whose list hasn't arrived yet: the search follows the list on screen, not the new setting.
        vm.Settings.SortAscending = false;
        t.Equal("song list jump: a newer sort direction not yet shown doesn't change the search", "Gamma", (await vm.FindRowAsync("g"))?.Title);
        vm.Settings.SortColumn = TrackSortColumn.Artist;
        t.Equal("song list jump: a newer sort column not yet shown doesn't change the search", "The Beach", (await vm.FindRowAsync("bea"))?.Title);
        vm.Settings.SortColumn = TrackSortColumn.Title;
        vm.Settings.SortAscending = true;
        vm.SortBy(TrackSortColumn.Title);   // Z→A
        await WaitFor(() => vm.Tracks.Count == 6 && vm.Tracks[0].Title == "Zed");
        await vm.WhenRefreshed;
        t.Equal("song list jump, Z→A: \"g\" finds the first G in the list", "Gamma Ray", (await vm.FindRowAsync("g"))?.Title);
        vm.SortBy(TrackSortColumn.Artist);
        await WaitFor(() => vm.Tracks.Count == 6 && vm.Tracks[0].Artist == "The Artist");
        await vm.WhenRefreshed;
        t.Equal("song list jump by artist: \"o\" finds the first \"Other\" song", "Other", (await vm.FindRowAsync("o"))?.Artist);
        t.True("song list jump by artist: \"art\" finds \"The Artist\"", (await vm.FindRowAsync("art"))?.Artist == "The Artist");

        // The browser's Artists column.
        await WaitFor(() => vm.ArtistColumn.Count > 1);
        t.Equal("browser jump: \"art\" finds \"The Artist\"", "The Artist", (await vm.FindBrowserItemAsync(vm.ArtistColumn, "art"))?.Value);
        t.True("browser jump: no match finds nothing", await vm.FindBrowserItemAsync(vm.ArtistColumn, "zz") is null);

        // Click-to-rate: one row, the selection left as it is.
        var rows = vm.Tracks;
        var selected = rows[0];
        var clicked = rows[2];
        vm.SelectedRows = new List<object> { selected };
        await vm.RateRowAsync(clicked, 4);
        await WaitFor(() => clicked.Stars == 4);
        t.True("star click: that song gets 4 stars", library.Get(clicked.Id)!.Stars == 4 && clicked.Stars == 4);
        t.True("star click: the selected song is untouched and stays selected",
            library.Get(selected.Id)!.Stars == 0 && vm.SelectedRows.Count == 1 && ReferenceEquals(vm.SelectedRows[0], selected));
        t.True("star click: can be undone (the Rating menu's edit)", vm.UndoCommand.CanExecute(null));
        await vm.RateRowAsync(clicked, 2);
        await WaitFor(() => clicked.Stars == 2);
        t.Equal("star click on another star: changes the rating", 2, library.Get(clicked.Id)!.Stars);
        await vm.RateRowAsync(clicked, 2);
        await WaitFor(() => clicked.Stars == 0);
        t.Equal("star click on the current rating: clears it", 0, library.Get(clicked.Id)!.Stars);
        await vm.RateRowAsync(clicked, 0);
        await vm.RateRowAsync(null, 3);
        t.True("star click outside the stars, or no row: nothing changes", library.Get(clicked.Id)!.Stars == 0);
        t.True("star click: never starts playback", player.Played.Count == 1);
    }

    // ---------- Playback follow-ups from group A's review ----------

    private static async Task PlaybackFollowUps(Check t, string folder)
    {
        var media = Directory.CreateDirectory(Path.Combine(folder, "follow-ups")).FullName;
        var library = MakeLibrary(media);

        // (a) A device drops out at 1:50; the held song is moved to 2:00 and left with Next: 1:50 was really heard.
        {
            var store = new SettingsStore(Path.Combine(folder, "follow-a"));
            var player = new FakePlayer();
            using var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, new FakeUi(), store.Load(), store);
            var songs = library.Snapshot().OrderBy(s => s.TrackNumber).ToList();
            var plays = library.Get(songs[0].Id)!.PlayCount;
            vm.PlayFrom(songs, 0, "Everything");
            player.Position = TimeSpan.FromSeconds(110);
            player.DropDevice();
            vm.SeekTo(120);
            vm.Next();
            t.True("held song moved forward then left: the 1:50 heard before the drop-out still counts as a play",
                library.Get(songs[0].Id)!.PlayCount == plays + 1, library.Get(songs[0].Id)!.PlayCount.ToString());
        }

        // (b) A device failure reported while music goes on: no message.
        {
            var store = new SettingsStore(Path.Combine(folder, "follow-b"));
            var player = new FakePlayer();
            using var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, new FakeUi(), store.Load(), store);
            var songs = library.Snapshot().OrderBy(s => s.TrackNumber).ToList();
            vm.PlayFrom(songs, 0, "Everything");
            vm.Activity = null;
            player.RaiseDeviceError(songs[0].Id);
            t.True("device failure while still playing: no message, still playing, same song",
                vm.Activity is null && vm.IsPlaying && vm.NowPlayingId == songs[0].Id, vm.Activity);
        }
        await Task.CompletedTask;
    }
}
