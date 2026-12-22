using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Wheelhouse.App.Controls;
using Wheelhouse.App.Interop;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _tick;
    private readonly PaneLayout _panes;
    private MediaKeys? _mediaKeys;
    private Services.WindowsMediaControls? _mediaControls;
    private Point _dragStart;
    private QueueItemViewModel? _dragItem;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        _panes = new PaneLayout(vm.Settings);
        InitializeComponent();
        ApplyPaneSizes();   // the remembered sizes (fitted to the window again once it has its size)
        SeekBar.Attach(SeekSlider, vm);   // dragging the seek bar isn't undone by the position ticks
        // Click-to-rate: a star click rates that row's song and leaves the selection as it was (see OnSongGridPress).
        SongGrid.AddHandler(StarRating.StarClickedEvent, new EventHandler<StarClickedEventArgs>(OnStarClicked));
        SongGrid.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnSongGridPress), handledEventsToo: true);
        SongGrid.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnSongGridPressDone), handledEventsToo: true);
        // Dragging songs: after the star handler above, so a press on the stars never starts a drag (see MainWindow.Drag).
        SongGrid.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnSongGridDragPress));
        SetUpColumns();   // the remembered columns (MainWindow.Columns)
        SetUpTaskbar();   // thumbnail buttons and progress (MainWindow.Taskbar)
        SetUpTilePage();   // menus, drags and stars of the Artists, Albums and Genres pages (MainWindow.LibraryPages)
        // The seek bar's hover time closes with the window going to the back or being minimised.
        Deactivated += (_, _) => SeekPreviewPopup.IsOpen = false;
        StateChanged += (_, _) => SeekPreviewPopup.IsOpen = false;
        SetUpTitleBar();   // the top bar as title bar (MainWindow.TitleBar)
        RestorePlacement();
#if DEBUG
        // Debug builds only: WHEELHOUSE_DEBUG_OPEN=playback|smart|folders opens that dialog at startup, for screenshots and
        // checks ("folders" only shows the Music Folders window; it never removes anything by itself);
        // ipod, ipod-review, ipod-sync, ipod-selected, ipod-contents and ipod-unsupported open the practice iPod's page (see App.AttachPracticeIpod);
        // cd, cd-play, cd-import and cd-cover open the practice CD's pages (see App.AttachPracticeCd);
        // music runs the same practice mode but stays on the Music view; about does too, and opens About Wheelhouse (the
        // pictures are then of that window); get-info opens Get Info on three songs (pictured as the dialog over this window);
        // equalizer opens the Equalizer window (owned by this one, so ShotHook pictures it); mini plays a song muted and
        // switches to the mini player (ShotHook pictures that while this window is hidden).
        if (App.PracticeOpen is { } mode)   // matched once, in App (Practice.FakeIpod.ModeFor)
        {
            ContentRendered += async (_, _) =>
            {
                try { await OpenPracticeIpodAsync(mode); }
                catch (Exception ex) { Services.Log.Error("Debug open " + mode, ex); }
            };
        }
        if (App.PracticeOpen is not (null or "about")) Practice.ShotHook.Start(this);   // WHEELHOUSE_DEBUG_SHOTS: pictures of this window
        switch (Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_OPEN"))
        {
            case "playback":
                ContentRendered += (_, _) => Dispatcher.BeginInvoke(() => _vm.PlaybackSettingsCommand.Execute(null));
                break;
            case "smart": // edits the first smart playlist
                ContentRendered += (_, _) => Dispatcher.BeginInvoke(() =>
                    _vm.EditSmartPlaylistCommand.Execute(_vm.Playlists.FirstOrDefault(p => p.IsSmart)));
                break;
            case "folders":
                ContentRendered += (_, _) => Dispatcher.BeginInvoke(() => _vm.MusicFoldersCommand.Execute(null));
                break;
        }
#endif

        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += (_, _) =>
        {
            _vm.Tick();
            _mediaControls?.Tick();
        };
        _tick.Start();

        _vm.NowPlayingFocusRequested += (_, id) => ScrollToTrack(id);
        _vm.ListOpened += (_, id) => OpenListAt(id);
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        SourceInitialized += (_, _) =>
        {
            NativeMethods.SetDarkTitleBar(this, App.IsDark);
            _mediaControls = Services.WindowsMediaControls.TryCreate(this, _vm);
            // Windows sends the media keys to the app that plays. Only without its controls does Wheelhouse take them for itself.
            _mediaKeys = new MediaKeys(this, _vm.OnMediaButton, global: _mediaControls is null);
        };
        Loaded += (_, _) => UpdateSortArrows();
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            _mini?.CloseForExit();   // the mini player goes too (it never closes by itself)
        };
    }

#if DEBUG
    /// <summary>Debug hook: selects the practice iPod, then (by mode) opens Review, starts the scripted sync, or picks
    /// a playlist and an artist in Selected mode. "recent" opens the Recently Added page. In the CD modes it selects the practice CD; "cd-play" plays it, muted, and
    /// "cd-import" imports it.</summary>
    private async Task OpenPracticeIpodAsync(string mode)
    {
        if (mode is "mini" or "porthole" or "porthole-full")
        {
            // "music", then a song of the library copy playing muted (this run's settings aren't kept), in the mini player.
            _vm.SelectedSource = _vm.MusicSource;
            for (var i = 0; i < 100 && _vm.Tracks.Count == 0; i++) await Task.Delay(100);
            var songs = _vm.Tracks.Select(r => r.Track).ToList();
            // Made-up songs (WHEELHOUSE_DEBUG_LIBRARY) have no file: only the first 200 are looked at.
            var playable = songs.FindIndex(0, Math.Min(200, songs.Count), t => System.IO.File.Exists(t.Path));
            if (playable >= 0)
            {
                _vm.Volume = 0;
                _vm.PlayFrom(songs, playable, "Music");
            }
            if (mode == "mini") _vm.SetMiniPlayer(true);
            else
            {
                _vm.Spot = NowPlayingSpot.Porthole;
                _vm.IsPortholeOpen = true;
                _vm.IsPortholeFullScreen = mode == "porthole-full";
            }
            return;
        }
        if (mode is "music" or "about" or "get-info" or "equalizer" or "checkup" or "checkup-made-up")
        {
            // Same safe practice run, but the main Music view stays in front (screenshots of the menu bar, dividers…).
            _vm.SelectedSource = _vm.MusicSource;
            if (mode == "about") ShowAbout();
            if (mode is "checkup" or "checkup-made-up") _vm.LibraryCheckupCommand.Execute(null);
            if (mode == "equalizer") _vm.EqualizerCommand.Execute(null);   // not modal: the pictures are then of that window
            if (mode == "get-info")
            {
                _vm.SelectedRows = ((App)Application.Current).PracticeGetInfoSongs().Select(t => new TrackRowViewModel(t)).ToList();
                _vm.GetInfoCommand.Execute(null);   // does nothing with an empty library
            }
            return;
        }
        SourceKind? view = mode switch
        {
            "artists" => SourceKind.Artists, "albums" => SourceKind.Albums, "genres" => SourceKind.Genres, "recent" => SourceKind.RecentlyAdded,
            "audiobooks" => SourceKind.Audiobooks, "podcasts" => SourceKind.Podcasts, _ => null,
        };
        if (view is { } kind)
        {
            _vm.SelectedSource = _vm.LibrarySources.First(s => s.Kind == kind);
            return;
        }
        var cd = mode is "cd" or "cd-play" or "cd-import" or "cd-cover";
        SourceItem? Wanted() => _vm.DeviceSources.FirstOrDefault(s => s.IsCd == cd);
        for (var i = 0; i < 100 && Wanted() is null; i++) await Task.Delay(100);
        if (Wanted() is not { } device) return;
        _vm.SelectedSource = device;
        if (cd)
        {
            if (mode == "cd" || _vm.CurrentCdPage is not { } cdPage || _vm.CurrentCdPlayer is not { } cdPlayer) return;
            if (mode != "cd-play") _vm.ShowCdImport(cdPlayer);
            // The names first, then (started by them) the cover.
            for (var i = 0; i < 100 && (cdPage.IsLookingUp || cdPage.IsGettingCover); i++) await Task.Delay(100);
            if (mode == "cd-play")
            {
                // Muted (this run's settings aren't kept): its tones are only for the pictures and the visualizer.
                _vm.Volume = 0;
                _vm.ShowUpNext = true;
                cdPlayer.PlaySong(cdPlayer.Songs[1]);
                return;
            }
            if (mode == "cd-cover")
            {
                cdPage.LookUpCoverCommand.Execute(null);
                return;
            }
            if (cdPage.ImportCommand.CanExecute(null)) cdPage.ImportCommand.Execute(null);
            return;
        }
        if (_vm.CurrentIpodPage is not { } page) return;
        switch (mode)
        {
            case "ipod-review":
                await page.WhenIdleAsync();
                if (page.ReviewCommand.CanExecute(null)) page.ReviewCommand.Execute(null);
                break;
            case "ipod-sync":
                await page.WhenIdleAsync();
                // The overview is modal: this runs once it's up.
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
                {
                    if (OwnedWindows.OfType<IpodOverviewWindow>().FirstOrDefault()?.DataContext is Presentation.ViewModels.IpodOverviewViewModel o) o.SyncNowCommand.Execute(null);
                });
                if (page.SyncCommand.CanExecute(null)) page.SyncCommand.Execute(null);
                break;
            case "ipod-overview" or "ipod-overview-open":
                await page.WhenIdleAsync();
                if (mode == "ipod-overview-open") _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
                {
                    if (OwnedWindows.OfType<IpodOverviewWindow>().FirstOrDefault()?.DataContext is not Presentation.ViewModels.IpodOverviewViewModel { Rows.Count: > 0 } o) return;
                    o.Rows[0].IsExpanded = true;
                    if (o.Rows.Count > 1 && o.Rows[1].Depth == 1) o.Rows[1].IsExpanded = true;
                });
                if (page.SyncCommand.CanExecute(null)) page.SyncCommand.Execute(null);
                break;
            case "ipod-contents":
                page.ShowsContents = true;
                await page.WhenIdleAsync();
                if (page.Contents.Playlists.FirstOrDefault() is { } onIpod) onIpod.IsTicked = true;
                if (page.Contents.Rows.FirstOrDefault() is { } first) first.IsExpanded = true;
                if (page.Contents.Rows.Count > 1 && page.Contents.Rows[1].Depth == 1) page.Contents.Rows[1].IsExpanded = true;
                break;
            case "ipod-backups" or "ipod-restore":
                page.ShowsBackups = true;
                await page.WhenIdleAsync();
                if (page.Backups.Rows.LastOrDefault(r => r.IsMine) is { } oldest) oldest.IsSelected = true;
                if (mode == "ipod-restore" && page.Backups.RestoreCommand.CanExecute(null)) page.Backups.RestoreCommand.Execute(null);
                break;
            case "ipod-selected":
                page.IsSelectedMode = true;
                await page.WhenIdleAsync();
                if (page.Playlists.FirstOrDefault() is { } playlist) playlist.IsTicked = true;
                if (page.Artists.FirstOrDefault() is { } artist) artist.IsTicked = true;
                break;
        }
    }
#endif

    // ---------- Resizable areas (sizes, limits and memory are PaneLayout's; this only measures and applies) ----------

    private Point _splitterDragOrigin;

    // ===== Top bar in a narrow window =====

    private double _baseMinWidth = double.NaN;

    private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e) => FitToolbar();

    /// <summary>
    /// Sizes the search box and volume slider, so Now Playing keeps its room (the order is <see cref="ToolbarLayout"/>'s).
    /// Also raises the window's minimum width if this screen's fonts need more than the XAML value, so nothing in the bar
    /// can overlap.
    /// </summary>
    private void FitToolbar()
    {
        if (ToolbarGrid.ActualWidth <= 0) return;
        if (double.IsNaN(_baseMinWidth)) _baseMinWidth = MinWidth;
        // Now Playing stretches into the free space, up to its largest width (the rule's, so XAML can't drift from it).
        if (NowPlayingDisplay.MaxWidth != ToolbarLayout.NowPlayingMax) NowPlayingDisplay.MaxWidth = ToolbarLayout.NowPlayingMax;
        if (NowPlayingDisplay.MinWidth != ToolbarLayout.NowPlayingMin) NowPlayingDisplay.MinWidth = ToolbarLayout.NowPlayingMin;

        // The menus, the app's name and the window buttons share the bar's first line; everything else goes below it.
        // The left column is at least as wide as the menu.
        if (MainMenu.ActualHeight > 0)
        {
            var below = Math.Max(0, Math.Ceiling(MainMenu.ActualHeight - ToolbarBorder.Padding.Top));
            if (Math.Abs(ToolbarGrid.Margin.Top - below) >= 1) ToolbarGrid.Margin = new Thickness(0, below, 0, 0);
            var wide = Math.Max(0, Math.Ceiling(MainMenu.ActualWidth - ToolbarBorder.Padding.Left));
            if (Math.Abs(LeftControls.MinWidth - wide) >= 1) LeftControls.MinWidth = wide;
        }

        // Everything in the bar that keeps its size whatever the width.
        // (When the menu is wider than the buttons, the volume slider can't win room back from it.)
        double leftFixed = Math.Max(LeftControls.ActualWidth - VolumeSlider.ActualWidth, LeftControls.MinWidth - ToolbarLayout.VolumeNarrow);
        double rightFixed = RightControls.ActualWidth - SearchBox.ActualWidth;
        double margins = 2 * ToolbarLayout.NowPlayingGap;
        double room = ToolbarGrid.ActualWidth - leftFixed - rightFixed - margins;

        var fit = ToolbarLayout.Fit(room);
        if (SearchBox.Width != fit.SearchWidth) SearchBox.Width = fit.SearchWidth;
        if (VolumeSlider.Width != fit.VolumeWidth) VolumeSlider.Width = fit.VolumeWidth;
        if (!Equals(SearchBox.Tag, fit.SearchHint)) SearchBox.Tag = fit.SearchHint;

        // Now Playing sits in the middle of the window, under the app's name, while there's room for that.
        var (gapLeft, gapRight) = ToolbarLayout.NowPlayingGaps(leftFixed + fit.VolumeWidth, rightFixed + fit.SearchWidth, fit.NowPlayingWidth);
        if (Math.Abs(NowPlayingDisplay.Margin.Left - gapLeft) >= 0.5 || Math.Abs(NowPlayingDisplay.Margin.Right - gapRight) >= 0.5)
            NowPlayingDisplay.Margin = new Thickness(gapLeft, 0, gapRight, 0);
        // The visualizer's side of the display is 28 wider than the cover's (70 + 12 against 44 + 10); a narrow display keeps the room.
        double shown = Math.Min(ToolbarLayout.NowPlayingMax, room - fit.SearchWidth - fit.VolumeWidth + margins - gapLeft - gapRight);
        double even = Math.Clamp(shown - ToolbarLayout.NowPlayingComfortable, 0, 28);
        if (Math.Abs(NowPlayingLines.Margin.Right - even) >= 0.5) NowPlayingLines.Margin = new Thickness(0, 0, even, 0);

        // The window can't get narrower than the bar's smallest layout (plus the window frame around the bar).
        double frame = ActualWidth - ToolbarGrid.ActualWidth;
        double needed = Math.Ceiling(leftFixed + rightFixed + margins + ToolbarLayout.MinRoom + frame);
        double min = Math.Max(_baseMinWidth, needed);
        if (ActualWidth > 0 && Math.Abs(MinWidth - min) >= 1) MinWidth = min;
    }

    /// <summary>Tells the layout the space there is now, then sizes the sidebar, Up Next, Cover Flow and the browser.</summary>
    private void ApplyPaneSizes()
    {
        _panes.BodyWidth = Body.ActualWidth;
        _panes.ContentHeight = MainContent.ActualHeight;
        _panes.UpNextShown = _vm.ShowUpNext;
        SidebarColumn.Width = new GridLength(_panes.SidebarWidth);
        UpNextPanel.Width = _panes.UpNextWidth;
        CoverFlowPanel.Height = _panes.CoverFlowHeight;
        BrowserPanel.Height = _panes.BrowserHeight;
    }

    private void OnPaneAreaSizeChanged(object sender, SizeChangedEventArgs e) => ApplyPaneSizes();

    private void OnSplitterDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Pane pane }) return;
        ApplyPaneSizes();
        _splitterDragOrigin = Mouse.GetPosition(this);   // window coordinates: they don't move while the divider does
        _panes.BeginDrag(pane);
    }

    private void OnSplitterDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Pane pane }) return;
        var now = Mouse.GetPosition(this);
        _panes.DragTo(pane, PaneLayout.IsWidth(pane) ? now.X - _splitterDragOrigin.X : now.Y - _splitterDragOrigin.Y);
        ApplyPaneSizes();
    }

    /// <summary>
    /// Double-click a divider: that area goes back to its usual size. Handled here, on the second press, so the press
    /// never starts a drag that could undo the reset (and any drag still running is cancelled).
    /// </summary>
    private void OnSplitterMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || sender is not Thumb { Tag: Pane pane } thumb) return;
        thumb.CancelDrag();
        _panes.Reset(pane);
        ApplyPaneSizes();
        e.Handled = true;
    }

    // ---------- Window placement ----------

    private void RestorePlacement()
    {
        var s = _vm.Settings;
        if (s.WindowWidth >= MinWidth) Width = s.WindowWidth;
        if (s.WindowHeight >= MinHeight) Height = s.WindowHeight;
        var onScreen = !double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop)
                       && s.WindowLeft > SystemParameters.VirtualScreenLeft - 50
                       && s.WindowTop > SystemParameters.VirtualScreenTop - 50
                       && s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
                       && s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;
        if (onScreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Closing during an iPod sync or a CD import asks first (the view model decides); on yes it stops, and the
    /// window closes once the songs that were already read have been finished. <see cref="OnClosing"/> then looks again
    /// whether anything is running.</summary>
    private async void StopSyncsThenClose()
    {
        _closePending = true;
        bool mayClose;
        try
        {
            // Out of the Closing event first: WPF refuses Close() inside it, and the sync or import may end by itself
            // while the question is showing (then there is nothing to wait for).
            await Dispatcher.Yield();
            _vm.SetMiniPlayer(false);   // "Stop the sync?" needs the full window (shown only now: never during Closing)
            mayClose = await _vm.StopSyncsForCloseAsync();
        }
        finally { _closePending = false; }
        if (mayClose) Close();
    }

    /// <summary>A close is already waiting for the question or for the sync or import to stop: more close requests are ignored.</summary>
    private bool _closePending;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // While this runs the window can't be shown: a switch back from the mini player waits (ApplyMiniPlayer).
        IsClosing = true;
        // First, whatever happens next: when Windows logs off or shuts down, the window closes even if this is cancelled.
        SaveWindowLayout();
        if (_closePending)
        {
            e.Cancel = true;
            IsClosing = false;
            return;
        }
        if (_vm.IsBusyWithDevices)
        {
            e.Cancel = true;
            IsClosing = false;
            StopSyncsThenClose();   // switches back to the full window, then asks "Stop the sync?", after this event
            return;
        }
        _tick.Stop();
        _mediaKeys?.Dispose();
        _mediaControls?.Dispose();
        // Windows itself can still refuse the close: then the window is usable again (Closed comes before this runs otherwise).
        Dispatcher.BeginInvoke(() => { if (!_closed) IsClosing = false; });
    }

    /// <summary>Saves the window's place and size and the song list's columns (with the other settings).</summary>
    private void SaveWindowLayout()
    {
        var s = _vm.Settings;
        // Never shown (this run stayed in the mini player): its place is still the saved one, or not worked out yet.
        if (IsLoaded)
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
            s.WindowMaximized = WindowState == WindowState.Maximized;
            SaveColumnLayout();   // order, widths and shown columns (unchanged when never shown)
        }
        _vm.SaveSettings();   // a Debug practice/theme run saves to its temp folder instead (see App.OnStartup)
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SortColumn) or nameof(MainViewModel.SortAscending)) UpdateSortArrows();
        if (e.PropertyName == nameof(MainViewModel.IsDarkTheme)) NativeMethods.SetDarkTitleBar(this, App.IsDark);
        if (e.PropertyName == nameof(MainViewModel.ShowUpNext)) ApplyPaneSizes();   // Up Next takes room from the list only while shown
        if (e.PropertyName is nameof(MainViewModel.IsPlaying) or nameof(MainViewModel.CanPlayPause) or nameof(MainViewModel.HasNowPlaying))
            UpdateThumbButtons();
        if (e.PropertyName == nameof(MainViewModel.Taskbar)) UpdateTaskbarProgress();
        if (e.PropertyName == nameof(MainViewModel.IsMiniPlayer)) ApplyMiniPlayer();
        if (e.PropertyName == nameof(MainViewModel.IsPortholeOpen)) FocusPorthole();
        if (e.PropertyName == nameof(MainViewModel.IsPortholeFullScreen)) ApplyPortholeFullScreen();
    }

    /// <summary>The keys go to the porthole while it is up (not to the page behind it), and back to the page afterwards.</summary>
    private void FocusPorthole()
    {
        if (_vm.IsPortholeOpen) Dispatcher.BeginInvoke(() => { if (_vm.IsPortholeOpen) PortholePage.Focus(); }, DispatcherPriority.Input);
        else if (PortholePage.IsKeyboardFocusWithin)
        {
            if (_vm.IsTilePage) TilePage.Focus();
            else SongGrid.Focus();
        }
    }

    /// <summary>A click on the page that is chosen already changes nothing by itself, but it too goes back from the porthole.</summary>
    private void OnSidebarClick(object sender, MouseButtonEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is Visual; at = VisualTreeHelper.GetParent(at))
            if (at is ListBoxItem) { _vm.ClosePorthole(); return; }
    }

    // ---------- Keyboard shortcuts ----------

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var typing = Keyboard.FocusedElement is TextBox;
        // Moving through the menu bar with the keyboard (Alt, arrows, Enter): leave the keys to the menu.
        if (Keyboard.FocusedElement is MenuItem) return;

        if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat) _vm.IsPortholeFullScreen = true;
            e.Handled = true;
            return;
        }

        if (typing && e.Key == Key.Escape && ReferenceEquals(Keyboard.FocusedElement, SearchBox))
        {
            _vm.SearchText = "";
            if (_vm.IsTilePage) TilePage.Focus();
            else SongGrid.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && !typing && _vm.IsPortholeOpen)
        {
            _vm.ClosePorthole();
            e.Handled = true;
            return;
        }

        if (ctrl)
        {
            // With Alt held, WPF reports the key as Key.System and puts the real key in SystemKey.
            switch (e.Key == Key.System ? e.SystemKey : e.Key)
            {
                case Key.F: SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return;
                case Key.I: if (_vm.GetInfoCommand.CanExecute(null)) _vm.GetInfoCommand.Execute(null); e.Handled = true; return;
                case Key.Z when !typing: _vm.UndoCommand.Execute(null); e.Handled = true; return;
                case Key.Right when !typing: _vm.Next(); e.Handled = true; return;
                case Key.Left when !typing: _vm.Previous(); e.Handled = true; return;
                case Key.A when !typing && _vm.ShowsSongs: SelectAllSongs(); e.Handled = true; return;   // in the search box it selects the text
                case Key.Up: _vm.Volume += VolumeStep; e.Handled = true; return;
                case Key.Down: _vm.Volume -= VolumeStep; e.Handled = true; return;
                case Key.L: _vm.FocusNowPlayingCommand.Execute(null); e.Handled = true; return;
                case Key.OemComma: _vm.PlaybackSettingsCommand.Execute(null); e.Handled = true; return;
                // Ctrl+Alt is AltGr on many keyboards (AltGr+E = €), so never while typing.
                case Key.E when !typing && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt): _vm.EqualizerCommand.Execute(null); e.Handled = true; return;
                case Key.M when !typing && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): _vm.ToggleMiniPlayerCommand.Execute(null); e.Handled = true; return;
                case Key.N when Keyboard.Modifiers.HasFlag(ModifierKeys.Alt): _vm.NewSmartPlaylistCommand.Execute(null); e.Handled = true; return;
                case Key.N when shift: _vm.NewPlaylistFromSelectionCommand.Execute(null); e.Handled = true; return;
                case Key.N: _vm.NewPlaylistCommand.Execute(null); e.Handled = true; return;
                case Key.O: _vm.AddMusicFolderCommand.Execute(null); e.Handled = true; return;
                case Key.D1: _vm.ShowCoverFlowCommand.Execute(null); e.Handled = true; return;
                case Key.D2: _vm.ShowBrowserCommand.Execute(null); e.Handled = true; return;
                case Key.U: _vm.ShowUpNext = !_vm.ShowUpNext; e.Handled = true; return;
                case Key.D0 when !typing: _vm.SetRatingCommand.Execute(0); e.Handled = true; return;
                case Key.D3 when !typing: _vm.SetRatingCommand.Execute(3); e.Handled = true; return;
                case Key.D4 when !typing: _vm.SetRatingCommand.Execute(4); e.Handled = true; return;
                case Key.D5 when !typing: _vm.SetRatingCommand.Execute(5); e.Handled = true; return;
            }
        }

        // A row of the iPod page's On This iPod tab: Space ticks it, Left and Right close and open it (IpodContentsView).
        var onTickRow = Keyboard.FocusedElement is ListBoxItem { DataContext: Presentation.ViewModels.IpodContentsPlaylistViewModel or Presentation.ViewModels.IpodOverviewRowViewModel
            or Presentation.ViewModels.IpodBackupRowViewModel };
        if (!typing && !(onTickRow && Keyboard.Modifiers == ModifierKeys.None && (e.Key is Key.Space or Key.Left or Key.Right)))
        {
            switch (e.Key)
            {
                case Key.Space:
                    _vm.PlayPause();
                    e.Handled = true;
                    break;
                // Without a song loaded, Left and Right go on to Cover Flow and the tile pages. One press is one jump:
                // the repeats of a held key would run through the whole song in a second.
                case Key.Left or Key.Right when Keyboard.Modifiers == ModifierKeys.None && _vm.HasNowPlaying:
                    if (!e.IsRepeat) _vm.SkipSeconds(e.Key == Key.Right ? SkipStep : -SkipStep);
                    e.Handled = true;
                    break;
                case Key.F5:
                    _vm.RescanCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }
    }

    // ---------- Song list ----------

    private void OnSongSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectionBeforeStarPress is not null) return;   // a press on the stars: put back in OnSongGridPressDone
        _vm.SelectedRows = SongGrid.SelectedItems.Cast<object>().ToList();
    }

    // A press on a row's stars must not change the selection. StarRating marks the press handled, but DataGridCell
    // selects its row on the bubbling MouseLeftButtonDown even when it is handled (a class handler with
    // handledEventsToo; checked with a test window, Dec 11 2026), and a handled event can't be kept from it. So the
    // selection is noted as the press starts (the grid sees the tunnelling press first) and put back when the same
    // press bubbles back up to the grid (after the cell); nothing in between reaches the view model.
    private List<object>? _selectionBeforeStarPress;

    private void OnSongGridPress(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<StarRating>(e.OriginalSource as DependencyObject) is null) return;
        _selectionBeforeStarPress = SongGrid.SelectedItems.Cast<object>().ToList();
    }

    private void OnSongGridPressDone(object sender, MouseButtonEventArgs e)
    {
        if (_selectionBeforeStarPress is not { } before) return;
        try
        {
            if (Mouse.Captured is DependencyObject captured && (ReferenceEquals(captured, SongGrid) || FindAncestor<DataGrid>(captured) == SongGrid))
                Mouse.Capture(null);   // the cell also began a drag-select; end it so moving the mouse selects nothing
            if (!SongGrid.SelectedItems.Cast<object>().SequenceEqual(before))
            {
                SongGrid.SelectedItems.Clear();
                foreach (var item in before) SongGrid.SelectedItems.Add(item);
            }
        }
        finally { _selectionBeforeStarPress = null; }
    }

    private void OnStarClicked(object? sender, StarClickedEventArgs e)
    {
        e.Handled = true;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRowViewModel row) _ = _vm.RateRowAsync(row, e.Stars);
    }

    private void OnSongDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<StarRating>(e.OriginalSource as DependencyObject) is not null) return;   // rating, not playing
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is { DataContext: TrackRowViewModel row })
        {
            _vm.PlayRowCommand.Execute(row);
            e.Handled = true;
        }
    }

    private void OnSongGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.PlaySelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            // Music: remove from the library (asks first). A regular playlist: remove from the playlist only.
            if (_vm.DeleteMeansLibrary) _vm.RemoveFromLibraryCommand.Execute(null);
            else if (_vm.SelectedSource?.Kind == SourceKind.Playlist) _vm.RemoveFromPlaylistCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---------- Type to jump (song list and browser columns) ----------

    private readonly TypeAhead _typeAhead = new();
    private object? _typeAheadList;

    /// <summary>The text typed so far in this list (letters within a second of each other add up), or null when the
    /// key isn't for us: shortcuts with Ctrl/Alt, and Space, stay as they are (Space is play/pause in the window).</summary>
    private string? TypedPrefix(object list, TextCompositionEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return null;
        if (Keyboard.FocusedElement is TextBox) return null;
        if (!ReferenceEquals(list, _typeAheadList))
        {
            _typeAhead.Reset();
            _typeAheadList = list;
        }
        return _typeAhead.Add(e.Text, DateTime.UtcNow);
    }

    private async void OnSongGridTextInput(object sender, TextCompositionEventArgs e)
    {
        if (TypedPrefix(SongGrid, e) is not { } prefix) return;
        e.Handled = true;
        ShowTypeJumpNote($"{_vm.TypeJumpColumnName}: {prefix}");
        if (await _vm.JumpAsync(prefix) is not { } found) return;   // searched off the UI thread; null = a newer search
        ShowTypeJumpNote(found.Note);
        if (found.Row is not { } row) return;
        SongGrid.SelectedItem = row;
        SongGrid.ScrollIntoView(row);
        if (SongGrid.Columns.Count > 0) SongGrid.CurrentCell = new DataGridCellInfo(row, SongGrid.Columns[0]);   // arrows carry on from here
    }

    private DispatcherTimer? _typeJumpTimer;

    /// <summary>Shows the typed text and column over the song list; it fades once the typing window has passed.</summary>
    private void ShowTypeJumpNote(string text)
    {
        TypeJumpText.Text = text;
        TypeJumpNote.BeginAnimation(OpacityProperty, null);
        TypeJumpNote.Opacity = 1;
        TypeJumpNote.Visibility = Visibility.Visible;
        if (_typeJumpTimer is null)
        {
            _typeJumpTimer = new DispatcherTimer { Interval = TypeAhead.Window };
            _typeJumpTimer.Tick += (_, _) =>
            {
                _typeJumpTimer!.Stop();
                if (!SystemParameters.ClientAreaAnimation)
                {
                    TypeJumpNote.Visibility = Visibility.Collapsed;
                    return;
                }
                var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
                fade.Completed += (_, _) => { if (TypeJumpNote.Opacity == 0) TypeJumpNote.Visibility = Visibility.Collapsed; };
                TypeJumpNote.BeginAnimation(OpacityProperty, fade);
            };
        }
        _typeJumpTimer.Stop();
        _typeJumpTimer.Start();
    }

    private async void OnBrowserTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not ListBox { ItemsSource: IReadOnlyList<BrowserItem> items } list) return;
        if (TypedPrefix(list, e) is not { } prefix) return;
        e.Handled = true;
        if (await _vm.FindBrowserItemAsync(items, prefix) is not { } item || !ReferenceEquals(list.ItemsSource, items)) return;
        list.SelectedItem = item;
        list.ScrollIntoView(item);
        await Dispatcher.InvokeAsync(() => (list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus(), DispatcherPriority.Loaded);
    }

    private void OnSongGridSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true; // the view model sorts (much faster than the grid for big libraries)
        if (Enum.TryParse<TrackSortColumn>(e.Column.SortMemberPath, out var column)) _vm.SortBy(column);
    }

    private void UpdateSortArrows()
    {
        foreach (var col in SongGrid.Columns)
        {
            col.SortDirection = col.SortMemberPath == _vm.SortColumn.ToString() && _vm.SortColumn != TrackSortColumn.None
                ? (_vm.SortAscending ? ListSortDirection.Ascending : ListSortDirection.Descending)
                : null;
        }
    }

    /// <summary>Goes to a song (null = the top) of the list that was just set, before it is painted, so the list doesn't show
    /// another part first. The grid itself keeps the last list's position.</summary>
    private void OpenListAt(long? id)
    {
        FindDescendant<ScrollViewer>(SongGrid)?.ScrollToTop();
        if (id is null || _vm.Tracks.FirstOrDefault(r => r.Id == id) is not { } row) return;
        SongGrid.SelectedItem = row;
        SongGrid.UpdateLayout();   // ScrollIntoView waits until after painting unless the list has its rows
        SongGrid.ScrollIntoView(row);
        SongGrid.UpdateLayout();
    }

    private void ScrollToTrack(long id)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var row = _vm.Tracks.FirstOrDefault(r => r.Id == id);
            if (row is null) return;
            SongGrid.SelectedItem = row;
            SongGrid.ScrollIntoView(row);
        }, DispatcherPriority.Background);
    }

    private void OnSongContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = SongGrid.ContextMenu!;
        menu.Items.Clear();
        if (IsOnColumnHeaders(e.OriginalSource))
        {
            FillColumnMenu(menu);   // the column chooser
            return;
        }
        if (!_vm.HasSelection)
        {
            e.Handled = true;
            return;
        }
        FillSongMenu(menu);
    }

    /// <summary>The menu of the selected songs: the song list's, and a page of tiles' open album's.</summary>
    private void FillSongMenu(ContextMenu menu)
    {
        menu.Items.Add(Item("Play", _vm.PlaySelectedCommand, "Enter"));
        menu.Items.Add(Item("Play Next", _vm.PlayNextCommand));
        menu.Items.Add(Item("Add to Up Next", _vm.AddToUpNextCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Get Info", _vm.GetInfoCommand, "Ctrl+I"));

        var rating = new MenuItem { Header = "Rating" };
        for (var stars = 5; stars >= 0; stars--)
        {
            var label = stars == 0 ? "None" : new string('★', stars) + new string('☆', 5 - stars);
            var item = Item(label, _vm.SetRatingCommand);
            item.CommandParameter = stars;
            item.IsChecked = _vm.SelectionStars == stars && stars > 0;
            rating.Items.Add(item);
        }
        menu.Items.Add(rating);

        var addTo = new MenuItem { Header = "Add to Playlist" };
        addTo.Items.Add(Item("New Playlist from Selection…", _vm.NewPlaylistFromSelectionCommand, "Ctrl+Shift+N"));
        var targets = _vm.Playlists.Where(p => p.CanAcceptSongs).ToList();
        if (targets.Count > 0) addTo.Items.Add(new Separator());
        foreach (var p in targets)
        {
            var item = Item(p.Name, _vm.AddToPlaylistCommand);
            item.CommandParameter = p;
            addTo.Items.Add(item);
        }
        menu.Items.Add(addTo);

        // Delete removes from the playlist inside a playlist, and from the library in Music (see OnSongGridKeyDown).
        var inPlaylist = _vm.SelectedSource?.Kind == SourceKind.Playlist;
        if (inPlaylist)
            menu.Items.Add(Item("Remove from Playlist", _vm.RemoveFromPlaylistCommand, "Delete"));
        menu.Items.Add(Item("Remove from Library…", _vm.RemoveFromLibraryCommand, _vm.DeleteMeansLibrary ? "Delete" : null));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Show in File Explorer", _vm.ShowInExplorerCommand));
    }

    // ---------- Albums, artists and genres (Cover Flow, column browser) ----------

    /// <summary>Right-click on a cover (or the menu key: the center album).</summary>
    private void OnCoverFlowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = CoverFlow.ContextMenu!;
        menu.Items.Clear();
        if (CoverFlow.ItemAt(e.OriginalSource) is not AlbumViewModel album)
        {
            e.Handled = true;
            return;
        }
        FillGroupMenu(menu, album);
    }

    private void OnGenreListContextMenuOpening(object sender, ContextMenuEventArgs e) => FillBrowserMenu(GenreList, BrowserColumn.Genre, e);

    private void OnArtistListContextMenuOpening(object sender, ContextMenuEventArgs e) => FillBrowserMenu(ArtistList, BrowserColumn.Artist, e);

    private void OnAlbumListContextMenuOpening(object sender, ContextMenuEventArgs e) => FillBrowserMenu(AlbumList, BrowserColumn.Album, e);

    /// <summary>The genre, artist or album under the mouse (else the selected one). Nothing for the "All …" entry.</summary>
    private void FillBrowserMenu(ListBox list, BrowserColumn column, ContextMenuEventArgs e)
    {
        var menu = list.ContextMenu!;
        menu.Items.Clear();
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as BrowserItem
                   ?? list.SelectedItem as BrowserItem;
        if (item?.Value is null)
        {
            e.Handled = true;
            return;
        }
        FillGroupMenu(menu, new BrowserTarget(column, item));
    }

    /// <summary>The menu of an artist, album or genre (<see cref="MainViewModel.GroupMenu"/>).</summary>
    private void FillGroupMenu(ItemsControl menu, object target) => AddEntries(menu, _vm.GroupMenu(target));

    private static void AddEntries(ItemsControl menu, IReadOnlyList<MenuEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            var item = new MenuItem { Header = entry.Header.Replace("_", "__") /* a playlist's name isn't an access key */, Command = entry.Command, CommandParameter = entry.Parameter };
            if (entry.Items is { } inside) AddEntries(item, inside);
            menu.Items.Add(item);
        }
    }

    private static MenuItem Item(string header, ICommand command, string? gesture = null) =>
        new() { Header = header, Command = command, InputGestureText = gesture ?? "" };

    // ---------- Sidebar devices ----------

    /// <summary>The CD that was selected already when the mouse button went down on it.</summary>
    private SourceItem? _pressedCd;

    private void OnDevicePress(object sender, MouseButtonEventArgs e)
    {
        var item = DeviceAt(e.OriginalSource);
        _pressedCd = item is { IsCd: true } && ReferenceEquals(item, _vm.SelectedSource) ? item : null;
    }

    /// <summary>A click on the selected CD goes back from its import page to the page that plays it.</summary>
    private void OnDeviceClick(object sender, MouseButtonEventArgs e)
    {
        if (_pressedCd is { } cd && ReferenceEquals(DeviceAt(e.OriginalSource), cd)) _vm.CdClicked(cd);
        _pressedCd = null;
    }

    /// <summary>A CD's menu; an iPod has none.</summary>
    private void OnDeviceContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = DeviceList.ContextMenu!;
        menu.Items.Clear();
        // The menu key has no place: it is for the selected one.
        var item = DeviceAt(e.OriginalSource) ?? (e.CursorLeft < 0 ? DeviceList.SelectedItem as SourceItem : null);
        if (item is null || _vm.CdPlayerFor(item) is not { } cd)
        {
            e.Handled = true;
            return;
        }
        menu.Items.Add(Item("Play", new RelayCommand(() => _vm.PlayCd(cd), () => cd.CanPlay)));
        menu.Items.Add(Item("Import CD…", cd.ImportCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Look Up Cover…", cd.Page.LookUpCoverCommand));
        menu.Items.Add(Item("Eject", cd.Page.EjectCommand));
    }

    private static SourceItem? DeviceAt(object source) => FindAncestor<ListBoxItem>(source as DependencyObject)?.DataContext as SourceItem;

    // ---------- Sidebar playlists ----------

    private void OnPlaylistRightClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { } item) item.IsSelected = true;
    }

    /// <summary>"+ New Playlist" offers a regular or a smart playlist.</summary>
    private void OnNewPlaylistClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = NewPlaylistButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Item("Playlist", _vm.NewPlaylistCommand, "Ctrl+N"));
        menu.Items.Add(Item("Smart Playlist…", _vm.NewSmartPlaylistCommand, "Ctrl+Alt+N"));
        if (SongGrid.SelectedItems.Count > 0)
            menu.Items.Add(Item("Playlist from Selected Songs", _vm.NewPlaylistFromSelectionCommand, "Ctrl+Shift+N"));
        menu.IsOpen = true;
    }

    private void OnPlaylistDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is SourceItem { IsSmart: true } playlist)
            _vm.EditSmartPlaylistCommand.Execute(playlist);
    }

    private void OnPlaylistContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = PlaylistList.ContextMenu!;
        menu.Items.Clear();
        if (PlaylistList.SelectedItem is not SourceItem playlist)
        {
            e.Handled = true;
            return;
        }
        if (playlist.IsSmart)
        {
            var edit = Item("Edit Smart Playlist…", _vm.EditSmartPlaylistCommand);
            edit.CommandParameter = playlist;
            menu.Items.Add(edit);
        }
        var rename = Item("Rename…", _vm.RenamePlaylistCommand);
        rename.CommandParameter = playlist;
        var delete = Item("Delete Playlist", _vm.DeletePlaylistCommand);
        delete.CommandParameter = playlist;
        menu.Items.Add(rename);
        menu.Items.Add(delete);
    }

    // ---------- Up Next ----------

    private void OnUpNextMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(UpNextList);
        _dragItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as QueueItemViewModel;
    }

    private void OnUpNextMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(UpNextList) - _dragStart;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var item = _dragItem;
        _dragItem = null;
        DragDrop.DoDragDrop(UpNextList, new DataObject(typeof(QueueItemViewModel), item), DragDropEffects.Move);
        ClearDropMarks();
    }

    private void OnUpNextDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is QueueItemViewModel item)
            _vm.PlayFromUpNextCommand.Execute(item);
    }

    private void OnUpNextContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = UpNextList.ContextMenu!;
        menu.Items.Clear();
        if (UpNextList.SelectedItem is not QueueItemViewModel item)
        {
            e.Handled = true;
            return;
        }
        var play = Item("Play Now", _vm.PlayFromUpNextCommand);
        play.CommandParameter = item;
        var remove = Item("Remove from Up Next", _vm.RemoveFromUpNextCommand);
        remove.CommandParameter = item;
        menu.Items.Add(play);
        menu.Items.Add(remove);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Clear Up Next", _vm.ClearUpNextCommand));
    }

    // ---------- Now Playing ----------

    /// <summary>Hovering the seek bar: a small label above the mouse with the time a click would jump to.</summary>
    private void OnSeekHover(object sender, MouseEventArgs e)
    {
        double seconds;
        if (SeekSlider.Template?.FindName("PART_Track", SeekSlider) is Track { ActualWidth: > 0 } track)
            seconds = track.ValueFromPoint(e.GetPosition(track));   // exactly where a click would put the thumb
        else
            seconds = Presentation.Services.NowPlayingDisplay.SecondsAt(e.GetPosition(SeekSlider).X / Math.Max(1, SeekSlider.ActualWidth), _vm.DurationSeconds);
        var text = Presentation.Services.NowPlayingDisplay.SeekPreview(seconds, _vm.DurationSeconds);
        if (text.Length == 0)
        {
            SeekPreviewPopup.IsOpen = false;
            return;
        }
        SeekPreviewText.Text = text;
        var label = (FrameworkElement)SeekPreviewPopup.Child;
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // On PCs set to right-handed (see PopupPlacement) WPF puts the label's right edge at the offset instead of its left.
        double edge = SystemParameters.MenuDropAlignment ? label.DesiredSize.Width / 2 : -label.DesiredSize.Width / 2;
        SeekPreviewPopup.HorizontalOffset = e.GetPosition(SeekSlider).X + edge;
        SeekPreviewPopup.VerticalOffset = -label.DesiredSize.Height - 4;
        SeekPreviewPopup.IsOpen = true;
    }

    private void OnSeekLeave(object sender, MouseEventArgs e) => SeekPreviewPopup.IsOpen = false;

    private void OnNowPlayingArtClick(object sender, MouseButtonEventArgs e) => _vm.FocusNowPlayingCommand.Execute(null);

    // ---------- Menu bar (most items are bound to view-model commands in MainWindow.xaml) ----------

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();   // same as the window's X (asks during a sync)

    private void OnSelectAllClick(object sender, RoutedEventArgs e) => SelectAllSongs();

    private void SelectAllSongs()
    {
        if (_vm.CurrentTilePage is { } page)
        {
            page.SelectAll();
            return;
        }
        if (!_vm.ShowSongList) return;
        SongGrid.Focus();
        SongGrid.SelectAll();
    }

    private void OnStopClick(object sender, RoutedEventArgs e) => _vm.StopPlayback();

    private void OnVolumeUpClick(object sender, RoutedEventArgs e) => _vm.Volume += VolumeStep;

    private void OnVolumeDownClick(object sender, RoutedEventArgs e) => _vm.Volume -= VolumeStep;

    /// <summary>Ctrl+Up / Ctrl+Down and the Controls menu change the volume by this much.</summary>
    internal const double VolumeStep = 0.05;
    private const double SkipStep = 10;   // seconds, the Left and Right keys

    private void OnShortcutsClick(object sender, RoutedEventArgs e) => ShowShortcuts();

    private void OnAboutClick(object sender, RoutedEventArgs e) => ShowAbout();

    private void ShowShortcuts() => MessageWindow.Inform(this, "Keyboard Shortcuts",
        "Space\tPlay / Pause\n" +
        "Right / Left\tForward / back 10 seconds in the current song\n" +
        "Ctrl+Right / Left\tNext / Previous song\n" +
        "Ctrl+Up / Down\tVolume\n" +
        "Enter\tPlay the selected song\n" +
        "Ctrl+A\tSelect all songs in the list\n" +
        "Delete\tRemove the selected songs (from your library in Music, from the playlist in a playlist)\n" +
        "Ctrl+F\tSearch (Esc clears)\n" +
        "Ctrl+I\tGet Info\n" +
        "Ctrl+Z\tUndo the last edit\n" +
        "Ctrl+3 / 4 / 5 / 0\tRate the selected songs\n" +
        "Ctrl+L\tShow the song that's playing\n" +
        "Ctrl+1 / Ctrl+2\tCover Flow / Browser\n" +
        "Ctrl+U\tShow or hide Up Next\n" +
        "Ctrl+,\tPlayback settings\n" +
        "Ctrl+Alt+N\tNew smart playlist\n" +
        "Ctrl+N\tNew playlist (Ctrl+Shift+N from selection)\n" +
        "Ctrl+O\tAdd a music folder\n" +
        "F5\tCheck music folders for changes\n" +
        "Left / Right (with no song loaded)\tMove through Cover Flow, or the tiles of Artists, Albums and Genres\n" +
        "Type letters (song list, browser)\tJump to the first match in the sorted column\n" +
        "Alt\tThe menu bar (Alt+F for File, and so on)\n\n" +
        "Media keys work in the background too. Windows sends them to the app that played last.");

    private void ShowAbout()
    {
        var about = new AboutWindow { Owner = this };
#if DEBUG
        if (App.PracticeOpen == "about") Practice.ShotHook.Start(about);
#endif
        about.ShowDialog();
    }

    // ---------- Drag and drop music onto the window ----------

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(QueueItemViewModel))) return; // Up Next reordering
        // Songs dragged inside Wheelhouse carry their files too (for File Explorer): never add those to the library
        // again. Places that take them (playlists, Up Next, a playlist's list) handle the drag before it gets here.
        e.Effects = !e.Data.GetDataPresent(SongDragFormat) && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
        ClearDropMarks();
        if (e.Data.GetDataPresent(SongDragFormat)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            e.Handled = true;
            await _vm.ImportAsync(paths);
        }
    }

    // ---------- Helpers ----------

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T match) return match;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
