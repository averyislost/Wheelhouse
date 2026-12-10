using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The menu bar greys out items that can't do anything: <see cref="MainViewModel.CanPlayPause"/> and
/// <see cref="MainViewModel.CanShowInExplorer"/> (Next / Previous / Stop / Show Current Song use HasNowPlaying).
/// Synthetic songs, a fake player and a temp settings folder; nothing real is touched.
/// </summary>
public static class MenuStateTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("menu bar: what can be done right now:");
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-menustate-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var library = new MusicLibrary(null);
            var player = new FakePlayer();
            var store = new SettingsStore(folder);
            var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, new FakeUi(), store.Load(), store);
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            t.True("empty library: Play/Pause greyed out", !vm.CanPlayPause);
            t.True("empty library: Show in File Explorer greyed out", !vm.CanShowInExplorer);
            t.True("empty library: nothing playing (Next, Previous, Stop, Show Current Song greyed out)", !vm.HasNowPlaying);

            File.WriteAllBytes(Path.Combine(folder, "song.mp3"), [1, 2, 3]);   // the fake player never reads it
            library.AddOrUpdateFromScan([new Track
            {
                Path = Path.Combine(folder, "song.mp3"), Title = "Song", Artist = "Someone", AlbumArtist = "Someone", Album = "Album",
                TrackNumber = 1, DurationMs = 180_000, FileSize = 3,
            }]);
            vm.Refresh();
            await vm.WhenRefreshed;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (vm.Tracks.Count == 0 && sw.ElapsedMilliseconds < 5000) await Task.Delay(20);

            t.True("songs listed: Play/Pause can start one", vm.CanPlayPause);
            t.True("songs listed: Play/Pause change was announced", changed.Contains(nameof(MainViewModel.CanPlayPause)));
            t.True("songs listed, none selected, nothing playing: Show in File Explorer still greyed out", !vm.CanShowInExplorer);

            vm.SelectedRows = new List<object> { vm.Tracks[0] };
            t.True("a song selected: Show in File Explorer available", vm.CanShowInExplorer);
            vm.SelectedRows = new List<object>();
            t.True("selection cleared: Show in File Explorer greyed out again", !vm.CanShowInExplorer);

            vm.PlayPause();
            sw.Restart();
            while (!vm.HasNowPlaying && sw.ElapsedMilliseconds < 5000) await Task.Delay(20);
            t.True("playing: Next, Previous, Stop, Show Current Song available", vm.HasNowPlaying);
            t.True("playing: Show in File Explorer shows the playing song", vm.CanShowInExplorer);

            vm.StopPlayback();
            t.True("stopped: nothing playing again", !vm.HasNowPlaying && !vm.CanShowInExplorer);
            vm.Dispose();
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }
}
