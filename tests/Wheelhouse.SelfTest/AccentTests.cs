using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Accent colours (View ▸ Accent Colour): the palette in <see cref="AccentPalette"/> (8 accents × Light/Dark, white text
/// readable on them), <see cref="AppSettings.Accent"/> saved and loaded, and the menu in <see cref="MainViewModel"/>.
/// Temp settings folders and a fake player; nothing real is touched.
/// </summary>
public static class AccentTests
{
    // The grey of a selected row in a list without the keyboard focus (Light.xaml / Dark.xaml "SelectionInactive").
    private const string LightSelectionInactive = "#DDE1E7";
    private const string DarkSelectionInactive = "#30343A";
    // The song list's background (Light.xaml / Dark.xaml "ContentBackground"): accent text and icons are drawn on it.
    private const string LightContent = "#FFFFFF";
    private const string DarkContent = "#181B1F";
    // Text drawn on SelectionBackground (browser rows, smart-playlist suggestions, Up Next's Now Playing card).
    private const string LightText = "#1B1F24";
    private const string DarkText = "#E8EBEF";
    private const string LightTextMuted = "#4A535E";
    private const string DarkTextMuted = "#B3BBC5";

    public static void Run(Check t)
    {
        Console.WriteLine("accent colours:");
        Palette(t);
        ThemeFiles(t);
        Settings(t);
        Menu(t);
    }

    /// <summary>Light.xaml and Dark.xaml hold Blue's values for every key App.ApplyAccent writes (so the designer and a
    /// missing setting look right), the glass keys, and the same keys as each other.</summary>
    private static void ThemeFiles(Check t)
    {
        var themes = FindThemes();
        if (themes is null)
        {
            t.True("theme files found (src/Wheelhouse.App/Themes)", false, "not found above " + AppContext.BaseDirectory);
            return;
        }
        var light = ReadTheme(Path.Combine(themes, "Light.xaml"));
        var dark = ReadTheme(Path.Combine(themes, "Dark.xaml"));
        t.True("Light.xaml and Dark.xaml define the same keys", light.Keys.OrderBy(k => k).SequenceEqual(dark.Keys.OrderBy(k => k)),
            "only in one: " + string.Join(", ", light.Keys.Except(dark.Keys).Concat(dark.Keys.Except(light.Keys))));
        string[] glass = ["GlassTop", "GlassBottom", "GlassBorder", "GlassHighlight", "GlassTopHover", "GlassBottomHover", "GlassDisabled",
                          "GlassOnTop", "GlassOnBottom", "GlassOnTopHover", "GlassOnBottomHover",
                          "GlassButtonBackground", "GlassButtonHover", "GlassButtonPressed", "GlassButtonOn", "GlassButtonOnHover"];
        foreach (var (theme, keys) in new[] { ("Light", light), ("Dark", dark) })
            t.True($"{theme}.xaml has every glass key", glass.All(keys.ContainsKey), string.Join(", ", glass.Where(k => !keys.ContainsKey(k))));

        foreach (var (theme, keys, isDark) in new[] { ("Light", light, false), ("Dark", dark, true) })
        {
            var c = AccentPalette.Get("Blue", isDark);
            var hover = AccentPalette.HoverGradient(c);
            var pressed = AccentPalette.PressedGradient(c);
            var expected = new Dictionary<string, string>
            {
                ["AccentBrush"] = c.AccentInk,
                ["AccentText"] = c.AccentText,
                ["AccentBorderBrush"] = c.AccentBorder,
                ["AccentButtonBackground"] = c.AccentGlassTop + " " + c.Accent,
                ["AccentButtonHover"] = hover.Top + " " + hover.Bottom,
                ["AccentButtonPressed"] = pressed.Top + " " + pressed.Bottom,
                ["SelectionActive"] = c.SelectionActive,
                ["SelectionActiveMuted"] = c.SelectionActiveMuted,
                ["SelectionActiveStarDot"] = c.SelectionActiveStarDot,
                ["SelectionBackground"] = c.SelectionSoft,
                ["NowPlayingBrush"] = c.NowPlaying,
            };
            foreach (var (key, value) in expected)
                t.Equal($"{theme}.xaml {key} = Blue's {value}", value, keys.GetValueOrDefault(key));
            foreach (var unused in new[] { "AccentHover", "AccentPressed", "AccentBorderColor" })
                t.True($"{theme}.xaml no longer has the unused {unused}", !keys.ContainsKey(unused));
            t.True($"{theme}.xaml SelectionInactive is the grey the palette check uses",
                keys.GetValueOrDefault("SelectionInactive") == (isDark ? DarkSelectionInactive : LightSelectionInactive));
            t.Equal($"{theme}.xaml ContentBackground is the one the palette check uses", isDark ? DarkContent : LightContent, keys.GetValueOrDefault("ContentBackground"));
            t.Equal($"{theme}.xaml TextBrush is the one the palette check uses", isDark ? DarkText : LightText, keys.GetValueOrDefault("TextBrush"));
            t.Equal($"{theme}.xaml TextMuted is the one the palette check uses", isDark ? DarkTextMuted : LightTextMuted, keys.GetValueOrDefault("TextMuted"));

            // The glass gradients are made of the named solid colours (so a tweak to one can't leave the other behind).
            string G(string key) => keys.GetValueOrDefault(key) ?? "?";
            var stops = new Dictionary<string, string>
            {
                ["GlassButtonBackground"] = G("GlassTop") + " " + G("GlassBottom"),
                ["GlassButtonHover"] = G("GlassTopHover") + " " + G("GlassBottomHover"),
                ["GlassButtonPressed"] = G("GlassBottom") + " " + G("GlassTop"),
                ["GlassButtonOn"] = G("GlassOnTop") + " " + G("GlassOnBottom"),
                ["GlassButtonOnHover"] = G("GlassOnTopHover") + " " + G("GlassOnBottomHover"),
            };
            foreach (var (key, value) in stops)
                t.Equal($"{theme}.xaml {key} stops = {value}", value, G(key));

            // Neutral greys whatever the accent (a blue tint would clash with the other accents).
            foreach (var key in new[] { "RowHover", "MenuItemHover", "EditedBadgeBackground", "EditedBadgeText", "SplitterLineHover" })
                t.True($"{theme}.xaml {key} is a neutral grey", IsHex(G(key)) && IsNeutral(G(key)), G(key));
            // The line the mouse is on in a menu must stand out from the menu (light grey on white needs less than grey on dark).
            if (IsHex(G("MenuItemHover")) && IsHex(G("MenuBackground")))
            {
                var stands = AccentPalette.Contrast(G("MenuItemHover"), G("MenuBackground"));
                t.True($"{theme}.xaml a menu's highlighted line stands out ({stands:0.00})", stands >= (isDark ? 1.4 : 1.1));
                Readable(t, $"{theme}.xaml highlighted menu line's shortcut", G("TextMuted"), G("MenuItemHover"));
            }
            if (IsHex(G("EditedBadgeText")) && IsHex(G("EditedBadgeBackground")))
                Readable(t, $"{theme}.xaml EDITED badge text", G("EditedBadgeText"), G("EditedBadgeBackground"));

            // A toggle that is on draws its icon/text in AccentBrush on the "on" gradient: readable for every accent,
            // at rest and hovered (measured at the gradient's middle, where the icon sits).
            if (!new[] { "GlassOnTop", "GlassOnBottom", "GlassOnTopHover", "GlassOnBottomHover" }.All(k => IsHex(G(k)))) continue;
            var onMid = AccentPalette.Mix(G("GlassOnTop"), G("GlassOnBottom"), 0.5);
            var onHoverMid = AccentPalette.Mix(G("GlassOnTopHover"), G("GlassOnBottomHover"), 0.5);
            foreach (var name in AccentPalette.Names)
            {
                var a = AccentPalette.Get(name, isDark);
                Readable(t, $"{name} {theme}: accent icon/text on a toggle that is on", a.AccentInk, onMid);
                Readable(t, $"{name} {theme}: accent icon/text on a hovered toggle that is on", a.AccentInk, onHoverMid);
            }
        }
    }

    /// <summary>Red, green and blue within 10 of each other: reads as grey, not tinted.</summary>
    private static bool IsNeutral(string hex)
    {
        var (r, g, b) = AccentPalette.Parse(hex);
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 10;
    }

    internal static string? FindThemes()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var themes = Path.Combine(dir.FullName, "src", "Wheelhouse.App", "Themes");
            if (File.Exists(Path.Combine(themes, "Light.xaml"))) return themes;
        }
        return null;
    }

    /// <summary>Key → colour: a brush's or Color's "#RRGGBB" (or "#AARRGGBB"), a gradient's stops joined by spaces.</summary>
    internal static Dictionary<string, string> ReadTheme(string path)
    {
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var result = new Dictionary<string, string>();
        foreach (var e in System.Xml.Linq.XDocument.Load(path).Root!.Elements())
        {
            var key = (string?)e.Attribute(x + "Key");
            if (key is null) continue;
            result[key] = e.Name.LocalName switch
            {
                "SolidColorBrush" => ((string?)e.Attribute("Color") ?? "").ToUpperInvariant(),
                "LinearGradientBrush" => string.Join(" ", e.Elements().Select(s => ((string?)s.Attribute("Color") ?? "").ToUpperInvariant())),
                _ => e.Value.Trim().ToUpperInvariant(),
            };
        }
        return result;
    }

    private static void Palette(Check t)
    {
        t.True("accent names: Blue, Graphite, Green, Teal, Purple, Pink, Orange, Red (in that order)",
            AccentPalette.Names.SequenceEqual(["Blue", "Graphite", "Green", "Teal", "Purple", "Pink", "Orange", "Red"]),
            string.Join(", ", AccentPalette.Names));

        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "Dark" : "Light";
            foreach (var name in AccentPalette.Names)
            {
                var c = AccentPalette.Get(name, dark);
                var fields = new[]
                {
                    c.Accent, c.AccentGlassTop, c.AccentGlassTopHover, c.AccentPressed, c.AccentBorder, c.AccentText,
                    c.SelectionActive, c.SelectionActiveMuted, c.SelectionActiveStarDot, c.SelectionSoft, c.NowPlaying, c.AccentInk,
                };
                t.True($"{name} {theme}: every colour set as #RRGGBB", fields.All(IsHex), string.Join(" ", fields));
                if (!fields.All(IsHex)) continue;
                t.True($"{name} {theme}: text on the accent is white", c.AccentText == "#FFFFFF", c.AccentText);
                Readable(t, $"{name} {theme}: white text on Accent", c.AccentText, c.Accent);
                Readable(t, $"{name} {theme}: white text on SelectionActive", c.AccentText, c.SelectionActive);
                // The button's label sits in the middle of its gradient: measured there, at rest, hovered and pressed.
                Readable(t, $"{name} {theme}: white text mid-way down the accent button", c.AccentText, Middle((c.AccentGlassTop, c.Accent)));
                Readable(t, $"{name} {theme}: white text mid-way down the hovered accent button", c.AccentText, Middle(AccentPalette.HoverGradient(c)));
                Readable(t, $"{name} {theme}: white text mid-way down the pressed accent button", c.AccentText, Middle(AccentPalette.PressedGradient(c)));
                t.True($"{name} {theme}: the hovered button is brighter at the top than at rest",
                    AccentPalette.Contrast(c.AccentGlassTopHover, "#FFFFFF") < AccentPalette.Contrast(c.AccentGlassTop, "#FFFFFF"),
                    $"{c.AccentGlassTopHover} vs {c.AccentGlassTop}");
                Readable(t, $"{name} {theme}: accent text/icons on the list background", c.AccentInk, dark ? DarkContent : LightContent);
                Readable(t, $"{name} {theme}: text on SelectionBackground", dark ? DarkText : LightText, c.SelectionSoft);
                Readable(t, $"{name} {theme}: muted text on SelectionBackground", dark ? DarkTextMuted : LightTextMuted, c.SelectionSoft);
                t.True($"{name} {theme}: SelectionActive differs from the grey SelectionInactive",
                    !string.Equals(c.SelectionActive, dark ? DarkSelectionInactive : LightSelectionInactive, StringComparison.OrdinalIgnoreCase));
            }
        }

        var blue = AccentPalette.Get("Blue", dark: false);
        t.True("Blue Light keeps today's Light.xaml colours (AccentBrush #2563C9, SelectionActive #2B68CF, SelectionBackground #DCE8FB, NowPlayingBrush #2563C9)",
            blue is { Accent: "#2563C9", SelectionActive: "#2B68CF", SelectionSoft: "#DCE8FB", NowPlaying: "#2563C9", AccentInk: "#2563C9" },
            blue.ToString());
        var blueDark = AccentPalette.Get("Blue", dark: true);
        t.True("Blue Dark keeps today's Dark.xaml selection colours (SelectionActive #2F5FB0, SelectionBackground #27426E, NowPlayingBrush #7AAAF5)",
            blueDark is { SelectionActive: "#2F5FB0", SelectionSoft: "#27426E", NowPlaying: "#7AAAF5" }, blueDark.ToString());

        t.Equal("unknown name falls back to Blue", AccentPalette.Get("Blue", false), AccentPalette.Get("nonsense", false));
        t.Equal("missing name falls back to Blue", AccentPalette.Get("Blue", true), AccentPalette.Get(null, true));
        t.Equal("names match whatever the case", AccentPalette.Get("Orange", false), AccentPalette.Get("orange", false));
        t.Equal("Normalize: unknown = Blue", "Blue", AccentPalette.Normalize("nonsense"));
        t.Equal("Normalize: missing = Blue", "Blue", AccentPalette.Normalize(null));
        t.Equal("Normalize: any case = the listed name", "Teal", AccentPalette.Normalize(" teal "));

        t.True("contrast: black on white is 21:1", Math.Abs(AccentPalette.Contrast("#000000", "#FFFFFF") - 21) < 0.01,
            AccentPalette.Contrast("#000000", "#FFFFFF").ToString("0.00"));
        t.True("contrast: same colour is 1:1", Math.Abs(AccentPalette.Contrast("#2563C9", "#2563C9") - 1) < 0.001);
        t.True("contrast: the order doesn't matter",
            Math.Abs(AccentPalette.Contrast("#FFFFFF", "#2563C9") - AccentPalette.Contrast("#2563C9", "#FFFFFF")) < 0.0001);
    }

    private static void Settings(Check t)
    {
        var folder = NewFolder("wheelhouse-accent-settings-");
        try
        {
            var store = new SettingsStore(folder);
            t.True("new settings: no accent saved (Blue)", store.Load().Accent is null);

            var s = new AppSettings { Accent = "Orange", Theme = AppTheme.Dark };
            store.Save(s);
            var back = store.Load();
            t.Equal("accent round-trips through settings.json", "Orange", back.Accent);
            t.Equal("the theme saved beside it is kept", AppTheme.Dark, back.Theme);

            // A settings.json from before accents: loads unchanged, with no accent.
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{\n  \"Theme\": \"Dark\",\n  \"Volume\": 0.5,\n  \"Shuffle\": true\n}");
            var old = store.Load();
            t.True("old settings.json loads unchanged (no Accent)", old is { Accent: null, Theme: AppTheme.Dark, Volume: 0.5, Shuffle: true },
                $"{old.Accent} {old.Theme} {old.Volume} {old.Shuffle}");
        }
        finally { Delete(folder); }
    }

    private static void Menu(Check t)
    {
        var folder = NewFolder("wheelhouse-accent-menu-");
        try
        {
            var library = new MusicLibrary(null);
            var store = new SettingsStore(folder);
            var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), new FakeUi(), store.Load(), store);
            var applied = new List<string>();
            vm.AccentChanged += (_, name) => applied.Add(name);

            t.True("menu lists every accent in order", vm.AccentItems.Select(i => i.Name).SequenceEqual(AccentPalette.Names));
            t.True("menu items each have a colour dot", vm.AccentItems.All(i => IsHex(i.SwatchHex)));
            t.True("menu items each have one access key, and the name without it",
                vm.AccentItems.All(i => i.Label.Count(ch => ch == '_') == 1 && i.Label.Replace("_", "") == i.Name),
                string.Join(", ", vm.AccentItems.Select(i => i.Label)));
            var keys = vm.AccentItems.Select(i => i.Label.IndexOf('_') is var k and >= 0 && k + 1 < i.Label.Length ? char.ToUpperInvariant(i.Label[k + 1]) : '?').ToList();
            t.True("menu access keys are all different", keys.Distinct().Count() == keys.Count, string.Join("", keys));
            t.Equal("no saved accent: Blue is ticked", "Blue", string.Join(",", vm.AccentItems.Where(i => i.IsChecked).Select(i => i.Name)));
            t.Equal("no saved accent: Accent = Blue", "Blue", vm.Accent);

            vm.SetAccentCommand.Execute("Orange");
            t.Equal("choosing Orange: exactly Orange is ticked", "Orange", string.Join(",", vm.AccentItems.Where(i => i.IsChecked).Select(i => i.Name)));
            t.Equal("choosing Orange: the App is asked to apply it once", "Orange", string.Join(",", applied));
            t.Equal("choosing Orange: saved to settings.json at once", "Orange", new SettingsStore(folder).Load().Accent);
            t.Equal("choosing Orange: Accent = Orange", "Orange", vm.Accent);

            vm.SetAccentCommand.Execute("Orange");
            t.Equal("choosing the current accent again: nothing to apply", 1, applied.Count);
            vm.SetAccentCommand.Execute("nonsense");
            t.Equal("an unknown name chooses Blue", "Blue", vm.Accent);
            t.Equal("an unknown name: exactly Blue is ticked", "Blue", string.Join(",", vm.AccentItems.Where(i => i.IsChecked).Select(i => i.Name)));
            vm.AccentItems.First(i => i.Name == "Teal").ChooseCommand.Execute(null);
            t.Equal("clicking the Teal menu item chooses Teal", "Teal", vm.Accent);
            t.Equal("clicking the Teal menu item: exactly Teal is ticked", "Teal", string.Join(",", vm.AccentItems.Where(i => i.IsChecked).Select(i => i.Name)));
            t.Equal("clicking the Teal menu item: applied", "Teal", applied.LastOrDefault());
            vm.Dispose();

            // An unknown value in settings.json (hand-edited, or from a newer version): Blue is shown ticked.
            var odd = new AppSettings { Accent = "Chartreuse" };
            var vm2 = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), new FakePlayer(), new FakeUi(), odd, store);
            t.Equal("unknown saved accent: Blue is ticked", "Blue", string.Join(",", vm2.AccentItems.Where(i => i.IsChecked).Select(i => i.Name)));
            t.Equal("unknown saved accent: Accent = Blue", "Blue", vm2.Accent);
            vm2.Dispose();
        }
        finally { Delete(folder); }
    }

    private static string Middle((string Top, string Bottom) gradient) => AccentPalette.Mix(gradient.Top, gradient.Bottom, 0.5);

    private static void Readable(Check t, string name, string fg, string bg)
    {
        var ratio = AccentPalette.Contrast(fg, bg);
        t.True($"{name} ≥ 4.5:1 ({ratio:0.00})", ratio >= 4.5, $"{fg} on {bg}");
    }

    private static bool IsHex(string? s) =>
        s is { Length: 7 } && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit) && s == s.ToUpperInvariant();

    private static string NewFolder(string prefix) =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static void Delete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
    }
}
