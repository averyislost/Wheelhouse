namespace Wheelhouse.Presentation.Services;

/// <summary>One display colour for one theme, as <c>#RRGGBB</c>. <c>App.ApplyDisplay</c> (WPF) writes them over the theme's
/// own <c>Lcd…</c> keys.</summary>
/// <param name="Background">The display itself.</param>
/// <param name="Border">Its 1 px outline.</param>
/// <param name="Text">The song's title.</param>
/// <param name="Subtext">The second line, the times and the note picture.</param>
/// <param name="Ink">The visualizer's bars and the played part of the seek bar.</param>
/// <param name="Track">The rest of the seek bar, and the plate behind the cover.</param>
public sealed record DisplayColors(string Background, string Border, string Text, string Subtext, string Ink, string Track);

/// <summary>
/// The colours of the Now Playing display, in the main window and the mini player (View ▸ Display Colour). "Original" is the
/// green one, the default (also what Light.xaml / Dark.xaml hold); "Match" is worked out from the accent in use. The others are
/// picked by hand. <c>DisplayColourTests</c> checks that they can be read. Saved as <see cref="AppSettings.DisplayColour"/>.
/// </summary>
public static class DisplayPalette
{
    public const string Default = "Original";
    /// <summary>Follows View ▸ Accent Colour.</summary>
    public const string Match = "Match";

    // (saved name, menu label with its access key, dot, Light, Dark)
    private static readonly (string Name, string Label, string Dot, DisplayColors Light, DisplayColors Dark)[] Entries =
    [
        (Default, "_Original", "#A3B583",
            new("#EEF2E7", "#C9D1BA", "#1B1F24", "#4F5944", "#5A6748", "#D3DAC6"),
            new("#262C22", "#3B4434", "#EEF2E7", "#C2CCB2", "#B9C89F", "#3E4836")),
        ("Amber", "_Amber", "#E3A83B",
            new("#F9EDD2", "#DCC794", "#2A1D08", "#684F1D", "#8A6218", "#E8D6A9"),
            new("#2F230E", "#4F3D1B", "#FFE9BF", "#E0BC78", "#F0B44C", "#4C3B1B")),
        ("Ice Blue", "_Ice Blue", "#7DB4DC",
            new("#E3EFF8", "#B5CBDB", "#14202B", "#3F566A", "#456A88", "#C7DAE8"),
            new("#1A2732", "#2E4354", "#E8F3FB", "#AFC8DB", "#8FC1E6", "#2E4354")),
        ("Rose", "_Rose", "#E296A6",
            new("#F8E7EB", "#DEBFC7", "#2A171B", "#69464E", "#8E5161", "#E9CFD5"),
            new("#311F24", "#513641", "#FBE9ED", "#DDB7C0", "#E89CAE", "#4F343D")),
        ("Silver", "_Silver", "#B4BAC2",
            new("#ECEDEF", "#C5C8CD", "#1B1F24", "#4F545C", "#5C636D", "#D2D5D9"),
            new("#2B2D31", "#45494F", "#F0F1F3", "#C0C4CA", "#BFC5CD", "#464A50")),
        ("Black", "_Black", "#101214",
            new("#101214", "#2A2E33", "#FFFFFF", "#C4C9CF", "#E8EAED", "#3A3F45"),
            new("#08090A", "#33383E", "#FFFFFF", "#C4C9CF", "#E8EAED", "#3A3F45")),
    ];

    /// <summary>The colours in menu order, <see cref="Match"/> last.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Entries.Select(e => e.Name), Match];

    /// <summary>The listed name for <paramref name="name"/> (any case, spaces trimmed); unknown or missing = Original.</summary>
    public static string Normalize(string? name) =>
        Names.FirstOrDefault(n => string.Equals(n, name?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Default;

    /// <summary>The menu label, with "_" before its access key.</summary>
    public static string MenuLabel(string name) =>
        Normalize(name) is var n && n == Match ? "_Match Accent Colour" : Entries.First(e => e.Name == n).Label;

    /// <summary>The menu's colour dot; for <see cref="Match"/> the accent's own.</summary>
    public static string Dot(string name, string? accent) =>
        Normalize(name) is var n && n == Match ? AccentPalette.Get(accent, dark: false).Accent : Entries.First(e => e.Name == n).Dot;

    /// <summary>The colours to draw. <paramref name="accent"/> matters only for <see cref="Match"/>.</summary>
    public static DisplayColors Get(string? name, string? accent, bool dark)
    {
        var n = Normalize(name);
        if (n == Match) return FromAccent(AccentPalette.Get(accent, dark), dark);
        var e = Entries.First(x => x.Name == n);
        return dark ? e.Dark : e.Light;
    }

    private static DisplayColors FromAccent(AccentColors a, bool dark) => dark
        ? new(Background: AccentPalette.Mix(a.SelectionSoft, "#14171A", 0.45),
              Border: AccentPalette.Mix(a.SelectionSoft, "#FFFFFF", 0.06),
              Text: "#F2F4F7",
              Subtext: AccentPalette.Mix(a.AccentInk, "#FFFFFF", 0.5),
              Ink: a.AccentInk,
              Track: AccentPalette.Mix(a.SelectionSoft, "#FFFFFF", 0.08))
        : new(Background: AccentPalette.Mix(a.SelectionSoft, "#FFFFFF", 0.2),
              Border: AccentPalette.Mix(a.SelectionSoft, a.Accent, 0.25),
              Text: "#1B1F24",
              Subtext: AccentPalette.Mix(a.Accent, "#1B1F24", 0.5),
              Ink: a.Accent,
              Track: AccentPalette.Mix(a.SelectionSoft, a.Accent, 0.13));
}
