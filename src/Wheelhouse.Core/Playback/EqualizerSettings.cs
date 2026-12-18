namespace Wheelhouse.Core.Playback;

/// <summary>One equalizer setting: a preamp and 10 bands, each −12 to +12 dB in 0.5 dB steps. Immutable.</summary>
public sealed class EqualizerSettings
{
    public const int BandCount = 10;
    public const double MaxDb = 12;

    /// <summary>One octave wide (the usual graphic-equalizer width).</summary>
    public const double Q = 1.41;

    /// <summary>The bands' centre frequencies in Hz.</summary>
    public static readonly IReadOnlyList<double> Frequencies = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    /// <summary>The bands' labels, as shown under the sliders.</summary>
    public static readonly IReadOnlyList<string> Labels = ["32", "64", "125", "250", "500", "1K", "2K", "4K", "8K", "16K"];

    public EqualizerSettings(double preamp, IReadOnlyList<double> bands)
    {
        Preamp = Clean(preamp);
        Bands = bands.Count == BandCount ? bands.Select(Clean).ToArray() : new double[BandCount];
    }

    public static EqualizerSettings Flat { get; } = new(0, new double[BandCount]);

    public double Preamp { get; }
    public IReadOnlyList<double> Bands { get; }

    /// <summary>Preamp and every band 0 dB. A plain loop: the audio thread asks this.</summary>
    public bool IsFlat
    {
        get
        {
            if (Preamp != 0) return false;
            for (var b = 0; b < Bands.Count; b++) if (Bands[b] != 0) return false;
            return true;
        }
    }

    public bool SameAs(EqualizerSettings? other) =>
        other is not null && other.Preamp == Preamp && other.Bands.SequenceEqual(Bands);

    public EqualizerSettings WithPreamp(double preamp) => new(preamp, Bands);

    public EqualizerSettings WithBand(int band, double db)
    {
        var bands = Bands.ToArray();
        bands[band] = db;
        return new EqualizerSettings(Preamp, bands);
    }

    /// <summary>Within ±12 dB, rounded to 0.5 dB; not-a-number = 0.</summary>
    public static double Clean(double db)
    {
        if (!double.IsFinite(db)) return 0;
        var v = Math.Round(Math.Clamp(db, -MaxDb, MaxDb) * 2, MidpointRounding.AwayFromZero) / 2;
        return v == 0 ? 0 : v;   // no −0
    }
}

/// <summary>A named setting as saved in settings.json (averyislost's own presets) and in the built-in list.</summary>
public sealed class EqualizerPreset
{
    public string Name { get; set; } = "";
    public double Preamp { get; set; }
    public double[] Bands { get; set; } = new double[EqualizerSettings.BandCount];

    public EqualizerSettings ToSettings() => new(Preamp, Bands ?? []);

    public static EqualizerPreset From(string name, EqualizerSettings s) => new() { Name = name, Preamp = s.Preamp, Bands = s.Bands.ToArray() };
}

/// <summary>
/// What the player is told: the main setting (null = the equalizer is Off) and the settings of songs that have their own
/// preset, by song id (only the playing and next songs need to be in it). Immutable; a new plan replaces the old one.
/// </summary>
public sealed class EqualizerPlan
{
    public EqualizerPlan(EqualizerSettings? main, IReadOnlyDictionary<long, EqualizerSettings>? songs = null)
    {
        Main = main;
        // A copy, so a dictionary changed later by whoever made the plan can't change it under the audio thread.
        Songs = songs is null ? new Dictionary<long, EqualizerSettings>() : new Dictionary<long, EqualizerSettings>(songs);
    }

    public static EqualizerPlan Off { get; } = new(null);

    public EqualizerSettings? Main { get; }
    public IReadOnlyDictionary<long, EqualizerSettings> Songs { get; }

    /// <summary>The setting for a song; null = no equalizer (Off).</summary>
    public EqualizerSettings? For(long trackId) =>
        Main is null ? null : Songs.TryGetValue(trackId, out var own) ? own : Main;

    public bool SameAs(EqualizerPlan other) =>
        (Main?.SameAs(other.Main) ?? other.Main is null)
        && Songs.Count == other.Songs.Count
        && Songs.All(kv => other.Songs.TryGetValue(kv.Key, out var o) && o.SameAs(kv.Value));
}
