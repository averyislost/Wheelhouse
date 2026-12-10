using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Wheelhouse.App.Interop;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _tick;
    private MediaKeys? _mediaKeys;
    private Point _dragStart;
    private QueueItemViewModel? _dragItem;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        // The slider handles clicks on its track itself (jump-to-point) and marks them handled, so listen to
        // handled events too; otherwise IsSeeking never turns on and the next position tick snaps it back.
        SeekSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnSeekStart), handledEventsToo: true);
        SeekSlider.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnSeekEnd), handledEventsToo: true);
        RestorePlacement();
#if DEBUG
        // Debug builds only: WHEELHOUSE_DEBUG_OPEN=playback|smart|folders opens that dialog at startup, for screenshots and
        // checks ("folders" only shows the Music Folders window; it never removes anything by itself);
        // ipod, ipod-review, ipod-sync and ipod-selected open the practice iPod's page (see App.AttachPracticeIpod).
        if (App.PracticeOpen is { } mode)   // matched once, in App (Practice.FakeIpod.ModeFor)
        {
            ContentRendered += async (_, _) =>
            {
                try { await OpenPracticeIpodAsync(mode); }
                catch (Exception ex) { Services.Log.Error("Debug open " + mode, ex); }
            };
        }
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
        _tick.Tick += (_, _) => _vm.Tick();
        _tick.Start();

        _vm.NowPlayingFocusRequested += (_, id) => ScrollToTrack(id);
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        SourceInitialized += (_, _) =>
        {
            NativeMethods.SetDarkTitleBar(this, App.IsDark);
            _mediaKeys = new MediaKeys(this, () => _vm.PlayPause(), () => _vm.Next(), () => _vm.Previous(), () => _vm.StopPlayback());
        };
        Loaded += (_, _) => UpdateSortArrows();
        Closing += OnClosing;
    }

#if DEBUG
    /// <summary>Debug hook: selects the practice iPod, then (by mode) opens Review, starts the scripted sync, or picks
    /// a playlist and an artist in Selected mode.</summary>
    private async Task OpenPracticeIpodAsync(string mode)
    {
        for (var i = 0; i < 100 && _vm.DeviceSources.Count == 0; i++) await Task.Delay(100);
        if (_vm.DeviceSources.Count == 0) return;
        _vm.SelectedSource = _vm.DeviceSources[0];
        if (_vm.CurrentIpodPage is not { } page) return;
        switch (mode)
        {
            case "ipod-review":
                await page.WhenIdleAsync();
                if (page.ReviewCommand.CanExecute(null)) page.ReviewCommand.Execute(null);
                break;
            case "ipod-sync":
                await page.WhenIdleAsync();
                if (page.Sections.FirstOrDefault(s => s.Kind == Presentation.Sync.IpodPreviewKind.Add) is { } add) add.IsExpanded = true;
                if (page.SyncCommand.CanExecute(null)) page.SyncCommand.Execute(null);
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

    private bool _closeConfirmed;

    /// <summary>Closing during an iPod sync asks first (the view model decides); on yes the sync stops, then the window closes.</summary>
    private async void StopSyncsThenClose()
    {
        _closePending = true;
        bool mayClose;
        try { mayClose = await _vm.StopSyncsForCloseAsync(); }
        finally { _closePending = false; }
        if (!mayClose) return;
        _closeConfirmed = true;
        Close();
    }

    /// <summary>A close is already waiting for the question or for the sync to stop: more close requests are ignored.</summary>
    private bool _closePending;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closePending)
        {
            e.Cancel = true;
            return;
        }
        if (!_closeConfirmed && _vm.IsSyncingAnyIpod)
        {
            e.Cancel = true;
            StopSyncsThenClose();
            return;
        }
        var s = _vm.Settings;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        s.WindowLeft = bounds.Left;
        s.WindowTop = bounds.Top;
        s.WindowWidth = bounds.Width;
        s.WindowHeight = bounds.Height;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        _tick.Stop();
        _mediaKeys?.Dispose();
        _vm.SaveSettings();   // a Debug practice/theme run saves to its temp folder instead (see App.OnStartup)
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SortColumn) or nameof(MainViewModel.SortAscending)) UpdateSortArrows();
        if (e.PropertyName == nameof(MainViewModel.IsDarkTheme)) NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    // ---------- Keyboard shortcuts ----------

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var typing = Keyboard.FocusedElement is TextBox;

        if (typing && e.Key == Key.Escape && ReferenceEquals(Keyboard.FocusedElement, SearchBox))
        {
            _vm.SearchText = "";
            SongGrid.Focus();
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
                case Key.Up: _vm.Volume += 0.05; e.Handled = true; return;
                case Key.Down: _vm.Volume -= 0.05; e.Handled = true; return;
                case Key.L: _vm.FocusNowPlayingCommand.Execute(null); e.Handled = true; return;
                case Key.OemComma: _vm.PlaybackSettingsCommand.Execute(null); e.Handled = true; return;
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

        if (!typing)
        {
            switch (e.Key)
            {
                case Key.Space:
                    _vm.PlayPause();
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

    private void OnSongSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _vm.SelectedRows = SongGrid.SelectedItems.Cast<object>().ToList();

    private void OnSongDoubleClick(object sender, MouseButtonEventArgs e)
    {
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
            if (_vm.IsMusicSource) _vm.RemoveFromLibraryCommand.Execute(null);
            else if (_vm.SelectedSource?.Kind == SourceKind.Playlist) _vm.RemoveFromPlaylistCommand.Execute(null);
            e.Handled = true;
        }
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
        if (!_vm.HasSelection)
        {
            e.Handled = true;
            return;
        }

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
        menu.Items.Add(Item("Remove from Library…", _vm.RemoveFromLibraryCommand, _vm.IsMusicSource ? "Delete" : null));

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Show in File Explorer", _vm.ShowInExplorerCommand));
    }

    // ---------- Albums and artists (Cover Flow, column browser) ----------

    /// <summary>Right-click on a cover (or the menu key: the center album): Play, Remove from Library….</summary>
    private void OnCoverFlowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = CoverFlow.ContextMenu!;
        menu.Items.Clear();
        if (CoverFlow.ItemAt(e.OriginalSource) is not AlbumViewModel album)
        {
            e.Handled = true;
            return;
        }
        AddAlbumItems(menu, _vm.PlayAlbumCommand, album);
    }

    private void OnArtistListContextMenuOpening(object sender, ContextMenuEventArgs e) => FillBrowserMenu(ArtistList, BrowserColumn.Artist, e);

    private void OnAlbumListContextMenuOpening(object sender, ContextMenuEventArgs e) => FillBrowserMenu(AlbumList, BrowserColumn.Album, e);

    /// <summary>The artist or album under the mouse (else the selected one). Nothing for the "All …" entry.</summary>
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
        AddAlbumItems(menu, _vm.PlayBrowserItemCommand, new BrowserTarget(column, item));
    }

    private void AddAlbumItems(ContextMenu menu, ICommand play, object target)
    {
        var playItem = Item("Play", play);
        playItem.CommandParameter = target;
        var remove = Item("Remove from Library…", _vm.RemoveFromLibraryCommand);
        remove.CommandParameter = target;
        menu.Items.Add(playItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(remove);
    }

    private static MenuItem Item(string header, ICommand command, string? gesture = null) =>
        new() { Header = header, Command = command, InputGestureText = gesture ?? "" };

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
    }

    private void OnUpNextDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(QueueItemViewModel)) is not QueueItemViewModel dragged) return;
        var target = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as QueueItemViewModel;
        var to = target?.Index ?? (_vm.UpNext.Count - 1);
        _vm.MoveUpNext(dragged.Index, to);
        e.Handled = true;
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

    private void OnSeekStart(object sender, MouseButtonEventArgs e) => _vm.IsSeeking = true;

    private void OnSeekEnd(object sender, MouseButtonEventArgs e) => _vm.IsSeeking = false;

    private void OnNowPlayingArtClick(object sender, MouseButtonEventArgs e) => _vm.FocusNowPlayingCommand.Execute(null);

    // ---------- Menu ----------

    private void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MenuButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Item("Add Music Folder…", _vm.AddMusicFolderCommand, "Ctrl+O"));
        menu.Items.Add(Item("Check Music Folders for Changes", _vm.RescanCommand, "F5"));
        menu.Items.Add(Item("Music Folders…", _vm.MusicFoldersCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("New Playlist", _vm.NewPlaylistCommand, "Ctrl+N"));
        menu.Items.Add(Item("New Smart Playlist…", _vm.NewSmartPlaylistCommand, "Ctrl+Alt+N"));
        menu.Items.Add(Item(_vm.UndoLabel, _vm.UndoCommand, "Ctrl+Z"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Playback Settings…", _vm.PlaybackSettingsCommand, "Ctrl+,"));
        var dark = Item("Dark Mode", _vm.ToggleThemeCommand);
        dark.IsChecked = _vm.IsDarkTheme;
        menu.Items.Add(dark);
        menu.Items.Add(new MenuItem { Header = "Keyboard Shortcuts…", Command = new Presentation.Mvvm.RelayCommand(ShowShortcuts) });
        menu.Items.Add(new MenuItem { Header = "About Wheelhouse", Command = new Presentation.Mvvm.RelayCommand(ShowAbout) });
        menu.IsOpen = true;
    }

    private void ShowShortcuts() => MessageWindow.Inform(this, "Keyboard Shortcuts",
        "Space\tPlay / Pause\n" +
        "Ctrl+Right / Left\tNext / Previous song\n" +
        "Ctrl+Up / Down\tVolume\n" +
        "Enter\tPlay the selected song\n" +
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
        "Left / Right (in Cover Flow)\tPrevious / next album\n\n" +
        "Keyboard media keys work even when Wheelhouse is in the background" +
        (_mediaKeys?.IsGlobal == true ? "." : " (another app is using them right now, so they only work while Wheelhouse is active)."));

    private void ShowAbout()
    {
        var version = typeof(App).Assembly.GetName().Version;
        MessageWindow.Inform(this, "About Wheelhouse",
            $"Wheelhouse {version?.ToString(3)}\n\nA music library and iPod manager for Windows.\n\n" +
            "Your library and settings are stored in:\n" + App.DataFolder + "\n\n" +
            "Built with TagLib# (tag reading) and NAudio (playback).");
    }

    // ---------- Drag and drop music onto the window ----------

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(QueueItemViewModel))) return; // Up Next reordering
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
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
