using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>View ▸ Display Colour: every colour can be read in both themes (and with every accent for Match Accent Colour),
/// Original is what the theme files hold, the setting and the menu. Temp settings folder, fake player.</summary>
public static class DisplayColourTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("display colours:");
        t.Equal("order", "Original, Amber, Ice Blue, Rose, Silver, Black, Match", string.Join(", ", DisplayPalette.Names));
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "Dark" : "Light";
            foreach (var name in DisplayPalette.Names.Where(n => n != DisplayPalette.Match)) Readable(t, $"{name} {theme}", DisplayPalette.Get(name, null, dark));
            foreach (var accent in AccentPalette.Names)
            {
                var c = DisplayPalette.Get(DisplayPalette.Match, accent, dark);
                Readable(t, $"Match {accent} {theme}", c);
                t.Equal($"Match {accent} {theme}: the bars are in the accent", AccentPalette.Get(accent, dark).AccentInk, c.Ink);
            }
        }
        t.True("only Match looks at the accent", DisplayPalette.Get("Amber", "Red", true) == DisplayPalette.Get("Amber", "Blue", true));
        t.Equal("missing = Original", "Original", DisplayPalette.Normalize(null));
        t.Equal("unknown = Original", "Original", DisplayPalette.Normalize("Plaid"));
        t.Equal("any case", "Ice Blue", DisplayPalette.Normalize(" ice blue "));
        ThemeFiles(t);
        Menu(t);
    }

    private static void Readable(Check t, string what, DisplayColors c)
    {
        void AtLeast(string part, string fg, string bg, double needed)
        {
            var ratio = AccentPalette.Contrast(fg, bg);
            t.True($"{what}: {part} ≥ {needed}:1 ({ratio:0.00})", ratio >= needed, $"{fg} on {bg}");
        }
        AtLeast("title", c.Text, c.Background, 4.5);
        AtLeast("second line", c.Subtext, c.Background, 4.5);
        AtLeast("bars", c.Ink, c.Background, 3);
        AtLeast("played part of the seek bar", c.Ink, c.Track, 2.5);
    }

    private static void ThemeFiles(Check t)
    {
        if (AccentTests.FindThemes() is not { } themes) { t.True("theme files found", false); return; }
        foreach (var dark in new[] { false, true })
        {
            var keys = AccentTests.ReadTheme(Path.Combine(themes, dark ? "Dark.xaml" : "Light.xaml"));
            var c = DisplayPalette.Get("Original", null, dark);
            t.Equal($"Original is the {(dark ? "Dark" : "Light")} theme file's display",
                string.Join(" ", new[] { "Background", "Border", "Text", "Subtext", "Ink", "Track" }.Select(k => keys.GetValueOrDefault("Lcd" + k))),
                string.Join(" ", c.Background, c.Border, c.Text, c.Subtext, c.Ink, c.Track));
        }
    }

    private static void Menu(Check t)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-display-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var library = new MusicLibrary(null);
            var store = new SettingsStore(folder);
            MainViewModel New(AppSettings s) => new(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), new FakeUi(), s, store);
            var vm = New(store.Load());
            var applied = new List<string>();
            vm.DisplayColourChanged += (_, c) => applied.Add(c);
            string Ticked(MainViewModel v) => string.Join(",", v.DisplayItems.Where(i => i.IsChecked).Select(i => i.Name));
            DisplayMenuItem Item(string name) => vm.DisplayItems.First(i => i.Name == name);

            t.Equal("menu: the colours, a line, Match Accent Colour", "Original|Amber|Ice Blue|Rose|Silver|Black|-|Match Accent Colour",
                string.Join("|", vm.DisplayItems.Select(i => i.IsSeparator ? "-" : i.SpokenName)));
            var keys = vm.DisplayItems.Where(i => !i.IsSeparator).Select(i => char.ToUpperInvariant(i.Label[i.Label.IndexOf('_') + 1])).ToList();
            t.True("menu: access keys all different", keys.Distinct().Count() == keys.Count, string.Join("", keys));
            t.Equal("nothing saved: Original ticked", "Original", Ticked(vm));

            Item("Amber").ChooseCommand!.Execute(null);
            Item("Amber").ChooseCommand!.Execute(null);
            t.Equal("Amber: applied once", "Amber", string.Join(",", applied));
            t.Equal("Amber: ticked alone", "Amber", Ticked(vm));
            t.Equal("Amber: saved at once", "Amber", new SettingsStore(folder).Load().DisplayColour);

            vm.SetAccentCommand.Execute("Red");
            t.Equal("a new accent: Match's dot follows", AccentPalette.Get("Red", false).Accent, Item("Match").SwatchHex);
            t.Equal("a new accent leaves the display's choice", "Amber", vm.DisplayColour);
            vm.Dispose();

            var odd = New(new AppSettings { DisplayColour = "Plaid" });
            t.Equal("unknown saved colour: Original ticked", "Original", Ticked(odd));
            odd.Dispose();
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
