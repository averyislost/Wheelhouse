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
    /// <summary>Converted to MP3 (LAME) at <see cref="IpodPlan.TargetBitrate"/>, when an MP3 format is chosen.</summary>
    ToMp3,
    /// <summary>Raw AAC (ADTS .aac) the iPod can't play as it is: the same audio is put into an .m4a container, no quality loss.</summary>
    Rewrap,
    /// <summary>Unknown, unreadable or copy-protected.</summary>
    Unsupported,
}

/// <summary>Why a song stays as it is although another format is the target.</summary>
public enum IpodKept
{
    None,
    /// <summary>Lower quality than the target: converting up makes a file bigger, not better.</summary>
    Lower,
    /// <summary>Same bitrate, other format: converting could make it sound worse.</summary>
    SameQuality,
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
    /// What a song becomes on the iPod with the target format <paramref name="choice"/>: lossless songs and MP3/AAC more
    /// than <see cref="SameBitrateKbps"/> above the target are converted to it; MP3/AAC at or below it are copied as they
    /// are (<see cref="KeptAs"/>); other lossy formats are converted, never above their own bitrate. With ALAC (the
    /// default) lossless songs become ALAC (downsampled above 16-bit/48 kHz) and MP3/AAC are always copied.
    /// </summary>
    public static IpodPlan PlanForIpod(Track t, IpodFormatChoice choice = IpodFormatChoice.Alac)
    {
        var lossyChoice = IpodFormatChoices.IsLossy(choice);
        var n = IpodFormatChoices.Kbps(choice);
        IpodPlan Encode(int kbps) => IpodFormatChoices.IsMp3(choice)
            ? new IpodPlan(IpodAction.ToMp3, AudioFormat.Mp3, kbps, $"MP3 {kbps}")
            : new IpodPlan(IpodAction.ToAac, AudioFormat.Aac, kbps, $"AAC {kbps}");
        bool Shrink(int sourceKbps) => lossyChoice && sourceKbps > n + SameBitrateKbps;

        switch (t.Format)
        {
            case AudioFormat.Mp3:
                return Shrink(t.Bitrate) ? Encode(n) : new IpodPlan(IpodAction.Copy, AudioFormat.Mp3, t.Bitrate, "MP3");
            case AudioFormat.Aac:
                var aacExt = Path.GetExtension(t.Path).ToLowerInvariant();
                if (aacExt == ".m4p") return new IpodPlan(IpodAction.Unsupported, AudioFormat.Unknown, 0, "Copy-protected (DRM)");
                if (Shrink(t.Bitrate)) return Encode(n);
                if (aacExt == ".aac") return new IpodPlan(IpodAction.Rewrap, AudioFormat.Aac, t.Bitrate, "AAC (repackaged)");
                return new IpodPlan(IpodAction.Copy, AudioFormat.Aac, t.Bitrate, "AAC");
            case AudioFormat.Alac or AudioFormat.Flac or AudioFormat.Wav or AudioFormat.Aiff:
                if (lossyChoice) return Encode(n);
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
                if (lossyChoice) rate = Math.Min(rate, n);
                return IpodFormatChoices.IsMp3(choice) ? new IpodPlan(IpodAction.ToMp3, AudioFormat.Mp3, rate, $"MP3 {rate}")
                    : new IpodPlan(IpodAction.ToAac, AudioFormat.Aac, rate, $"AAC {rate}");
            default:
                return new IpodPlan(IpodAction.Unsupported, AudioFormat.Unknown, 0, "Not supported");
        }
    }

    /// <summary>Bitrates this close count as the same (files report e.g. 252 for a 256 encode).</summary>
    public const int SameBitrateKbps = 8;

    /// <summary>
    /// Why an MP3 or AAC song is copied instead of converted to <paramref name="choice"/>: it is below the target (any
    /// MP3/AAC is, when the target is ALAC), or it is the same quality in the other format. None for songs that are
    /// converted, already in the target format, or whose bitrate isn't known.
    /// </summary>
    public static IpodKept KeptAs(Track t, IpodFormatChoice choice)
    {
        if (t.Format is not (AudioFormat.Mp3 or AudioFormat.Aac)) return IpodKept.None;
        if (PlanForIpod(t, choice).Action is not (IpodAction.Copy or IpodAction.Rewrap)) return IpodKept.None;
        if (!IpodFormatChoices.IsLossy(choice)) return IpodKept.Lower;
        if (t.Bitrate <= 0) return IpodKept.None;
        if (t.Bitrate < IpodFormatChoices.Kbps(choice) - SameBitrateKbps) return IpodKept.Lower;
        return IpodFormatChoices.IsMp3(choice) == (t.Format == AudioFormat.Mp3) ? IpodKept.None : IpodKept.SameQuality;
    }

    /// <summary>
    /// About how many bytes a song takes on the iPod after <paramref name="p"/> (spec "Size estimate"). Copies: the file
    /// size. ALAC from FLAC/ALAC: the file size scaled to 16-bit and the target rate, +5%. ALAC from WAV/AIFF: PCM size
    /// (stereo at most) × 0.6. Lossy: duration × bitrate ÷ 8, +1%.
    /// </summary>
    public static long EstimateIpodBytes(Track t, IpodPlan p)
    {
        var seconds = t.DurationMs / 1000.0;
        switch (p.Action)
        {
            case IpodAction.Copy or IpodAction.Rewrap:
                return t.FileSize;
            case IpodAction.ToAlac or IpodAction.ToAlacDownsampled:
                var bits = t.BitsPerSample > 0 ? t.BitsPerSample : 16;
                var rate = t.SampleRate > 0 ? t.SampleRate : 44100;
                var target = DownsampleTarget(rate);
                if (t.Format is AudioFormat.Flac or AudioFormat.Alac)
                    return (long)Math.Round(t.FileSize * (16.0 / Math.Max(bits, 16)) * ((double)target / rate) * 1.05);
                var channels = Math.Clamp(t.Channels, 1, 2);
                return (long)Math.Round(seconds * target * channels * 2 * 0.6);
            case IpodAction.ToAac or IpodAction.ToMp3:
                return (long)Math.Round(seconds * p.TargetBitrate * 1000 / 8 * 1.01);
            default:
                return 0;
        }
    }

    /// <summary>True when the song's audio has to go through the converter (anything but a straight copy).</summary>
    public static bool NeedsConversion(IpodPlan p) => p.Action is not (IpodAction.Copy or IpodAction.Unsupported);

    /// <summary>The converted file's extension: .mp3 for MP3, .m4a for everything else.</summary>
    public static string OutputExtension(IpodPlan p) => p.TargetFormat == AudioFormat.Mp3 ? ".mp3" : ".m4a";

    /// <summary>
    /// How a song was sent, as stored in the device record (<c>IpodSongLink.SentAs</c>): "copy" (same audio, copied or
    /// repackaged), "alac", "alac16" (downsampled), "aac256", "mp3192"; "none" for unsupported.
    /// </summary>
    public static string SentAsKey(IpodPlan p) => p.Action switch
    {
        IpodAction.Copy or IpodAction.Rewrap => "copy",
        IpodAction.ToAlac => "alac",
        IpodAction.ToAlacDownsampled => "alac16",
        IpodAction.ToAac => $"aac{p.TargetBitrate}",
        IpodAction.ToMp3 => $"mp3{p.TargetBitrate}",
        _ => "none",
    };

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
