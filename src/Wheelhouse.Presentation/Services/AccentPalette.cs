using System.Globalization;

namespace Wheelhouse.Presentation.Services;

/// <summary>
/// One accent's colours for one theme, as <c>#RRGGBB</c>. <c>App.ApplyAccent</c> (WPF) writes them over the
/// theme's own accent keys.
/// </summary>
/// <param name="Accent">The base: the bottom of accent buttons (Play, Sync, OK); white text sits on it.</param>
/// <param name="AccentGlassTop">The lighter top of the accent buttons' gradient.</param>
/// <param name="AccentGlassTopHover">The top of a hovered accent button (a little lighter than <paramref name="AccentGlassTop"/>).</param>
/// <param name="AccentPressed">The top of a pressed accent button (pushed-in look).</param>
/// <param name="AccentBorder">The 1 px outline of accent buttons.</param>
/// <param name="AccentText">Text and icons on the accent: white.</param>
/// <param name="SelectionActive">A selected row while its list has the keyboard focus (white text).</param>
/// <param name="SelectionActiveMuted">The softer text on that row.</param>
/// <param name="SelectionActiveStarDot">The empty-star dots on that row.</param>
/// <param name="SelectionSoft">The pale accent behind the usual text ("SelectionBackground": browser rows, smart-playlist
/// suggestions, Up Next's Now Playing card).</param>
/// <param name="NowPlaying">The now-playing mark in the song list.</param>
/// <param name="AccentInk">The accent drawn as text or lines on the theme's own backgrounds ("AccentBrush": links,
/// menu ticks, a toggle that is on, focus rings, sliders). In Light it is <paramref name="Accent"/>; in Dark it is
/// lighter, so it reads on the dark greys (a colour that white text reads on can't also read on near-black).</param>
public sealed record AccentColors(
    string Accent,
    string AccentGlassTop,
    string AccentGlassTopHover,
    string AccentPressed,
    string AccentBorder,
    string AccentText,
    string SelectionActive,
    string SelectionActiveMuted,
    string SelectionActiveStarDot,
    string SelectionSoft,
    string NowPlaying,
    string AccentInk);

/// <summary>
/// The fixed list of accent colours (View ▸ Accent Colour). Every value is picked by hand so it can be tuned by eye;
/// <c>AccentTests</c> checks, for every accent in both themes, that white text reaches 4.5:1 on
/// <see cref="AccentColors.Accent"/>, <see cref="AccentColors.SelectionActive"/> and the middle of the accent button's
/// gradient at rest, hovered and pressed; that <see cref="AccentColors.AccentInk"/> reaches 4.5:1 on the list
/// background and on a toggle that is on (hovered too); and that the theme's text reaches 4.5:1 on
/// <see cref="AccentColors.SelectionSoft"/>. Blue is the default (also what Light.xaml / Dark.xaml hold).
/// Saved as <see cref="AppSettings.Accent"/>.
/// </summary>
public static class AccentPalette
{
    public const string Default = "Blue";

    private const string White = "#FFFFFF";

    // (name, Light, Dark). Fields in AccentColors order: Accent, GlassTop, GlassTopHover, Pressed, Border, Text,
    // SelectionActive, SelectionActiveMuted, SelectionActiveStarDot, SelectionSoft, NowPlaying, AccentInk.
    private static readonly (string Name, AccentColors Light, AccentColors Dark)[] Entries =
    [
        ("Blue",
            new("#2563C9", "#497DD2", "#5585D5", "#1C4A97", "#1D4D9D", White, "#2B68CF", "#E8EFFC", "#A9C4EE", "#DCE8FB", "#2563C9", "#2563C9"),
            new("#2B62C1", "#5380CD", "#5C86CF", "#204A91", "#1E4587", White, "#2F5FB0", "#DCE6F7", "#8DA8DA", "#27426E", "#7AAAF5", "#74A7F4")),
        ("Graphite",
            new("#4F5866", "#888E98", "#8E949D", "#3B424D", "#3E4550", White, "#4F5866", "#F1F2F3", "#B5B9BF", "#E3E4E7", "#4F5866", "#4F5866"),
            new("#596373", "#7B8390", "#828995", "#434A56", "#3E4551", White, "#4E5765", "#E9EBED", "#9EA3AA", "#3C434D", "#B4BDC7", "#A4AEBB")),
        ("Green",
            new("#287047", "#558E6E", "#5F9476", "#1E5435", "#1F5737", White, "#287047", "#EEF4F0", "#A5C3B2", "#DDE8E2", "#287047", "#287047"),
            new("#287249", "#508C6B", "#599273", "#1E5637", "#1C5033", White, "#236440", "#E3EDE7", "#86AA96", "#214B36", "#6FCB96", "#4FBF7F")),
        ("Teal",
            new("#0D6E72", "#428E91", "#4D9497", "#0A5356", "#0A5659", White, "#0D6E72", "#ECF3F4", "#99C2C4", "#D8E8E8", "#0D6E72", "#0D6E72"),
            new("#107074", "#3F8C8F", "#499295", "#0C5457", "#0B4E51", White, "#0E6366", "#E0ECED", "#7AA9AB", "#144A4E", "#60CBCE", "#3DBFC3")),
        ("Purple",
            new("#6E44C2", "#9677D3", "#9B7ED5", "#533392", "#563597", White, "#6E44C2", "#F3F0FA", "#C2B0E5", "#E8E1F5", "#6E44C2", "#6E44C2"),
            new("#744EC2", "#8E70CE", "#9477D0", "#573B92", "#513788", White, "#6645AB", "#EDE8F7", "#AB99D1", "#4B3779", "#B59BF3", "#B296F2")),
        ("Pink",
            new("#AC3767", "#C0688C", "#C47193", "#81294D", "#862B50", White, "#AC3767", "#F8EFF3", "#DCABBF", "#F2DFE7", "#AC3767", "#AC3767"),
            new("#AC3B6C", "#BE658C", "#C16D91", "#812C51", "#78294C", White, "#97345F", "#F4E6EC", "#C68FA7", "#692D49", "#F191B8", "#EF83AF")),
        ("Orange",
            new("#9B4E0A", "#B27641", "#B57C4A", "#743B08", "#793D08", White, "#9B4E0A", "#F7F1EB", "#D5B598", "#EFE3D8", "#9B4E0A", "#9B4E0A"),
            new("#9D500D", "#B1743F", "#B57A47", "#763C0A", "#6E3809", White, "#8A460B", "#F2E8E0", "#BF9979", "#613815", "#F1AC6B", "#EE9A4A")),
        ("Red",
            new("#B3261E", "#CE746F", "#D17D78", "#861D17", "#8C1E17", White, "#B3261E", "#F9EEED", "#DFA4A1", "#F3DCDB", "#B3261E", "#B3261E"),
            new("#BB3229", "#CB635C", "#CF6D67", "#8C261F", "#83231D", White, "#A52C24", "#F6E4E3", "#CE8B87", "#722825", "#F48B83", "#F4867D")),
    ];

    // The menu labels with their access keys (all different: B G E T P I O R).
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["Blue"] = "_Blue", ["Graphite"] = "_Graphite", ["Green"] = "Gr_een", ["Teal"] = "_Teal",
        ["Purple"] = "_Purple", ["Pink"] = "P_ink", ["Orange"] = "_Orange", ["Red"] = "_Red",
    };

    /// <summary>The accents in menu order: Blue, Graphite, Green, Teal, Purple, Pink, Orange, Red.</summary>
    public static IReadOnlyList<string> Names { get; } = Entries.Select(e => e.Name).ToArray();

    /// <summary>The listed name for <paramref name="name"/> (any case, spaces trimmed); unknown or missing = Blue.</summary>
    public static string Normalize(string? name)
    {
        var trimmed = name?.Trim();
        foreach (var e in Entries)
            if (string.Equals(e.Name, trimmed, StringComparison.OrdinalIgnoreCase)) return e.Name;
        return Default;
    }

    /// <summary>The menu label of an accent, with "_" before its access key ("Gr_een").</summary>
    public static string MenuLabel(string name) => Labels.GetValueOrDefault(Normalize(name), "_" + Normalize(name));

    /// <summary>The colours of an accent in the Light or Dark theme; an unknown or missing name gives Blue's.</summary>
    public static AccentColors Get(string? name, bool dark)
    {
        var n = Normalize(name);
        var e = Entries.First(x => x.Name == n);
        return dark ? e.Dark : e.Light;
    }

    /// <summary>An accent button at rest (top to bottom).</summary>
    public static (string Top, string Bottom) RestGradient(AccentColors c) => (c.AccentGlassTop, c.Accent);

    /// <summary>A hovered accent button: a slightly lighter top (top to bottom).</summary>
    public static (string Top, string Bottom) HoverGradient(AccentColors c) => (c.AccentGlassTopHover, c.Accent);

    /// <summary>A pressed accent button: darker at the top, so it looks pushed in (top to bottom).</summary>
    public static (string Top, string Bottom) PressedGradient(AccentColors c) => (c.AccentPressed, c.Accent);

    /// <summary>WCAG 2 contrast ratio between two <c>#RRGGBB</c> colours (1 to 21; the order doesn't matter).</summary>
    public static double Contrast(string fg, string bg)
    {
        var a = Luminance(fg);
        var b = Luminance(bg);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary><paramref name="a"/> moved a share <paramref name="t"/> (0–1) of the way to <paramref name="b"/>.</summary>
    public static string Mix(string a, string b, double t)
    {
        var (ar, ag, ab) = Parse(a);
        var (br, bg, bb) = Parse(b);
        static int Lerp(int x, int y, double t) => (int)Math.Round(x + (y - x) * t, MidpointRounding.AwayFromZero);
        return $"#{Lerp(ar, br, t):X2}{Lerp(ag, bg, t):X2}{Lerp(ab, bb, t):X2}";
    }

    /// <summary>The red, green and blue bytes of <c>#RRGGBB</c>.</summary>
    public static (byte R, byte G, byte B) Parse(string hex)
    {
        var s = hex.TrimStart('#');
        if (s.Length != 6) throw new FormatException("Expected #RRGGBB: " + hex);
        return (byte.Parse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(s[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static double Luminance(string hex)
    {
        var (r, g, b) = Parse(hex);
        static double Linear(byte v)
        {
            var c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }
}
