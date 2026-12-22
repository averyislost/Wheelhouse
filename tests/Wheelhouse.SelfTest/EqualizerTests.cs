using NAudio.Wave;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Playback;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The equalizer: filter maths, the audio stage, presets, settings, the per-song rule, the window's view model and the
/// Get Info field. Synthetic sound and fakes only; no sound device.
/// </summary>
public static class EqualizerTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("Equalizer:");
        Maths(t);
        Presets(t);
        Stage(t);
        SongPreset(t);
        SettingsAndChooser(t);
        InTemp(folder => InViewModel(t, folder));
        InTemp(folder => PlanFollowsQueue(t, folder));
        GetInfo(t);
        InTemp(folder => GetInfoInViewModel(t, folder));
        Placement(t);
        PresetChoices(t);
        InTemp(folder => WindowMemory(t, folder));
    }

    /// <summary>Where a window with a remembered spot opens (the Equalizer window; no window needed).</summary>
    private static void Placement(Check t)
    {
        var main = new ScreenArea(0, 0, 1920, 1040);
        var second = new ScreenArea(1920, 0, 1280, 984);
        ScreenArea[] both = [main, second];
        t.Equal("saved spot on a screen: used", (100.0, 200.0), WindowPlacement.Place(100, 200, 500, 300, both));
        t.Equal("saved spot on the second screen: used", (2000.0, 50.0), WindowPlacement.Place(2000, 50, 500, 300, both));
        t.True("saved spot on an unplugged screen: not used", WindowPlacement.Place(2000, 50, 500, 300, [main]) is null);
        t.True("nothing saved: not used", WindowPlacement.Place(null, 200, 500, 300, both) is null);
        t.True("a nonsense spot: not used", WindowPlacement.Place(double.NaN, 5, 500, 300, both) is null
            && WindowPlacement.Place(5, double.PositiveInfinity, 500, 300, both) is null);
        t.True("no screens known: not used", WindowPlacement.Place(100, 200, 500, 300, []) is null);
        t.Equal("its middle on a screen but past the edge: moved back inside that screen", (1420.0, 740.0),
            WindowPlacement.Place(1600, 850, 500, 300, [main]));
        t.Equal("above or left of the screen: moved back inside", (0.0, 0.0), WindowPlacement.Place(-200, -100, 500, 300, [main]));
        t.Equal("bigger than the screen: its top-left corner stays on it", (0.0, 0.0),
            WindowPlacement.Place(-10, -10, 3000, 2000, [new ScreenArea(0, 0, 2000, 1500)]));
        t.Equal("moved inside the screen its middle is on, not another", (1920.0 + 1280 - 500, 10.0),
            WindowPlacement.Place(2900, 10, 500, 300, both));
    }

    /// <summary>The Equalizer window's preset drop-down: built-in presets, a line, own ones, and "Custom" only while it is shown.</summary>
    private static void PresetChoices(Check t)
    {
        static string Show(EqualizerViewModel vm) =>
            string.Join(",", vm.PresetChoices.Select(c => c.IsSeparator ? "—" : c.IsEnabled ? c.Name : $"({c.Name})"));
        var builtIn = string.Join(",", EqualizerPresets.BuiltIn.Select(p => p.Name));
        var flat = new AppSettings { EqualizerPreset = "Flat" };
        var vm = new EqualizerViewModel(flat, new FakeUi(), () => { }, _ => Task.FromResult(0), _ => Task.CompletedTask);
        t.Equal("no own presets: the built-in ones only, no line", builtIn, Show(vm));
        var changes = new List<string?>();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.Bands[2].Db = 4;
        t.Equal("moved away from a preset: a greyed Custom first, then a line", $"(Custom),—,{builtIn}", Show(vm));
        t.True("the drop-down hears of the new list before the new name",
            changes.IndexOf(nameof(EqualizerViewModel.PresetChoices)) is >= 0 and var i && i < changes.LastIndexOf(nameof(EqualizerViewModel.SelectedPreset)));
        t.True("starts off", !vm.IsOn);
        var onHeard = false;
        vm.PropertyChanged += (_, e) => onHeard |= e.PropertyName == nameof(EqualizerViewModel.IsOn);
        vm.SelectedPreset = "Rock";
        t.True("choosing a preset turns the equalizer on (and the switch hears of it)", vm.IsOn && flat.EqualizerOn && onHeard);
        vm.IsOn = false;
        vm.Bands[0].Db = 1;
        t.True("moving a slider doesn't turn it on", !vm.IsOn);
        vm.SelectedPreset = "Rock";
        t.Equal("a preset chosen: Custom is gone", builtIn, Show(vm));

        var own = new AppSettings
        {
            EqualizerPreset = "Flat",
            EqualizerUserPresets = [new() { Name = "zed", Bands = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0] }, new() { Name = "Alpha", Bands = [2, 0, 0, 0, 0, 0, 0, 0, 0, 0] }],
        };
        var mine = new EqualizerViewModel(own, new FakeUi(), () => { }, _ => Task.FromResult(0), _ => Task.CompletedTask);
        t.Equal("own presets after a line, in name order", $"{builtIn},—,Alpha,zed", Show(mine));
        t.Equal("each slider's name for screen readers", "Preamp,32 Hz,64 Hz,125 Hz,250 Hz,500 Hz,1 kHz,2 kHz,4 kHz,8 kHz,16 kHz",
            string.Join(",", new[] { mine.PreampBand }.Concat(mine.Bands).Select(b => b.SpokenName)));
        t.Equal("screen readers read a line's name", "Alpha", mine.PresetChoices[^2].ToString());
        var last = EqualizerPresets.BuiltIn.Count - 1;
        t.Equal("Down from the last built-in preset passes the line to the first own preset", "Alpha", mine.ChoiceMovingTo(last, last + 1));
        t.Equal("Up from the first own preset passes it back", EqualizerPresets.BuiltIn[^1].Name, mine.ChoiceMovingTo(last + 2, last + 1));
        t.True("past the end: nothing", mine.ChoiceMovingTo(mine.PresetChoices.Count - 1, mine.PresetChoices.Count) is null);
        vm.Bands[2].Db = 5;   // Custom again: (Custom), line, Flat…
        t.Equal("the preset in use is found (Custom is line 0)", 0, vm.SelectedLine());
        t.Equal("Down from Custom passes the line to Flat", "Flat", vm.ChoiceMovingTo(0, 1));
        t.True("Up from Flat stops (Custom can't be chosen)", vm.ChoiceMovingTo(2, 1) is null);
        t.True("separators and Custom are marked not choosable", mine.PresetChoices.Where(c => c.IsEnabled).All(c => !c.IsSeparator && c.Name.Length > 0)
            && mine.PresetChoices.Where(c => c.IsSeparator).All(c => !c.IsEnabled));
    }

    /// <summary>The Equalizer window's spot is remembered when it closes, and the settings are saved then (not 400 ms later).</summary>
    private static void WindowMemory(Check t, string folder)
    {
        var library = PlaybackPolishTests.MakeLibrary(folder);
        var screens = new[] { new ScreenArea(0, 0, 1920, 1040) };
        using (var s = PlaybackPolishTests.Make(folder, library, "eq-window-settings"))
        {
            var eq = s.Vm.Equalizer;
            t.True("first time: no spot (it opens over the main window)", eq.StartPosition(screens, 500, 300) is null);
            eq.Bands[0].Db = 2;   // a change whose delayed save hasn't happened yet
            eq.WindowClosed(300, 400);
            var saved = new SettingsStore(Path.Combine(folder, "eq-window-settings")).Load();
            t.True("closing saves its spot at once", saved.EqualizerLeft == 300 && saved.EqualizerTop == 400);
            t.Equal("and the change waiting to be saved", 2.0, saved.EqualizerMain.Bands[0]);
            t.Equal("next time it opens there", (300.0, 400.0), eq.StartPosition(screens, 500, 300));
            eq.WindowClosed(double.NaN, 10);
            t.True("a nonsense spot isn't kept", s.Vm.Settings.EqualizerLeft == 300 && s.Vm.Settings.EqualizerTop == 400);
        }
        using (var s = PlaybackPolishTests.Make(folder, library, "eq-window-settings"))
            t.Equal("remembered in the next run", (300.0, 400.0), s.Vm.Equalizer.StartPosition(screens, 500, 300));
    }

    private static void GetInfo(Check t)
    {
        var names = new[] { "Flat", "Rock", "Live Hall" };
        var one = new GetInfoViewModel([new Track { Id = 1, EqPreset = "Rock" }], names);
        t.Equal("choices: None, then every preset", "None,Flat,Rock,Live Hall", string.Join(",", one.EqPresetChoices));
        t.Equal("one song: its preset is shown", "Rock", one.EqPreset);
        t.True("unchanged: not in the edit", one.BuildEdit().EqPreset is null);
        one.EqPreset = "None";
        t.True("None clears it, and shows as edited", one.BuildEdit().EqPreset == "" && one.EqPresetIsEdited);
        one.EqPreset = null;   // a drop-down losing its selection
        t.True("nothing chosen is never an edit", one.BuildEdit().IsEmpty && !one.EqPresetIsEdited);
        var mixed = new GetInfoViewModel([new Track { Id = 1, EqPreset = "Rock" }, new Track { Id = 2 }], names);
        t.True("songs that differ: Mixed (nothing chosen)", mixed.EqPreset is null && mixed.EqPresetIsMixed);
        t.True("Mixed and untouched: not in the edit", mixed.BuildEdit().EqPreset is null);
        mixed.EqPreset = "Live Hall";
        t.True("choosing one sets it on all", mixed.BuildEdit().EqPreset == "Live Hall" && !mixed.EqPresetIsMixed && mixed.EqPresetIsEdited);
        var none = new GetInfoViewModel([new Track { Id = 1 }, new Track { Id = 2 }], names);
        t.Equal("songs with none: None", "None", none.EqPreset);
        var deleted = new GetInfoViewModel([new Track { Id = 1, EqPreset = "Gone" }], names);
        t.Equal("a deleted preset shows as None", "None", deleted.EqPreset);
        var otherCase = new GetInfoViewModel([new Track { Id = 1, EqPreset = "live hall" }, new Track { Id = 2, EqPreset = "Live Hall" }], names);
        t.Equal("a name differing only in case: the list's spelling, not Mixed", "Live Hall", otherCase.EqPreset);
        t.True("and untouched, it isn't an edit", otherCase.BuildEdit().IsEmpty);
    }

    /// <summary>Get Info from the main view model to the library, with the person's own presets in the list.</summary>
    private static void GetInfoInViewModel(Check t, string folder)
    {
        var library = PlaybackPolishTests.MakeLibrary(folder);
        var songs = library.Snapshot().Take(3).ToList();
        library.Update([songs[0].Id], x => x.EqPreset = "Rock");
        var writes = 0;
        var editor = new TagEditor(library, _ => writes++, _ => writes++, (_, _) => { writes++; return []; });
        var store = new SettingsStore(Path.Combine(folder, "eq-info-settings"));
        var settings = store.Load();
        settings.EqualizerUserPresets = [new() { Name = "Live Hall", Bands = new double[10] }];
        var ui = new FakeUi();
        using var vm = new MainViewModel(library, new LibraryScanner(library), editor, new FakePlayer(), ui, settings, store);
        var offered = false;
        var wasMixed = false;
        ui.OnGetInfo = info =>
        {
            offered = info.EqPresetChoices.SequenceEqual(["None", .. vm.Equalizer.PresetNames]) && info.EqPresetChoices.Contains("Live Hall");
            wasMixed = info.EqPresetIsMixed;
            info.EqPreset = "Live Hall";
            return true;
        };
        vm.SelectedRows = songs.Select(s => (object)new TrackRowViewModel(s)).ToList();
        vm.GetInfoCommand.Execute(null);
        SpinWait.SpinUntil(() => vm.UndoCommand.CanExecute(null), TimeSpan.FromSeconds(5));
        t.True("Get Info lists None, the built-in presets and the person's own", offered);
        t.True("Get Info on songs that differ starts as Mixed", wasMixed);
        t.True("the chosen preset is set on every selected song, and no other",
            library.Snapshot().All(x => x.EqPreset == (songs.Any(s => s.Id == x.Id) ? "Live Hall" : null)));
        t.Equal("Get Info writes no music file for a preset", 0, writes);
        t.Equal("and shows no error", 0, ui.Errors.Count);
    }

    private static void SettingsAndChooser(Check t)
    {
        var s = new AppSettings
        {
            EqualizerPreamp = 99, EqualizerBands = [1, 2, 3],
            EqualizerUserPresets = [new() { Name = "Mine", Bands = [1, 1, 1, 1, 1, 1, 1, 1, 1, 1] },
                                    new() { Name = "mine", Bands = new double[10] },
                                    new() { Name = "Rock", Bands = new double[10] },
                                    new() { Name = "  ", Bands = new double[10] },
                                    new() { Name = "Custom", Bands = new double[10] },
                                    new() { Name = "Short", Bands = [4] }],
        };
        EqualizerChooser.Normalize(s);
        t.True("wrong band count → Flat", s.EqualizerBands!.Length == 10 && s.EqualizerBands.All(b => b == 0));
        t.Equal("preamp clamped", 12.0, s.EqualizerPreamp);
        t.Equal("own presets: duplicates, names Wheelhouse uses, blank names dropped",
            "Mine,Short", string.Join(",", s.EqualizerUserPresets!.Select(p => p.Name)));
        t.True("an own preset with bad bands is made flat", s.EqualizerUserPresets![1].Bands.Length == 10);
        t.True("a preset name that isn't what the sliders say becomes Custom", s.EqualizerPreset is null);

        var rock = EqualizerPresets.Find("Rock", null)!.ToSettings();
        var classical = EqualizerPresets.Find("Classical", null)!.ToSettings();
        var songs = new[]
        {
            new Track { Id = 1, EqPreset = "Classical" },
            new Track { Id = 2 },
            new Track { Id = 3, EqPreset = "Gone" },
            new Track { Id = -4, EqPreset = "Classical" },
        };
        var on = EqualizerChooser.Plan(true, rock, songs, null);
        t.True("On: a song's own preset is in the plan", on.For(1)!.SameAs(classical));
        t.True("On: a song without one gets the main setting", on.For(2)!.SameAs(rock));
        t.True("On: a deleted preset counts as none", on.For(3)!.SameAs(rock) && !on.Songs.ContainsKey(3));
        t.True("On: CD songs have no preset", !on.Songs.ContainsKey(-4));
        t.True("Off: no equalizer at all", EqualizerChooser.Plan(false, rock, songs, null).For(1) is null);
        t.True("null songs are skipped", EqualizerChooser.Plan(true, rock, [null, songs[0]], null).Songs.Count == 1);
    }

    private static void InTemp(Action<string> checks)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-eq-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            checks(folder);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void InViewModel(Check t, string folder)
    {
        var library = PlaybackPolishTests.MakeLibrary(folder);
        using var s = PlaybackPolishTests.Make(folder, library, "eq-settings");
        var songs = s.Songs;
        s.Vm.PlayFrom(songs, 0, "A");
        t.True("Off by default: the player gets Off", s.Player.Equalizer.Main is null);

        s.Vm.EqualizerCommand.Execute(null);
        var eq = s.Vm.Equalizer;
        t.True("the command shows the one Equalizer view model", ReferenceEquals(eq, s.Ui.ShownEqualizer));
        eq.IsOn = true;
        t.True("turning it on sends the main setting (Flat)", s.Player.Equalizer.Main!.IsFlat);
        eq.SelectedPreset = "Rock";
        t.True("choosing a preset sends it", s.Player.Equalizer.Main!.SameAs(EqualizerPresets.Find("Rock", null)!.ToSettings()));
        t.Equal("the sliders follow the preset", 5.0, eq.Bands[0].Db);
        t.Equal("the preamp follows the preset", -2.5, eq.Preamp);
        eq.Bands[0].Db = 6;
        t.True("moving a slider makes it Custom", eq.SelectedPreset == EqualizerViewModel.CustomName && s.Vm.Settings.EqualizerPreset is null);
        t.Equal("and is sent", 6.0, s.Player.Equalizer.Main!.Bands[0]);
        eq.Bands[0].Db = 5;
        t.Equal("back to the preset's values: its name again", "Rock", eq.SelectedPreset);
        eq.Bands[3].Reset();
        t.Equal("double-click (Reset) = 0 dB", 0.0, eq.Bands[3].Db);

        // Own presets: save, replace (asks), names Wheelhouse uses refused, delete (asks; songs go back to None).
        s.Ui.PromptAnswer = "Live Hall";
        eq.SaveAsCommand.Execute(null);
        t.True("Save as Preset adds it and selects it", eq.PresetNames.Contains("Live Hall") && eq.SelectedPreset == "Live Hall");
        foreach (var taken in new[] { "Pop", "custom", "None" })
        {
            var errors = s.Ui.Errors.Count;
            s.Ui.PromptAnswer = taken;
            eq.SaveAsCommand.Execute(null);
            t.True($"the name {taken} is refused", s.Vm.Settings.EqualizerUserPresets!.Count == 1 && s.Ui.Errors.Count == errors + 1);
        }
        library.Update([songs[0].Id], x => x.EqPreset = "Live Hall");
        s.Ui.ConfirmAnswer = false;
        s.Ui.PromptAnswer = "live hall";
        eq.Bands[9].Db = 3;
        eq.SaveAsCommand.Execute(null);
        t.True("replacing asks; No keeps the old one", s.Vm.Settings.EqualizerUserPresets!.Single().Bands[9] != 3);
        s.Ui.ConfirmAnswer = true;
        eq.SaveAsCommand.Execute(null);
        t.True("Yes replaces it", s.Vm.Settings.EqualizerUserPresets!.Single() is { Name: "Live Hall" } replaced && replaced.Bands[9] == 3);
        t.Equal("and the playing song that uses it gets the new values", 3.0, s.Player.Equalizer.For(songs[0].Id)!.Bands[9]);
        t.True("Delete Preset is offered for own presets only", eq.DeleteCommand.CanExecute(null));
        s.Ui.ConfirmAnswer = false;
        eq.DeleteAsync().GetAwaiter().GetResult();
        t.True("deleting asks first, saying how many songs use it; No keeps it",
            s.Ui.Confirms[^1].Message.StartsWith("1 song uses “Live Hall”") && eq.PresetNames.Contains("Live Hall") && library.Get(songs[0].Id)!.EqPreset is not null);
        s.Ui.ConfirmAnswer = true;
        eq.DeleteAsync().GetAwaiter().GetResult();
        t.True("the songs using it go back to None", library.Get(songs[0].Id)!.EqPreset is null);
        t.True("it is gone from the list", !eq.PresetNames.Contains("Live Hall") && eq.SelectedPreset == EqualizerViewModel.CustomName);
        t.True("and from the player's plan, with the note", s.Player.Equalizer.Songs.Count == 0 && eq.NowPlayingNote is null);
        eq.SelectedPreset = "Pop";
        t.True("Delete Preset is not offered for built-ins", !eq.DeleteCommand.CanExecute(null));

        // Something goes wrong while the songs are gone through.
        var own = EqualizerPreset.From("Mine", EqualizerPresets.Find("Rock", null)!.ToSettings().WithPreamp(5));
        var failing = new AppSettings
        {
            EqualizerPreset = "Mine", EqualizerPreamp = own.Preamp, EqualizerBands = own.Bands, EqualizerUserPresets = [own],
        };
        var failUi = new FakeUi();
        var broken = new EqualizerViewModel(failing, failUi, () => { }, _ => Task.FromException<int>(new IOException("test")), _ => Task.CompletedTask);
        broken.DeleteAsync().GetAwaiter().GetResult();
        t.True("a delete that fails says so, keeps the preset and can be tried again",
            failUi.Errors.Count == 1 && failing.EqualizerUserPresets.Count == 1 && broken.DeleteCommand.CanExecute(null));

        // Saved: a fresh view model over the same settings file shows the same.
        s.Vm.FlushEqualizerSave();
        var again = new SettingsStore(Path.Combine(folder, "eq-settings")).Load();
        t.True("saved: on, preset and bands", again.EqualizerOn && again.EqualizerPreset == "Pop"
            && again.EqualizerMain.SameAs(EqualizerPresets.Find("Pop", null)!.ToSettings()));
        using var next = PlaybackPolishTests.Make(folder, library, "eq-settings");
        t.True("the next run sends the saved setting at once", next.Player.Equalizer.Main?.SameAs(again.EqualizerMain) == true);
    }

    /// <summary>The audio stage switches at a join only if the next song's setting is in the plan already, so every
    /// change of the next song must reach the player while the song before still plays.</summary>
    private static void PlanFollowsQueue(Check t, string folder)
    {
        var library = PlaybackPolishTests.MakeLibrary(folder);
        using var s = PlaybackPolishTests.Make(folder, library, "eq-queue-settings");
        var songs = s.Songs;
        // Every song its own preset, so the setting says which song it belongs to.
        string[] names = ["Classical", "Jazz", "Pop", "Dance", "Acoustic", "Loudness"];
        for (var i = 0; i < songs.Count; i++)
        {
            var name = names[i];
            library.Update([songs[i].Id], x => x.EqPreset = name);
        }
        var vm = s.Vm;
        bool Has(long id) => library.Get(id)!.EqPreset is { } p && s.Player.Equalizer.For(id)!.SameAs(EqualizerPresets.Find(p, null)!.ToSettings());
        // The song the player holds as next, whichever it is, has its own setting in the plan it was sent.
        bool NextIs(int song) => s.Player.NextId == songs[song].Id && Has(songs[song].Id);

        vm.PlayFrom(songs, 0, "All");
        vm.Equalizer.IsOn = true;
        s.Player.EqualizerAtHandOver.Clear();
        t.True("the playing and the next song's settings are in the plan", Has(songs[0].Id) && NextIs(1));
        t.Equal("the note says the playing song uses its own", "Now playing uses “Classical” (set on this song)", vm.Equalizer.NowPlayingNote);

        vm.QueueTracks([songs[3]], next: true);
        t.True("Play Next: the new next song's setting", NextIs(3) && Has(songs[0].Id));
        vm.MoveUpNext(1, 0);
        t.True("moving a song up in Up Next", NextIs(1));
        vm.RemoveFromUpNextCommand.Execute(vm.UpNext[0]);
        t.True("removing one from Up Next", NextIs(3));
        vm.ClearUpNextCommand.Execute(null);
        t.True("clearing Up Next: only the playing song", s.Player.NextId == 0 && s.Player.Equalizer.Songs.Count == 1 && Has(songs[0].Id));
        vm.QueueTracks([songs[4]], next: false);
        t.True("Add to Up Next, with nothing waiting", NextIs(4));
        vm.ClearUpNextCommand.Execute(null);   // queued songs would stay queued when another list is started

        vm.PlayFrom(songs, 5, "All");
        t.True("a new song: the plan follows it", Has(songs[5].Id) && !s.Player.Equalizer.Songs.ContainsKey(songs[0].Id) && s.Player.NextId == 0);
        vm.Repeat = RepeatMode.All;
        t.True("Repeat All on the last song: the first one is next", NextIs(0));
        vm.Repeat = RepeatMode.Off;
        t.True("Repeat off: nothing is next", s.Player.NextId == 0 && s.Player.Equalizer.Songs.Count == 1);

        vm.PlayFrom(songs, 0, "All");
        var seen = new HashSet<long>();
        var kept = true;
        // Until the next song has changed (each shuffle has 1 chance in 5 of keeping it).
        for (var i = 0; i < 200 && seen.Count < 2; i++)
        {
            vm.Shuffle = !vm.Shuffle;
            seen.Add(s.Player.NextId);
            kept &= Has(s.Player.NextId);
        }
        t.True("Shuffle on and off: whichever song is next has its setting", kept && seen.Count > 1);
        vm.Shuffle = false;
        t.True("a song's setting is there before the song is started or queued",
            s.Player.EqualizerAtHandOver.Count > 0 && s.Player.EqualizerAtHandOver.All(x => x.Planned));

        // The presets themselves change.
        library.Update([songs[1].Id], x => x.EqPreset = "Rock");
        t.True("a changed preset on the next song is sent by itself", NextIs(1));
        library.Update([songs[0].Id], x => x.EqPreset = null);
        t.True("a cleared one on the playing song too", !s.Player.Equalizer.Songs.ContainsKey(songs[0].Id) && vm.Equalizer.NowPlayingNote is null);

        // The player goes on by itself (gapless).
        s.Player.Finish();
        t.True("after a join: the song playing now and the one after it", vm.NowPlayingId == songs[1].Id && Has(songs[1].Id) && NextIs(2));
        library.Remove([songs[2].Id]);
        t.True("the next song leaves the library: the one after it", NextIs(3));
        library.Remove([songs[1].Id]);
        t.True("the playing song leaves the library: it keeps its sound to the end",
            s.Player.Equalizer.For(songs[1].Id)!.SameAs(EqualizerPresets.Find("Rock", null)!.ToSettings()) && NextIs(3));

        vm.StopAfterSongCommand.Execute(null);
        s.Player.Finish();
        t.True("Stop After This Song: the song loaded paused and its next one", vm.NowPlayingId == songs[3].Id && Has(songs[3].Id) && NextIs(4));

        // The queue put back at start-up.
        var saved = new PlaybackStateStore(folder);
        saved.Save(vm.CapturePlaybackState());
        vm.SaveSettings();
        using (var back = PlaybackPolishTests.Make(folder, library, "eq-queue-settings"))
        {
            back.Vm.RestorePlaybackAsync(saved).GetAwaiter().GetResult();
            var plan = back.Player.Equalizer;
            t.True("a restored queue: the loaded song and the next one", back.Player.CurrentTrackId == songs[3].Id && back.Player.NextId == songs[4].Id
                && plan.Songs.ContainsKey(songs[3].Id) && plan.Songs.ContainsKey(songs[4].Id));
            t.True("a window opened now says so", back.Vm.Equalizer.NowPlayingNote?.Contains("Dance") == true);
        }

        vm.StopPlayback();
        t.True("stopped: no note", vm.Equalizer.NowPlayingNote is null);

        // An edit of the next song's preset, and its undo.
        var editor = TagEditor.LibraryOnly(library);
        var player = new FakePlayer();
        var store = new SettingsStore(Path.Combine(folder, "eq-undo-settings"));
        using var editing = new MainViewModel(library, new LibraryScanner(library), editor, player, new FakeUi(), store.Load(), store);
        editing.Equalizer.IsOn = true;
        editing.PlayFrom([library.Get(songs[3].Id)!, library.Get(songs[4].Id)!], 0, "B");
        editor.Apply([songs[4].Id], new TagEdit { EqPreset = "Electronic" });
        t.True("an edit of the next song's preset reaches the player",
            player.Equalizer.For(songs[4].Id)!.SameAs(EqualizerPresets.Find("Electronic", null)!.ToSettings()));
        editing.UndoCommand.Execute(null);
        var acoustic = EqualizerPresets.Find("Acoustic", null)!.ToSettings();
        SpinWait.SpinUntil(() => player.Equalizer.For(songs[4].Id)!.SameAs(acoustic), TimeSpan.FromSeconds(5));
        t.True("and so does its undo", player.Equalizer.For(songs[4].Id)!.SameAs(acoustic));
    }

    private static void SongPreset(Check t)
    {
        var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan([
            new Track { Path = @"C:\none\a.mp3", Title = "a" },
            new Track { Path = @"C:\none\b.mp3", Title = "b" },
        ]);
        var ids = library.Snapshot().Select(s => s.Id).ToList();
        var writes = 0;
        var editor = new TagEditor(library, _ => writes++, _ => writes++, (_, _) => { writes++; return []; });
        var result = editor.Apply(ids, new TagEdit { EqPreset = "Classical" });
        t.True("a preset is set on every chosen song", ids.All(id => library.Get(id)!.EqPreset == "Classical"));
        t.Equal("no music file is written for a preset", 0, writes);
        t.Equal("the edit counts as done", ids.Count, result.Succeeded);
        t.Equal("its undo is called Equalizer Preset", "Equalizer Preset", editor.UndoDescription);
        editor.Apply([ids[0]], new TagEdit { EqPreset = "" });
        t.True("an empty name clears it (None)", library.Get(ids[0])!.EqPreset is null);
        editor.Undo();
        t.Equal("undo brings it back", "Classical", library.Get(ids[0])!.EqPreset);
        editor.Undo();
        t.True("undo again: no preset", ids.All(id => library.Get(id)!.EqPreset is null));
        t.Equal("undo writes no files either", 0, writes);
        editor.Apply([ids[0]], new TagEdit { EqPreset = "Jazz" });
        library.Update([ids[0]], x => x.Rating = 80);
        editor.Undo();
        t.True("undoing a preset keeps a rating set since", library.Get(ids[0])!.EqPreset is null && library.Get(ids[0])!.Rating == 80);
        t.True("a preset alone is not empty", !new TagEdit { EqPreset = "Rock" }.IsEmpty);
        t.True("a preset alone changes no tags", !new TagEdit { EqPreset = "Rock" }.ChangesTags);
        t.True("a preset alone writes no files", !new TagEdit { EqPreset = "Rock" }.WritesFiles);

        // A tag edit made before a preset change doesn't bring an old preset back when it is undone later.
        editor.Apply([ids[1]], new TagEdit { Title = "b2" });
        t.Equal("a tag edit still writes its file", 1, writes);
        library.Update([ids[1]], x => x.EqPreset = "Rock");
        editor.Undo();
        t.True("undoing a tag edit leaves the preset alone", library.Get(ids[1])!.Title == "b" && library.Get(ids[1])!.EqPreset == "Rock");

        // A title and a preset saved together.
        writes = 0;
        editor.Apply([ids[1]], new TagEdit { Title = "b3", EqPreset = "Jazz" });
        t.True("tags and a preset together: one write, both set",
            writes == 1 && library.Get(ids[1])!.Title == "b3" && library.Get(ids[1])!.EqPreset == "Jazz");
        editor.Undo();
        t.True("and one undo puts both back", writes == 2 && library.Get(ids[1])!.Title == "b" && library.Get(ids[1])!.EqPreset == "Rock");

        editor.Apply([ids[1]], new TagEdit { EqPreset = "Classical" });
        var copy = library.Get(ids[1])!.Clone();
        t.Equal("Clone keeps the preset", "Classical", copy.EqPreset);
    }

    /// <summary>A stereo float sine (both channels the same) at 44.1 kHz.</summary>
    private sealed class Sine(double frequency, float amplitude) : ISampleProvider
    {
        private long _frame;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            for (var i = 0; i < count / 2; i++, _frame++)
            {
                var v = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * _frame / 44100));
                buffer[offset + 2 * i] = v;
                buffer[offset + 2 * i + 1] = v;
            }
            return count;
        }
    }

    /// <summary>A stereo float signal at 44.1 kHz made by <paramref name="sample"/> (frame number → value).</summary>
    private sealed class Signal(Func<long, float> sample) : ISampleProvider
    {
        /// <summary>How many frames have been read so far.</summary>
        public long FramesRead { get; private set; }
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            for (var i = 0; i < count / 2; i++, FramesRead++)
            {
                var v = sample(FramesRead);
                buffer[offset + 2 * i] = v;
                buffer[offset + 2 * i + 1] = v;
            }
            return count;
        }
    }

    private static float SineAt(long frame, float amplitude = 0.25f) => (float)(amplitude * Math.Sin(2 * Math.PI * 1000 * frame / 44100));

    /// <summary>Reads <paramref name="ms"/> of sound in 10 ms buffers (as the output does) and returns the left channel.</summary>
    private static float[] Pull(ISampleProvider p, int ms)
    {
        var frames = 44100 * ms / 1000;
        var left = new float[frames];
        var buffer = new float[882];
        for (var done = 0; done < frames;)
        {
            p.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < 441 && done < frames; i++) left[done++] = buffer[2 * i];
        }
        return left;
    }

    private static double Peak(float[] s, int from, int to) { double m = 0; for (var i = from; i < to; i++) m = Math.Max(m, Math.Abs(s[i])); return m; }

    private static void Stage(Check t)
    {
        var boost1k = new EqualizerSettings(0, [0, 0, 0, 0, 0, 6, 0, 0, 0, 0]);

        // Off and all-zero settings leave every sample exactly as it was.
        var reference = Pull(new Sine(1000, 0.95f), 200);
        var off = new EqualizerSampleProvider(new Sine(1000, 0.95f), () => 1) { Plan = EqualizerPlan.Off };
        t.True("Off: samples untouched", Pull(off, 200).SequenceEqual(reference));
        var zero = new EqualizerSampleProvider(new Sine(1000, 0.95f), () => 1) { Plan = new EqualizerPlan(EqualizerSettings.Flat) };
        t.True("On with all zeros: samples untouched (no limiter either)", Pull(zero, 200).SequenceEqual(reference));

        // +6 dB at 1 kHz doubles a 1 kHz sine (from the first buffer: nothing has played yet, so no glide).
        var on = new EqualizerSampleProvider(new Sine(1000, 0.25f), () => 1) { Plan = new EqualizerPlan(boost1k) };
        var boosted = Pull(on, 300);
        t.True("+6 dB at 1 kHz: a 1 kHz sine comes out about twice as loud", Math.Abs(Peak(boosted, 8820, 13230) / 0.25 - 2.0) < 0.07,
            $"{Peak(boosted, 8820, 13230) / 0.25:0.000}×");

        // A change while playing glides over 50 ms (35 blocks of 64 frames = 2240 frames): the level rises in dB in a
        // straight line, so after 10 ms (~7 blocks) it is about +1.2 dB (0.25 → ~0.29), after 40 ms about +4.7 dB
        // (~0.43), and from ~51 ms on it is the full +6 dB (0.5).
        var glide = new EqualizerSampleProvider(new Sine(1000, 0.25f), () => 1) { Plan = new EqualizerPlan(EqualizerSettings.Flat) };
        Pull(glide, 100);
        glide.Plan = new EqualizerPlan(boost1k);
        var after = Pull(glide, 200);
        var early = Peak(after, 0, 441);
        t.True("a change glides: after 10 ms it is part-way (about +1.2 dB)", early is > 0.27 and < 0.33, $"{early:0.000}");
        var at40 = Peak(after, 1764, 1808);
        t.True("a change glides: after 40 ms it isn't there yet", at40 is > 0.38 and < 0.47, $"{at40:0.000}");
        var at50 = Peak(after, 2290, 2646);
        t.True("a change glides: from about 52 ms it is there (50 ms glide)", Math.Abs(at50 - 0.5) < 0.02, $"{at50:0.000}");

        // The limiter keeps a boosted full-scale sine under 1 and leaves quiet sound alone.
        var loud = new EqualizerSampleProvider(new Sine(1000, 1f), () => 1) { Plan = new EqualizerPlan(new EqualizerSettings(0, [0, 0, 0, 0, 0, 12, 0, 0, 0, 0])) };
        t.True("limiter: a +12 dB boost of a full-scale sine stays under 1.0", Peak(Pull(loud, 300), 0, 13230) < 1.0);
        t.Equal("limiter: −6 dBFS passes unchanged", 0.5f, SoftLimiter.Apply(0.5f));
        t.Equal("limiter: −1 dBFS passes unchanged", -0.89f, SoftLimiter.Apply(-0.89f));
        t.True("limiter: over full scale is rounded off under 1", SoftLimiter.Apply(3f) < 1f && SoftLimiter.Apply(3f) > 0.95f && SoftLimiter.Apply(-3f) > -1f);
        t.True("limiter: it only grows (no folding back)", SoftLimiter.Apply(1.2f) > SoftLimiter.Apply(1.1f));

        // Songs with their own setting: the stage follows the current song id. A reference sine is pulled in step with
        // the stage, so "untouched" can be checked sample for sample.
        long current = 1;
        var plan = new EqualizerPlan(EqualizerSettings.Flat, new Dictionary<long, EqualizerSettings> { [2] = boost1k });
        var songs = new EqualizerSampleProvider(new Sine(1000, 0.25f), () => current) { Plan = plan };
        var inStep = new Sine(1000, 0.25f);
        var first = Pull(songs, 100);
        t.True("song without its own preset: main setting (flat, untouched)", first.SequenceEqual(Pull(inStep, 100)));
        // The song change glides over 20 ms (14 blocks = 896 frames): in the first 5 ms it has barely begun, from
        // 25 ms (1100 frames, after the glide and the filter settling) it is the full +6 dB.
        current = 2;
        var second = Pull(songs, 100);
        Pull(inStep, 100);
        var start = Peak(second, 0, 220);
        t.True("next song with its own preset: the switch glides (first 5 ms still near the old level)", start < 0.35, $"{start:0.000}");
        var settled = Peak(second, 1100, 1550);
        t.True("next song with its own preset: there after the 20 ms glide", Math.Abs(settled - 0.5) < 0.02, $"{settled:0.000}");
        current = 3;
        Pull(songs, 50);
        Pull(inStep, 50);
        t.True("back to a song without one: exactly untouched again after the glide", Pull(songs, 50).SequenceEqual(Pull(inStep, 50)));

        // The per-song switch lands within one block of where the new song starts, even mid-buffer: the join is at
        // frame 300, inside the block of frames 256–319 (the stage asks after reading each block, then processes it), so
        // frames 0–255 are untouched and the glide begins with that block, at most 63 frames (1.4 ms) before the join.
        // Before, the whole 10 ms buffer was asked about at once and the switch came up to a buffer early.
        var joinSource = new Signal(f => SineAt(f));
        var join = new EqualizerSampleProvider(joinSource, () => joinSource.FramesRead > 300 ? 2 : 1) { Plan = plan };
        var joined = Pull(join, 50);
        var reference2 = Pull(new Sine(1000, 0.25f), 50);
        t.True("a song's own setting doesn't start before the join's block", joined.Take(256).SequenceEqual(reference2.Take(256)),
            $"first difference at frame {Enumerable.Range(0, 256).FirstOrDefault(i => joined[i] != reference2[i], -1)}");
        t.True("a song's own setting starts with the join's block", !joined.Skip(256).Take(64).SequenceEqual(reference2.Skip(256).Take(64)));
        t.True("a song's own setting is there 20 ms after the join", Math.Abs(Peak(joined, 1400, 1850) - 0.5) < 0.02, $"{Peak(joined, 1400, 1850):0.000}");

        Hygiene(t, boost1k);
    }

    /// <summary>Bad input samples and long silences don't break the filters.</summary>
    private static void Hygiene(Check t, EqualizerSettings boost1k)
    {
        // One not-a-number sample, then a sine: the output is finite from then on (the bad sample counts as 0).
        var poisoned = new Signal(f => f == 1000 ? float.NaN : SineAt(f));
        var stage = new EqualizerSampleProvider(poisoned, () => 1) { Plan = new EqualizerPlan(boost1k) };
        var outp = Pull(stage, 200);
        t.True("a not-a-number input sample: every output sample is finite", outp.All(float.IsFinite));
        t.True("a not-a-number input sample: the sound carries on boosted", Math.Abs(Peak(outp, 4410, 8820) - 0.5) < 0.02,
            $"{Peak(outp, 4410, 8820):0.000}");
        var inf = new Signal(f => f == 1000 ? float.PositiveInfinity : SineAt(f));
        t.True("an infinite input sample: every output sample is finite",
            Pull(new EqualizerSampleProvider(inf, () => 1) { Plan = new EqualizerPlan(boost1k) }, 200).All(float.IsFinite));

        // A boosted tone, then silence: the filters' tail dies away to exactly 0 (tiny values are flushed, never
        // denormal numbers ringing on for ever).
        var toneThenSilence = new Signal(f => f < 44100 / 2 ? SineAt(f) : 0f);
        var bass = new EqualizerSettings(0, [12, 12, 0, 0, 0, 6, 0, 0, 0, 0]);
        // (It reaches 0 after about 1.4 s of silence. Without the flush the 32 Hz filter's tail would still be about
        // 1e-35 after 2 s, which is a non-zero float, so this check fails without it.)
        var tail = Pull(new EqualizerSampleProvider(toneThenSilence, () => 1) { Plan = new EqualizerPlan(bass) }, 3000);
        t.True("silence after a boosted tone: exactly 0 after 2 s of silence", tail.Skip(44100 * 5 / 2).All(v => v == 0f),
            $"last non-zero at frame {Array.FindLastIndex(tail, v => v != 0f)}");
    }

    private static void Maths(Check t)
    {
        foreach (var rate in new[] { 44100, 48000, 96000 })
        {
            for (var b = 0; b < EqualizerSettings.BandCount; b++)
            {
                var f = EqualizerSettings.Frequencies[b];
                foreach (var gain in new[] { 12.0, -12.0 })
                {
                    var q = Biquad.Peak(f, gain, EqualizerSettings.Q, rate);
                    t.True($"{f} Hz at {gain:+0;-0} dB, {rate} Hz: centre gain", Math.Abs(q.MagnitudeDb(f, rate) - gain) < 0.2,
                        $"{q.MagnitudeDb(f, rate):0.00} dB");
                    var far = f * 8 < rate * 0.45 ? f * 8 : f / 8;
                    t.True($"{f} Hz at {gain:+0;-0} dB, {rate} Hz: 3 octaves away ≈ 0 dB", Math.Abs(q.MagnitudeDb(far, rate)) < 0.5,
                        $"{q.MagnitudeDb(far, rate):0.00} dB at {far} Hz");
                }
            }
        }
        var flat = Biquad.Peak(1000, 0, EqualizerSettings.Q, 44100);
        t.True("0 dB is the identity filter", flat.B0 == 1 && flat.B1 == flat.A1 && flat.B2 == flat.A2);
        var near = Biquad.Peak(16000, 12, EqualizerSettings.Q, 34000);   // 16 kHz is 0.47 × 34 kHz
        t.True("a band just under half the sample rate is moved down, not broken",
            Math.Abs(near.MagnitudeDb(34000 * 0.45, 34000) - 12) < 0.2, $"{near.MagnitudeDb(34000 * 0.45, 34000):0.00} dB");
        t.True("a band at half the sample rate is no filter", Biquad.Peak(16000, 12, EqualizerSettings.Q, 32000) == Biquad.Identity);

        // At 22.05 kHz output the 16 kHz band can't exist; it must not be moved onto the 8 kHz band and add to it.
        t.True("16 kHz band at 22.05 kHz output is no filter", Biquad.Peak(16000, 12, EqualizerSettings.Q, 22050) == Biquad.Identity);
        var allUp = EqualizerSettings.Frequencies.Sum(f => Biquad.Peak(f, 12, EqualizerSettings.Q, 22050).MagnitudeDb(10000, 22050));
        t.True("all bands +12 at 22.05 kHz: 10 kHz isn't boosted by two bands at once", allUp < 18, $"{allUp:0.00} dB");
    }

    private static void Presets(Check t)
    {
        var all = EqualizerPresets.BuiltIn;
        t.Equal("18 built-in presets", 18, all.Count);
        t.Equal("Flat is first", "Flat", all[0].Name);
        t.True("names are unique", all.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == all.Count);
        t.True("every preset has 10 bands within ±12 dB in 0.5 dB steps", all.All(p => p.Bands.Length == 10
            && p.Bands.All(b => Math.Abs(b) <= 12 && b * 2 == Math.Round(b * 2))));
        t.True("Flat is all zeros", all[0].ToSettings().IsFlat);
        var rock = EqualizerPresets.Find("rock", null)!;
        t.True("find is case-insensitive", rock.Name == "Rock");
        t.Equal("preamp rule: half the biggest boost, down, in 0.5 dB steps", -2.5, rock.Preamp);
        t.Equal("preamp rule: no boost = 0", 0.0, EqualizerPresets.Find("Bass Reducer", null)!.Preamp);
        t.Equal("a setting equal to a preset gets its name", "Rock", EqualizerPresets.NameFor(rock.ToSettings(), null));
        var changed = new EqualizerSettings(rock.Preamp, rock.Bands.Select((b, i) => i == 0 ? b + 0.5 : b).ToArray());
        t.True("a changed setting has no name (Custom)", EqualizerPresets.NameFor(changed, null) is null);
        var mine = new EqualizerPreset { Name = "Live Hall", Preamp = -1, Bands = [1, 1, 1, 1, 1, 1, 1, 1, 1, 2] };
        t.Equal("own presets are found by name", "Live Hall", EqualizerPresets.Find("live hall", [mine])!.Name);
        t.Equal("own presets are named too", "Live Hall", EqualizerPresets.NameFor(mine.ToSettings(), [mine]));
        t.True("built-in names are reserved", EqualizerPresets.IsBuiltIn("Pop") && !EqualizerPresets.IsBuiltIn("Live Hall"));

        var odd = new EqualizerSettings(40, [99, -99, double.NaN, 1.26, 0, 0, 0, 0, 0, 0]);
        t.True("settings are clamped and rounded to 0.5 dB", odd.Preamp == 12 && odd.Bands[0] == 12 && odd.Bands[1] == -12
            && odd.Bands[2] == 0 && odd.Bands[3] == 1.5);
        t.True("a wrong band count gives Flat", new EqualizerSettings(0, [1, 2, 3]).IsFlat);
        t.True("SameAs compares values", new EqualizerSettings(1, rock.Bands).SameAs(new EqualizerSettings(1, rock.Bands.ToArray())));

        var plan = new EqualizerPlan(EqualizerSettings.Flat, new Dictionary<long, EqualizerSettings> { [7] = rock.ToSettings() });
        t.True("plan: a song with its own setting gets it", plan.For(7)!.SameAs(rock.ToSettings()));
        t.True("plan: other songs get the main setting", plan.For(8)!.IsFlat);
        t.True("plan: Off gives nothing for any song", EqualizerPlan.Off.For(7) is null);
    }
}
