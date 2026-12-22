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
        Scene(t);
        Sea(t);
        Drops(t);
        SceneColours(t);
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
        var still = BarMotion.Still(PortholeSceneLayout.Bars);
        t.True("bars: the still ones have a shape", still.Length == PortholeSceneLayout.Bars && still.All(l => l is > 0 and < 1) && still.Max() > still.Min() * 3 && BarMotion.Still(1).Length == 1);
    }

    private static void Sizes(Check t)
    {
        foreach (var (w, h, bars) in new[] { (54.0, 54.0, PortholeLayout.SmallBars), (70, 50, PortholeLayout.SmallBars), (40, 90, 5) })
        {
            var fit = PortholeLayout.Fit(w, h, bars)!;
            var what = $"{w} x {h}";
            t.True($"size {what}: round, in the middle and inside", fit.CenterX == w / 2 && fit.CenterY == h / 2 && fit.Radius * 2 <= Math.Min(w, h));
            bool Inside(double x, double y) => Math.Sqrt(Math.Pow(x - fit.CenterX, 2) + Math.Pow(y - fit.CenterY, 2)) < fit.GlassRadius;
            t.True($"size {what}: every bar stays behind the glass", fit.Bars.Count == bars && fit.Bars.All(b => new[] { b.X, b.X + b.Width }.All(x => Inside(x, b.Middle - PortholeLayout.HalfOf(b, 1)) && Inside(x, b.Middle + PortholeLayout.HalfOf(b, 1)))));
            t.True($"size {what}: bars side by side, from the left", fit.Bars.Zip(fit.Bars.Skip(1)).All(p => p.Second.X > p.First.X + p.First.Width));
            t.True($"size {what}: eight rivets, all on the metal", fit.Rivets.Count == 8 && fit.Rivets.All(p =>
            {
                var far = Math.Sqrt(Math.Pow(p.X - fit.CenterX, 2) + Math.Pow(p.Y - fit.CenterY, 2));
                return far + fit.RivetRadius < fit.Radius && far - fit.RivetRadius > fit.GlassRadius;
            }));
            t.True($"size {what}: the bars grow both ways from the middle, and are dots there at rest", fit.Bars.All(b => b.Middle == fit.CenterY && Math.Abs(PortholeLayout.HalfOf(b, 0) * 2 - b.Width) < 1e-6));
        }
        t.True("size: nothing to draw in no room", PortholeLayout.Fit(0, 40, 7) is null && PortholeLayout.Fit(double.NaN, 40, 7) is null);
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
            string One(string key) => Regex.Match(text, $"x:Key=\"{key}\" Color=\"(#[0-9A-F]+)\"").Groups[1].Value;
            t.Equal($"colours: {theme}.xaml has Blue's sea", string.Join(" ", [blue.SkyTop, blue.SkyMiddle, blue.SkyBottom, .. blue.Waves, blue.Crest, blue.Moon, blue.WaterDark]),
                string.Join(" ", [In("PortholeSky"), .. Enumerable.Range(1, 5).Select(i => One("PortholeWave" + i)), One("PortholeCrest"), One("PortholeMoon"), One("PortholeWaterEdge")]));
        }
    }

    private static void Scene(Check t)
    {
        foreach (var (w, h) in new[] { (1153.0, 656.0), (1920, 1080), (3840, 2160), (2560, 700), (650, 520), (600, 1100), (900, 900) })
        {
            var fit = PortholeSceneLayout.Fit(w, h)!;
            var what = $"{w} x {h}";
            double Far(double x, double y) => Math.Sqrt(Math.Pow(x - fit.CenterX, 2) + Math.Pow(y - fit.CenterY, 2));
            t.True($"scene {what}: larger than the page", fit.RingRadius * 2 > Math.Max(w, h) && fit.GlassRadius * 2 > Math.Min(w, h) * 0.89);
            t.True($"scene {what}: the bolts are on the metal", fit.Bolts.Count == 24 && fit.Bolts.All(b => Far(b.X, b.Y) - fit.BoltRadius > fit.LipRadius && Far(b.X, b.Y) + fit.BoltRadius < fit.RingRadius));
            var top = fit.SongBottom - Math.Max(fit.CoverSize, 56);
            t.True($"scene {what}: the song is on the glass and on the page", fit.SongWidth > 200 && fit.SongX > 0 && fit.SongX + fit.SongWidth < w && fit.SongBottom < h && top > 0
                && new[] { fit.SongX, fit.SongX + fit.SongWidth }.All(x => Far(x, fit.SongBottom) < fit.GlassRadius && Far(x, top) < fit.GlassRadius));
            t.True($"scene {what}: a cover only with room", fit.ShowsCover == w >= 700);
        }
        t.True("scene: nothing to draw in no room", PortholeSceneLayout.Fit(0, 500) is null && PortholeSceneLayout.Fit(double.NaN, 500) is null);
    }

    private static void Sea(Check t)
    {
        const int n = PortholeSceneLayout.Bars;
        float[] Loud(float v) => Enumerable.Repeat(v, n).ToArray();
        NightSea After(double fps, double seconds)
        {
            var sea = new NightSea(n);
            for (var i = 0; i < (int)Math.Round(fps * seconds); i++) sea.Step(Loud(0.8f), true, 1 / fps);
            return sea;
        }
        var (slow, fast) = (After(30, 2), After(240, 2));
        t.True("sea: the same at 30 and at 240 frames a second", Enumerable.Range(0, NightSea.Layers).All(k => new[] { -400.0, 0, 250 }.All(x => Math.Abs(slow.Height(k, x) - fast.Height(k, x)) < 3)));
        var calm = new NightSea(n);
        t.True("sea: music lifts the waves", slow.Height(0, 0) < calm.Height(0, 0) - 20 && slow.Bass > 0.7 && calm.Bass == 0);

        var bass = new NightSea(n);
        var low = new float[n];
        for (var i = 0; i < 6; i++) low[i] = 1;
        for (var i = 0; i < 60; i++) bass.Step(low, true, 1.0 / 60);
        var same = new NightSea(n);
        for (var i = 0; i < 60; i++) same.Step(new float[n], true, 1.0 / 60);
        t.True("sea: the bass lifts the middle, not the sides", same.Height(0, 0) - bass.Height(0, 0) > 20 && Math.Abs(same.Height(0, 500) - bass.Height(0, 500)) < 1);

        var frames = 0;
        while (slow.Step(Loud(0.8f), false, 1.0 / 60) && frames < 2000) frames++;
        var rest = slow.Height(2, 100);
        t.True("sea: paused, it comes to rest within some seconds", frames is > 30 and < 600 && !slow.Step([], false, 1) && slow.Height(2, 100) == rest, frames.ToString());
        t.True("sea: a silent part of a song still rolls", calm.Step(new float[n], true, 0.02));

        var beats = new NightSea(n);
        var heard = 0;
        for (var i = 0; i < 240; i++) { beats.Step(i % 30 < 6 ? Loud(0.9f) : Loud(0.2f), true, 1.0 / 60); if (beats.Beat) heard++; }
        t.Equal("sea: two beats a second for four seconds", 8, heard);
        for (var i = 0; i < 120; i++) beats.Step(Loud(0.9f), true, 1.0 / 60);
        heard = 0;
        for (var i = 0; i < 120; i++) { beats.Step(Loud(0.9f), true, 1.0 / 60); if (beats.Beat) heard++; }
        t.Equal("sea: a steady sound is no beat", 0, heard);

        var odd = new NightSea(n);
        odd.Step([float.NaN, 9, float.PositiveInfinity, -4], true, 5);
        odd.Step([], true, double.MaxValue);
        t.True("sea: odd or missing levels do no harm", Enumerable.Range(0, NightSea.Layers).All(k => double.IsFinite(odd.Height(k, 0))) && odd.Bass is >= 0 and <= 1 && Enumerable.Range(0, NightSea.Stars).All(i => odd.Star(i) is >= 0 and <= 1));
        odd.Still(true);
        t.True("sea: still, with waves for a song", odd.Height(0, 100) < calm.Height(0, 100) && !odd.Beat);
    }

    private static void Drops(Check t)
    {
        var drops = new GlassDrops(1);
        drops.Resize(575, 325);
        t.True("drops: only a few at first, none running", drops.Beads.Count is > 14 and <= GlassDrops.AtFirst && drops.Runners.Count == 0);
        var (runs, last) = (0, 0);
        bool fine = true, ran = false, trail = false, dried = false;
        for (var i = 0; i < 60 * 120; i++)
        {
            drops.Step(1.0 / 60, i % 15 == 0);
            fine &= drops.Beads.Count(b => !b.Trail) <= GlassDrops.MostResting && drops.Beads.Count(b => b.Trail) <= GlassDrops.MostTrail && drops.Runners.Count(r => !r.Gone) <= GlassDrops.MostRunning;
            fine &= drops.Beads.All(b => Math.Sqrt(b.X * b.X + b.Y * b.Y) <= 518 && Math.Abs(b.Y) <= 325) && drops.Runners.All(r => Math.Sqrt(r.X * r.X + r.Y * r.Y) <= 518 && r.Radius <= 13);
            var running = drops.Runners.Count(r => !r.Gone);
            if (running > last) runs++;
            last = running;
            ran |= drops.Runners.Any(r => !r.Gone && r.Trail.Count > 10);
            trail |= drops.Beads.Any(b => b.Trail);
            dried |= drops.Runners.Any(r => r.Gone);
        }
        t.True("drops: for two minutes, all on the glass and within the limits", fine);
        t.True("drops: one runs now and then, not all the time", runs is >= 8 and <= 40, runs.ToString());
        t.True("drops: some ran, left a trail, and were gone at the edge", ran && trail && dried);

        var quiet = new GlassDrops(2);
        quiet.Resize(575, 325);
        for (var i = 0; i < 600; i++) quiet.Step(1.0 / 60, false);
        t.True("drops: none comes loose without a beat", quiet.Runners.Count == 0);
        var before = quiet.Beads.Select(b => (b.X, b.Y)).ToList();
        quiet.Resize(575, 325);
        t.True("drops: the same size keeps them", quiet.Beads.Select(b => (b.X, b.Y)).SequenceEqual(before));
        quiet.Resize(300, 518);
        t.True("drops: another size gets its own", quiet.Beads.Count > 14 && quiet.Beads.All(b => Math.Abs(b.X) <= 300));
    }

    private static void SceneColours(Check t)
    {
        foreach (var accent in AccentPalette.Names)
        {
            var c = PortholeColors.For(accent);
            t.True($"colours: {accent} waves can be told apart, darker to the front", c.Waves.Zip(c.Waves.Skip(1)).All(p => AccentPalette.Contrast(p.First, p.Second) > 1.1 && AccentPalette.Contrast(p.First, "#000000") > AccentPalette.Contrast(p.Second, "#000000")),
                string.Join(" ", c.Waves.Zip(c.Waves.Skip(1)).Select(p => AccentPalette.Contrast(p.First, p.Second).ToString("0.00"))));
            t.True($"colours: {accent} title and artist read on the front waves", AccentPalette.Contrast("#FFFFFF", c.Wave4) >= 7 && AccentPalette.Contrast(c.Crest, c.Wave4) >= 4.5);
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
                vm.SetSpotCommand.Execute("nonsense");
                t.True("menu: exactly one is ticked", vm.SpotIsPorthole && !vm.SpotIsBars && !vm.SpotIsFormat);

                var raised = new List<string?>();
                vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
                vm.IsPortholeOpen = true;
                t.True("big porthole: Now Playing shows the format meanwhile", vm.SpotIsFormat && !vm.SpotIsPorthole && raised.Contains(nameof(vm.SpotIsFormat)) && raised.Contains(nameof(vm.SpotIsPorthole)));
                vm.IsPortholeOpen = false;
                t.True("big porthole: closed, the old choice is back", vm.SpotIsPorthole && !vm.SpotIsFormat);
                vm.IsPortholeFullScreen = true;
                t.True("big porthole: the format in full screen too", vm.SpotIsFormat);
                vm.IsPortholeFullScreen = false;
                t.True("big porthole: and still in the window after it", vm.SpotIsFormat);
                vm.ClickSpotCommand.Execute(null);
                t.True("big porthole: a click still changes it", vm.SpotIsBars);
                vm.ClosePorthole();
                t.True("big porthole: but only until it closes", vm.SpotIsPorthole);
                vm.IsPortholeOpen = true;   // left open: the saved choice must not be the format
            }
            using (var again = View(folder)) t.True("setting: remembered; the big porthole isn't", again.SpotIsPorthole && !again.IsPortholeOpen && !again.IsPortholeFullScreen);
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

        // Full screen
        var raised = new List<bool>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsPortholeFullScreen)) raised.Add(vm.IsPortholeFullScreen); };
        vm.TogglePortholeFullScreenCommand.Execute(null);
        t.True("full screen: from the porthole", vm.IsPortholeFullScreen && vm.IsPortholeOpen);
        vm.TogglePortholeFullScreenCommand.Execute(null);
        t.True("full screen: leaving it shows the porthole in the window", !vm.IsPortholeFullScreen && vm.IsPortholeOpen && raised.SequenceEqual([true, false]));
        vm.ClosePorthole();
        vm.IsPortholeFullScreen = true;
        t.True("full screen: from any page", vm.IsPortholeFullScreen && vm.IsPortholeOpen && !vm.ShowsSongs);
        vm.ClosePorthole();
        t.True("full screen: closing the porthole ends it too", !vm.IsPortholeFullScreen && !vm.IsPortholeOpen && vm.ShowsSongs);
        vm.SetMiniPlayer(true);
        vm.IsPortholeFullScreen = true;
        t.True("full screen: from the mini player, which closes", vm.IsPortholeFullScreen && !vm.IsMiniPlayer);
        vm.IsPortholeFullScreen = false;
        t.True("full screen: and then the porthole is in the full window", vm.IsPortholeOpen && !vm.IsMiniPlayer);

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
