using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// UI polish Top 10, group A: volume levelling (the gain rule, the tags it reads, the setting), remembering the queue
/// between runs, and the sleep timer / "Stop after this song / album". Synthetic songs, a fake player, a fake clock and
/// temp folders only; nothing real is touched. The audio side of levelling is in <see cref="PlaybackTests"/>.
/// </summary>
public static class PlaybackPolishTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Volume levelling, remembering the queue, sleep timer:");
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-polish-a-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            LevellingRule(t);
            LevellingTags(t, folder);
            LevellingSetting(t, folder);
            QueueState(t);
            StateFile(t, folder);
            SleepTimerRule(t);
            await RestoreInViewModel(t, folder);
            await LevellingInViewModel(t, folder);
            await SleepInViewModel(t, folder);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }

    // ---------- Volume levelling ----------

    private static void LevellingRule(Check t)
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
        var song = new Track { SoundCheckDb = -6.5 };
        t.True("levelling off: no change", VolumeLevelling.GainDb(song, VolumeLevellingMode.Off) == 0 && VolumeLevelling.Gain(song, VolumeLevellingMode.Off) == 1f);
        t.True("by song: a loud song is turned down by its own value", Near(VolumeLevelling.GainDb(song, VolumeLevellingMode.BySong), -6.5));
        t.True("by song: -6.5 dB is a multiplier of about 0.473", Math.Abs(VolumeLevelling.Gain(song, VolumeLevellingMode.BySong) - 0.4732) < 0.001);
        t.True("no value: the song plays unchanged", VolumeLevelling.Gain(new Track(), VolumeLevellingMode.BySong) == 1f
                                                    && VolumeLevelling.Gain(new Track(), VolumeLevellingMode.ByAlbum) == 1f);
        var albumSong = new Track { SoundCheckDb = -2, AlbumGainDb = -4 };
        t.True("by album: the album gain is used", Near(VolumeLevelling.GainDb(albumSong, VolumeLevellingMode.ByAlbum), -4));
        t.True("by song: the album gain is ignored", Near(VolumeLevelling.GainDb(albumSong, VolumeLevellingMode.BySong), -2));
        t.True("by album: no album gain (not rescanned yet) falls back to the song's", Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = -3 }, VolumeLevellingMode.ByAlbum), -3));
        t.True("a boost with no peak known is capped at +6 dB", Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = 9 }, VolumeLevellingMode.BySong), 6));
        t.True("a small boost with no peak known is kept", Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = 2.5 }, VolumeLevellingMode.BySong), 2.5));
        t.True("a boost is limited by the song's peak (0.5 → at most +6.02 dB)",
            Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = 9, TrackPeak = 0.5 }, VolumeLevellingMode.BySong), -20 * Math.Log10(0.5)));
        t.True("a boost under the peak limit is kept", Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = 3, TrackPeak = 0.5 }, VolumeLevellingMode.BySong), 3));
        t.True("a song already at full scale is never turned up", VolumeLevelling.GainDb(new Track { SoundCheckDb = 3, TrackPeak = 1.0 }, VolumeLevellingMode.BySong) == 0);
        t.True("a peak over full scale is never turned up", VolumeLevelling.GainDb(new Track { SoundCheckDb = 3, TrackPeak = 1.2 }, VolumeLevellingMode.BySong) == 0);
        t.True("the album peak stands in when the song's peak is missing",
            Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = 1, AlbumGainDb = 5, AlbumPeak = 0.8 }, VolumeLevellingMode.ByAlbum), -20 * Math.Log10(0.8)));
        t.True("turning down ignores the peak", Near(VolumeLevelling.GainDb(new Track { SoundCheckDb = -8, TrackPeak = 1.3 }, VolumeLevellingMode.BySong), -8));
        var bothPeaks = new Track { SoundCheckDb = 9, AlbumGainDb = 9, TrackPeak = 0.5, AlbumPeak = 0.8 };
        t.True("by album: the album peak limits the boost (the album is raised together)",
            Near(VolumeLevelling.GainDb(bothPeaks, VolumeLevellingMode.ByAlbum), -20 * Math.Log10(0.8)));
        t.True("by song: the song's own peak limits the boost", Near(VolumeLevelling.GainDb(bothPeaks, VolumeLevellingMode.BySong), -20 * Math.Log10(0.5)));
        t.True("by album: the song's peak stands in when the album peak is missing",
            Near(VolumeLevelling.GainDb(new Track { AlbumGainDb = 9, TrackPeak = 0.6 }, VolumeLevellingMode.ByAlbum), -20 * Math.Log10(0.6)));
        t.True("an unknown levelling value counts as Off", VolumeLevelling.GainDb(song, (VolumeLevellingMode)7) == 0
                                                          && VolumeLevelling.Gain(song, (VolumeLevellingMode)(-1)) == 1f);
        var clipCheck = new Track { SoundCheckDb = 12, TrackPeak = 0.7 };
        t.True("never clips: peak × gain stays at or under full scale", 0.7 * VolumeLevelling.Gain(clipCheck, VolumeLevellingMode.BySong) <= 1.0001);

        t.Equal("peak text read", (double?)0.988525, SoundCheck.ParsePeak(" 0.988525 "));
        t.True("bad peak texts are ignored", SoundCheck.ParsePeak("abc") is null && SoundCheck.ParsePeak("0") is null
                                             && SoundCheck.ParsePeak("-0.5") is null && SoundCheck.ParsePeak("NaN") is null && SoundCheck.ParsePeak(null) is null);
        t.Equal("album gain text read", (double?)2.5, SoundCheck.ParseGainDb("+2.5 dB"));
        t.Equal("bad album gain text ignored", (double?)null, SoundCheck.ParseGainDb("loud"));
    }

    private static void LevellingTags(Check t, string folder)
    {
        var path = Path.Combine(folder, "gain.mp3");
        IpodTestAlbumTests.WriteSilentMp3(path, 40, "Gain", "Gain Album", 1);
        using (var f = TagLib.File.Create(path))
        {
            var id3 = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
            TagLib.Id3v2.UserTextInformationFrame.Get(id3, "REPLAYGAIN_TRACK_GAIN", true).Text = ["-5.20 dB"];
            TagLib.Id3v2.UserTextInformationFrame.Get(id3, "REPLAYGAIN_ALBUM_GAIN", true).Text = ["-7.10 dB"];
            TagLib.Id3v2.UserTextInformationFrame.Get(id3, "replaygain_track_peak", true).Text = ["0.912345"];
            TagLib.Id3v2.UserTextInformationFrame.Get(id3, "REPLAYGAIN_ALBUM_PEAK", true).Text = ["0.987654"];
            f.Save();
        }
        var song = TagReader.Read(path);
        t.True("mp3: track gain read (as before)", song.SoundCheckDb == -5.2, song.SoundCheckDb?.ToString());
        t.True("mp3: album gain read", song.AlbumGainDb == -7.1, song.AlbumGainDb?.ToString());
        t.True("mp3: track peak read (any letter case)", song.TrackPeak == 0.912345, song.TrackPeak?.ToString());
        t.True("mp3: album peak read", song.AlbumPeak == 0.987654, song.AlbumPeak?.ToString());

        var plain = Path.Combine(folder, "plain.mp3");
        IpodTestAlbumTests.WriteSilentMp3(plain, 40, "Plain", "Gain Album", 2);
        var none = TagReader.Read(plain);
        t.True("mp3 without ReplayGain: all four empty", none.SoundCheckDb is null && none.AlbumGainDb is null && none.TrackPeak is null && none.AlbumPeak is null);

        var target = new Track();
        target.CopyFileDataFrom(song);
        t.True("a rescan copies the album gain and peaks", target.AlbumGainDb == -7.1 && target.TrackPeak == 0.912345 && target.AlbumPeak == 0.987654);
        t.True("Clone keeps them", song.Clone() is { AlbumGainDb: -7.1, AlbumPeak: 0.987654 });

        // library.json: the new fields are optional (old files load; empty values aren't written).
        var store = new LibraryStore(Path.Combine(folder, "lib"));
        var data = new LibraryData();
        data.Tracks.Add(new Track { Id = 1, Path = path, Title = "With", AlbumGainDb = -7.1, TrackPeak = 0.9 });
        data.Tracks.Add(new Track { Id = 2, Path = plain, Title = "Without" });
        store.Save(data);
        var json = File.ReadAllText(Path.Combine(folder, "lib", "library.json"));
        var back = store.Load();
        t.True("library.json keeps the album gain and peak", back.Tracks.Single(x => x.Id == 1) is { AlbumGainDb: -7.1, TrackPeak: 0.9, AlbumPeak: null });
        t.True("library.json: a song without them writes no extra fields", json.Split("\"Without\"")[1].Split('}')[0].Contains("AlbumGainDb") == false);
        File.WriteAllText(Path.Combine(folder, "lib", "library.json"),
            """{"Version":4,"NextId":3,"Tracks":[{"Id":1,"Path":"x.mp3","Title":"Old","SoundCheckDb":-3}],"Playlists":[],"WatchFolders":[]}""");
        var old = store.Load();
        t.True("an older library.json loads with the new fields empty", old.Tracks.Single() is { SoundCheckDb: -3, AlbumGainDb: null, TrackPeak: null, AlbumPeak: null });
        t.True("an older library.json is reread once (to pick up the album gain)", old.Version < LibraryData.CurrentVersion);
    }

    private static void LevellingSetting(Check t, string folder)
    {
        t.Equal("volume levelling is off by default", VolumeLevellingMode.Off, new AppSettings().VolumeLevelling);
        var settingsFolder = Directory.CreateDirectory(Path.Combine(folder, "settings")).FullName;
        File.WriteAllText(Path.Combine(settingsFolder, "settings.json"), """{ "Volume": 0.5, "GapMs": 0 }""");
        var store = new SettingsStore(settingsFolder);
        var loaded = store.Load();
        t.True("an older settings.json loads with levelling off", loaded.Volume == 0.5 && loaded.VolumeLevelling == VolumeLevellingMode.Off);
        loaded.VolumeLevelling = VolumeLevellingMode.ByAlbum;
        store.Save(loaded);
        t.Equal("the levelling choice is saved", VolumeLevellingMode.ByAlbum, store.Load().VolumeLevelling);
        File.WriteAllText(Path.Combine(settingsFolder, "settings.json"), """{ "Volume": 0.4, "VolumeLevelling": 7 }""");
        var odd = store.Load();
        t.True("an out-of-range levelling value in settings.json loads as Off", odd.VolumeLevelling == VolumeLevellingMode.Off && odd.Volume == 0.4);

        var settings = new AppSettings();
        var vm = new PlaybackSettingsViewModel(settings, new FakePlayer());
        t.Equal("settings window: three choices", "Off|By song|By album", string.Join("|", vm.LevellingChoices.Select(c => c.Name)));
        t.Equal("settings window: shows Off at first", "Off", vm.SelectedLevelling.Name);
        vm.SelectedLevelling = vm.LevellingChoices[1];
        t.Equal("settings window: choosing By song sets it", VolumeLevellingMode.BySong, settings.VolumeLevelling);
        vm.ResetCommand.Execute(null);
        t.Equal("settings window: Reset turns levelling off", VolumeLevellingMode.Off, settings.VolumeLevelling);
    }

    // ---------- Remembering the queue ----------

    private static void QueueState(Check t)
    {
        static string Ups(PlaybackQueue q) => string.Join(",", q.Upcoming(100).Select(u => u.id));
        static PlaybackQueue Restored(PlaybackQueueState? s)
        {
            var q = new PlaybackQueue();
            if (s is not null) q.RestoreState(s);
            return q;
        }

        var queue = new PlaybackQueue();
        t.True("nothing playing: nothing to save", queue.SaveState() is null);
        queue.Start([1, 2, 3, 4, 5], 1, "Album A");
        queue.AddToUpNext([9]);
        var saved = queue.SaveState()!;
        var all = PlaybackQueue.Clean(saved, _ => true);
        var again = Restored(all);
        t.True("restored: same song, list name and Up Next", again.Current == 2 && again.ContextName == "Album A" && Ups(again) == "9,3,4,5", Ups(again));
        again.MoveNext();
        again.MoveNext();
        t.True("restored: carries on through Up Next then the list", again.Current == 3, again.Current.ToString());

        var shuffled = new PlaybackQueue(new Random(7)) { Shuffle = true };
        shuffled.Start(Enumerable.Range(1, 30).Select(i => (long)i).ToList(), 4, "Library");
        shuffled.MoveNext();
        var before = Ups(shuffled);
        var back = Restored(PlaybackQueue.Clean(shuffled.SaveState()!, _ => true));
        t.True("restored: the shuffle order is kept exactly", back.Shuffle && back.Current == shuffled.Current && Ups(back) == before);

        var gone = Restored(PlaybackQueue.Clean(saved, id => id != 3));
        t.True("a removed song is skipped quietly", gone.Current == 2 && Ups(gone) == "9,4,5", Ups(gone));

        var nowGone = PlaybackQueue.Clean(Positioned(saved, 30_000), id => id != 2)!;
        var q2 = Restored(nowGone);
        t.True("the saved song removed: Up Next's first song takes its place, from the start",
            q2.Current == 9 && nowGone.PositionMs == 0 && Ups(q2) == "3,4,5", $"{q2.Current} {Ups(q2)}");

        var plain = new PlaybackQueue();
        plain.Start([1, 2, 3, 4], 1, "A");
        var noUpNext = PlaybackQueue.Clean(Positioned(plain.SaveState()!, 5000), id => id != 2)!;
        var q3 = Restored(noUpNext);
        t.True("the saved song removed, no Up Next: the next song of the list takes its place",
            q3.Current == 3 && noUpNext.PositionMs == 0 && Ups(q3) == "4", $"{q3.Current} {Ups(q3)}");
        t.True("the saved song kept: its position is kept", PlaybackQueue.Clean(Positioned(plain.SaveState()!, 5000), _ => true)!.PositionMs == 5000);

        var last = new PlaybackQueue();
        last.Start([1, 2], 1, "A");
        t.True("nothing left to play: start empty", PlaybackQueue.Clean(last.SaveState()!, id => id != 2) is null);
        var wrapped = PlaybackQueue.Clean(Positioned(last.SaveState()!, 7000), id => id != 2, repeatAll: true);
        var q7 = Restored(wrapped);
        t.True("Repeat All, the removed saved song was last: the list starts over from its first song",
            wrapped is { CurrentId: 1, PositionMs: 0, OrderPosition: 0 } && q7.Current == 1, $"{wrapped?.CurrentId} {wrapped?.OrderPosition}");
        q7.Repeat = RepeatMode.All;
        t.True("…and goes round again after it", q7.MoveNext() == 1, q7.Current.ToString());
        t.True("every song removed: start empty", PlaybackQueue.Clean(saved, _ => false) is null);

        var fromUpNext = new PlaybackQueue();
        fromUpNext.Start([1, 2, 3], 0, "A");
        fromUpNext.PlayNext([7]);
        fromUpNext.MoveNext();
        var q4 = Restored(PlaybackQueue.Clean(fromUpNext.SaveState()!, _ => true));
        t.True("a song played from Up Next: the list carries on after it", q4.Current == 7 && Ups(q4) == "2,3", $"{q4.Current} {Ups(q4)}");
        var q5 = Restored(PlaybackQueue.Clean(fromUpNext.SaveState()!, id => id != 1));
        t.True("…also when the list song before it was removed", q5.Current == 7 && Ups(q5) == "2,3", $"{q5.Current} {Ups(q5)}");

        var broken = new PlaybackQueueState { CurrentId = 5, Order = null!, Context = null!, UpNext = null!, OrderPosition = 99 };
        var q6 = Restored(PlaybackQueue.Clean(broken, _ => true));
        t.True("missing lists in the file: just the song", q6.Current == 5 && Ups(q6) == "");
    }

    private static PlaybackQueueState Positioned(PlaybackQueueState s, long ms)
    {
        s.PositionMs = ms;
        return s;
    }

    private static void StateFile(Check t, string folder)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "state")).FullName;
        var store = new PlaybackStateStore(dir);
        t.True("no playback-state.json: start empty", store.Load() is null);
        var state = new PlaybackQueueState { CurrentId = 12, PositionMs = 61_500, ContextName = "Mix", Context = [11, 12, 13], Order = [12, 13, 11], OrderPosition = 0, UpNext = [40], Shuffle = true };
        store.Save(state);
        var back = store.Load();
        t.True("playback-state.json round trip", back is { CurrentId: 12, PositionMs: 61_500, ContextName: "Mix", OrderPosition: 0, Shuffle: true }
                                                 && back.Order.SequenceEqual([12L, 13, 11]) && back.UpNext.SequenceEqual([40L]) && back.Context.Count == 3);
        t.True("saved by a temp file, swapped in (no .tmp left)", !File.Exists(store.FilePath + ".tmp") && Path.GetFileName(store.FilePath) == "playback-state.json");
        File.WriteAllText(store.FilePath, "{ not json");
        t.True("a damaged file: start empty, no error", store.Load() is null);
        File.WriteAllText(store.FilePath, "null");
        t.True("an empty file: start empty", store.Load() is null);
        store.Save(state);
        store.Save(null);
        t.True("nothing playing at close: the old file is removed", !File.Exists(store.FilePath));

        // A save that can't be done (a folder in the file's place) never throws: it runs while Wheelhouse closes.
        var blocked = new PlaybackStateStore(Directory.CreateDirectory(Path.Combine(folder, "state-blocked")).FullName);
        Directory.CreateDirectory(blocked.FilePath);
        var threw = false;
        try { blocked.Save(state); blocked.Save(null); }
        catch (Exception) { threw = true; }
        t.True("a save that fails never throws (nothing escapes while closing)", !threw && blocked.Load() is null);
    }

    // ---------- Sleep timer ----------

    private static void SleepTimerRule(Check t)
    {
        var now = new DateTime(2026, 12, 11, 22, 0, 0, DateTimeKind.Utc);
        var timer = new SleepTimer(() => now);
        t.True("sleep timer: off at first", !timer.IsSet && timer.Note is null && !timer.IsDue);
        timer.StopAfterMinutes(15);
        t.True("15 minutes: set, not due yet", timer.IsSet && timer.Minutes == 15 && !timer.IsDue);
        t.Equal("15 minutes: note", "Sleep timer: 15 min left", timer.Note);
        now = now.AddMinutes(14).AddSeconds(30);
        t.Equal("30 s left: note rounds up to 1 min", "Sleep timer: 1 min left", timer.Note);
        t.True("not due before the time", !timer.IsDue);
        now = now.AddSeconds(30);
        t.True("due at the time", timer.IsDue);
        timer.StopAfterMinutes(0);
        t.True("Off turns it off", !timer.IsSet && !timer.IsDue && timer.Note is null);
        t.Equal("the menu's minute choices", "15,30,45,60", string.Join(",", SleepTimer.MinuteChoices));

        Track Song(string album, int no) => new() { Album = album, AlbumArtist = "X", Artist = "X", TrackNumber = no };
        timer.StopAfterSong();
        t.Equal("after song: note", "Stopping after this song", timer.Note);
        t.True("after song: stops whatever comes next", timer.StopsAfter(Song("A", 1), Song("A", 2)) && timer.StopsAfter(Song("A", 1), null));
        timer.StopAfterAlbum();
        t.Equal("after album: note", "Stopping after this album", timer.Note);
        t.True("after album: the same album goes on", !timer.StopsAfter(Song("A", 1), Song("A", 2)));
        t.True("after album: stops before another album", timer.StopsAfter(Song("A", 3), Song("B", 1)));
        t.True("after album: stops at the end of the list", timer.StopsAfter(Song("A", 3), null));
        t.True("after album: songs with no album name stop after the song", timer.StopsAfter(Song("", 1), Song("", 2)));
        t.True("after album: nothing playing, nothing to stop", !timer.StopsAfter(null, Song("A", 1)));
        var same = Song("A", 2);
        t.True("after album with Repeat One: stops after this play (the song would only repeat)",
            timer.StopsAfter(same, same, repeatOne: true) && !timer.StopsAfter(same, same));
        timer.Cancel();
        t.True("cancelled: holds nothing back", !timer.StopsAfter(Song("A", 1), Song("B", 1)));
    }

    // ---------- In the main view model ----------

    internal sealed record Setup(MusicLibrary Library, FakePlayer Player, FakeUi Ui, SettingsStore Store, MainViewModel Vm, List<Track> Songs) : IDisposable
    {
        public void Dispose() => Vm.Dispose();
    }

    /// <summary>A library of six songs (albums A: 1-3, B: 1-2, and one more), each with a tiny file the fake player
    /// never reads.</summary>
    internal static MusicLibrary MakeLibrary(string folder)
    {
        var library = new MusicLibrary(null);
        var songs = new List<Track>();
        void Add(string album, int no, double? gain)
        {
            var path = Path.Combine(folder, $"{album}-{no}.mp3");
            File.WriteAllBytes(path, [1, 2, 3]);
            songs.Add(new Track
            {
                Path = path, Title = $"{album} {no}", Artist = "Someone", AlbumArtist = "Someone", Album = album, TrackNumber = no,
                DurationMs = 200_000, FileSize = 3, SoundCheckDb = gain,
            });
        }
        Add("A", 1, -6); Add("A", 2, -6); Add("A", 3, null); Add("B", 1, 4); Add("B", 2, null); Add("C", 1, null);
        library.AddOrUpdateFromScan(songs);
        return library;
    }

    internal static Setup Make(string folder, MusicLibrary library, string settingsName)
    {
        var player = new FakePlayer();
        var ui = new FakeUi();
        var store = new SettingsStore(Path.Combine(folder, settingsName));
        var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, ui, store.Load(), store);
        var songs = library.Snapshot().OrderBy(s => s.Album).ThenBy(s => s.TrackNumber).ToList();
        return new Setup(library, player, ui, store, vm, songs);
    }

    private static async Task RestoreInViewModel(Check t, string folder)
    {
        var media = Directory.CreateDirectory(Path.Combine(folder, "restore")).FullName;
        var library = MakeLibrary(media);
        var stateStore = new PlaybackStateStore(Path.Combine(folder, "restore-state"));

        using (var first = Make(folder, library, "restore-settings-1"))
        {
            t.True("nothing playing: nothing captured", first.Vm.CapturePlaybackState() is null);
            first.Vm.PlayFrom(first.Songs, 1, "Everything");
            first.Vm.Shuffle = false;
            first.Player.Position = TimeSpan.FromSeconds(42);
            stateStore.Save(first.Vm.CapturePlaybackState());
            t.True("closing: the song, position and list are saved", stateStore.Load() is { CurrentId: var id, PositionMs: 42_000, ContextName: "Everything" } && id == first.Songs[1].Id);
        }

        using (var second = Make(folder, library, "restore-settings-2"))
        {
            await second.Vm.RestorePlaybackAsync(stateStore);
            var s = second.Songs;
            t.True("start: the song is loaded paused at the same place",
                second.Player.Loaded.SequenceEqual([(s[1].Id, TimeSpan.FromSeconds(42))]) && second.Player.State == PlayerState.Paused, string.Join(";", second.Player.Loaded));
            t.True("start: Now Playing shows it, not playing, position 0:42", second.Vm.NowPlayingId == s[1].Id && !second.Vm.IsPlaying && Math.Abs(second.Vm.PositionSeconds - 42) < 0.01);
            t.True("start: Up Next as it was", second.Vm.UpNext.Select(u => u.Track.Id).SequenceEqual(s.Skip(2).Select(x => x.Id)));
            t.True("start: no song was started and no message shown", second.Player.Played.Count == 0 && second.Ui.Errors.Count == 0 && second.Vm.Activity is null);
            t.True("start: the next song is ready for gapless", second.Player.NextId == s[2].Id);
            second.Vm.PlayPause();
            t.True("one click on Play carries on", second.Player.State == PlayerState.Playing && second.Vm.IsPlaying && second.Player.Played.Count == 0);
        }

        // The saved song's file has gone: the next one is loaded instead, from the start.
        using (var third = Make(folder, library, "restore-settings-3"))
        {
            var s = third.Songs;
            File.Move(s[1].Path, s[1].Path + ".moved");
            await third.Vm.RestorePlaybackAsync(stateStore);
            t.True("saved song's file missing: the next song is loaded paused at 0:00",
                third.Player.Loaded.LastOrDefault() == (s[2].Id, TimeSpan.Zero) && third.Vm.NowPlayingId == s[2].Id && !third.Vm.IsPlaying);
            File.Move(s[1].Path + ".moved", s[1].Path);
        }

        // Something already started before the saved state was read: it is left alone.
        using (var fourth = Make(folder, library, "restore-settings-4"))
        {
            fourth.Vm.PlayFrom(fourth.Songs, 4, "B");
            await fourth.Vm.RestorePlaybackAsync(stateStore);
            t.True("a song already started: the saved queue doesn't replace it", fourth.Player.Loaded.Count == 0 && fourth.Vm.NowPlayingId == fourth.Songs[4].Id);
        }

        // A damaged file, or a queue whose songs were all removed: start empty, no message.
        File.WriteAllText(stateStore.FilePath, "{ broken");
        using (var fifth = Make(folder, library, "restore-settings-5"))
        {
            await fifth.Vm.RestorePlaybackAsync(stateStore);
            t.True("damaged playback-state.json: start empty, no message", !fifth.Vm.HasNowPlaying && fifth.Player.Loaded.Count == 0 && fifth.Ui.Errors.Count == 0 && fifth.Vm.Activity is null);
        }
        stateStore.Save(new PlaybackQueueState { CurrentId = 99_999, Order = [99_999, 99_998], OrderPosition = 0 });
        using (var sixth = Make(folder, library, "restore-settings-6"))
        {
            await sixth.Vm.RestorePlaybackAsync(stateStore);
            t.True("all saved songs removed from the library: start empty", !sixth.Vm.HasNowPlaying && sixth.Player.Loaded.Count == 0);
        }

        // The shuffle setting follows the restored queue.
        stateStore.Save(new PlaybackQueueState { CurrentId = library.Snapshot()[0].Id, Order = [library.Snapshot()[0].Id], OrderPosition = 0, Shuffle = true });
        using (var seventh = Make(folder, library, "restore-settings-7"))
        {
            await seventh.Vm.RestorePlaybackAsync(stateStore);
            t.True("restored shuffle: the Shuffle button shows it", seventh.Vm.Shuffle && seventh.Vm.Settings.Shuffle);
        }

        var all = library.Snapshot().OrderBy(x => x.Album).ThenBy(x => x.TrackNumber).Select(x => x.Id).ToList();
        PlaybackQueueState SavedAt(long ms) => new() { CurrentId = all[1], PositionMs = ms, ContextName = "Everything", Context = [.. all], Order = [.. all], OrderPosition = 1 };

        // The sound device can't be opened at start: the queue and the song stay, and Play tries again.
        stateStore.Save(SavedAt(42_000));
        using (var eighth = Make(folder, library, "restore-settings-8"))
        {
            var s = eighth.Songs;
            eighth.Player.DeviceFails = true;
            await eighth.Vm.RestorePlaybackAsync(stateStore);
            t.True("device fails at start: no other song is tried", eighth.Player.LoadCalls == 1, eighth.Player.LoadCalls.ToString());
            t.True("device fails at start: the song still shows, not playing, at 0:42",
                eighth.Vm.NowPlayingId == s[1].Id && !eighth.Vm.IsPlaying && Math.Abs(eighth.Vm.PositionSeconds - 42) < 0.01);
            t.True("device fails at start: Up Next is kept", eighth.Vm.UpNext.Select(u => u.Track.Id).SequenceEqual(s.Skip(2).Select(x => x.Id)));
            eighth.Vm.Tick();
            t.True("device fails at start: the position stays shown", Math.Abs(eighth.Vm.PositionSeconds - 42) < 0.01);
            var captured = eighth.Vm.CapturePlaybackState();
            t.True("device fails at start: closing still saves the song at 0:42", captured is { PositionMs: 42_000 } && captured.CurrentId == s[1].Id);
            var copy = new PlaybackStateStore(Path.Combine(folder, "restore-state-8"));
            copy.Save(captured);
            t.True("device fails at start: playback-state.json is kept, not removed", copy.Load() is not null);
            t.True("device fails at start: a short message says so", eighth.Vm.Activity == MainViewModel.DeviceFailedMessage, eighth.Vm.Activity);

            // Play while the device is still missing: nothing is lost.
            eighth.Vm.PlayPause();
            eighth.Vm.PlayPause();
            t.True("Play with the device still missing: the song, its spot and the queue stay",
                eighth.Vm.NowPlayingId == s[1].Id && !eighth.Vm.IsPlaying && Math.Abs(eighth.Vm.PositionSeconds - 42) < 0.01
                && eighth.Vm.UpNext.Select(u => u.Track.Id).SequenceEqual(s.Skip(2).Select(x => x.Id)), $"{eighth.Vm.NowPlayingId} {eighth.Vm.PositionSeconds}");
            t.True("Play with the device still missing: no other song is tried", eighth.Player.PlayCalls == 0 && eighth.Player.LoadCalls == 3);
            t.True("Play with the device still missing: closing still saves it at 0:42", eighth.Vm.CapturePlaybackState() is { PositionMs: 42_000 });

            // Moving the spot on a held song: Play starts there; Previous goes back to 0:00 on the same song.
            eighth.Vm.SeekTo(80);
            t.True("seeking a held song moves the saved spot", eighth.Vm.CapturePlaybackState() is { PositionMs: 80_000 } && Math.Abs(eighth.Vm.PositionSeconds - 80) < 0.01);
            eighth.Vm.Previous();
            t.True("Previous on a held song (past 3 s): back to 0:00 of the same song",
                eighth.Vm.NowPlayingId == s[1].Id && eighth.Vm.CapturePlaybackState() is { PositionMs: 0 } && eighth.Vm.PositionSeconds == 0);
            eighth.Vm.SeekTo(42);

            eighth.Player.DeviceFails = false;
            eighth.Vm.PlayPause();
            t.True("device works again: Play carries on from 0:42",
                eighth.Player.Loaded.LastOrDefault() == (s[1].Id, TimeSpan.FromSeconds(42)) && eighth.Player.State == PlayerState.Playing && eighth.Vm.IsPlaying);
        }

        // Held at 0:00: Play with the device back loads it from the start (no special case).
        stateStore.Save(SavedAt(0));
        using (var held0 = Make(folder, library, "restore-settings-8b"))
        {
            var s = held0.Songs;
            held0.Player.DeviceFails = true;
            await held0.Vm.RestorePlaybackAsync(stateStore);
            held0.Vm.PlayPause();
            t.True("held at 0:00, device still missing: Play keeps it held", held0.Vm.NowPlayingId == s[1].Id && held0.Player.PlayCalls == 0 && held0.Vm.HasNowPlaying);
            held0.Player.DeviceFails = false;
            held0.Vm.PlayPause();
            t.True("held at 0:00, device back: plays from the start", held0.Player.Loaded.LastOrDefault() == (s[1].Id, TimeSpan.Zero) && held0.Player.State == PlayerState.Playing);
        }

        // Double-clicking the held song plays it from the start.
        stateStore.Save(SavedAt(42_000));
        using (var picked = Make(folder, library, "restore-settings-8c"))
        {
            var s = picked.Songs;
            picked.Player.DeviceFails = true;
            await picked.Vm.RestorePlaybackAsync(stateStore);
            picked.Player.DeviceFails = false;
            picked.Vm.PlayFrom(s, 1, "Everything");
            t.True("double-clicking the held song plays it from the start", picked.Player.Played.LastOrDefault() == s[1].Id && picked.Player.Position == TimeSpan.Zero && picked.Vm.IsPlaying);
        }

        // An ordinary Play when the device fails doesn't walk through the queue.
        using (var plain = Make(folder, library, "restore-settings-8d"))
        {
            var s = plain.Songs;
            plain.Player.DeviceFails = true;
            plain.Vm.PlayFrom(s, 0, "Everything");
            t.True("Play with no audio device: stays on that song, the queue isn't advanced",
                plain.Player.PlayCalls == 1 && plain.Vm.NowPlayingId == s[0].Id && !plain.Vm.IsPlaying
                && plain.Vm.UpNext.Select(u => u.Track.Id).SequenceEqual(s.Skip(1).Select(x => x.Id)), $"{plain.Player.PlayCalls} {plain.Vm.NowPlayingId}");
            t.True("Play with no audio device: a message says so", plain.Vm.Activity == MainViewModel.DeviceFailedMessage);
            plain.Vm.Next();
            t.True("Next with no audio device: moves one song only", plain.Player.PlayCalls == 2 && plain.Vm.NowPlayingId == s[1].Id);
            t.True("…and closing keeps the queue", plain.Vm.CapturePlaybackState() is { } st && st.CurrentId == s[1].Id);
            plain.Player.DeviceFails = false;
            plain.Vm.PlayPause();
            t.True("device back: Play plays that song", plain.Player.Loaded.LastOrDefault() == (s[1].Id, TimeSpan.Zero)
                                                         && plain.Player.State == PlayerState.Playing && plain.Vm.IsPlaying);
        }

        // The device drops out in the middle of a song: it is held at that spot, and Play opens it again there.
        using (var drop = Make(folder, library, "restore-settings-8f"))
        {
            var s = drop.Songs;
            var plays = library.Get(s[0].Id)!.PlayCount;
            drop.Vm.PlayFrom(s, 0, "Everything");
            drop.Player.Position = TimeSpan.FromSeconds(90);
            drop.Player.DropDevice();
            t.True("device drops mid-song: the song stays, not playing, at 1:30",
                drop.Vm.NowPlayingId == s[0].Id && !drop.Vm.IsPlaying && Math.Abs(drop.Vm.PositionSeconds - 90) < 0.01, $"{drop.Vm.PositionSeconds}");
            t.True("device drops mid-song: a message, the queue untouched",
                drop.Vm.Activity == MainViewModel.DeviceFailedMessage && drop.Vm.UpNext.Select(u => u.Track.Id).SequenceEqual(s.Skip(1).Select(x => x.Id)));
            drop.Vm.Tick();
            t.True("device drops mid-song: closing saves the song at 1:30",
                Math.Abs(drop.Vm.PositionSeconds - 90) < 0.01 && drop.Vm.CapturePlaybackState() is { PositionMs: 90_000 } st && st.CurrentId == s[0].Id);
            drop.Vm.PlayPause();
            t.True("device back: Play opens the song again on a fresh output at 1:30",
                drop.Player.Loaded.LastOrDefault() == (s[0].Id, TimeSpan.FromSeconds(90)) && drop.Player.State == PlayerState.Playing && drop.Vm.IsPlaying
                && drop.Player.Played.Count == 1);
            drop.Player.Finish();
            t.True("device drop-out mid-song: the song played to its end still counts as a play", library.Get(s[0].Id)!.PlayCount == plays + 1);
        }

        // A device switch fails under a restored song loaded paused: held at its real spot, not 0:00.
        stateStore.Save(SavedAt(42_000));
        using (var paused = Make(folder, library, "restore-settings-8g"))
        {
            var s = paused.Songs;
            await paused.Vm.RestorePlaybackAsync(stateStore);
            paused.Player.DropDevice();
            t.True("device fails under a paused restored song: held at 0:42",
                paused.Vm.NowPlayingId == s[1].Id && !paused.Vm.IsPlaying && paused.Vm.CapturePlaybackState() is { PositionMs: 42_000 });
            paused.Vm.PlayPause();
            t.True("…and Play carries on from 0:42", paused.Player.Loaded.LastOrDefault() == (s[1].Id, TimeSpan.FromSeconds(42)) && paused.Player.State == PlayerState.Playing);
        }

        // Seeking back before where listening began gives credit for the part heard again.
        stateStore.Save(SavedAt(150_000));
        using (var back = Make(folder, library, "restore-settings-8e"))
        {
            var plays = library.Get(all[1])!.PlayCount;
            await back.Vm.RestorePlaybackAsync(stateStore);
            back.Vm.PlayPause();
            back.Vm.SeekTo(10);
            back.Player.Finish();   // 190 s from the new start
            t.True("restored at 2:30, sought back to 0:10, played to the end: counts as a play", library.Get(all[1])!.PlayCount == plays + 1);
        }

        // Plays and skips count only what was listened to in this run.
        stateStore.Save(SavedAt(10_000));
        using (var ninth = Make(folder, library, "restore-settings-9"))
        {
            var song = library.Get(all[1])!;
            var (plays, skips) = (song.PlayCount, song.SkipCount);
            await ninth.Vm.RestorePlaybackAsync(stateStore);
            ninth.Vm.Next();
            t.True("restored at 0:10, left without playing: no skip and no play",
                library.Get(all[1])!.SkipCount == skips && library.Get(all[1])!.PlayCount == plays);
        }
        stateStore.Save(SavedAt(150_000));
        using (var tenth = Make(folder, library, "restore-settings-10"))
        {
            var plays = library.Get(all[1])!.PlayCount;
            await tenth.Vm.RestorePlaybackAsync(stateStore);
            tenth.Vm.PlayPause();
            tenth.Player.Finish();   // the last 50 s of a 200 s song
            t.True("restored at 2:30 and played to the end: 50 s isn't a play", library.Get(all[1])!.PlayCount == plays);
            tenth.Player.Finish();   // the next song, played from the start to its end
            t.True("…the next song, played whole, counts as usual", library.Get(all[2])!.PlayCount > 0);
        }
        stateStore.Save(SavedAt(10_000));
        using (var eleventh = Make(folder, library, "restore-settings-11"))
        {
            var plays = library.Get(all[1])!.PlayCount;
            await eleventh.Vm.RestorePlaybackAsync(stateStore);
            eleventh.Vm.PlayPause();
            eleventh.Player.Finish();   // 190 s listened
            t.True("restored at 0:10 and played to the end: counts as a play", library.Get(all[1])!.PlayCount == plays + 1);
        }
    }

    private static async Task LevellingInViewModel(Check t, string folder)
    {
        var media = Directory.CreateDirectory(Path.Combine(folder, "levelling")).FullName;
        var library = MakeLibrary(media);
        using var s = Make(folder, library, "levelling-settings");
        var songs = s.Songs;
        s.Vm.PlayFrom(songs, 0, "A");
        t.True("levelling off: songs start unchanged", s.Player.Gains[songs[0].Id] == 1f && s.Player.Gains[songs[1].Id] == 1f);
        s.Vm.Settings.VolumeLevelling = VolumeLevellingMode.BySong;
        s.Vm.PlayFrom(songs, 0, "A");
        t.True("by song: the song starts at its own gain (-6 dB ≈ 0.501)", Math.Abs(s.Player.Gains[songs[0].Id] - 0.5012f) < 0.001);
        t.True("by song: the next song is queued with its gain too", Math.Abs(s.Player.Gains[songs[1].Id] - 0.5012f) < 0.001 && s.Player.NextId == songs[1].Id);
        s.Vm.PlayFrom(songs, 3, "B");
        t.True("by song: a quiet song is turned up (+4 dB, no peak known)", Math.Abs(s.Player.Gains[songs[3].Id] - 1.585f) < 0.001);
        t.True("by song: a song without a value plays unchanged", s.Player.Gains[songs[4].Id] == 1f);
        await Task.CompletedTask;
    }

    private static async Task SleepInViewModel(Check t, string folder)
    {
        var media = Directory.CreateDirectory(Path.Combine(folder, "sleep")).FullName;
        var library = MakeLibrary(media);
        using var s = Make(folder, library, "sleep-settings");
        var songs = s.Songs;   // A1 A2 A3 B1 B2 C1
        var vm = s.Vm;
        var player = s.Player;

        vm.PlayFrom(songs, 0, "Everything");
        t.True("playing: the next song is queued", player.NextId == songs[1].Id);
        vm.StopAfterSongCommand.Execute(null);
        t.True("Stop After This Song: ticked, next song held back", vm.IsStopAfterSong && player.NextId == 0);
        t.True("Stop After This Song: a note on the status line", vm.StatusText.EndsWith("Stopping after this song"), vm.StatusText);
        vm.StopAfterSongCommand.Execute(null);
        t.True("clicked again: off, next song queued again", !vm.IsStopAfterSong && player.NextId == songs[1].Id && !vm.StatusText.Contains("Stopping"));

        vm.StopAfterSongCommand.Execute(null);
        var playsBefore = library.Get(songs[0].Id)!.PlayCount;
        player.Finish();   // the song reaches its end with nothing queued
        t.True("song ends: playback stops, the next song waits paused at 0:00",
            vm.NowPlayingId == songs[1].Id && !vm.IsPlaying && player.State == PlayerState.Paused && player.Loaded.LastOrDefault() == (songs[1].Id, TimeSpan.Zero));
        t.True("song ends: it counts as played", library.Get(songs[0].Id)!.PlayCount == playsBefore + 1);
        t.True("song ends: the timer turns itself off and the note goes", !vm.IsStopAfterSong && !vm.StatusText.Contains("Stopping"));
        t.True("song ends: Up Next still there", vm.UpNext.Select(u => u.Track.Id).SequenceEqual(songs.Skip(2).Select(x => x.Id)));
        vm.PlayPause();
        t.True("Play carries on from the next song", player.State == PlayerState.Playing && vm.IsPlaying);

        // Stop after this album: A2 is playing; A3 follows (same album), then B1 is held back.
        vm.StopAfterAlbumCommand.Execute(null);
        t.True("Stop After This Album: the album's next song still follows", vm.IsStopAfterAlbum && player.NextId == songs[2].Id);
        player.Finish();   // A2 → A3 (gapless)
        t.True("album's last song: the next album is held back", vm.NowPlayingId == songs[2].Id && player.NextId == 0);
        player.Finish();   // A3 ends
        t.True("album ends: stops, the next album's first song waits paused", vm.NowPlayingId == songs[3].Id && !vm.IsPlaying && !vm.IsStopAfterAlbum);

        // Stop after this song at the very end of the list: it just ends as usual.
        vm.PlayFrom(songs, 5, "C");
        vm.StopAfterSongCommand.Execute(null);
        player.Finish();
        t.True("last song of the list: playback ends as usual", !vm.HasNowPlaying && !vm.IsStopAfterSong);

        // Stop after this album with Repeat One: the song would only repeat, so it stops after this play.
        vm.PlayFrom(songs, 0, "Everything");
        vm.Repeat = RepeatMode.One;
        vm.StopAfterAlbumCommand.Execute(null);
        t.True("Repeat One + Stop After This Album: nothing queued after this play", vm.IsStopAfterAlbum && player.NextId == 0);
        player.Finish();
        t.True("Repeat One + Stop After This Album: stops, the timer turns off", !vm.IsPlaying && !vm.IsStopAfterAlbum && player.State != PlayerState.Playing);
        vm.Repeat = RepeatMode.Off;

        // The Stop menu item clears "Stop after this song".
        vm.PlayFrom(songs, 0, "Everything");
        vm.StopAfterSongCommand.Execute(null);
        vm.StopPlayback();
        t.True("Stop: also clears Stop After This Song", !vm.IsStopAfterSong && !vm.StatusText.Contains("Stopping"));

        // Sleep timer: fades out and pauses when the minutes are up.
        var now = new DateTime(2026, 12, 11, 23, 0, 0, DateTimeKind.Utc);
        vm.SleepTimer.Clock = () => now;
        vm.PlayFrom(songs, 0, "Everything");
        vm.SleepTimerCommand.Execute("30");
        t.True("Sleep Timer 30 minutes: ticked, note shown", vm.SleepTimerMinutes == 30 && vm.StatusText.EndsWith("Sleep timer: 30 min left"), vm.StatusText);
        t.True("sleep timer: the next song still follows", player.NextId == songs[1].Id);
        now = now.AddMinutes(10);
        vm.Tick();
        t.True("10 minutes later: still playing, note counts down", player.State == PlayerState.Playing && vm.StatusText.EndsWith("20 min left"), vm.StatusText);
        now = now.AddMinutes(20);
        vm.Tick();
        t.True("time's up: paused with a slow fade", player.State == PlayerState.Paused && player.LastPauseFadeMs == SleepTimer.FadeOutMs && !vm.IsPlaying);
        t.True("time's up: the timer turns off, the song stays loaded", vm.SleepTimerMinutes == 0 && !vm.StatusText.Contains("Sleep timer") && vm.HasNowPlaying);
        vm.SleepTimerCommand.Execute("15");
        vm.SleepTimerCommand.Execute("0");
        t.True("Sleep Timer Off: cleared", vm.SleepTimerMinutes == 0 && !vm.SleepTimer.IsSet);
        await Task.CompletedTask;
    }
}
