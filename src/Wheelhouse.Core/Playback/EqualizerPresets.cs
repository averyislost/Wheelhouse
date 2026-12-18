namespace Wheelhouse.Core.Playback;

/// <summary>
/// The built-in presets. The names are the usual ones in music players; the values are Wheelhouse's own. Each preset's
/// preamp is minus half its biggest boost (rounded to 0.5 dB), so ordinary music doesn't clip.
/// </summary>
public static class EqualizerPresets
{
    public const string FlatName = "Flat";

    public static IReadOnlyList<EqualizerPreset> BuiltIn { get; } =
    [
        Make(FlatName,         0,    0,    0,    0,    0,    0,    0,    0,    0,    0),
        Make("Acoustic",       4,    4,    3,    1,    1.5,  1,    2.5,  3,    2.5,  1.5),
        Make("Bass Booster",   6,    5,    4,    2.5,  1,    0,    0,    0,    0,    0),
        Make("Bass Reducer",  -6,   -5,   -4,   -2.5, -1,    0,    0,    0,    0,    0),
        Make("Classical",      4,    3.5,  2.5,  1.5, -1,   -1,    0,    2,    3,    3.5),
        Make("Dance",          4,    6,    4.5,  0,    1.5,  3,    4.5,  4,    3,    0),
        Make("Electronic",     4,    3.5,  1,    0,   -2,    2,    1,    1,    3.5,  4.5),
        Make("Hip-Hop",        5,    4,    1.5,  3,   -1,   -1,    1.5, -0.5,  2,    3),
        Make("Jazz",           4,    3,    1.5,  2,   -1.5, -1.5,  0,    1.5,  3,    3.5),
        Make("Loudness",       6,    4,    0,    0,   -2,    0,   -1,   -5,    5,    1),
        Make("Pop",           -1.5, -1,    0,    2,    4,    4,    2,    0,   -1,   -1.5),
        Make("R&B",            2.5,  7,    5.5,  1.5, -2.5, -1.5,  2.5,  3,    3,    3.5),
        Make("Rock",           5,    4,    3,    1.5, -0.5, -1,    0.5,  2.5,  3.5,  4.5),
        Make("Small Speakers", 5.5,  4.5,  3.5,  2.5,  1,    0,   -1,   -2,   -3,   -4),
        Make("Spoken Word",   -3.5, -0.5,  0,    0.5,  3.5,  4.5,  4.5,  4,    2.5,  0),
        Make("Treble Booster", 0,    0,    0,    0,    0,    1,    2.5,  4,    5,    6),
        Make("Treble Reducer", 0,    0,    0,    0,    0,   -1,   -2.5, -4,   -5,   -6),
        Make("Vocal Booster", -1.5, -3,   -3,    1.5,  3.5,  3.5,  3,    1.5,  0,   -1.5),
    ];

    public static bool IsBuiltIn(string name) => BuiltIn.Any(p => p.Name.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A built-in or own preset by name (case ignored); null when there is none.</summary>
    public static EqualizerPreset? Find(string? name, IEnumerable<EqualizerPreset>? own)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return BuiltIn.Concat(own ?? []).FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The name of the first preset (built-in first) with exactly these values; null = "Custom".</summary>
    public static string? NameFor(EqualizerSettings settings, IEnumerable<EqualizerPreset>? own) =>
        BuiltIn.Concat(own ?? []).FirstOrDefault(p => p.ToSettings().SameAs(settings))?.Name;

    private static EqualizerPreset Make(string name, params double[] bands)
    {
        var boost = Math.Max(0, bands.Max());
        var preamp = -Math.Round(boost / 2 * 2, MidpointRounding.AwayFromZero) / 2;
        return new EqualizerPreset { Name = name, Preamp = preamp == 0 ? 0 : preamp, Bands = bands };
    }
}
