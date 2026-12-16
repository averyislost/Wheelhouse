using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>Playing CDs, Tasks 3 to 5: the player page's sizes, a CD's songs in the queue and Now Playing, and which of a CD's two
/// pages shows. Everything is fake (player, drive, look-ups, converter, watcher) or in a temp folder.</summary>
internal static class CdPlaybackTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("CD player page (fakes only):");
        Sizes(t);
        Paths(t);
        Queue(t);
        await Playing(t);
        await UpNextWithLibrarySongs(t);
        await Names(t);
        await Pages(t);
        await Importing(t);
        await SlowDrive(t);
        await HiddenSelection(t);
        await Ejecting(t);
        await TakenOut(t);
        await LateNews(t);
        await Trouble(t);
        await NotSaved(t);
        await TwoDrives(t);
        await Drives(t);
    }

    // ---- sizes ---------------------------------------------------------------------------------------------------

    private static void Sizes(Check t)
    {
        foreach (var (width, height, panel, cover, list) in new[] { (768, 900, 228, 195, 540), (484, 900, 188, 155, 296), (1128, 900, 278, 238, 850), (1688, 900, 356, 315, 1332), (380, 900, 160, 127, 220) })
        {
            var fit = CdPanelLayout.Fit(width, height);
            t.True($"cd panel: at {width} wide the cover is about {cover} and the songs get {list}", Math.Round(fit.PanelWidth) == panel && Math.Abs(fit.CoverSize - cover) <= 1 && Math.Round(fit.ListWidth) == list, fit.ToString());
        }

        var (narrowList, overlap, grows, tooTall, badColumns) = ("", "", "", "", "");
        for (var height = 300; height <= 1400; height += 10)
        {
            var last = 0.0;
            for (var width = 380; width <= 2600; width += 4)
            {
                var fit = CdPanelLayout.Fit(width, height);
                var at = $"{width}x{height}: {fit}";
                if (fit.ListWidth < 0.55 * width) narrowList = at;
                if (fit.PanelWidth + fit.ListWidth > width + 0.01 || fit.CoverSize < 100 || fit.CoverSize + 2 * fit.Margin > fit.PanelWidth) overlap = at;
                if (fit.CoverSize < last - 0.01) grows = at;
                if (!fit.Scrolls && CdPanelLayout.Needed(fit.PanelWidth) > height + 0.01) tooTall = at;
                if (new[] { fit.ArtistWidth, fit.GenreWidth, fit.YearWidth, fit.Margin }.Any(x => x < 0) || fit.NameWidth < 60
                    || fit.NameWidth + fit.ArtistWidth + fit.GenreWidth + fit.YearWidth + CdPanelLayout.MarkWidth + CdPanelLayout.NumberWidth + CdPanelLayout.TimeWidth > fit.ListWidth) badColumns = at;
                last = fit.CoverSize;
            }
        }
        t.Equal("cd panel: the songs always get at least 55% of the page", "", narrowList);
        t.Equal("cd panel: nothing overlaps", "", overlap);
        t.Equal("cd panel: the cover never grows when the window gets narrower", "", grows);
        t.Equal("cd panel: everything fits in the height, or the panel scrolls", "", tooTall);
        t.Equal("cd panel: the columns fit in the list", "", badColumns);
        t.True("cd panel: a window too low for the smallest cover scrolls", CdPanelLayout.Fit(800, 300).Scrolls && !CdPanelLayout.Fit(768, 459).Scrolls);
        t.True("cd panel: odd sizes do no harm", CdPanelLayout.Fit(0, 0).ListWidth == 0 && CdPanelLayout.Fit(double.NaN, double.PositiveInfinity).CoverSize >= 0 && CdPanelLayout.Fit(-5, -5).NameWidth == 0);
    }

    private static void Paths(Check t)
    {
        t.True("cd songs: the path says which drive and song", CdTracks.PathFor("D:\\", 3) == "cd:D:\\#3" && CdTracks.TryParse("cd:D:\\#12", out var root, out var number) && root == "D:\\" && number == 12);
        t.True("cd songs: a file's path is never taken for one", new[] { "C:\\Music\\#1.mp3", "D:\\cd:#3", "cd:", "cd:#3", "cd:D:\\#", "cd:D:\\#-3", "cd:D:\\#x", "" }.All(p => !CdTracks.TryParse(p, out _, out _)));
        var (a, b) = (CdTracks.NewId(), CdTracks.NewId());
        t.True("cd songs: ids are below 0 and never the same", a < 0 && b < 0 && a != b && CdTracks.IsCd(a) && !CdTracks.IsCd(0) && !CdTracks.IsCd(5));
        Track Song(long id, string drive, int n) => new() { Id = id, Path = CdTracks.PathFor(drive, n), TrackNumber = n };
        t.True("cd songs: the next song of the CD follows without a gap, also with no album name", MainViewModel.IsAlbumContinuation(Song(-1, "D:\\", 1), Song(-2, "D:\\", 2))
            && !MainViewModel.IsAlbumContinuation(Song(-1, "D:\\", 1), Song(-3, "D:\\", 3)) && !MainViewModel.IsAlbumContinuation(Song(-1, "D:\\", 1), Song(-9, "F:\\", 2)));
    }

    private static void Queue(Check t)
    {
        var q = new PlaybackQueue();
        q.Start([1, -1, 2, -2, 3], 2, "Mix");
        q.AddToUpNext([-3, 4]);
        q.RemoveTracks(new HashSet<long> { -1, -2, -3 });
        t.True("queue: taking songs out keeps the place in the list", q.Current == 2 && q.Upcoming(10).Select(x => x.id).SequenceEqual([4, 3]), string.Join(" ", q.Upcoming(10).Select(x => x.id)));
        t.True("queue: … and nothing of them is left anywhere", !q.Contains(new HashSet<long> { -1, -2, -3 }) && q.Contains(new HashSet<long> { 3 }));
        q = new PlaybackQueue();
        q.Start([-1, 5, 6], 0, "Mix");
        q.MoveNext();
        q.MoveNext();
        q.RemoveTracks(new HashSet<long> { -1 });
        t.True("queue: Previous doesn't go back to a song that was taken out", q.MovePrevious() == 5 && q.MovePrevious() == 0);
        q.Start([-1, -2, 7], 1, "Mix");
        var rest = PlaybackQueue.Clean(q.SaveState()!, id => id > 0);
        t.True("queue: without the CD's songs the next one left takes the place", rest is { CurrentId: 7, PositionMs: 0 });
        q.Start([-1, -2], 1, "CD");
        t.True("queue: … and with none left there is no queue", PlaybackQueue.Clean(q.SaveState()!, id => id > 0, true) is null);
    }

    // ---- the window ----------------------------------------------------------------------------------------------

    private sealed class Window : IDisposable
    {
        public readonly string Work = Path.Combine(Path.GetTempPath(), "wheelhouse-cdplay-" + Guid.NewGuid().ToString("N")[..8]);
        public readonly FakeUi Ui = new();
        public readonly CdPageTests.FakeCdWatcher Watcher = new();
        public readonly FakePlayer Player = new();
        public readonly CdRipperTests.Rig Cd = new();
        public readonly CdPageTests.FakeReleases Releases = new() { Result = new ReleaseLookupResult([CdPageTests.Release("a", "The Album", 3)], false) };
        public readonly CdPageTests.FakeCovers Covers = new();
        public readonly List<CdPageViewModel> Made = new();
        public readonly CdImportServices Services;
        public readonly MainViewModel Vm;
        public readonly List<long> Library = new();                  // three songs whose files exist
        public int Opened;

        public Window()
        {
            Directory.CreateDirectory(Work);
            var songs = Enumerable.Range(1, 3).Select(i => new Track { Path = Path.Combine(Work, $"{i}.mp3"), Title = $"Library {i}", Album = "Other", TrackNumber = i }).ToList();
            foreach (var song in songs) File.WriteAllBytes(song.Path, [0]);
            Cd.Library.AddOrUpdateFromScan(songs);
            Library.AddRange(Cd.Library.Snapshot().OrderBy(s => s.TrackNumber).Select(s => s.Id));
            var store = new SettingsStore(Work);
            Vm = new MainViewModel(Cd.Library, new LibraryScanner(Cd.Library), new TagEditor(Cd.Library), Player, Ui, store.Load(), store);
            Vm.Settings.RipFolder = Cd.Music;
            Vm.Settings.RipFormat = RipCodec.Mp3;
            Vm.Settings.DriveOffsets = new() { ["FAKE|RIPPER|1.0"] = 0 };
            Services = new CdImportServices
            {
                Releases = Releases, Covers = Covers, CoverSearch = new CdPageTests.FakeCoverSearch(), Ripper = Cd.Ripper(), Settings = Vm.Settings,
                OpenDrive = _ => { Interlocked.Increment(ref Opened); return Cd.Drive; },
                SaveSettings = () => { }, WatchFolders = () => Cd.Library.WatchFolders, Ui = Ui,
            };
            Vm.AttachCds(Watcher, disc =>
            {
                var page = new CdPageViewModel(disc, Services);
                Made.Add(page);
                return page;
            });
        }

        public CdSeen Seen(string drive = "D:\\") => new(drive, Cd.Drive.Toc);
        public Task IdleAsync() => Task.WhenAll(Made.Select(p => p.WhenIdleAsync())).WaitAsync(Patience);
        public CdPlayerViewModel Page => Vm.CurrentCdPlayer!;
        public long Id(int song) => Page.Songs[song - 1].Track.Id;
        public string Up => string.Join(", ", Vm.UpNext.Select(q => q.Title));
        public List<Track> Songs => Library.Select(id => Cd.Library.Get(id)!).ToList();

        /// <summary>Puts the CD in and selects it.</summary>
        public async Task<CdPlayerViewModel> InsertAsync()
        {
            Watcher.Set(Seen());
            await IdleAsync();
            Vm.SelectedSource = Vm.DeviceSources[0];
            return Page;
        }

        public void Dispose()
        {
            Vm.Dispose();
            Services.Dispose();
            Cd.Dispose();
            try { Directory.Delete(Work, true); } catch (IOException) { }
        }
    }

    private static async Task Playing(Check t)
    {
        using var w = new Window();
        w.Covers.Covers["a"] = [1, 2, 3];
        var page = await w.InsertAsync();
        var vm = w.Vm;
        t.True("player page: selecting a CD shows it, not the import page", vm is { IsCdPlayerShown: true, IsCdImportShown: false, IsCdSource: true, ShowSongList: false });
        t.True("player page: the names and the cover are the import page's", page.Title == "The Album" && page.Artist == "The Band" && page.YearAndGenre == "1999 · Rock" && page.Page.Cover is { Length: 3 }
            && page.Songs.Select(s => s.Title).SequenceEqual(["The Album 1", "The Album 2", "The Album 3"]) && page.Songs[1].Artist == "Guest", $"{page.Title}, {page.Artist}, {page.YearAndGenre}");
        t.True("player page: nothing plays by itself, and Play can be used", w.Player.Played.Count == 0 && page.CanPlay && page.PlayCommand.CanExecute(null) && vm.CanPlayPause);

        page.PlayCommand.Execute(null);
        t.True("player page: Play starts the first song", w.Player.Played.SequenceEqual([w.Id(1)]) && vm.IsPlaying && vm.NowPlayingId == w.Id(1));
        t.True("player page: … the rest of the CD is up next", w.Up == "The Album 2, The Album 3", w.Up);
        t.True("player page: … the next song is ready, joined without a gap", w.Player.NextId == w.Id(2) && w.Player.NextContinuous);
        t.True("now playing: shows the CD's song with the cover", vm.NowTitle == "The Album 1" && vm.NowSubtitle.Contains("The Band") && vm is { NowFormatName: "CD", NowFormatDetail: "16-bit · 44.1 kHz", NowArtworkPath: null } && ReferenceEquals(vm.NowArtworkPicture, page.Page.Cover), $"{vm.NowTitle}, {vm.NowSubtitle}, {vm.NowFormatDetail}");
        t.True("player page: the song that plays is marked", page.Songs.Select(s => s.IsNowPlaying).SequenceEqual([true, false, false]));
        t.True("now playing: a CD's song has no file to show", !vm.CanShowInExplorer);
        vm.SetRatingCommand.Execute("4");
        t.True("now playing: … and can't be rated", page.Songs[0].Track.Stars == 0 && w.Ui.Errors.Count == 0);

        w.Player.Finish();
        t.True("player page: the next song takes over, and the mark moves", vm.NowPlayingId == w.Id(2) && page.Songs[1].IsNowPlaying && !page.Songs[0].IsNowPlaying && w.Up == "The Album 3");
        w.Player.Position = TimeSpan.FromSeconds(190);
        vm.NextCommand.Execute(null);
        t.True("player page: Next goes on", vm.NowPlayingId == w.Id(3) && vm.UpNext.Count == 0);
        w.Player.Finish();
        t.True("player page: the CD ends", !vm.IsPlaying);
        t.True("player page: no plays or skips are counted", w.Cd.Library.Snapshot().All(s => s.PlayCount == 0 && s.SkipCount == 0));

        page.PlaySong(page.Songs[1]);
        t.True("player page: a double-click plays from there to the end", vm.NowPlayingId == w.Id(2) && w.Up == "The Album 3");
        vm.StopPlayback();
        t.True("player page: after Stop nothing is marked", page.Songs.All(s => !s.IsNowPlaying) && vm.NowArtworkPicture is null);
        page.SelectedSongs = [page.Songs[2]];
        vm.PlayPauseCommand.Execute(null);
        t.True("player page: the toolbar's Play (and Space) starts the selected song", vm.NowPlayingId == w.Id(3));
        vm.StopPlayback();
        page.SelectedSongs = [];
        vm.PlayPauseCommand.Execute(null);
        t.True("player page: … or the first one", vm.NowPlayingId == w.Id(1));

        page.ShuffleCommand.Execute(null);
        t.True("player page: Shuffle turns Shuffle on and plays every song once", vm.Shuffle && vm.UpNext.Select(u => u.Id).Append(vm.NowPlayingId).Order().SequenceEqual(page.Songs.Select(s => s.Track.Id).Order()));
        page.PlayCommand.Execute(null);
        t.True("player page: Play starts with the first song, with Shuffle as it is", vm.Shuffle && vm.NowPlayingId == w.Id(1));

        CdPlayerSongViewModel? focused = null;
        page.FocusRequested += (_, song) => focused = song;
        vm.SelectedSource = vm.MusicSource;
        vm.FocusNowPlayingCommand.Execute(null);
        t.True("now playing: a click on it goes back to the CD and the song", vm.IsCdPlayerShown && ReferenceEquals(focused, page.Songs[0]));
        vm.SelectedSource = vm.MusicSource;
        t.True("player page: looking at something else doesn't stop the CD", vm.IsPlaying && w.Player.State == PlayerState.Playing);
    }

    private static async Task UpNextWithLibrarySongs(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        t.True("up next: needs a selection", !page.PlayNextCommand.CanExecute(null) && !page.AddToUpNextCommand.CanExecute(null));
        page.SelectedSongs = [page.Songs[2], page.Songs[0]];
        page.AddToUpNextCommand.Execute(null);
        t.True("up next: with nothing playing the songs just play, in the CD's order", vm.NowPlayingId == w.Id(1) && w.Up == "The Album 3", w.Up);

        vm.PlayFrom(w.Songs, 0, "Music");
        page.SelectedSongs = [page.Songs[1]];
        page.PlayNextCommand.Execute(null);
        page.SelectedSongs = [page.Songs[2]];
        page.AddToUpNextCommand.Execute(null);
        t.True("up next: a CD's songs wait among the library's", vm.NowPlayingId == w.Library[0] && w.Up == "The Album 2, The Album 3, Library 2, Library 3", w.Up);
        w.Player.Finish();
        t.True("up next: … and play in their turn", vm.NowPlayingId == w.Id(2) && w.Player.NextId == w.Id(3) && w.Cd.Library.Get(w.Library[0])!.PlayCount == 1);
        w.Player.Finish();
        w.Player.Finish();
        t.True("up next: … then the library goes on", vm.NowPlayingId == w.Library[1] && vm is { NowArtworkPicture: null, NowFormatName: not "CD" } && vm.NowArtworkPath == w.Songs[1].Path);
        vm.PreviousCommand.Execute(null);
        t.Equal("up next: Previous goes back to the CD's song", w.Id(3), vm.NowPlayingId);
    }

    private static async Task Names(Check t)
    {
        using var w = new Window();
        w.Releases.Result = ReleaseLookupResult.NotFound;
        var page = await w.InsertAsync();
        var vm = w.Vm;
        t.True("names: a CD nobody knows plays as Track 01, Track 02…", page.Songs[0].Title == "Track 01" && page.Title == "Audio CD" && page.Artist == "" && page.YearAndGenre == "", $"{page.Songs[0].Title}, {page.Title}, \"{page.Artist}\"");
        page.PlayCommand.Execute(null);
        t.Equal("names: … also in Now Playing", "Track 01", vm.NowTitle);
        var id = vm.NowPlayingId;

        page.Page.Songs[0].Title = "Mine";
        page.Page.Songs[1].Title = "Also mine";
        page.Page.Album = "My CD";
        page.Page.AlbumArtist = "Me";
        page.Page.YearText = "2001";
        t.True("names: what is typed on the import page shows on the player page", page.Songs[0].Title == "Mine" && page.Title == "My CD" && page.Artist == "Me" && page.YearAndGenre == "2001" && page.Songs[0].Year == "2001");
        t.True("names: … in Now Playing and Up Next, and the song plays on", vm.NowTitle == "Mine" && w.Up.StartsWith("Also mine, ") && vm.NowPlayingId == id && w.Player.Played.Count == 1, $"{vm.NowTitle}; {w.Up}");
        page.Page.Songs[0].Title = "  ";
        t.Equal("names: an emptied title is the number again", "Track 01", page.Songs[0].Title);

        var before = page.Songs[0].Track;
        w.Ui.QueuePosts = true;
        var changes = 0;
        page.Songs[0].PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CdPlayerSongViewModel.Track)) changes++; };
        page.Page.Album = "X";
        page.Page.Genre = "Pop";
        page.Page.Songs[0].Title = "Y";
        w.Ui.RunQueuedPosts();
        t.True("names: many at once change the list once", changes == 1 && page.Songs[0] is { Title: "Y", Genre: "Pop" } && !ReferenceEquals(before, page.Songs[0].Track) && before.Title == "Track 01", $"{changes}");

        // Several releases.
        using var several = new Window();
        several.Releases.Result = new ReleaseLookupResult([CdPageTests.Release("a", "One", 3), CdPageTests.Release("b", "Two", 3)], false);
        var other = await several.InsertAsync();
        t.True("names: with several releases the player page says so, and the import page has the choice", other.Page.ShowReleases && other.ReleaseNote == CdPlayerViewModel.SeveralReleases);
    }

    private static async Task Pages(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        page.ImportCommand.Execute(null);
        t.True("pages: Import CD… shows the import page, and imports nothing", vm is { IsCdImportShown: true, IsCdPlayerShown: false, IsImportingAnyCd: false } && ReferenceEquals(vm.CurrentCdPage, page.Page) && w.Cd.Library.Count == 3);
        vm.CdClicked(vm.DeviceSources[0]);
        t.True("pages: a click on the CD goes back to the player page", vm is { IsCdPlayerShown: true, IsCdImportShown: false });
        vm.SelectedSource = vm.MusicSource;
        t.True("pages: neither shows elsewhere", vm is { IsCdPlayerShown: false, IsCdImportShown: false } && vm.CurrentCdPlayer is null);
        vm.ShowCdImport(vm.CdPlayerFor(vm.DeviceSources[0])!);
        t.True("pages: Import CD… in the CD's menu selects the CD too", vm.IsCdImportShown && ReferenceEquals(vm.SelectedSource, vm.DeviceSources[0]));
        vm.SelectedSource = vm.MusicSource;
        vm.SelectedSource = vm.DeviceSources[0];
        t.True("pages: coming back shows the player page", vm.IsCdPlayerShown);
        vm.SelectedSource = vm.MusicSource;
        vm.PlayCd(page);
        t.True("pages: Play in the CD's menu shows the player page and plays", vm.IsCdPlayerShown && vm.NowPlayingId == page.Songs[0].Track.Id);
        t.True("pages: the menu is only for a CD", vm.CdPlayerFor(vm.MusicSource) is null);
        vm.CdClicked(vm.MusicSource);
        page.ImportCommand.Execute(null);
        t.True("pages: the import page alone doesn't stop the CD", vm.IsPlaying && vm.NowPlayingId == page.Songs[0].Track.Id);
    }

    private static async Task Importing(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        using var inside = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        w.Cd.Encoder.OnEncode = (n, _) => { if (n == 1) { inside.Set(); go.Wait(Patience); } };
        vm.PlayFrom([page.Songs[0].Track, w.Songs[1], page.Songs[1].Track, w.Songs[2]], 0, "Mix");
        page.Page.ImportCommand.Execute(null);
        inside.Wait(Patience);
        t.True("importing: the CD stops, and the library's next song waits, paused", vm is { IsPlaying: false } && vm.NowPlayingId == w.Library[1] && w.Player.State == PlayerState.Paused && w.Up == "Library 3", $"{vm.NowPlayingId}; {w.Up}");
        t.True("importing: shows the import page", vm.IsCdImportShown);
        var refused = false;
        try { w.Services.Playback.Open(page.Songs[0].Track.Path)?.Dispose(); } catch (IOException) { refused = true; }
        t.True("importing: the player can't open the CD's songs, so the import has the drive to itself", refused);
        t.True("importing: the player page can't play now, and says why", !page.CanPlay && page.Note == CdPlayerViewModel.Importing && !page.PlayCommand.CanExecute(null) && !page.ShuffleCommand.CanExecute(null));
        page.PlaySong(page.Songs[0]);
        t.True("importing: … nor by a double-click", vm.NowPlayingId == w.Library[1]);
        vm.PlayPauseCommand.Execute(null);
        t.True("importing: library songs play on meanwhile", vm.IsPlaying && vm.NowPlayingId == w.Library[1]);
        vm.CdClicked(vm.DeviceSources[0]);
        vm.SelectedSource = vm.MusicSource;
        vm.SelectedSource = vm.DeviceSources[0];
        t.True("importing: the import page stays in front", vm.IsCdImportShown);
        go.Set();
        await w.IdleAsync();
        t.True("importing: then the CD can be played again, with the results still showing", page is { CanPlay: true, Note: null } && vm.IsCdImportShown && page.Page.HasResults, page.Page.ResultText);
        t.True("importing: … and the library's song wasn't touched", vm.IsPlaying && vm.NowPlayingId == w.Library[1]);
        vm.SelectedSource = vm.MusicSource;
        vm.SelectedSource = vm.DeviceSources[0];
        t.True("importing: results that were seen don't come first again", vm.IsCdPlayerShown);

        // Finished while looking at something else: the results come first, once.
        foreach (var song in page.Page.Songs) song.IsTicked = true;
        vm.SelectedSource = vm.MusicSource;
        page.Page.ImportCommand.Execute(null);
        await w.IdleAsync();
        vm.SelectedSource = vm.DeviceSources[0];
        t.True("importing: results nobody has seen come first", vm.IsCdImportShown);
        vm.CdClicked(vm.DeviceSources[0]);
        vm.SelectedSource = vm.MusicSource;
        vm.SelectedSource = vm.DeviceSources[0];
        t.True("importing: … once", vm.IsCdPlayerShown);

        // The songs are in the folder now: the question comes before the drive is needed.
        foreach (var song in page.Page.Songs) song.IsTicked = true;
        page.PlayCommand.Execute(null);
        var playedOn = false;
        w.Ui.OnExistingSongs = () => { playedOn = vm.IsPlaying && vm.NowPlayingId == w.Id(1); return ExistingSongsAnswer.Cancel; };
        var asked = w.Ui.ExistingSongs.Count;
        page.Page.ImportCommand.Execute(null);
        await w.IdleAsync();
        t.True("importing: the CD plays on while the question about songs already there is open", w.Ui.ExistingSongs.Count == asked + 1 && playedOn);
        t.True("importing: … and after Cancel, with the rest of the CD still up next", vm.IsPlaying && vm.NowPlayingId == w.Id(1) && w.Player.NextId == w.Id(2) && w.Up == "The Album 2, The Album 3" && page.CanPlay, w.Up);
    }

    /// <summary>A drive that hangs while it plays: Stop ends the import at once, and a disc that has gone is waited for too.</summary>
    private static async Task SlowDrive(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        using var inside = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        w.Cd.Drive.OnToc = _ => { inside.Set(); go.Wait(Patience); };
        var drives = w.Services.Playback;
        using var song = drives.Open(page.Songs[0].Track.Path)!;
        inside.Wait(Patience);
        page.Page.ImportCommand.Execute(null);
        t.True("slow drive: an import waits until the drive is free", SpinWait.SpinUntil(() => page.Page.ProgressStep == "Opening the CD…", Patience) && page.Page.IsImporting);
        page.Page.StopCommand.Execute(null);
        await w.IdleAsync();
        t.True("slow drive: … and Stop doesn't", page.Page is { IsImporting: false, HasResults: true } && page.Page.ResultText!.StartsWith("Stopped.") && !go.IsSet, page.Page.ResultText);

        drives.Add("D:\\", w.Cd.Drive.Toc, () => w.Cd.Drive);
        using (drives.Hold("d:\\", out var free))
        {
            t.True("slow drive: the drive isn't free while it is still busy with the CD before", !free.IsCompleted);
            go.Set();
            await free.WaitAsync(Patience);
        }
    }

    private static async Task HiddenSelection(Check t)
    {
        using var w = new Window();
        var vm = w.Vm;
        vm.SelectedRows = new List<object> { new TrackRowViewModel(w.Songs[0]) };
        t.True("hidden selection: songs selected in Music can be changed there", vm.CanEditSelection && vm.GetInfoCommand.CanExecute(null));
        var page = await w.InsertAsync();
        page.PlayCommand.Execute(null);
        vm.SetRatingCommand.Execute("5");
        t.True("hidden selection: … but not from the CD's page, where nobody sees them", !vm.CanEditSelection && !vm.GetInfoCommand.CanExecute(null) && w.Songs.All(s => s.Stars == 0));
        vm.SelectedSource = vm.MusicSource;
        t.True("hidden selection: … and again back in Music", vm.CanEditSelection && vm.GetInfoCommand.CanExecute(null));
    }

    private static async Task Ejecting(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        page.PlayCommand.Execute(null);
        using var go = new ManualResetEventSlim();
        w.Cd.Drive.OnEject = () => go.Wait(Patience);
        page.Page.EjectCommand.Execute(null);
        t.True("eject: the CD stops playing first", !vm.IsPlaying && !vm.HasNowPlaying && w.Player.State == PlayerState.Stopped && !page.CanPlay && page.Note == CdPlayerViewModel.Ejecting && !vm.CanPlayPause);
        go.Set();
        await w.IdleAsync();
        w.Watcher.Set();
        t.True("eject: then it leaves the list", vm.DeviceSources.Count == 0 && vm.IsMusicSource);

        w.Cd.Drive.OnEject = () => throw new CdReadException(-1, "made up");
        page = await w.InsertAsync();
        page.Page.EjectCommand.Execute(null);
        await w.IdleAsync();
        t.True("eject: when it fails the player page and the status line say so, and the CD can be played", page.Note is { Length: > 0 } note && vm.Activity == note && page.CanPlay, $"{page.Note}; {vm.Activity}");
    }

    private static async Task TakenOut(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        page.PlayCommand.Execute(null);
        vm.SelectedSource = vm.MusicSource;
        w.Watcher.Set();
        t.True("taken out: playback stops and the status line says why", !vm.HasNowPlaying && !vm.IsPlaying && vm.UpNext.Count == 0 && vm.Activity == CdPageViewModel.DiscOut, vm.Activity);

        page = await w.InsertAsync();
        vm.PlayFrom([w.Songs[0], page.Songs[0].Track, w.Songs[1]], 0, "Mix");
        w.Watcher.Set();
        t.True("taken out: a library song plays on; only the CD's songs leave Up Next", vm.IsPlaying && vm.NowPlayingId == w.Library[0] && w.Up == "Library 2" && w.Player.NextId == w.Library[1], w.Up);

        // After an import with the disc ejected at the end: the results stay until the import page is left.
        page = await w.InsertAsync();
        page.Page.ImportCommand.Execute(null);
        await w.IdleAsync();
        w.Watcher.Set();
        t.True("taken out: the results stay", vm.IsCdImportShown && page is { CanPlay: false, Note: CdPageViewModel.DiscOut });
        vm.CdClicked(vm.DeviceSources[0]);
        t.True("taken out: … until the import page is left", vm.DeviceSources.Count == 0 && vm.IsMusicSource);

        page = await w.InsertAsync();
        w.Watcher.Set(new CdSeen("D:\\", CdWatcherTests.Disc([4500, 4600])));
        await w.IdleAsync();
        t.True("taken out: another disc starts on its player page", vm.IsCdPlayerShown && w.Page.Songs.Count == 2 && !ReferenceEquals(w.Page, page));
    }

    /// <summary>The player's news comes from another thread, so it may arrive after the CD was stopped.</summary>
    private static async Task LateNews(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        page.PlayCommand.Execute(null);
        w.Ui.QueuePosts = true;
        w.Player.Finish();                                           // the second song began…
        w.Watcher.Set();                                             // … and the disc came out, both waiting for the window
        w.Ui.RunQueuedPosts();
        t.True("late news: a song that began just before the disc came out doesn't stay", !vm.HasNowPlaying && !vm.IsPlaying && vm.DeviceSources.Count == 0);

        page = await w.InsertAsync();
        page.PlayCommand.Execute(null);
        w.Ui.QueuePosts = true;
        w.Watcher.Set();
        w.Player.Finish();
        w.Ui.RunQueuedPosts();
        t.True("late news: … nor one whose news comes after it", !vm.HasNowPlaying && !vm.IsPlaying);

        page = await w.InsertAsync();
        page.PlaySong(page.Songs[2]);
        vm.PlayFrom(w.Songs, 0, "Music");
        w.Player.RaiseError(page.Songs[2].Track.Id);
        t.True("late news: an error of a CD's song that no longer plays leaves the library's song alone", vm.IsPlaying && vm.NowPlayingId == w.Library[0]);
    }

    private static async Task Trouble(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        page.PlayCommand.Execute(null);
        w.Player.RaiseError(page.Songs[0].Track.Id);
        t.True("trouble: when a CD's song can't be read, its other songs aren't tried, and the reason shows", w.Player.PlayCalls == 1 && !vm.HasNowPlaying && vm.Activity == "test", $"{w.Player.PlayCalls}; {vm.Activity}");
        page.PlayCommand.Execute(null);
        t.True("trouble: … and Play tries again", vm.IsPlaying && w.Player.PlayCalls == 2);

        w.Player.Position = TimeSpan.FromSeconds(7);
        w.Player.DropDevice();
        t.True("trouble: when the sound device drops out the song is kept", vm.NowPlayingId == page.Songs[0].Track.Id && !vm.IsPlaying);
        page.Page.ImportCommand.Execute(null);
        await w.IdleAsync();
        t.True("trouble: … until its CD is needed", !vm.HasNowPlaying);

        // A library song, then a CD song that fails before the window has heard that it began.
        void Mix(params Track[] songs) => vm.PlayFrom(songs, 0, "Mix");
        int Plays(int song) => w.Cd.Library.Get(w.Library[song])!.PlayCount;
        Mix(w.Songs[0], page.Songs[0].Track, page.Songs[1].Track, w.Songs[1]);
        w.Player.FinishIntoFailure();
        t.True("trouble: a CD's song that fails right after a library song: the next library song waits, paused", vm.NowPlayingId == w.Library[1] && !vm.IsPlaying && w.Player.State == PlayerState.Paused && vm.UpNext.Count == 0 && vm.Activity == "test", $"{vm.NowTitle}; {w.Up}");
        vm.NextCommand.Execute(null);
        t.True("trouble: … and the finished one counts as played once", Plays(0) == 1 && !vm.HasNowPlaying, $"{Plays(0)}");
        Mix(w.Songs[0], page.Songs[0].Track);
        w.Player.FinishIntoFailure();
        t.True("trouble: … or playback ends when nothing is left", !vm.HasNowPlaying && !vm.IsPlaying && Plays(0) == 2);

        foreach (var fails in new[] { true, false })
        {
            Mix(w.Songs[0], page.Songs[0].Track, w.Songs[1]);
            w.Ui.QueuePosts = true;
            w.Watcher.Set();                              // the disc comes out just as the player goes on to it
            if (fails) w.Player.FinishIntoFailure(); else w.Player.Finish();
            w.Ui.RunQueuedPosts();
            w.Ui.QueuePosts = false;
            t.True($"trouble: the disc comes out as its song {(fails ? "fails" : "begins")} after a library song: the next library song waits", vm.NowPlayingId == w.Library[1] && !vm.IsPlaying && vm.UpNext.Count == 0, $"{vm.NowTitle}; {w.Up}");
            page = await w.InsertAsync();
        }
        Mix(w.Songs[0], page.Songs[0].Track, w.Songs[1]);
        w.Ui.QueuePosts = true;
        w.Player.FinishIntoFailure();
        Mix(w.Songs[2]);
        w.Ui.RunQueuedPosts();
        w.Ui.QueuePosts = false;
        t.True("trouble: … but a song started meanwhile plays on", vm.IsPlaying && vm.NowPlayingId == w.Library[2]);

        vm.Repeat = RepeatMode.All;
        vm.StopAfterSongCommand.Execute(null);
        page.PlayCommand.Execute(null);
        w.Watcher.Set();
        t.True("trouble: a sleep timer has nothing left to stop after", !vm.IsStopAfterSong && !vm.HasNowPlaying);
    }

    private static async Task NotSaved(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var vm = w.Vm;
        page.PlayCommand.Execute(null);
        t.True("closing: a CD alone isn't remembered", vm.CapturePlaybackState() is null);
        vm.PlayFrom([page.Songs[0].Track, w.Songs[0], page.Songs[1].Track, w.Songs[1]], 0, "Mix");
        w.Player.Position = TimeSpan.FromSeconds(9);
        var state = vm.CapturePlaybackState();
        t.True("closing: only the library's songs are, from the next one's start", state is not null && state.CurrentId == w.Library[0] && state.PositionMs == 0 && state.Order.Concat(state.Context).Concat(state.UpNext).All(id => id > 0));
        vm.NextCommand.Execute(null);
        w.Player.Position = TimeSpan.FromSeconds(9);
        state = vm.CapturePlaybackState();
        t.True("closing: … a library song keeps its place", state is { PositionMs: 9000 } && state.CurrentId == w.Library[0] && state.Order.SequenceEqual([w.Library[0], w.Library[1]]));
    }

    private static async Task TwoDrives(Check t)
    {
        using var w = new Window();
        w.Watcher.Set(w.Seen(), w.Seen("F:\\"));
        await w.IdleAsync();
        var vm = w.Vm;
        var (one, two) = (vm.CdPlayerFor(vm.DeviceSources[0])!, vm.CdPlayerFor(vm.DeviceSources[1])!);
        vm.PlayFrom([one.Songs[0].Track, two.Songs[0].Track, two.Songs[1].Track], 0, "Both");
        t.True("two drives: the same CD twice has songs of its own", !one.TrackIds.Overlaps(two.TrackIds) && one.Songs[0].IsNowPlaying && !two.Songs[0].IsNowPlaying && !w.Player.NextContinuous);
        w.Watcher.Set(w.Seen("F:\\"));
        t.True("two drives: taking out the one that plays leaves the other's songs waiting", vm.NowPlayingId == two.Songs[0].Track.Id && !vm.IsPlaying && w.Player.State == PlayerState.Paused && vm.UpNext.Count == 1);
    }

    private static async Task Drives(Check t)
    {
        using var w = new Window();
        var page = await w.InsertAsync();
        var drives = w.Services.Playback;
        t.True("drives: an ordinary file isn't a CD's song", drives.Open("C:\\Music\\a.mp3") is null);
        var before = w.Opened;
        page.PlayCommand.Execute(null);
        t.Equal("drives: showing and queueing a CD doesn't open its drive (the player does)", before, w.Opened);
        using (var song = drives.Open(page.Songs[0].Track.Path)!)
        {
            var bytes = new byte[2352];
            var got = 0;
            SpinWait.SpinUntil(() => (got = song.Read(bytes)) > 0 && bytes.Any(b => b != 0), Patience);
            t.True("drives: a CD's song gives its own sound", got > 0 && bytes.AsSpan(0, 400).SequenceEqual(w.Cd.Disc.TrueTrack(0).AsSpan(0, 400)));
            var hold = drives.Hold("d:\\", out var free);
            await free.WaitAsync(Patience);
            t.True("drives: the drive can be freed for an import", w.Opened == before + 1);
            hold.Dispose();
            hold.Dispose();
            using var again = drives.Open(page.Songs[0].Track.Path);
            t.True("drives: … and its songs can be opened again afterwards", again is not null);
        }
        w.Watcher.Set();
        var refused = "";
        try { drives.Open(page.Songs[0].Track.Path); }
        catch (IOException e) { refused = e.Message; }
        t.Equal("drives: once the CD is out its songs can't be opened", "The CD is no longer in the drive.", refused);
        t.True("drives: … and a menu left open does nothing", !page.PlayCommand.CanExecute(null) && !page.CanPlay);
    }
}
