using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.SelfTest;

/// <summary>The library views (Artists, Albums, Genres, Recently Added): made-up songs, fakes and temp folders only.</summary>
public static class LibraryViewsTests
{
    private static readonly DateTime Day = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    public static void Run(Check t) => OneThread.Run(() => RunAsync(t));

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Library views (Artists, Albums, Genres, Recently Added):");
        FirstGenre(t);
        Newest(t);
        await RecentInViewModel(t);
        await OpeningLists(t);
        AlbumTiles(t);
        Layout(t);
        Rows(t);
        Offsets(t);
        PageBehaviour(t);
        await PageInViewModel(t);
        Artists(t);
        Genres(t);
        Speed(t);
    }

    /// <summary>50,000 songs, 5,000 albums, 1,500 artists, 30 genres.</summary>
    internal static List<Track> BigLibrary() => Enumerable.Range(0, 50_000).Select(i =>
    {
        var album = i / 10;
        return Song(i + 1, $"Artist {album % 1500:0000}", $"Album {album:0000}", i % 10 + 1, genre: $"Genre {album % 30:00}", year: 1960 + album % 60);
    }).ToList();

    private static void Speed(Check t)
    {
        var songs = BigLibrary();
        LibraryPageData.Build(LibraryPageKind.Albums, songs, "");   // the first run also fills the songs' sort keys
        var books = BigLibrary();
        foreach (var b in books) b.KindChoice = MediaKind.Audiobook;
        foreach (var kind in Enum.GetValues<LibraryPageKind>())
        {
            if (kind == LibraryPageKind.Audiobooks) LibraryPageData.Build(kind, songs = books, "");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var data = LibraryPageData.Build(kind, songs, "");
            t.Timed($"50,000 songs: {kind}", watch.ElapsedMilliseconds, 500);
            var page = new LibraryPageViewModel(kind, "", s => new TrackRowViewModel(s), (_, _, _) => { });
            page.Show(data);
            watch.Restart();
            page.Toggle(page.Tiles[page.Tiles.Count / 2]);
            t.Timed($"50,000 songs: opening in {kind}", watch.ElapsedMilliseconds, 50);
            watch.Restart();
            page.SetWidth(700);
            t.Timed($"50,000 songs: resizing {kind}", watch.ElapsedMilliseconds, 50);
        }
        var recent = System.Diagnostics.Stopwatch.StartNew();
        LibraryQuery.RecentlyAdded(songs);
        t.Timed("50,000 songs: Recently Added", recent.ElapsedMilliseconds, 500);
    }

    internal static Track Song(long id, string artist, string album, int number, string title = "", string genre = "",
        int year = 0, int disc = 0, DateTime? added = null) => new()
    {
        Id = id, Path = $@"C:\made-up\{artist}\{album}\{disc}-{number} {id}.mp3", Title = title.Length > 0 ? title : $"Song {id}",
        Artist = artist, AlbumArtist = artist, Album = album, TrackNumber = number, DiscNumber = disc, Genre = genre,
        Year = year, DurationMs = 200_000, FileSize = 1000, DateAddedUtc = added ?? Day,
    };

    private static void FirstGenre(Check t)
    {
        t.Equal("genre: the first of several", "Hip hop", GenreText.First("Hip hop; Reggae; Rock"));
        t.Equal("genre: a slash isn't a separator", "R&B/Soul", GenreText.First(" R&B/Soul "));
        t.Equal("genre: none", "", GenreText.First(null));
    }

    /// <summary>A main view model over made-up songs, with a fake player and window, and its settings in a temp folder.</summary>
    internal sealed class Rig : IDisposable
    {
        public MusicLibrary Library { get; } = new(null);
        public FakeUi Ui { get; } = new();
        public MainViewModel Vm { get; }
        private readonly string _work = Path.Combine(Path.GetTempPath(), "wheelhouse-views-" + Guid.NewGuid().ToString("N")[..8]);

        /// <param name="editor">Null = one that writes to the (empty) files.</param>
        public Rig(IEnumerable<Track> songs, Func<MusicLibrary, TagEditor>? editor = null)
        {
            Directory.CreateDirectory(_work);
            foreach (var (song, i) in songs.Select((s, i) => (s, i)).ToList())
            {
                song.Path = Path.Combine(_work, $"{i}.mp3");   // an empty file: a song whose file is missing isn't played
                File.WriteAllBytes(song.Path, []);
                Library.AddOrUpdateFromScan([song]);
            }
            var store = new SettingsStore(_work);
            Vm = new MainViewModel(Library, new LibraryScanner(Library), editor?.Invoke(Library) ?? new TagEditor(Library), new FakePlayer(), Ui, store.Load(), store);
        }

        public SourceItem Source(SourceKind kind) => Vm.LibrarySources.Single(s => s.Kind == kind);

        public async Task Show(SourceKind kind)
        {
            Vm.SelectedSource = Source(kind);
            await Vm.WhenRefreshed;
        }

        public void Dispose()
        {
            Vm.Dispose();
            try { Directory.Delete(_work, true); } catch (IOException) { /* temp */ }
        }
    }

    private static async Task RecentInViewModel(Check t)
    {
        using var rig = new Rig([
            Song(0, "Zed", "Old", 1, "Beta", added: Day), Song(0, "Zed", "Old", 2, "Alpha", added: Day),
            Song(0, "Amy", "New", 1, "Delta", added: Day.AddDays(1)), Song(0, "Amy", "New", 2, "Carol", added: Day.AddDays(1))]);
        var vm = rig.Vm;
        string Titles() => string.Join(",", vm.Tracks.Select(r => r.Title));

        t.Equal("sidebar: Music and the views under it", "Music,Artists,Albums,Genres,Recently Added,Audiobooks,Podcasts",
            string.Join(",", vm.LibrarySources.Select(s => s.Name)));
        t.True("sidebar: Music's views are in the Library list and indented; Music, Audiobooks and Podcasts aren't",
            vm.LibrarySources.All(s => s.Group == "Library") && vm.LibrarySources.Skip(1).Take(4).All(s => s.IsNested) && !vm.MusicSource.IsNested && vm.LibrarySources.Skip(5).All(s => !s.IsNested));
        t.True("sidebar: Wheelhouse starts on Music", vm.IsMusicSource);

        vm.ShowBrowserCommand.Execute(null);
        vm.SortBy(TrackSortColumn.Title);
        await vm.WhenRefreshed;
        t.Equal("recent: Music is sorted by name first", "Alpha,Beta,Carol,Delta", Titles());

        await rig.Show(SourceKind.RecentlyAdded);
        t.Equal("recent: opens newest album first, whatever Music is sorted by", "Delta,Carol,Beta,Alpha", Titles());
        t.True("recent: no column is marked as sorted", vm.SortColumn == TrackSortColumn.None);
        vm.SortBy(TrackSortColumn.Title);
        await vm.WhenRefreshed;
        t.Equal("recent: a column click sorts it", "Alpha,Beta,Carol,Delta", Titles());
        vm.SortBy(TrackSortColumn.Title);
        await vm.WhenRefreshed;
        t.Equal("recent: a second click turns it around", "Delta,Carol,Beta,Alpha", Titles());
        t.True("recent: Music's saved sort is untouched", vm.Settings is { SortColumn: TrackSortColumn.Title, SortAscending: true });

        await rig.Show(SourceKind.Music);
        t.True("recent: Music still has its own sort", vm.SortColumn == TrackSortColumn.Title && vm.SortAscending);
        await rig.Show(SourceKind.RecentlyAdded);
        t.True("recent: coming back starts in its own order again", vm.SortColumn == TrackSortColumn.None && Titles() == "Delta,Carol,Beta,Alpha");

        vm.SearchText = "zed";
        vm.Refresh();   // the search box waits 180 ms; the test doesn't
        await vm.WhenRefreshed;
        t.Equal("recent: search looks within it", "Beta,Alpha", Titles());
        vm.ShowCoverFlowCommand.Execute(null);
        t.True("recent: the Cover Flow button goes to Music", vm.IsMusicSource);
    }

    /// <summary>Cover Flow, its albums and the browser open at the playing song if they have it, else at the top.</summary>
    private static async Task OpeningLists(Check t)
    {
        using var rig = new Rig([
            Song(0, "Amy", "First", 1, "Alpha", genre: "Jazz"), Song(0, "Zed", "Last", 1, "Beta", genre: "Rock"), Song(0, "Zed", "Last", 2, "Gamma", genre: "Rock")]);
        var vm = rig.Vm;
        // Where each opened list starts (a title, or "top"), with the number of songs already in it.
        var opened = new List<string>();
        vm.ListOpened += (_, id) => opened.Add($"{(id is null ? "top" : vm.Tracks.Single(r => r.Id == id).Title)} of {vm.Tracks.Count}");
        string Opened() { var all = string.Join(",", opened); opened.Clear(); return all; }
        void Center(string album) => vm.CoverFlowIndex = vm.Albums.ToList().FindIndex(a => a.Title == album);
        await vm.WhenRefreshed;
        opened.Clear();

        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: with nothing playing the browser starts at the top", "top of 3", Opened());
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        Center("First");
        opened.Clear();

        vm.PlayAlbumCommand.Execute(vm.Albums.Single(a => a.Title == "Last"));
        vm.NextCommand.Execute(null);
        t.Equal("opening: a new song leaves the list where it is", "", Opened());
        Center("Last");
        t.Equal("opening: the playing album starts at the playing song", "Gamma of 2", Opened());
        Center("First");
        t.Equal("opening: another album starts at its top", "top of 1", Opened());
        Center("Last");
        opened.Clear();

        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: the browser starts at the playing song, in the full list", "Gamma of 3", Opened());
        vm.Refresh();
        await vm.WhenRefreshed;
        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: a later refresh leaves the browser's list where it is", "", Opened());
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: Cover Flow starts at the playing song", "Gamma of 2", Opened());
        vm.Refresh();
        await vm.WhenRefreshed;
        t.Equal("opening: a later refresh leaves Cover Flow's list where it is", "", Opened());
        vm.ShowBrowserCommand.Execute(null);
        vm.Refresh();   // a newer refresh takes over before the switch's own is shown
        await vm.WhenRefreshed;
        t.Equal("opening: also when another refresh takes over", "Gamma of 3", Opened());

        // Cover Flow opens on the playing album, whichever one was in the middle before; a refresh then leaves it alone.
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        Center("First");
        vm.Refresh();
        await vm.WhenRefreshed;
        t.Equal("opening: a refresh keeps the album in the middle", "First", vm.CenterAlbum?.Title);
        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;
        opened.Clear();
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: Cover Flow opens on the playing album", "Last, Gamma of 2", $"{vm.CenterAlbum?.Title}, {Opened()}");
        vm.SearchText = "Alpha";
        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: … unless the search leaves it out", "First", vm.CenterAlbum?.Title);
        vm.SearchText = "";
        vm.Refresh();
        await vm.WhenRefreshed;

        await rig.Show(SourceKind.RecentlyAdded);
        opened.Clear();
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("opening: Cover Flow from another page too", "Gamma of 2", Opened());
        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;

        // The window changes once: it isn't told of the new view until that view's songs are there.
        var songsWhenTold = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.ShowBrowser)) songsWhenTold.Add($"{vm.ShowBrowser} {vm.Tracks.Count}"); };
        vm.ShowCoverFlowCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("switching: Cover Flow appears with its album's songs", "False 2", string.Join(",", songsWhenTold));
        songsWhenTold.Clear();
        vm.ShowBrowserCommand.Execute(null);
        await vm.WhenRefreshed;
        t.Equal("switching: the browser appears with the full list", "True 3", string.Join(",", songsWhenTold));
        songsWhenTold.Clear();
        vm.ShowCoverFlowCommand.Execute(null);
        vm.SelectedSource = rig.Source(SourceKind.Albums);   // left before the switch was shown
        await vm.WhenRefreshed;
        t.True("switching: leaving Music meanwhile still tells of the mode", songsWhenTold.Count > 0 && vm.IsCoverFlowMode && !vm.ShowBrowser);
    }

    private static void AlbumTiles(Check t)
    {
        var songs = new[]
        {
            Song(1, "The Band", "Later", 1, year: 1975), Song(2, "The Band", "Early", 1, year: 1970),
            Song(3, "Amy", "Solo", 1), Song(4, "Amy", "Solo", 2, "Needle"), Song(5, "", "", 1),
        };
        var data = LibraryPageData.Build(LibraryPageKind.Albums, songs, "");
        t.Equal("albums: by artist, then year; unknown last", "Solo,Early,Later,Unknown Album", string.Join(",", data.Tiles.Select(a => a.Title)));
        t.Equal("albums: the second line is the artist", "Amy", data.Tiles[0].Subtitle);
        t.Equal("albums: status line", "4 albums, 5 songs", data.Status);
        var found = LibraryPageData.Build(LibraryPageKind.Albums, songs, "needle");
        t.True("albums: search keeps albums with a match, and only their matching songs",
            found.Tiles.Count == 1 && found.Tiles[0].Album!.Group.Tracks.Single().Id == 4);
        t.Equal("albums: nothing matches", 0, LibraryPageData.Build(LibraryPageKind.Albums, songs, "zzz").Tiles.Count);
        t.Equal("jump: artist first", 1, LibraryTile.Find(data.Tiles, "ban"));   // "The" is skipped
        t.Equal("jump: then album", 2, LibraryTile.Find(data.Tiles, "lat"));
        t.Equal("jump: no match", -1, LibraryTile.Find(data.Tiles, "zzz"));
    }

    private static void Layout(Check t)
    {
        t.Equal("layout: a 1000 px page has 5 columns", new TileLayout(5, 174, 20, 24), TileLayout.Page(1000));
        t.Equal("layout: a narrow page has one tile, not a giant one", new TileLayout(1, 216, 20, 24), TileLayout.Page(300));
        t.Equal("layout: no width yet", 1, TileLayout.Page(0).Columns);
        t.Equal("layout: covers inside a panel are smaller", new TileLayout(7, 116, 16, 44), TileLayout.Panel(1000));
        var fits = Enumerable.Range(200, 3000).All(w =>
        {
            var l = TileLayout.Page(w);
            return 2 * l.Side + l.Columns * l.TileWidth + (l.Columns - 1) * l.Gap <= w;
        });
        t.True("layout: tiles never go past the edge", fits);
    }

    private static string Shape(IEnumerable<PageRow> rows) => string.Join(" ", rows.Select(r => r switch
    {
        TileRow tiles => $"T{tiles.Level}x{tiles.Tiles.Count}",
        PanelTopRow => "[",
        DiscRow disc => $"d{disc.Disc}",
        SongRow => "s",
        _ => "]",
    }));

    private static void Rows(Check t)
    {
        var songs = new List<Track>();
        for (var a = 0; a < 12; a++)
            for (var n = 1; n <= 2; n++)
                songs.Add(Song(a * 10 + n, $"Artist {a:00}", "Album", n, disc: a == 6 ? n : 0));
        var tiles = LibraryPageData.Build(LibraryPageKind.Albums, songs, "").Tiles;
        IReadOnlyList<PageRow> Build(LibraryTile? open, double width = 1000) =>
            TileRows.Build(tiles, width, open, null, s => new TrackRowViewModel(s));

        t.Equal("rows: closed", "T0x5 T0x5 T0x2", Shape(Build(null)));
        t.Equal("rows: an album opens under its own row", "T0x5 [ s s ] T0x5 T0x2", Shape(Build(tiles[4])));
        t.Equal("rows: two discs get a line each", "T0x5 T0x5 [ d1 s d2 s ] T0x2", Shape(Build(tiles[6])));
        t.Equal("rows: … also under the last, short row", "T0x5 T0x5 T0x2 [ s s ]", Shape(Build(tiles[11])));
        t.Equal("rows: fewer columns", "T0x1", Shape(Build(tiles[0], 300).Take(1)));
        t.Equal("rows: no tiles", "", Shape(TileRows.Build([], 1000, null, null, s => new TrackRowViewModel(s))));

        var open = Build(tiles[6]);
        t.Equal("rows: which row a tile is in", 1, TileRows.RowOf(open, tiles[6]));
        t.Equal("rows: the panel's rows", (2, 6), TileRows.PanelOf(open, tiles[6]));
        t.Equal("rows: a closed tile has no panel", (-1, 0), TileRows.PanelOf(open, tiles[0]));
        t.True("rows: every key is different", open.Select(r => r.Key).Distinct().Count() == open.Count);
        // Second tile of five: 24 + 1 × (174 + 20) + 174 / 2.
        t.Equal("rows: the panel points at the middle of its tile", 305.0, ((PanelTopRow)open[2]).PointerX);
    }

    private sealed class PlainRow(int i) : PageRow("plain:" + i, 100);

    private static void Offsets(Check t)
    {
        var offsets = new RowOffsets(Enumerable.Range(0, 10).Select(i => (PageRow)new PlainRow(i)).ToList());
        string At(double offset, double view, RowSlide? slide = null) =>
            string.Join(" ", offsets.OnScreen(offset, view, slide).Select(p => p.Visible < 100 ? $"{p.Index}@{p.Top:0}/{p.Visible:0}" : $"{p.Index}@{p.Top:0}"));

        t.Equal("offsets: the whole height", 1000.0, offsets.Total(null));
        t.Equal("offsets: rows on screen", "1@-50 2@50 3@150", At(150, 200));
        t.Equal("offsets: past the end shows nothing", "", At(5000, 200));
        var half = new RowSlide(2, 3, 150);
        t.Equal("slide: the page is shorter while it runs", 850.0, offsets.Total(half));
        t.Equal("slide: the panel is cut off and the rest follows it", "1@0 2@100 3@200/50 5@250 6@350", At(100, 400, half));
        t.Equal("slide: just started", "1@0 5@100", At(100, 150, new RowSlide(2, 3, 0)));

        t.Equal("scroll: the clicked tile stays where it was", 300.0, RowOffsets.KeepInPlace(oldTop: 700, oldOffset: 600, newTop: 400));
        t.Equal("scroll: … but not above the top", 0.0, RowOffsets.KeepInPlace(oldTop: 500, oldOffset: 0, newTop: 200));
        t.Equal("scroll: a panel that fits needs none", 0.0, RowOffsets.ShowPanel(offset: 0, view: 600, tileTop: 100, panelTop: 200, panelHeight: 300));
        t.Equal("scroll: one below the edge shows its start", 160.0, RowOffsets.ShowPanel(offset: 0, view: 200, tileTop: 190, panelTop: 200, panelHeight: 900));
        t.Equal("scroll: never past the clicked tile", 100.0, RowOffsets.ShowPanel(offset: 0, view: 200, tileTop: 100, panelTop: 280, panelHeight: 900));
        t.Equal("scroll: a row above the window", 100.0, RowOffsets.ShowRow(offset: 400, view: 200, top: 100, height: 50));
        t.Equal("scroll: a row below it", 350.0, RowOffsets.ShowRow(offset: 0, view: 200, top: 500, height: 50));
    }

    private static void PageBehaviour(Check t)
    {
        var songs = new List<Track>();
        for (var a = 0; a < 12; a++)
            for (var n = 1; n <= 4; n++) songs.Add(Song(a * 10 + n, $"Artist {a:00}", "Album", n));
        var played = new List<(string Songs, int Index, string Name)>();
        var page = new LibraryPageViewModel(LibraryPageKind.Albums, "Albums", s => new TrackRowViewModel(s),
            (list, index, name) => played.Add((string.Join(",", list.Select(s => s.Id)), index, name)));
        var updates = new List<RowsUpdate>();
        page.RowsChanged += (_, u) => updates.Add(u);
        page.SetWidth(1000);
        page.Show(LibraryPageData.Build(LibraryPageKind.Albums, songs, ""));
        LibraryTile Tile(int i) => page.Tiles[i];
        SongRow SongAt(int i) => page.Rows.OfType<SongRow>().ElementAt(i);

        page.Toggle(Tile(1));
        t.True("page: a click opens", page.Open == Tile(1) && Tile(1).IsOpen && updates[^1] is { Slide: RowSlideKind.Open, SlideCount: 6 });
        page.Toggle(Tile(7));
        t.True("page: another closes the first", page.Open == Tile(7) && !Tile(1).IsOpen && page.Rows.OfType<SongRow>().Count() == 4);
        t.Equal("page: the clicked tile is the one that stays put", Tile(7), updates[^1].Anchor);

        page.ClickSong(SongAt(1), ctrl: false, shift: false);
        page.ClickSong(SongAt(3), ctrl: false, shift: true);
        t.Equal("select: Shift takes the range", "72,73,74", string.Join(",", page.SelectedSongs.Select(s => s.Id)));
        page.ClickSong(SongAt(2), ctrl: true, shift: false);
        t.Equal("select: Ctrl takes one away", "72,74", string.Join(",", page.SelectedSongs.Select(s => s.Id)));
        page.SelectForMenu(SongAt(3));
        t.Equal("select: a right-click inside the selection keeps it", 2, page.SelectedSongs.Count);
        page.SelectForMenu(SongAt(0));
        t.Equal("select: … outside it takes that song", "71", string.Join(",", page.SelectedSongs.Select(s => s.Id)));
        page.SelectAll();
        t.Equal("select: all of the open album", 4, page.SelectedSongs.Count);

        page.PlaySong(SongAt(2));
        t.Equal("play: the album, from that song", ("71,72,73,74", 2, "Album"), played[^1]);

        page.Show(LibraryPageData.Build(LibraryPageKind.Albums, songs.Where(s => s.Id != 72).ToList(), ""));
        t.True("refresh: the open album stays open, without the song that left",
            page.Open?.Title == "Album" && page.Rows.OfType<SongRow>().Count() == 3 && page.SelectedSongs.Count == 3);
        page.Show(LibraryPageData.Build(LibraryPageKind.Albums, songs.Where(s => s.Id / 10 != 7).ToList(), ""));
        t.True("refresh: … and closes when the album is gone", page.Open is null && page.SelectedSongs.Count == 0);

        // Keys: five columns. Down into the open album, through it, and out below.
        page.Show(LibraryPageData.Build(LibraryPageKind.Albums, songs, ""));
        page.Toggle(Tile(1));
        page.Move(PageMove.Down);
        t.Equal("keys: Down goes into the open panel", "11", string.Join(",", page.SelectedSongs.Select(s => s.Id)));
        for (var i = 0; i < 4; i++) page.Move(PageMove.Down);
        t.True("keys: … and out to the next row, same column", Tile(6).IsCursor && page.SelectedSongs.Count == 0);
        page.Move(PageMove.Right);
        t.True("keys: Right", Tile(7).IsCursor && !Tile(6).IsCursor);
        page.Activate();
        t.True("keys: Enter opens", page.Open == Tile(7));
        t.True("keys: Esc closes, once", page.Escape() && page.Open is null && !page.Escape());
        t.True("keys: typing goes to a tile", page.JumpTo("artist 11") && Tile(11).IsCursor);
        page.Show(LibraryPageData.Build(LibraryPageKind.Albums, songs, "zzz"));
        t.True("page: nothing matches", page.IsEmpty && page.Rows.Count == 0);
    }

    private static async Task PageInViewModel(Check t)
    {
        using var rig = new Rig([
            Song(0, "Amy", "Solo", 1, "One"), Song(0, "Amy", "Solo", 2, "Two"), Song(0, "Zed", "Last", 1, "Three")]);
        var vm = rig.Vm;
        await vm.WhenRefreshed;
        var told = new List<string>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName ?? "");
        await rig.Show(SourceKind.Albums);
        t.True("window: choosing Albums tells the window (page, IsTilePage, ShowsSongs)",
            new[] { "CurrentTilePage", "IsTilePage", "ShowsSongs" }.All(told.Contains));
        t.True("window: the page replaces the song list", vm is { ShowSongList: false, IsTilePage: true, ShowsSongs: true } && vm.CurrentTilePage is not null);
        t.Equal("window: status line", "2 albums, 3 songs", vm.StatusText);
        t.True("window: nothing is selected yet", !vm.HasSelection && !vm.CanEditSelection);

        var page = vm.CurrentTilePage!;
        page.Toggle(page.Tiles[0]);
        page.ClickSong(page.Rows.OfType<SongRow>().Last(), ctrl: false, shift: false);
        t.True("window: Get Info, Rating and Remove see the page's selection",
            vm.CanEditSelection && vm.GetInfoCommand.CanExecute(null) && vm.RemoveFromLibraryCommand.CanExecute(null));
        vm.PlaySelectedCommand.Execute(null);
        t.Equal("window: Play plays the album from the selected song", "Two", vm.NowPlayingTrack?.Title);
        t.True("window: … and its row gets the now-playing mark", page.Rows.OfType<SongRow>().Last().Song.IsNowPlaying);

        told.Clear();
        await rig.Show(SourceKind.Music);
        t.True("window: going back to Music tells the window too",
            new[] { "CurrentTilePage", "IsTilePage", "ShowsSongs" }.All(told.Contains));
        t.True("window: the selection doesn't follow to Music", !vm.HasSelection && vm is { ShowSongList: true, CurrentTilePage: null });
        await rig.Show(SourceKind.Albums);
        t.True("window: coming back finds the album still open, and its selection", ReferenceEquals(page, vm.CurrentTilePage) && page.Open is not null && vm.HasSelection);

        var (inAlbum, what, _) = LibraryRemoval.WholeTarget(rig.Library.Snapshot(), page.Tiles[0], null);
        t.True("remove: an album tile means the whole album", inAlbum.Count == 2 && what == "the album “Solo”");
        t.True("remove: … and the command takes it", vm.RemoveFromLibraryCommand.CanExecute(page.Tiles[0]));

        rig.Library.Remove([.. rig.Library.Snapshot().Select(s => s.Id)]);
        vm.Refresh();
        await vm.WhenRefreshed;
        t.True("window: an empty library shows the welcome screen here too", vm.ShowWelcome && page.IsEmpty);
    }

    private static void Artists(Check t)
    {
        var guest = Song(9, "Amy", "Solo", 2);
        guest.Artist = "Amy feat. Guest";
        var mix = Song(10, "", "Mix", 1);
        (mix.Artist, mix.Compilation) = ("Someone", true);
        var songs = new[]
        {
            Song(1, "The Band", "Later", 1, year: 1975), Song(2, "The Band", "Early", 1, year: 1970), Song(3, "the band", "Middle", 1, year: 1972),
            Song(4, "Amy", "Solo", 1), guest, mix, Song(11, "", "", 1),
        };
        var data = LibraryPageData.Build(LibraryPageKind.Artists, songs, "");
        t.Equal("artists: one tile each, 'The' skipped, unknown last", "Amy,The Band,Various Artists,Unknown Artist", string.Join(",", data.Tiles.Select(a => a.Title)));
        t.Equal("artists: counts", "3 albums, 3 songs", data.Tiles[1].Subtitle);
        t.Equal("artists: albums by year", "Early,Middle,Later", string.Join(",", data.Tiles[1].AlbumTiles.Select(a => a.Title)));
        t.Equal("artists: status line", "4 artists, 6 albums, 7 songs", data.Status);

        var page = new LibraryPageViewModel(LibraryPageKind.Artists, "Artists", s => new TrackRowViewModel(s), (_, _, _) => { });
        page.SetWidth(1000);
        page.Show(data);
        page.Toggle(page.Tiles[1]);
        t.Equal("artists: the panel shows the covers", "T0x4 [ T1x3 ]", Shape(page.Rows));
        page.Toggle(page.Tiles[1].AlbumTiles[2]);
        t.Equal("artists: an album opens below them", "T0x4 [ T1x3 [ s ] ]", Shape(page.Rows));
        page.Toggle(page.Tiles[1].AlbumTiles[0]);
        t.True("artists: one album at a time", page.OpenAlbum?.Title == "Early" && !page.Tiles[1].AlbumTiles[2].IsOpen);
        t.True("artists: Esc closes the album, then the artist", page.Escape() && page is { OpenAlbum: null, Open: not null } && page.Escape() && page.Open is null);

        var (all, what, _) = LibraryRemoval.WholeTarget(songs, data.Tiles[1], null);
        t.True("artists: remove means every song of the artist", all.Count == 3 && what == "everything by “The Band”");
        var (unknown, words, _) = LibraryRemoval.WholeTarget(songs, data.Tiles[3], null);
        t.True("artists: … and works for songs without one", unknown.Single().Id == 11 && words == "everything without an artist");
    }

    private static void Genres(Check t)
    {
        var songs = new[]
        {
            Song(1, "A", "Mostly rock", 1, genre: "Pop"), Song(2, "A", "Mostly rock", 2, genre: "Rock; Blues"), Song(3, "A", "Mostly rock", 3, genre: "rock"),
            Song(4, "B", "Tie", 1, genre: "Jazz"), Song(5, "B", "Tie", 2, genre: "Pop"),
            Song(6, "C", "Half tagged", 1), Song(7, "C", "Half tagged", 2, "Findme", genre: "Jazz"),
            Song(8, "D", "Untagged", 1),
        };
        var data = LibraryPageData.Build(LibraryPageKind.Genres, songs, "");
        t.Equal("genres: A–Z, No Genre last", "Jazz,Rock,No Genre", string.Join(",", data.Tiles.Select(g => g.Title)));
        t.Equal("genres: a tie goes to the earliest song; untagged songs don't count", "Tie,Half tagged", string.Join(",", data.Tiles[0].AlbumTiles.Select(a => a.Title)));
        t.Equal("genres: the number of albums", "2 albums", data.Tiles[0].Subtitle);
        t.Equal("genres: status line", "3 genres, 4 albums, 8 songs", data.Status);
        var found = LibraryPageData.Build(LibraryPageKind.Genres, songs, "pop");
        t.Equal("genres: searching doesn't move an album to another genre", "Jazz,Rock", string.Join(",", found.Tiles.Select(g => g.Title)));
        t.True("genres: four covers wanted, at most a dozen tried",
            data.Tiles[0].CoversWanted == 4 && LibraryPageData.Build(LibraryPageKind.Genres, BigLibrary(), "").Tiles[0].Covers.Count == LibraryTile.MaxCovers);

        var page = new LibraryPageViewModel(LibraryPageKind.Genres, "Genres", s => new TrackRowViewModel(s), (_, _, _) => { });
        RowsUpdate? last = null;
        page.RowsChanged += (_, u) => last = u;
        page.SetWidth(1000);
        page.Show(data);
        page.Toggle(page.Tiles[0]);
        t.True("genres: a click slides a panel open under the genre, which stays put",
            page.Open == page.Tiles[0] && page.Tiles.Count == 3 && last is { Slide: RowSlideKind.Open, SlideFirst: 1, SlideCount: 3, ScrollTo: null } && last.Anchor == page.Tiles[0]);
        t.Equal("genres: … with its albums", "T0x3 [ T1x2 ]", Shape(page.Rows));
        page.Toggle(page.Tiles[0].AlbumTiles[0]);
        t.True("genres: an album slides open inside it", page.OpenAlbum?.Title == "Tie" && last!.Slide == RowSlideKind.Open);
        t.Equal("genres: … with its songs", "T0x3 [ T1x2 [ s s ] ]", Shape(page.Rows));
        t.True("genres: Esc closes the album, then the genre, both sliding", page.Escape() && page is { OpenAlbum: null, Open: not null } && last!.Slide == RowSlideKind.Close
            && page.Escape() && page.Open is null && last!.Slide == RowSlideKind.Close && !page.Escape());
        page.Toggle(page.Tiles[2]);
        page.Show(LibraryPageData.Build(LibraryPageKind.Genres, songs.Take(5).ToList(), ""));
        t.True("genres: a genre that is gone closes", page.Open is null && page.Tiles.Count == 2);
    }

    private static void Newest(Check t)
    {
        // Album B was added last, its songs a second apart in track order; album A earlier; 250 older songs.
        var songs = new List<Track>();
        for (var i = 0; i < 250; i++) songs.Add(Song(1000 + i, "Old", $"Old {i / 10}", i % 10 + 1, added: Day.AddDays(-30).AddMinutes(i)));
        for (var i = 1; i <= 3; i++) songs.Add(Song(i, "A", "First", i, added: Day.AddSeconds(i)));
        for (var i = 1; i <= 3; i++) songs.Add(Song(10 + i, "B", "Second", i, added: Day.AddHours(1).AddSeconds(i)));

        var newest = LibraryQuery.RecentlyAdded(songs);
        t.Equal("recent: 200 songs", 200, newest.Count);
        t.True("recent: newest album first, songs in album order",
            newest.Take(6).Select(s => s.Id).SequenceEqual(new long[] { 11, 12, 13, 1, 2, 3 }));
        t.True("recent: the oldest songs are left out", newest.All(s => s.Id != 1000) && newest.Any(s => s.Id == 1249));
        t.Equal("recent: a small library shows all of it", 6, LibraryQuery.RecentlyAdded(songs.Skip(250)).Count);
        t.Equal("recent: an empty library", 0, LibraryQuery.RecentlyAdded([]).Count);
    }
}
