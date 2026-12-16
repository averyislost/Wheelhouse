using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Windows' media controls, without Windows: the song they show, what their buttons and seek bar do, and when the position is
/// sent. Synthetic songs, a fake player and a temp settings folder; nothing real is touched.
/// </summary>
public static class MediaControlsTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Windows media controls:");
        Timeline(t);
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-media-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try { await InViewModel(t, folder); }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }

    private static void Timeline(Check t)
    {
        var start = new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);
        DateTime At(double s) => start.AddSeconds(s);
        var line = new MediaPositionPacer();
        t.True("position: the first one is sent", line.ShouldSend(1, 0, 200, true, At(0)));
        t.True("position: playing on isn't sent again at once", !line.ShouldSend(1, 0.25, 200, true, At(0.25)) && !line.ShouldSend(1, 4, 200, true, At(4)));
        t.True("position: sent again after 5 s to stay in step", line.ShouldSend(1, 5, 200, true, At(5)));
        t.True("position: a seek forward is sent at once", line.ShouldSend(1, 90, 200, true, At(5.25)));
        t.True("position: a seek back is sent at once", line.ShouldSend(1, 10, 200, true, At(5.5)));
        t.True("position: pausing is sent at once", line.ShouldSend(1, 10.25, 200, false, At(5.75)));
        t.True("position: nothing is sent while paused", !line.ShouldSend(1, 10.25, 200, false, At(600)));
        t.True("position: a seek while paused is sent", line.ShouldSend(1, 60, 200, false, At(601)));
        t.True("position: playing again is sent at once", line.ShouldSend(1, 60, 200, true, At(700)));
        t.True("position: another song is sent at once", line.ShouldSend(2, 61, 200, true, At(701)));
        t.True("position: a corrected length is sent at once", line.ShouldSend(2, 61.25, 210, true, At(701.25)));
        t.True("position: the PC's clock going back doesn't stop it", line.ShouldSend(2, 61.5, 210, true, At(0)));
        line.Reset();
        t.True("position: sent again after the controls were hidden", line.ShouldSend(2, 61.5, 210, true, At(0.1)));
    }

    private static async Task InViewModel(Check t, string folder)
    {
        var library = new MusicLibrary(null);
        var player = new FakePlayer();
        var store = new SettingsStore(folder);
        var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, new FakeUi(), store.Load(), store);

        t.True("nothing loaded: no song for Windows", vm.MediaSong is null);
        vm.OnMediaButton(MediaButton.Pause);
        vm.OnMediaButton(MediaButton.Next);
        vm.OnMediaButton(MediaButton.Previous);
        vm.OnMediaSeek(TimeSpan.FromSeconds(30));
        t.True("nothing loaded: Left and Right are left to the lists", !vm.SkipSeconds(10) && !vm.SkipSeconds(-10));
        t.True("nothing loaded: Pause, Next, Previous and seeking do nothing", vm.MediaSong is null && player.PlayCalls == 0 && vm.PositionSeconds == 0);

        Track Song(int n, string title, string artist)
        {
            var path = Path.Combine(folder, $"song{n}.mp3");
            File.WriteAllBytes(path, [1, 2, 3]);   // the fake player never reads it
            return new Track { Path = path, Title = title, Artist = artist, AlbumArtist = "The Band", Album = "Album", TrackNumber = n, DurationMs = 200_000, FileSize = 3 };
        }
        library.AddOrUpdateFromScan([Song(1, "One", "The Band feat. Someone"), Song(2, "", "")]);
        var songs = library.Snapshot().OrderBy(s => s.TrackNumber).ToList();
        async Task Showing(int n)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (vm.MediaSong?.TrackNumber != n && sw.ElapsedMilliseconds < 5000) await Task.Delay(10);
        }

        vm.PlayFrom(songs, 0, "Album");
        await Showing(1);
        t.Equal("playing: the song's texts", new MediaSong(songs[0].Id, "One", "The Band feat. Someone", "Album", "The Band", 1), vm.MediaSong);
        vm.OnMediaButton(MediaButton.Play);
        t.True("Play while playing: keeps playing", player.State == PlayerState.Playing && vm.IsPlaying);
        vm.OnMediaButton(MediaButton.Pause);
        t.True("Pause: pauses", player.State == PlayerState.Paused && !vm.IsPlaying);
        vm.OnMediaButton(MediaButton.Pause);
        t.True("Pause twice: stays paused", player.State == PlayerState.Paused && !vm.IsPlaying);
        vm.OnMediaButton(MediaButton.Play);
        t.True("Play: goes on", player.State == PlayerState.Playing && vm.IsPlaying);
        vm.OnMediaButton(MediaButton.PlayPause);
        t.True("Play/Pause: switches", player.State == PlayerState.Paused);
        vm.OnMediaButton(MediaButton.PlayPause);

        vm.OnMediaSeek(TimeSpan.FromSeconds(75));
        t.True("seek bar: goes there", player.Position == TimeSpan.FromSeconds(75) && vm.PositionSeconds == 75, $"{player.Position}");
        vm.OnMediaSeek(TimeSpan.FromSeconds(9999));
        t.Equal("seek bar: never past the end", 200.0, vm.PositionSeconds);
        vm.OnMediaSeek(TimeSpan.FromSeconds(-5));
        t.Equal("seek bar: never before the start", 0.0, vm.PositionSeconds);

        // The Left and Right keys.
        vm.SeekTo(50);
        t.True("Right: 10 s on, and says it took the key", vm.SkipSeconds(10) && player.Position == TimeSpan.FromSeconds(60) && vm.PositionSeconds == 60, $"{player.Position}");
        vm.SkipSeconds(10);
        vm.SkipSeconds(10);
        t.Equal("Right twice more: 20 s further", 80.0, vm.PositionSeconds);
        vm.SkipSeconds(-10);
        t.True("Left: 10 s back", player.Position == TimeSpan.FromSeconds(70) && vm.PositionSeconds == 70, $"{player.Position}");
        vm.OnMediaButton(MediaButton.Pause);
        vm.SkipSeconds(10);
        t.True("Right while paused: moves, and stays paused", player.Position == TimeSpan.FromSeconds(80) && vm.PositionSeconds == 80 && player.State == PlayerState.Paused && !vm.IsPlaying);
        vm.OnMediaButton(MediaButton.Play);
        vm.SeekTo(4);
        vm.SkipSeconds(-10);
        t.Equal("Left near the start: stops at 0:00", 0.0, vm.PositionSeconds);
        vm.SeekTo(195);
        vm.SkipSeconds(10);
        t.Equal("Right near the end: stops at the end", 200.0, vm.PositionSeconds);
        vm.SeekTo(50);
        vm.IsSeeking = true;
        t.True("Right while the seek bar is dragged: the drag wins", vm.SkipSeconds(10) && vm.PositionSeconds == 50);
        vm.IsSeeking = false;

        vm.OnMediaButton(MediaButton.Next);
        await Showing(2);
        t.True("Next: the next song", vm.MediaSong?.Id == songs[1].Id);
        t.True("a song without tags: the file's name, and the album artist", vm.MediaSong is { Title: "song2", Artist: "The Band" }, vm.MediaSong?.ToString());
        vm.OnMediaButton(MediaButton.Previous);
        await Showing(1);
        t.True("Previous: back to the first", vm.MediaSong?.Id == songs[0].Id);
        vm.OnMediaButton(MediaButton.Stop);
        t.True("Stop: nothing for Windows to show", vm.MediaSong is null && player.State == PlayerState.Stopped);
        vm.Dispose();
    }
}
