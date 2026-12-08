using System.IO;
using System.Windows;
using System.Windows.Threading;
using Wheelhouse.App.Interop;
using Wheelhouse.App.Services;
using Wheelhouse.App.Views;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Playback;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App;

public partial class App : Application
{
    private MusicLibrary? _library;
    private FolderWatcher? _watcher;
    private NAudioPlayer? _player;
    private MainViewModel? _viewModel;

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
        ApplyTheme(settings.Theme);
        ArtworkCache.Initialize(Path.Combine(DataFolder, "ArtworkCache"));

        try
        {
            _library = new MusicLibrary(new LibraryStore(DataFolder));
        }
        catch (InvalidDataException ex)
        {
            Log.Error("Library unreadable", ex);
            var keep = Path.Combine(DataFolder, "damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(keep);
            foreach (var f in Directory.GetFiles(DataFolder, "library*.json")) File.Move(f, Path.Combine(keep, Path.GetFileName(f)));
            MessageBox.Show("Your library file couldn't be read, and neither could its backups. Wheelhouse will start with an empty library; " +
                            "the damaged files were moved to:\n\n" + keep, "Wheelhouse", MessageBoxButton.OK, MessageBoxImage.Warning);
            _library = new MusicLibrary(new LibraryStore(DataFolder));
        }

        var scanner = new LibraryScanner(_library);
        var editor = new TagEditor(_library);
        _player = new NAudioPlayer();
        var ui = new WpfUiServices(Dispatcher);
        _viewModel = new MainViewModel(_library, scanner, editor, _player, ui, settings, settingsStore);
        _viewModel.ThemeChanged += (_, theme) => ApplyTheme(theme);

        _watcher = new FolderWatcher(_library, scanner);
        _watcher.Applied += (_, result) => ui.Post(() => _viewModel.OnWatcherApplied(result));
        _watcher.Start();

        var window = new MainWindow(_viewModel);
        MainWindow = window;
        window.Show();

        if (_library.RecoveredFrom is { } recovered)
        {
            ui.ShowError("Library restored from a backup",
                "The library file was damaged, so Wheelhouse loaded the most recent backup instead:\n\n" + recovered +
                "\n\nRecent changes (the last few minutes or hours) may be missing.");
        }

        // Catch up on anything that changed in the music folders while Wheelhouse was closed.
        if (_library.WatchFolders.Count > 0)
            _ = _viewModel.ScanAsync(_library.WatchFolders, "Checking your music folders");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Exiting");
        try
        {
            _viewModel?.Dispose();
            _watcher?.Dispose();
            _player?.Dispose();
            _library?.Dispose(); // saves any pending changes
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown", ex);
        }
        base.OnExit(e);
    }

    public static void ApplyTheme(AppTheme theme)
    {
        IsDark = theme == AppTheme.Dark;
        var dictionaries = Current.Resources.MergedDictionaries;
        var uri = new Uri($"pack://application:,,,/Wheelhouse;component/Themes/{theme}.xaml", UriKind.Absolute);
        dictionaries[0] = new ResourceDictionary { Source = uri };
        foreach (Window w in Current.Windows) NativeMethods.SetDarkTitleBar(w, IsDark);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled (UI)", e.Exception);
        e.Handled = true;
        MessageBox.Show("Something went wrong, but Wheelhouse will keep running.\n\n" + e.Exception.Message +
                        "\n\nDetails were saved to:\n" + Path.Combine(DataFolder, "wheelhouse.log"),
                        "Wheelhouse", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
