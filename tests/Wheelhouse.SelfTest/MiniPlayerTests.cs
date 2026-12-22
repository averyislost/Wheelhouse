using Wheelhouse.Presentation.Services;

namespace Wheelhouse.SelfTest;

/// <summary>The mini player: where it opens, its keys, the switch, the pin and what is remembered. No window.</summary>
public static class MiniPlayerTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("Mini player:");
        Placement(t);
        Keys(t);
        InViewModel(t);
    }

    private static void Placement(Check t)
    {
        var main = new ScreenArea(0, 0, 1920, 1040);
        var second = new ScreenArea(1920, 0, 1280, 984);
        ScreenArea[] both = [main, second];
        var topRight = (1920 - MiniPlayerLayout.Width - MiniPlayerLayout.Margin, 0 + MiniPlayerLayout.Margin);

        t.Equal("saved spot on a screen: used", (100.0, 200.0), MiniPlayerLayout.Place(100, 200, both, main));
        t.Equal("saved spot on the second screen: used", (2000.0, 50.0), MiniPlayerLayout.Place(2000, 50, both, main));
        t.Equal("saved spot on an unplugged screen: top-right of the main screen", topRight, MiniPlayerLayout.Place(2000, 50, [main], main));
        t.Equal("nothing saved: top-right of the main screen", topRight, MiniPlayerLayout.Place(null, null, both, main));
        t.Equal("only one of the two saved: top-right of the main screen", topRight, MiniPlayerLayout.Place(100, null, both, main));
        t.Equal("half off the edge but its middle on screen: moved fully onto that screen",
            (1920 - MiniPlayerLayout.Width, 10.0), MiniPlayerLayout.Place(1500, 10, [main], main));
        t.Equal("above the top of the screen: moved down onto it", (100.0, 0.0), MiniPlayerLayout.Place(100, -30, [main], main));
        t.Equal("a nonsense spot is not used: top-right of the main screen", topRight, MiniPlayerLayout.Place(double.NaN, 5, both, main));
        t.Equal("an infinite spot is not used: top-right of the main screen", topRight, MiniPlayerLayout.Place(5, double.PositiveInfinity, both, main));
        var offsetMain = new ScreenArea(-1280, 40, 1280, 984);
        t.Equal("main screen not at 0,0: its own top-right", (-MiniPlayerLayout.Width - MiniPlayerLayout.Margin, 40 + MiniPlayerLayout.Margin),
            MiniPlayerLayout.Place(null, null, [offsetMain], offsetMain));
        t.Equal("the size the window is made at", (560.0, 78.0), (MiniPlayerLayout.Width, MiniPlayerLayout.Height));
    }

    private static void Keys(Check t)
    {
        const MiniPlayerModifiers none = MiniPlayerModifiers.None, ctrl = MiniPlayerModifiers.Control, shift = MiniPlayerModifiers.Shift;
        t.Equal("Esc: back to the full window", MiniPlayerAction.FullWindow, MiniPlayerKeys.ActionFor(MiniPlayerKey.Escape, none, false, hasSong: false));
        t.Equal("Ctrl+Shift+M: back to the full window", MiniPlayerAction.FullWindow, MiniPlayerKeys.ActionFor(MiniPlayerKey.M, ctrl | shift, false, hasSong: true));
        t.Equal("F11: the porthole in full screen", MiniPlayerAction.PortholeFullScreen, MiniPlayerKeys.ActionFor(MiniPlayerKey.F11, none, false, hasSong: false));
        t.Equal("F11 held down: once", MiniPlayerAction.Swallow, MiniPlayerKeys.ActionFor(MiniPlayerKey.F11, none, true, hasSong: false));
        t.Equal("M alone: nothing", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.M, none, false, hasSong: true));
        t.Equal("Ctrl+M: nothing", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.M, ctrl, false, hasSong: true));
        t.Equal("Ctrl+Alt+Shift+M (AltGr): nothing",
            MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.M, ctrl | shift | MiniPlayerModifiers.Alt, false, hasSong: true));
        t.Equal("Space: play or pause", MiniPlayerAction.PlayPause, MiniPlayerKeys.ActionFor(MiniPlayerKey.Space, none, false, hasSong: true));
        t.Equal("Space with nothing loaded: still asks (Play starts the list, as in the main window)",
            MiniPlayerAction.PlayPause, MiniPlayerKeys.ActionFor(MiniPlayerKey.Space, none, false, hasSong: false));
        t.Equal("Shift+Space: nothing", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Space, shift, false, hasSong: true));
        t.Equal("Left: 10 s back", MiniPlayerAction.Back, MiniPlayerKeys.ActionFor(MiniPlayerKey.Left, none, false, hasSong: true));
        t.Equal("Right: 10 s on", MiniPlayerAction.Forward, MiniPlayerKeys.ActionFor(MiniPlayerKey.Right, none, false, hasSong: true));
        t.Equal("Right held down: one jump per press", MiniPlayerAction.Swallow, MiniPlayerKeys.ActionFor(MiniPlayerKey.Right, none, true, hasSong: true));
        t.Equal("Left with nothing loaded: nothing", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Left, none, false, hasSong: false));
        t.Equal("Ctrl+Left: nothing here", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Left, ctrl, false, hasSong: true));
        t.Equal("Win+Left (snapping the window): left to Windows",
            MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Left, MiniPlayerModifiers.Windows, false, hasSong: true));
        t.Equal("Win+Right: left to Windows", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Right, MiniPlayerModifiers.Windows, false, hasSong: true));
        t.Equal("Win+Space: left to Windows", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Space, MiniPlayerModifiers.Windows, false, hasSong: true));
        t.Equal("Left on a focused slider (volume): left to the slider",
            MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Left, none, false, hasSong: true, onSlider: true));
        t.Equal("Right on a focused slider, held: left to the slider",
            MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Right, none, true, hasSong: true, onSlider: true));
        t.Equal("Space on a focused slider: still play or pause",
            MiniPlayerAction.PlayPause, MiniPlayerKeys.ActionFor(MiniPlayerKey.Space, none, false, hasSong: true, onSlider: true));
        t.Equal("another key: nothing", MiniPlayerAction.None, MiniPlayerKeys.ActionFor(MiniPlayerKey.Other, none, false, hasSong: true));
        t.Equal("the jump is the main window's 10 s", 10.0, MiniPlayerKeys.JumpSeconds);
    }

    private static void InViewModel(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-mini-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var library = PlaybackPolishTests.MakeLibrary(folder);
            using (var s = PlaybackPolishTests.Make(folder, library, "mini-settings"))
            {
                var changed = new List<string?>();
                s.Vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
                t.True("starts in the full window", !s.Vm.IsMiniPlayer);
                t.True("pinned on top by default", s.Vm.MiniPlayerOnTop);
                t.Equal("nothing playing: the name line says Wheelhouse", "Wheelhouse", s.Vm.NowTitle);
                s.Vm.ShowFullWindowCommand.Execute(null);
                t.True("Back to full window in the full window: nothing happens", !s.Vm.IsMiniPlayer && !changed.Contains(nameof(s.Vm.IsMiniPlayer)));
                // Each change is read back at once, before anything else saves (Dispose saves anyway): it must save by itself.
                AppSettings Saved() => new SettingsStore(Path.Combine(folder, "mini-settings")).Load();
                s.Vm.ShowMiniPlayerCommand.Execute(null);
                t.True("View ▸ Mini Player switches (and says so)", s.Vm.IsMiniPlayer && changed.Contains(nameof(s.Vm.IsMiniPlayer)));
                t.True("saved at once: open", Saved().MiniPlayerOpen);
                s.Vm.ShowMiniPlayerCommand.Execute(null);
                t.Equal("asked again: told once only", 1, changed.Count(n => n == nameof(s.Vm.IsMiniPlayer)));
                s.Vm.ToggleMiniPlayerCommand.Execute(null);
                t.True("Ctrl+Shift+M goes back", !s.Vm.IsMiniPlayer);
                s.Vm.ToggleMiniPlayerCommand.Execute(null);
                t.True("Ctrl+Shift+M again: the mini player", s.Vm.IsMiniPlayer);
                s.Vm.MiniPlayerOnTop = false;
                t.True("the pin says it changed", changed.Contains(nameof(s.Vm.MiniPlayerOnTop)));
                t.True("saved at once: the pin", !Saved().MiniPlayerOnTop);
                s.Vm.SaveMiniPlayerPosition(300, 400);
                t.True("saved at once: the spot", Saved() is { MiniPlayerLeft: 300, MiniPlayerTop: 400 });
                s.Vm.SaveMiniPlayerPosition(double.NaN, 1);
                t.True("a nonsense spot isn't used", Saved() is { MiniPlayerLeft: 300, MiniPlayerTop: 400 } && s.Vm.Settings.MiniPlayerLeft == 300);
                s.Vm.PlayFrom(s.Songs, 0, "A");
                t.Equal("playing: the song's name", s.Songs[0].Title, s.Vm.NowTitle);
            }
            using (var s = PlaybackPolishTests.Make(folder, library, "mini-settings"))
            {
                t.True("starts in the mini player next time", s.Vm.IsMiniPlayer);
                t.True("the pin stays off", !s.Vm.MiniPlayerOnTop);
                s.Vm.ShowFullWindowCommand.Execute(null);
                t.True("Back to full window", !s.Vm.IsMiniPlayer);
                t.True("back in the full window: saved at once too", !new SettingsStore(Path.Combine(folder, "mini-settings")).Load().MiniPlayerOpen);
            }
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
