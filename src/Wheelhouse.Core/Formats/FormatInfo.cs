using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Formats;

/// <summary>What the iPod will receive for a given source file.</summary>
public enum IpodAction
{
    /// <summary>Already playable: copied as-is (MP3, AAC, ALAC, WAV, AIFF within limits).</summary>
    Copy,
    /// <summary>Lossless source converted bit-perfect to ALAC.</summary>
    ToAlac,
    /// <summary>Lossless source above 16-bit/48 kHz, downsampled then converted to ALAC.</summary>
    ToAlacDownsampled,
    /// <summary>Lossy format the iPod can't play (Ogg, Opus, WMA): converted to AAC at the source bitrate.</summary>
    ToAac,
    /// <summary>Raw AAC (ADTS .aac) the iPod can't play as it is: the same audio is put into an .m4a container, no quality loss.</summary>
    Rewrap,
    /// <summary>Unknown, unreadable or copy-protected.</summary>
    Unsupported,
}

public readonly record struct IpodPlan(IpodAction Action, AudioFormat TargetFormat, int TargetBitrate, string Label);

public static class FormatInfo
{
    public static readonly IReadOnlySet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".m4b", ".m4p", ".mp4", ".aac", ".flac", ".wav", ".aif", ".aiff", ".aifc", ".ogg", ".oga", ".opus", ".wma",
    };

    public static bool IsAudioFile(string path) => AudioExtensions.Contains(Path.GetExtension(path));

    public static string ShortName(AudioFormat f) => f switch
    {
        AudioFormat.Mp3 => "MP3",
        AudioFormat.Aac => "AAC",
        AudioFormat.Alac => "ALAC",
        AudioFormat.Flac => "FLAC",
        AudioFormat.Wav => "WAV",
        AudioFormat.Aiff => "AIFF",
        AudioFormat.Ogg => "Ogg",
        AudioFormat.Opus => "Opus",
        AudioFormat.Wma => "WMA",
        _ => "Unknown",
    };

    public static bool IsLossless(AudioFormat f) => f is AudioFormat.Alac or AudioFormat.Flac or AudioFormat.Wav or AudioFormat.Aiff;

    /// <summary>"FLAC 16/44.1", "MP3 320", "AAC 256", "ALAC 24/96".</summary>
    public static string Describe(Track t)
    {
        var name = ShortName(t.Format);
        if (IsLossless(t.Format))
        {
            var bits = t.BitsPerSample > 0 ? t.BitsPerSample : 16;
            return t.SampleRate > 0 ? $"{name} {bits}/{FormatKhz(t.SampleRate)}" : name;
        }
        return t.Bitrate > 0 ? $"{name} {t.Bitrate}" : name;
    }

    /// <summary>
    /// The conversion rules from the design: lossless → ALAC (downsampled above 16-bit/48 kHz),
    /// MP3/AAC copied untouched, other lossy formats → AAC at the source bitrate (never higher, capped at 320).
    /// </summary>
    public static IpodPlan PlanForIpod(Track t)
    {
        switch (t.Format)
        {
            case AudioFormat.Mp3:
                return new IpodPlan(IpodAction.Copy, AudioFormat.Mp3, t.Bitrate, "MP3");
            case AudioFormat.Aac:
                var aacExt = Path.GetExtension(t.Path).ToLowerInvariant();
                if (aacExt == ".m4p") return new IpodPlan(IpodAction.Unsupported, AudioFormat.Unknown, 0, "Copy-protected (DRM)");
                if (aacExt == ".aac") return new IpodPlan(IpodAction.Rewrap, AudioFormat.Aac, t.Bitrate, "AAC (repackaged)");
                return new IpodPlan(IpodAction.Copy, AudioFormat.Aac, t.Bitrate, "AAC");
            case AudioFormat.Alac or AudioFormat.Flac or AudioFormat.Wav or AudioFormat.Aiff:
                var tooBig = t.BitsPerSample > 16 || t.SampleRate > 48000;
                if (t.Format == AudioFormat.Alac && !tooBig)
                    return Path.GetExtension(t.Path).Equals(".m4a", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(t.Path).Length == 0
                        ? new IpodPlan(IpodAction.Copy, AudioFormat.Alac, 0, "ALAC")
                        : new IpodPlan(IpodAction.Rewrap, AudioFormat.Alac, 0, "ALAC (repackaged)");
                return tooBig
                    ? new IpodPlan(IpodAction.ToAlacDownsampled, AudioFormat.Alac, 0, "ALAC 16/" + FormatKhz(DownsampleTarget(t.SampleRate)))
                    : new IpodPlan(IpodAction.ToAlac, AudioFormat.Alac, 0, "ALAC");
            case AudioFormat.Ogg or AudioFormat.Opus or AudioFormat.Wma:
                var rate = MatchAacBitrate(t.Bitrate);
                return new IpodPlan(IpodAction.ToAac, AudioFormat.Aac, rate, $"AAC {rate}");
            default:
                return new IpodPlan(IpodAction.Unsupported, AudioFormat.Unknown, 0, "Not supported");
        }
    }

    /// <summary>True for DRM-protected files (.m4p) the iPod can't play from a Wheelhouse-managed library.</summary>
    public static bool IsCopyProtected(Track t) => Path.GetExtension(t.Path).Equals(".m4p", StringComparison.OrdinalIgnoreCase);

    /// <summary>The file extensions the iPod classic plays for each encoding (lowercase, with the dot).</summary>
    public static IReadOnlyList<string> IpodExtensions(AudioFormat f) => f switch
    {
        AudioFormat.Mp3 => new[] { ".mp3" },
        AudioFormat.Aac => new[] { ".m4a", ".m4b", ".mp4" },
        AudioFormat.Alac => new[] { ".m4a" },
        AudioFormat.Wav => new[] { ".wav" },
        AudioFormat.Aiff => new[] { ".aif", ".aiff" },
        _ => Array.Empty<string>(),
    };

    /// <summary>Rounds a source bitrate to the nearest standard AAC bitrate at or below it (min 96, max 320).</summary>
    public static int MatchAacBitrate(int sourceKbps)
    {
        int[] steps = { 96, 112, 128, 160, 192, 224, 256, 320 };
        if (sourceKbps <= 0) return 192;
        var pick = steps[0];
        foreach (var s in steps)
            if (s <= sourceKbps + 8) pick = s; // small tolerance: VBR files report e.g. 252 for a 256 encode
        return pick;
    }

    /// <summary>96/192 kHz → 48 kHz; 88.2/176.4 kHz → 44.1 kHz; anything at or below 48 kHz stays.</summary>
    public static int DownsampleTarget(int sampleRate) =>
        sampleRate <= 48000 ? (sampleRate > 0 ? sampleRate : 44100) : (sampleRate % 48000 == 0 ? 48000 : 44100);

    private static string FormatKhz(int hz) => (hz % 1000 == 0) ? (hz / 1000).ToString() : (hz / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
}
