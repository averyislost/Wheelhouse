using System.Globalization;
using System.Text.RegularExpressions;

namespace Wheelhouse.Core.Tags;

/// <summary>
/// Volume-levelling ("Sound Check") gain for a song, in dB. Ported from iOpenPod's app/media/tags.py
/// (GPL-3.0-or-later): a ReplayGain track gain wins; otherwise the iTunNORM value is converted.
/// </summary>
public static partial class SoundCheck
{
    [GeneratedRegex(@"^[+-]?[0-9]+(?:\.[0-9]+)?\s*(?:dB)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GainText();

    [GeneratedRegex(@"^[0-9a-fA-F]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HexWord();

    /// <summary>The gain in dB, or null when neither tag holds a usable value.</summary>
    public static double? FromTags(string? replayGainTrackGain, string? iTunNorm) =>
        FromReplayGain(replayGainTrackGain) ?? FromITunNorm(iTunNorm);

    /// <summary>A ReplayGain gain text ("-6.5 dB") in dB, or null when it isn't a usable value.</summary>
    public static double? ParseGainDb(string? raw) => FromReplayGain(raw);

    /// <summary>A ReplayGain peak text ("0.988525", 1.0 = full scale), or null when it isn't a usable value.</summary>
    public static double? ParsePeak(string? raw)
    {
        if (raw is null) return null;
        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        return double.IsFinite(value) && value > 0 && value <= 10 ? value : null;
    }

    private static double? FromReplayGain(string? raw)
    {
        if (raw is null) return null;
        raw = raw.Trim();
        if (!GainText().IsMatch(raw)) return null;
        var number = raw.EndsWith("db", StringComparison.OrdinalIgnoreCase) ? raw[..^2].TrimEnd() : raw;
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        if (!double.IsFinite(value) || value < -100 || value > 100) return null;
        var scaled = Math.Round(1000 * Math.Pow(10, -value / 10));
        return scaled > 0 && scaled <= uint.MaxValue ? value : null;
    }

    private static double? FromITunNorm(string? raw)
    {
        if (raw is null) return null;
        var words = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != 10 || !words.All(w => HexWord().IsMatch(w))) return null;
        var energy = Math.Max(Convert.ToUInt32(words[0], 16), Convert.ToUInt32(words[1], 16));
        return energy == 0 ? null : 10 * Math.Log10(1000.0 / energy);
    }
}
