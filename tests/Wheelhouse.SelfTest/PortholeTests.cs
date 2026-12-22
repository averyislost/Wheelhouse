using System.Text.RegularExpressions;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using static Wheelhouse.SelfTest.LibraryViewsTests;

namespace Wheelhouse.SelfTest;

/// <summary>The porthole visualizer: how the bars move, sizes, colours, the choice in Now Playing, and opening and closing the big one.</summary>
public static class PortholeTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("porthole visualizer:");
        Motion(t);
        Sizes(t);
        Colours(t);
        Setting(t);
        OneThread.Run(() => OpenAndClose(t));
    }

    private static void Motion(Check t)
    {
        var m = new BarMotion(2);
        t.True("bars: silence at rest changes nothing", !m.Step([0, 0], 0.025));
        t.True("bars: up fast, 60% of the way in a fortieth of a second", m.Step([1, 0.5f], 0.025) && Math.Abs(m.Levels[0] - 0.6) < 0.001 && Math.Abs(m.Levels[1] - 0.3) < 0.001);
        m.Step([0, 0], 0.025);
        t.True("bars: down slowly", Math.Abs(m.Levels[0] - 0.56) < 0.001);
        for (var i = 0; i < 40; i++) m.Step([0, 0], 0.025);
        t.True("bars: they come to rest, and then nothing is drawn", m.Levels.All(l => l == 0) && !m.Step([0, 0], 0.025));

        float After(int frames, double fps, float from, float to)
        {
            var one = new BarMotion(1);
            one.Levels[0] = from;
            for (var i = 0; i < frames; i++) one.Step([to], 1 / fps);
            return one.Levels[0];
        }
        t.True("bars: the same at 30 and at 240 frames a second", Math.Abs(After(3, 30, 0, 1) - After(24, 240, 0, 1)) < 0.01 && Math.Abs(After(6, 30, 1, 0) - After(48, 240, 1, 0)) < 0.01);
        t.True("bars: slow frames don't jump", After(1, 0.1, 1, 0) > 0.8f);
        t.Equal("bars: at 240 frames a second they still get to rest", 0f, After(300, 240, 1, 0));
        var odd = new BarMotion(3);
        odd.Step([float.NaN, 7], 0.1);
        t.True("bars: odd or missing levels do no harm", odd.Levels[0] == 0 && odd.Levels[1] is > 0.9f and <= 1 && odd.Levels[2] == 0);
        var still = BarMotion.Still(PortholeLayout.BigBars);
        t.True("bars: the still ones have a shape", still.Length == PortholeLayout.BigBars && still.All(l => l is > 0 and < 1) && still.Max() > still.Min() * 3 && BarMotion.Still(1).Length == 1);
    }

    private static void Sizes(Check t)
    {
        foreach (var (w, h, bars, big) in new[] { (54.0, 54.0, PortholeLayout.SmallBars, false), (700, 500, PortholeLayout.BigBars, true), (260, 900, PortholeLayout.BigBars, true), (3000, 2000, PortholeLayout.BigBars, true) })
        {
            var fit = PortholeLayout.Fit(w, h, bars, big)!;
            var what = $"{w} x {h}";
            t.True($"size {what}: round, in the middle and inside", fit.CenterX == w / 2 && fit.CenterY == h / 2 && fit.Radius * 2 <= Math.Min(w, h) && fit.Radius * 2 <= PortholeLayout.MaxSize);
            bool Inside(double x, double y) => Math.Sqrt(Math.Pow(x - fit.CenterX, 2) + Math.Pow(y - fit.CenterY, 2)) < fit.GlassRadius;
            t.True($"size {what}: every bar stays behind the glass", fit.Bars.Count == bars && fit.Bars.All(b => new[] { b.X, b.X + b.Width }.All(x => Inside(x, b.Middle - PortholeLayout.HalfOf(b, 1)) && Inside(x, b.Middle + PortholeLayout.HalfOf(b, 1)))));
            t.True($"size {what}: bars side by side, from the left", fit.Bars.Zip(fit.Bars.Skip(1)).All(p => p.Second.X > p.First.X + p.First.Width));
            t.True($"size {what}: eight rivets, all on the metal", fit.Rivets.Count == 8 && fit.Rivets.All(p =>
            {
                var far = Math.Sqrt(Math.Pow(p.X - fit.CenterX, 2) + Math.Pow(p.Y - fit.CenterY, 2));
                return far + fit.RivetRadius < fit.Radius && far - fit.RivetRadius > fit.InnerRadius;
            }));
            t.True($"size {what}: the bars grow both ways from the middle, and are dots there at rest", fit.Bars.All(b => b.Middle == fit.CenterY && Math.Abs(PortholeLayout.HalfOf(b, 0) * 2 - b.Width) < 1e-6));
        }
        t.True("size: nothing to draw in no room", PortholeLayout.Fit(0, 40, 7, false) is null && PortholeLayout.Fit(double.NaN, 40, 7, false) is null);
    }

    private static void Colours(Check t)
    {
        foreach (var accent in AccentPalette.Names)
        {
            var c = PortholeColors.For(accent);
            var least = new[] { c.BarTop, c.BarBottom }.Min(b => new[] { c.GlassTop, c.GlassBottom }.Min(g => AccentPalette.Contrast(b, g)));
            t.True($"colours: {accent} bars stand out from the glass", least >= 3, least.ToString("0.00"));
        }
        t.Equal("colours: every accent has its own", AccentPalette.Names.Count, AccentPalette.Names.Select(PortholeColors.For).Distinct().Count());
        if (AccentTests.FindThemes() is not { } themes) { t.True("theme files found", false); return; }
        var blue = PortholeColors.For(null);
        foreach (var theme in new[] { "Light", "Dark" })
        {
            var text = File.ReadAllText(Path.Combine(themes, theme + ".xaml"));
            string In(string key) => string.Join(" ", Regex.Matches(Regex.Match(text, $"x:Key=\"{key}\".*?</LinearGradientBrush>", RegexOptions.Singleline).Value, "Color=\"(#[0-9A-F]+)\"").Select(m => m.Groups[1].Value));
            t.Equal($"colours: {theme}.xaml has Blue's", $"{blue.GlassTop} {blue.GlassBottom} {blue.BarTop} {blue.BarBottom}", $"{In("PortholeGlass")} {In("PortholeBars")}");
        }
    }

    private static MainViewModel View(string folder)
    {
        var library = new MusicLibrary(null);
        var store = new SettingsStore(folder);
        return new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), new FakeUi(), store.Load(), store);
    }

    private static void Setting(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-porthole-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            NowPlayingSpot From(string json)
            {
                File.WriteAllText(Path.Combine(folder, "settings.json"), json);
                using var vm = View(folder);
                return vm.Spot;
            }
            t.Equal("setting: new = bars", NowPlayingSpot.Bars, From("{}"));
            t.Equal("setting: an old \"audio format\" carries over", NowPlayingSpot.Format, From("{\"ShowVisualizer\": false}"));
            t.Equal("setting: an old \"visualizer\" carries over", NowPlayingSpot.Bars, From("{\"ShowVisualizer\": true}"));
            t.Equal("setting: the new one wins", NowPlayingSpot.Porthole, From("{\"ShowVisualizer\": false, \"NowPlayingShows\": \"Porthole\"}"));
            t.True("setting: an unknown one does no harm", From("{\"NowPlayingShows\": \"Radar\"}") == NowPlayingSpot.Bars && From("{\"NowPlayingShows\": \"9\"}") == NowPlayingSpot.Bars);

            File.Delete(Path.Combine(folder, "settings.json"));
            using (var vm = View(folder))
            {
                vm.ClickSpotCommand.Execute(null);
                t.True("click: bars → porthole", vm.SpotIsPorthole && !vm.SpotIsBars && !vm.IsPortholeOpen);
                vm.ClickSpotCommand.Execute(null);
                t.True("click: porthole → format; the big one stays closed", vm.SpotIsFormat && !vm.SpotIsPorthole && !vm.IsPortholeOpen);
                vm.ClickSpotCommand.Execute(null);
                t.True("click: format → bars", vm.SpotIsBars);
                vm.SetSpotCommand.Execute("Porthole");
                vm.IsPortholeOpen = true;
                vm.SetSpotCommand.Execute("nonsense");
                t.True("menu: exactly one is ticked", vm.SpotIsPorthole && !vm.SpotIsBars && !vm.SpotIsFormat);
            }
            using (var again = View(folder)) t.True("setting: remembered; the big porthole isn't", again.SpotIsPorthole && !again.IsPortholeOpen);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static async Task OpenAndClose(Check t)
    {
        using var rig = new Rig([Song(0, "Amy", "First", 1, "One"), Song(0, "Amy", "First", 2, "Two")], TagEditor.LibraryOnly);
        var vm = rig.Vm;
        await rig.Show(SourceKind.Albums);
        await rig.Show(SourceKind.Music);
        for (var i = 0; i < 100 && vm.Tracks.Count == 0; i++) await Task.Delay(20);
        vm.SelectedRows = new List<object> { vm.Tracks[0] };
        void Open() => vm.IsPortholeOpen = true;

        t.True("open: closed at first", !vm.IsPortholeOpen && vm.PortholeTitle == "Nothing playing" && vm.PortholeArtist == "");
        vm.TogglePortholeCommand.Execute(null);
        t.True("open: from the menu; the songs behind it are left alone", vm.IsPortholeOpen && !vm.ShowsSongs && !vm.GetInfoCommand.CanExecute(null));
        vm.TogglePortholeCommand.Execute(null);
        t.True("close: the menu item again, and the selection is still there", !vm.IsPortholeOpen && vm.ShowsSongs && vm.GetInfoCommand.CanExecute(null));

        Open();
        vm.PlayFrom(vm.Tracks.Select(r => r.Track).ToList(), 1, "Music");
        t.True("open: playing keeps it, with the song under it", vm.IsPortholeOpen && vm.PortholeTitle == "Two" && vm.PortholeArtist == "Amy");
        vm.ShowUpNext = !vm.ShowUpNext;
        t.True("open: Up Next keeps it", vm.IsPortholeOpen);

        vm.SelectedSource = rig.Source(SourceKind.Artists);
        t.True("close: another page", !vm.IsPortholeOpen);
        Open();
        vm.ShowBrowserCommand.Execute(null);
        t.True("close: Column Browser", !vm.IsPortholeOpen);
        Open();
        vm.ShowBrowserCommand.Execute(null);
        t.True("close: Column Browser when that is behind it already", !vm.IsPortholeOpen);
        Open();
        vm.FocusNowPlayingCommand.Execute(null);
        t.True("close: Show Current Song", !vm.IsPortholeOpen);
        Open();
        vm.SearchText = "tw";
        t.True("close: searching", !vm.IsPortholeOpen);
        Open();
        vm.SearchText = "";
        t.True("open: emptying the search box keeps it", vm.IsPortholeOpen);
        await vm.WhenRefreshed;
    }
}
