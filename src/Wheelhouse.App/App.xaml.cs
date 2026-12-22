using System.IO;
using System.Windows;
using System.Windows.Threading;
using Wheelhouse.App.Interop;
using Wheelhouse.App.Services;
using Wheelhouse.App.Views;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.Models;
using Wheelhouse.Playback;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App;

public partial class App : Application
{
    private MusicLibrary? _library;
    private FolderWatcher? _watcher;
    private TagEditor? _editor;
    private NAudioPlayer? _player;
    private MainViewModel? _viewModel;
    private IpodWatcher? _ipodWatcher;
    private CdWatcher? _cdWatcher;
    private CdImportServices? _cdServices;
    private ShellFileRecycler? _recycler;
    private Presentation.Podcasts.PodcastLibrary? _podcasts;
    private PlaybackStateStore? _playbackStore;

    public static bool IsDark { get; private set; }

    /// <summary>%LOCALAPPDATA%\Wheelhouse: library.json (+ backups), settings.json, artwork cache, log.</summary>
    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Directory.CreateDirectory(DataFolder);
        Log.Initialize(Path.Combine(DataFolder, "wheelhouse.log"));
        Log.Info("Starting Wheelhouse " + typeof(App).Assembly.GetName().Version);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Unhandled (background)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task", args.Exception);
            args.SetObserved();
        };

        // Make sure background work (player events) can find its way back to the UI thread.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));

        var settingsStore = new SettingsStore(DataFolder);
        var settings = settingsStore.Load();
        // The queue and position from last time (playback-state.json). Read from the usual place; saved on exit to the
        // same place, or to the debug runs' temp folder below.
        var restoreStore = new PlaybackStateStore(DataFolder);
        _playbackStore = restoreStore;
        // Where the library and the cover cache live (a temp copy in the practice-iPod mode below).
        var libraryFolder = DataFolder;
        var artworkFolder = Path.Combine(DataFolder, "ArtworkCache");
#if DEBUG
        // Debug builds only: WHEELHOUSE_DEBUG_OPEN=ipod|ipod-review|ipod-sync|ipod-selected|ipod-contents|ipod-unsupported|music shows a
        // practice iPod instead of real ones (screenshots; "music" stays on the Music view, "recent" opens Recently Added, "artists", "albums" and "genres" those pages; "ipod-unsupported" shows it as
        // an iPod nano (4th generation), so Sync is off with its reason), and WHEELHOUSE_DEBUG_THEME=Dark|Light picks the theme for this run.
        // "cd" adds a practice CD and shows its page; "cd-play" plays it (muted); "cd-import" imports it, into the temp folder;
        // "cd-cover" opens Look Up Cover.
        // Either way the settings are read from the usual place but saved only to a temp folder (removed on exit), so
        // settings.json is never touched. WHEELHOUSE_DEBUG_IPOD_MODEL=<model number> (e.g. MA107) makes the practice iPod
        // that model, to see its picture.
        PracticeOpen = Practice.FakeIpod.ModeFor(Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_OPEN"));
        var themeOverride = Enum.TryParse<AppTheme>(Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_THEME"), ignoreCase: true, out var debugTheme)
                            && Enum.IsDefined(debugTheme);
        if (IsPracticeMode || themeOverride)
        {
            _debugFolder = Path.Combine(Path.GetTempPath(),
                (IsPracticeMode ? "wheelhouse-practice-ipod-" : "wheelhouse-debug-") + Guid.NewGuid().ToString("N")[..8]);
            settingsStore = new SettingsStore(_debugFolder);
            _playbackStore = new PlaybackStateStore(_debugFolder);
            if (themeOverride) settings.Theme = debugTheme;   // the theme menu ticks the theme shown
        }
        if (IsPracticeMode)
        {
            // The practice iPod works on a copy of the library and its own cover cache, so playing or editing in a
            // practice run never saves to the real library.json or ArtworkCache. Both go with the temp folder on exit.
            libraryFolder = Directory.CreateDirectory(Path.Combine(_debugFolder!, "library")).FullName;
            // WHEELHOUSE_DEBUG_LIBRARY=50000: made-up songs (added below) instead of a copy of the real library.
            if (MadeUpSongCount() == 0 && PracticeOpen != "checkup-made-up")
                foreach (var f in Directory.GetFiles(DataFolder, "library*.json"))
                    File.Copy(f, Path.Combine(libraryFolder, Path.GetFileName(f)));
            artworkFolder = Path.Combine(_debugFolder!, "ArtworkCache");
            // WHEELHOUSE_DEBUG_DISPLAY=Amber|Match|…: the Now Playing display's colour for this run.
            if (Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_DISPLAY") is { Length: > 0 } display) settings.DisplayColour = display;
            // WHEELHOUSE_DEBUG_ACCENT=Orange|Graphite|…: the accent colour for this run.
            if (Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_ACCENT") is { Length: > 0 } accent) settings.Accent = accent;
            settings.MiniPlayerOpen = false;   // the pictures start in the full window; "mini" switches by itself
        }
#endif
        CurrentAccent = AccentPalette.Normalize(settings.Accent);
        CurrentDisplay = DisplayPalette.Normalize(settings.DisplayColour);
        ApplyTheme(settings.Theme);   // also paints the accent and the display
        ArtworkCache.Initialize(artworkFolder);

        try
        {
            _library = new MusicLibrary(new LibraryStore(libraryFolder));
        }
        catch (InvalidDataException ex)
        {
            Log.Error("Library unreadable", ex);
            var keep = Path.Combine(libraryFolder, "damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(keep);
            foreach (var f in Directory.GetFiles(libraryFolder, "library*.json")) File.Move(f, Path.Combine(keep, Path.GetFileName(f)));
            MessageBox.Show("Your library file couldn't be read, and neither could its backups. Wheelhouse will start with an empty library; " +
                            "the damaged files were moved to:\n\n" + keep, "Wheelhouse", MessageBoxButton.OK, MessageBoxImage.Warning);
            _library = new MusicLibrary(new LibraryStore(libraryFolder));
        }

#if DEBUG
        if (IsPracticeMode && MadeUpSongCount() is > 0 and var made) _library.AddOrUpdateFromScan(MadeUpSongs(made));
        if (PracticeOpen == "checkup-made-up") _library.AddOrUpdateFromScan(Practice.CheckupSongs.Create(Path.Combine(_debugFolder!, "checkup-music")));
#endif
        var scanner = new LibraryScanner(_library);
        // The practice modes edit only their temp copy of the library: ratings, Get Info and Undo never write to the
        // real music files there. (Remove from Library's Recycle Bin is off there too: Recycler stays null below.)
        var editor = IsPracticeMode ? TagEditor.LibraryOnly(_library) : new TagEditor(_library);
        editor.CoverChanged += ArtworkCache.Forget;
        _editor = editor;
        // CD songs come straight from the drive; every other path is a file.
        var cdPlayback = new CdPlaybackDrives();
        _player = new NAudioPlayer(openStream: cdPlayback.Open);
        var ui = new WpfUiServices(Dispatcher);
        _viewModel = new MainViewModel(_library, scanner, editor, _player, ui, settings, settingsStore);
        var ignoredFolder = DataFolder;
#if DEBUG
        ignoredFolder = _debugFolder ?? DataFolder;
#endif
        _viewModel.CheckupIgnored = new CheckupIgnored(ignoredFolder);
        _viewModel.ThemeChanged += (_, theme) => ApplyTheme(theme);
        _viewModel.AccentChanged += (_, accent) => ApplyAccent(accent);
        _viewModel.DisplayColourChanged += (_, colour) => ApplyDisplay(colour);
        Controls.SmoothScrolling.Start(settings.SmoothScrolling);
        _viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(MainViewModel.SmoothScrolling)) Controls.SmoothScrolling.Set(_viewModel.SmoothScrolling);
        };

        // iPods: the sidebar's DEVICES list and the sync page. Nothing here touches an iPod until one is plugged in,
        // and the app starts the same without one.
        var library = _library;
        if (IsPracticeMode)
        {
            AttachPracticeIpod(library, ui, settings, () => settingsStore.Save(settings), cdPlayback);
#if DEBUG
            // Photos to choose are drawn by the app itself (no request); the real finder is only attached in the else branch below.
            _viewModel.AttachArtistPhotos(new Practice.DrawnPhotos(Dispatcher), new ArtistPhotoStore(Path.Combine(_debugFolder!, "ArtistPhotos")), (what, e) => Log.Error(what, e));
            _viewModel.AttachCoverSearch(PracticeCd.MadeUpCovers(TimeSpan.FromMilliseconds(600)), (what, e) => Log.Error(what, e));
            // Podcasts there are made up too: nothing goes online, episodes go to this run's temp folder.
            settings.PodcastFolder = Path.Combine(_debugFolder!, "podcasts");
            AttachPodcasts(new Practice.PracticePodcasts(Dispatcher), _debugFolder!, settings, () => settingsStore.Save(settings));
            if (PracticeOpen == "podcasts")
                for (var show = 0; show < 3; show++) _ = _podcasts!.SubscribeAsync(Practice.PracticePodcasts.Feed(show));
#endif
        }
        else
        {
            var records = new IpodDeviceRecordStore(IpodDeviceRecordStore.DefaultFolder);   // %LOCALAPPDATA%\Wheelhouse\Devices
            Func<string, IpodGuid?> guid = root => IpodDevice.TryOpen(root)?.ResolveFirewireGuid();
            // Which iPod model it is (read-only): only the models Wheelhouse supports are synced.
            Func<string, IpodModelResult> model = root => IpodDevice.TryOpen(root)?.IdentifyModel() ?? IpodModelResult.Unknown;
            // The converter: the ffmpeg.exe shipped beside the app (or WHEELHOUSE_FFMPEG); without it, songs that need
            // converting are skipped with a reason.
            var ffmpeg = Wheelhouse.Core.Conversion.FfmpegLocator.Find();
            var converter = ffmpeg is null ? null : new Wheelhouse.Core.Conversion.FfmpegConverter(ffmpeg);
            var runner = new IpodSyncRunner(_library, records, editor, guid, model, converter: converter);   // backups: the usual %LOCALAPPDATA% place
            var access = new IpodAccess(records, runner, guid, model, DriveEject.Eject, new IpodPlaylistRemover(records, guid, model),
                new IpodBackups(_library, records, guid, model));
            _viewModel.IpodLinkedSongs = records.LinkedLibraryIds;   // read-only: warns before songs leave the library
            _recycler = new ShellFileRecycler();   // Recycle Bin only; not offered in the practice mode
            _viewModel.Recycler = _recycler;
            DriveEject.ProtectedPaths = () => [DataFolder, .. library.WatchFolders];
            var watcher = new IpodWatcher();
            _ipodWatcher = watcher;
            var pageOptions = new IpodPageOptions { CanConvert = converter is not null, Settings = settings, SaveSettings = () => settingsStore.Save(settings) };
            _viewModel.AttachIpods(watcher, root => new IpodPageViewModel(root, library, access, ui, pageOptions));
            watcher.Start();

            // Audio CDs: the same DEVICES list, a page that plays them and one that imports them. The same IpodAccess as the iPod pages: it
            // holds the lock on the iPods' records. Nothing goes online until a CD is in a drive.
            var cds = CdImportServices.Online(library, access, FfmpegRipEncoder.TryCreate(), Cd.Windows.WindowsCdDrive.Open, settings,
                () => settingsStore.Save(settings), ui, (what, e) => Log.Error(what, e),
                fileReplaced: ArtworkCache.Forget, playback: cdPlayback);
            _cdServices = cds;
            _viewModel.AttachArtistPhotos(cds.ArtistPhotos!, new ArtistPhotoStore(Path.Combine(DataFolder, "ArtistPhotos")), (what, e) => Log.Error(what, e));
            _viewModel.AttachCoverSearch(cds.CoverSearch, (what, e) => Log.Error(what, e));
            AttachPodcasts(new Presentation.Podcasts.PodcastClient(), DataFolder, settings, () => settingsStore.Save(settings));
            var cdWatcher = new CdWatcher();
            _cdWatcher = cdWatcher;
            _viewModel.AttachCds(cdWatcher, disc => new CdPageViewModel(disc, cds));
            cdWatcher.Start();
        }

        // The practice iPod only reads the library: no folder watching or catch-up scan that could change it.
        if (!IsPracticeMode)
        {
            _watcher = new FolderWatcher(_library, scanner);
            _watcher.Applied += (_, result) => ui.Post(() => _viewModel.OnWatcherApplied(result));
            _watcher.Start();
        }

        var window = new MainWindow(_viewModel);
        MainWindow = window;
        window.ShowAtStart();   // or the mini player, when the last run ended in it
        if (_recycler is not null) _recycler.Owner = new System.Windows.Interop.WindowInteropHelper(window).Handle;

        // Carry on where the last session left off: the song is loaded paused at the same place.
        _ = _viewModel.RestorePlaybackAsync(restoreStore);

        if (_library.RecoveredFrom is { } recovered)
        {
            ui.ShowError("Library restored from a backup",
                "The library file was damaged, so Wheelhouse loaded the most recent backup instead:\n\n" + recovered +
                "\n\nRecent changes (the last few minutes or hours) may be missing.");
        }

        // Catch up on anything that changed in the music folders while Wheelhouse was closed.
        if (_library.WatchFolders.Count > 0 && !IsPracticeMode)
            _ = _viewModel.ScanAsync(_library.WatchFolders, "Checking your music folders");
    }

    /// <summary>Debug builds: the WHEELHOUSE_DEBUG_OPEN practice mode ("ipod", "ipod-review", "ipod-sync",
    /// "ipod-selected", "ipod-contents", "ipod-unsupported", "music", "recent", "artists", "albums", "genres", "cd", "cd-play", "cd-import", "cd-cover", "about", "get-info", "equalizer", "mini"), else null. Always null in Release.</summary>
    public static string? PracticeOpen { get; private set; }

    /// <summary>Debug builds with WHEELHOUSE_DEBUG_OPEN=ipod…: the page shows a practice iPod made in %TEMP%.</summary>
    public static bool IsPracticeMode => PracticeOpen is not null;

#if DEBUG
    /// <summary>Debug builds: the temp folder for this run's settings (and the practice iPod), removed on exit.</summary>
    private string? _debugFolder;

#if DEBUG
    /// <summary>WHEELHOUSE_DEBUG_LIBRARY=<c>n</c> (practice mode only): the number of made-up songs, 0 = none.</summary>
    private static int MadeUpSongCount() =>
        int.TryParse(Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_LIBRARY"), out var n) && n > 0 ? n : 0;

    /// <summary>Made-up songs, ten to an album, 1,500 artists and 30 genres at 50,000 (paths under the debug folder; no files).</summary>
    private IEnumerable<Track> MadeUpSongs(int count) => Enumerable.Range(0, count).Select(i =>
    {
        var album = i / 10;
        var artist = $"Artist {album % 1500:0000}";
        return new Track
        {
            Path = Path.Combine(_debugFolder!, "made-up", artist, $"Album {album:0000}", $"{i % 10 + 1} Song {i}.mp3"),
            Title = $"Song {i}", Artist = artist, AlbumArtist = artist, Album = $"Album {album:0000}", TrackNumber = i % 10 + 1,
            Genre = $"Genre {album % 30:00}", Year = 1960 + album % 60, DurationMs = 200_000, FileSize = 1000,
            DateAddedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i),
        };
    }).ToList();

    /// <summary>"get-info": the first three songs of the practice library copy, the first two given different equalizer
    /// presets. Empty outside the practice mode: the real library is never changed.</summary>
    internal IReadOnlyList<Track> PracticeGetInfoSongs()
    {
        if (!IsPracticeMode || _library is not { } library) return [];
        var songs = library.Snapshot().Take(3).ToList();
        string[] presets = ["Rock", "Jazz"];
        foreach (var (song, preset) in songs.Zip(presets)) library.Update([song.Id], t => t.EqPreset = preset);
        return songs;
    }
#endif
#endif

    /// <summary>Debug builds only: hooks the DEVICES list to the practice iPod. No real drive, record store or runner
    /// is made, so %LOCALAPPDATA%\Wheelhouse\Devices is never created or used. Does nothing in Release.</summary>
    private void AttachPracticeIpod(MusicLibrary library, IUiServices ui, AppSettings settings, Action saveSettings, CdPlaybackDrives cdPlayback)
    {
#if DEBUG
        var root = Practice.FakeIpod.Create(_debugFolder!);
        Log.Info("Practice iPod for screenshots (nothing is written to any iPod)");
        var access = new Practice.PracticeIpodAccess(library, Practice.FakeIpod.DevicesFolder, Practice.FakeIpod.ModelFor(PracticeOpen));
        var watcher = new Practice.FakeIpodWatcher(root);
        // Timing for screenshots runs: the page's background and UI steps, and any time the UI thread was stuck.
        // Songs copied from the practice iPod go to this run's temp folder, never to the real music folder.
        settings.IpodImportFolder = Directory.CreateDirectory(Path.Combine(_debugFolder!, "ipod-music")).FullName;
        var options = new IpodPageOptions { Trace = Log.Info, Settings = settings, SaveSettings = saveSettings };
        _viewModel!.AttachIpods(watcher, r => new IpodPageViewModel(r, library, access, ui, options));
        watcher.Start();
        if (PracticeOpen is "cd" or "cd-play" or "cd-import" or "cd-cover") AttachPracticeCd(library, access, ui, settings, saveSettings, cdPlayback);
        Practice.UiStallWatch.Start(Dispatcher, TimeSpan.FromMinutes(2));
#endif
    }

#if DEBUG
    /// <summary>Debug builds only: the practice CD beside the practice iPod. Its names, cover and CUETools Database answer are
    /// made up and no real drive is opened; the songs go to this run's temp folder (and the library's temp copy).</summary>
    private void AttachPracticeCd(MusicLibrary library, IIpodAccess access, IUiServices ui, AppSettings settings, Action saveSettings, CdPlaybackDrives cdPlayback)
    {
        Log.Info("Practice CD for screenshots (no drive is opened, nothing goes online)");
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(_debugFolder!, name)).FullName;
        var cd = new PracticeCd(TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(600), cdText: true);
        var services = cd.Services(library, access, Practice.FakeIpod.RipEncoder(), settings, saveSettings, ui,
            Folder("cd-music"), Folder("cd-work"), (what, e) => Log.Error(what, e), cdPlayback);
        _cdServices = services;
        _viewModel!.AttachCds(cd.Watcher, disc => new CdPageViewModel(disc, services));
    }
#endif

    /// <summary>The subscriptions (podcasts.json in <paramref name="folder"/>) and their page. Nothing goes online until the
    /// person asks, or a show they set to download new episodes is due.</summary>
    private void AttachPodcasts(Presentation.Podcasts.IPodcastClient client, string folder, AppSettings settings, Action saveSettings)
    {
        _podcasts = new Presentation.Podcasts.PodcastLibrary(_library!, new Wheelhouse.Core.Podcasts.PodcastStore(folder), client, () => Presentation.ViewModels.Podcasts.PodcastsViewModel.Folder(settings))
        {
            ShrinkCover = bytes => PictureFile.Shrink(bytes, 600),
            OnError = (what, e) => Log.Error(what, e),
        };
        _viewModel!.AttachPodcasts(_podcasts, saveSettings);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Exiting");
        try
        {
            _ipodWatcher?.Dispose();   // before the view model, which disposes it too (harmless twice)
            _cdWatcher?.Dispose();     // likewise
            // The queue and position, while the player still knows where it is.
            if (_viewModel is not null) _playbackStore?.Save(_viewModel.CapturePlaybackState());
            _viewModel?.Dispose();
            _podcasts?.Dispose();      // before the library: stops the downloads
            _watcher?.Dispose();
            _player?.Dispose();
            _editor?.RetryPendingWrites();   // changes that waited for the song that was playing
            _cdServices?.Dispose();    // after the pages and the player that use it; lets go of the CD drives
            _library?.Dispose(); // saves any pending changes
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown", ex);
        }
#if DEBUG
        Practice.FakeIpod.Delete(_debugFolder);
#endif
        base.OnExit(e);
    }

    public static void ApplyTheme(AppTheme theme)
    {
        IsDark = theme == AppTheme.Dark;
        var dictionaries = Current.Resources.MergedDictionaries;
        var uri = new Uri($"pack://application:,,,/Wheelhouse;component/Themes/{theme}.xaml", UriKind.Absolute);
        dictionaries[0] = new ResourceDictionary { Source = uri };
        foreach (Window w in Current.Windows) NativeMethods.SetDarkTitleBar(w, IsDark);
        ApplyAccent(CurrentAccent);   // the accent's Light or Dark shades for the new theme
    }

    /// <summary>The accent in use (View ▸ Accent Colour); Blue until <see cref="ApplyAccent"/> is called.</summary>
    public static string CurrentAccent { get; private set; } = AccentPalette.Default;

    /// <summary>
    /// Paints the app in an accent (<see cref="AccentPalette"/>; unknown or missing = Blue) for the current theme. The
    /// brushes go into the app's own resources, which outrank the theme dictionary's keys of the same name; every
    /// control uses them through DynamicResource, so the change shows at once. Fixed whatever the accent: warning and
    /// error red, the taskbar's red, the iPod capacity bar's colours, the grey SelectionInactive, RowHover, the EDITED
    /// badge, the dividers' hover line and the grey glass (a toggle that is on included).
    /// </summary>
    public static void ApplyAccent(string? name)
    {
        CurrentAccent = AccentPalette.Normalize(name);
        var c = AccentPalette.Get(CurrentAccent, IsDark);
        var res = Current.Resources;
        res["AccentBrush"] = Solid(c.AccentInk);
        res["AccentText"] = Solid(c.AccentText);
        res["AccentBorderBrush"] = Solid(c.AccentBorder);
        var rest = AccentPalette.RestGradient(c);
        res["AccentButtonBackground"] = Vertical(rest.Top, rest.Bottom);
        var hover = AccentPalette.HoverGradient(c);
        res["AccentButtonHover"] = Vertical(hover.Top, hover.Bottom);
        var pressed = AccentPalette.PressedGradient(c);
        res["AccentButtonPressed"] = Vertical(pressed.Top, pressed.Bottom);
        res["SelectionActive"] = Solid(c.SelectionActive);
        res["SelectionActiveMuted"] = Solid(c.SelectionActiveMuted);
        res["SelectionActiveStarDot"] = Solid(c.SelectionActiveStarDot);
        res["SelectionBackground"] = Solid(c.SelectionSoft);
        res["NowPlayingBrush"] = Solid(c.NowPlaying);
        var porthole = PortholeColors.For(CurrentAccent);
        res["PortholeGlass"] = Vertical(porthole.GlassTop, porthole.GlassBottom);
        res["PortholeBars"] = Vertical(porthole.BarTop, porthole.BarBottom);
        var sky = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        sky.GradientStops.Add(new(ToColor(porthole.SkyTop), 0));
        sky.GradientStops.Add(new(ToColor(porthole.SkyMiddle), 0.5));
        sky.GradientStops.Add(new(ToColor(porthole.SkyBottom), 1));
        sky.Freeze();
        res["PortholeSky"] = sky;
        for (var i = 0; i < porthole.Waves.Count; i++) res["PortholeWave" + (i + 1)] = Solid(porthole.Waves[i]);
        res["PortholeCrest"] = Solid(porthole.Crest);
        res["PortholeMoon"] = Solid(porthole.Moon);
        var (inner, outer) = (ToColor(porthole.Crest), ToColor(porthole.Crest));
        (inner.A, outer.A) = (0x99, 0);
        var glow = new System.Windows.Media.RadialGradientBrush(inner, outer);
        glow.Freeze();
        res["PortholeGlow"] = glow;
        var (dark, middle, light) = (ToColor(porthole.WaterDark), ToColor(porthole.WaterMiddle), ToColor(porthole.WaterLight));
        (dark.A, middle.A, light.A) = (0xB8, 0x80, 0xE0);
        var water = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        water.GradientStops.Add(new(dark, 0));
        water.GradientStops.Add(new(middle, 0.5));
        water.GradientStops.Add(new(light, 1));
        water.Freeze();
        res["PortholeWater"] = water;
        res["PortholeWaterEdge"] = Solid(porthole.WaterDark);
        ApplyDisplay(CurrentDisplay);   // "Match Accent Colour" follows the accent
    }

    /// <summary>The Now Playing display's colour in use (View ▸ Display Colour).</summary>
    public static string CurrentDisplay { get; private set; } = DisplayPalette.Default;

    /// <summary>Paints the Now Playing display, here and in the mini player (<see cref="DisplayPalette"/>), for the current
    /// theme and accent, in the same way as <see cref="ApplyAccent"/>.</summary>
    public static void ApplyDisplay(string? name)
    {
        CurrentDisplay = DisplayPalette.Normalize(name);
        var c = DisplayPalette.Get(CurrentDisplay, CurrentAccent, IsDark);
        var res = Current.Resources;
        res["LcdBackground"] = Solid(c.Background);
        res["LcdBorder"] = Solid(c.Border);
        res["LcdText"] = Solid(c.Text);
        res["LcdSubtext"] = Solid(c.Subtext);
        res["LcdInk"] = Solid(c.Ink);
        res["LcdTrack"] = Solid(c.Track);
    }

    private static System.Windows.Media.Color ToColor(string hex)
    {
        var (r, g, b) = AccentPalette.Parse(hex);
        return System.Windows.Media.Color.FromRgb(r, g, b);
    }

    private static System.Windows.Media.SolidColorBrush Solid(string hex)
    {
        var brush = new System.Windows.Media.SolidColorBrush(ToColor(hex));
        brush.Freeze();
        return brush;
    }

    private static System.Windows.Media.LinearGradientBrush Vertical(string top, string bottom)
    {
        var brush = new System.Windows.Media.LinearGradientBrush(ToColor(top), ToColor(bottom), new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled (UI)", e.Exception);
        e.Handled = true;
        var text = "Something went wrong, but Wheelhouse will keep running.\n\n" + e.Exception.Message +
                   "\n\nDetails were saved to:\n" + Path.Combine(DataFolder, "wheelhouse.log");
        // Over a window that is on screen, so it can't open behind the always-on-top mini player. (Not by switching back
        // to the full window: the error may have come from that switch.)
        var owner = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                    ?? (MainWindow is { IsVisible: true } main ? main : null)
                    ?? Windows.OfType<Views.MiniPlayerWindow>().FirstOrDefault(w => w.IsVisible);
        if (owner is not null) MessageBox.Show(owner, text, "Wheelhouse", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(text, "Wheelhouse", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
