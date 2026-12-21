using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Presentation.Services;

/// <summary>Which equalizer setting each song gets (averyislost's rule: a song's own preset wins while the equalizer is
/// On), and cleaning the saved equalizer settings.</summary>
public static class EqualizerChooser
{
    /// <summary>What the preset list shows when the sliders match no preset.</summary>
    public const string CustomName = "Custom";

    /// <summary>What Get Info shows for a song without a preset.</summary>
    public const string NoneName = "None";

    /// <summary>A name the person can't give a preset: a built-in one, or a word the preset lists use.</summary>
    public static bool IsReserved(string name) =>
        EqualizerPresets.IsBuiltIn(name) || new[] { CustomName, NoneName }.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The plan for the player: Off, or the main setting plus the songs with an existing preset of their own
    /// (never CD songs).</summary>
    public static EqualizerPlan Plan(bool on, EqualizerSettings main, IEnumerable<Track?> songs, IEnumerable<EqualizerPreset>? own)
    {
        if (!on) return EqualizerPlan.Off;
        var ownList = own?.ToList();
        var bySong = new Dictionary<long, EqualizerSettings>();
        foreach (var song in songs)
        {
            if (song is null || CdTracks.IsCd(song.Id)) continue;
            if (EqualizerPresets.Find(song.EqPreset, ownList) is { } preset) bySong[song.Id] = preset.ToSettings();
        }
        return new EqualizerPlan(main, bySong);
    }

    /// <summary>Settings read from a file: values within their limits, own presets with usable names, and a preset name
    /// only when the sliders are at that preset's values.</summary>
    public static void Normalize(AppSettings s)
    {
        var main = s.EqualizerMain;   // cleans preamp and bands (wrong count → flat)
        s.EqualizerPreamp = main.Preamp;
        s.EqualizerBands = main.Bands.ToArray();
        if (s.EqualizerUserPresets is { } list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            s.EqualizerUserPresets = list
                .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
                .Select(p => EqualizerPreset.From(p.Name.Trim(), p.ToSettings()))
                .Where(p => !IsReserved(p.Name) && seen.Add(p.Name))
                .ToList();
        }
        if (EqualizerPresets.Find(s.EqualizerPreset, s.EqualizerUserPresets)?.ToSettings().SameAs(main) != true)
            s.EqualizerPreset = EqualizerPresets.NameFor(main, s.EqualizerUserPresets);
    }
}
