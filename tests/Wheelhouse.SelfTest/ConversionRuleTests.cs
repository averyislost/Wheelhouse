using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.SelfTest;

/// <summary>Format choices and conversion rules (spec 2026-12-10-format-conversion-design.md).</summary>
public static class ConversionRuleTests
{
    public static void Run(Check t)
    {
        Choices(t);
        Rules(t);
        Estimates(t);
        Arguments(t);
        AlacBlock(t);
    }

    /// <summary>The ALAC settings block parser on hand-made boxes (moov contents → … → 'alac' entry → 'alac' box).</summary>
    private static void AlacBlock(Check t)
    {
        static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(p => p).ToArray();
            var size = BitConverter.GetBytes(8 + body.Length); Array.Reverse(size);
            return [.. size, .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
        }
        byte[] config = [0, 0, 0, 0, /* frameLength */ 0, 0, 0x10, 0, /* compat */ 0, /* bits */ 16, 40, 10, 14, /* ch */ 2,
            0, 255, 0, 0, 0, 0, 0, 0, 0, 0, /* rate 96000 */ 0, 1, 0x77, 0];
        var entryHead = new byte[28]; entryHead[7] = 1; entryHead[17] = 2; entryHead[19] = 16; entryHead[24] = 0xBB; entryHead[25] = 0x80;
        var stsd = Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1], Box("alac", entryHead, Box("alac", config)));
        var moov = Box("trak", Box("mdia", Box("minf", Box("stbl", stsd))));
        t.Equal("ALAC block: 16-bit 96 kHz read from the settings block", (16, 96000), Wheelhouse.Core.Tags.AlacConfig.Parse(moov));
        t.Equal("ALAC block: none = (0, 0)", (0, 0), Wheelhouse.Core.Tags.AlacConfig.Parse(Box("trak", Box("mdia"))));

        // Malformed files: no overflow, no endless loop, just (0, 0).
        var huge = BitConverter.GetBytes(long.MaxValue - 15); Array.Reverse(huge);
        byte[] hugeBox = [0, 0, 0, 1, .. System.Text.Encoding.ASCII.GetBytes("trak"), .. huge, 0, 0, 0, 0];
        t.Equal("ALAC block: a huge 64-bit box size gives (0, 0)", (0, 0), Wheelhouse.Core.Tags.AlacConfig.Parse(hugeBox));
        var truncated = moov[..(moov.Length - 20)];
        t.Equal("ALAC block: a cut-off stsd gives (0, 0)", (0, 0), Wheelhouse.Core.Tags.AlacConfig.Parse(truncated));
        var shortStsd = Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1], Box("alac", entryHead, Box("alac", config[..19])));
        t.Equal("ALAC block: a settings box under 28 bytes gives (0, 0)", (0, 0),
            Wheelhouse.Core.Tags.AlacConfig.Parse(Box("trak", Box("mdia", Box("minf", Box("stbl", shortStsd))))));
        byte[] zeroSize = [.. Box("trak", [0, 0, 0, 0, .. System.Text.Encoding.ASCII.GetBytes("mdia"), .. new byte[40]])];
        t.Equal("ALAC block: a size-0 box inside gives (0, 0)", (0, 0), Wheelhouse.Core.Tags.AlacConfig.Parse(zeroSize));
    }

    private static string A(Track s, IpodFormatChoice c = IpodFormatChoice.Alac, bool cover = true) =>
        string.Join(" ", Wheelhouse.Core.Conversion.FfmpegArguments.For(s, FormatInfo.PlanForIpod(s, c), "in", "out", cover));

    private static void Arguments(Check t)
    {
        const string head = "-hide_banner -nostdin -loglevel error -y -i in -map 0:a:0";
        const string tail = "-map_metadata 0";
        var flac = Song(AudioFormat.Flac, ".flac", bits: 16);
        var flac24 = Song(AudioFormat.Flac, ".flac", bits: 24, rate: 96000);
        var adts = Song(AudioFormat.Aac, ".aac", kbps: 128);
        var surround = Song(AudioFormat.Flac, ".flac", bits: 16); surround.Channels = 6;
        t.Equal("ffmpeg: FLAC → ALAC",
            $"{head} -map 0:v:0? -c:v copy -disposition:v:0 attached_pic {tail} -c:a alac -sample_fmt s16p -ar 44100 -movie_timescale 44100 -f mp4 out", A(flac));
        t.Equal("ffmpeg: 24/96 → ALAC 16/48 with dither",
            $"{head} -map 0:v:0? -c:v copy -disposition:v:0 attached_pic {tail} -c:a alac -af aresample=out_sample_rate=48000:out_sample_fmt=s16p:dither_method=triangular -ar 48000 -movie_timescale 48000 -f mp4 out", A(flac24));
        t.Equal("ffmpeg: FLAC → AAC 256",
            $"{head} -map 0:v:0? -c:v copy -disposition:v:0 attached_pic {tail} -c:a aac -b:a 256k -ar 44100 -movie_timescale 44100 -f mp4 out", A(flac, IpodFormatChoice.Aac256));
        t.Equal("ffmpeg: FLAC → MP3 192",
            $"{head} -map 0:v:0? -c:v copy -disposition:v:0 attached_pic {tail} -c:a libmp3lame -b:a 192k -ar 44100 -id3v2_version 3 -write_xing 1 -f mp3 out", A(flac, IpodFormatChoice.Mp3192));
        t.Equal("ffmpeg: ADTS repackaged",
            $"{head} {tail} -c:a copy -bsf:a aac_adtstoasc -movie_timescale 44100 -f mp4 out", A(adts));
        t.Equal("ffmpeg: no cover", $"{head} {tail} -c:a alac -sample_fmt s16p -ar 44100 -movie_timescale 44100 -f mp4 out", A(flac, cover: false));
        t.True("ffmpeg: surround → stereo", A(surround).Contains(" -ac 2 "));
        t.Equal("convert: length tolerance for a short song", 100L, Wheelhouse.Core.Conversion.FfmpegConverter.LengthTolerance(5_000));
        t.Equal("convert: length tolerance for a 10-minute song", 3000L, Wheelhouse.Core.Conversion.FfmpegConverter.LengthTolerance(600_000));
        t.True("ffmpeg: Ogg/Opus tags come from the audio stream",
            A(Song(AudioFormat.Opus, ".opus", kbps: 160)).Contains(" -map_metadata 0 -map_metadata 0:s:a:0 ")
            && !A(flac).Contains("0:s:a:0"));
    }

    private static void Choices(Check t)
    {
        t.Equal("choices: 9 in quality order", "alac,aac320,mp3320,aac256,mp3256,aac192,mp3192,aac128,mp3128",
            string.Join(",", IpodFormatChoices.ByQuality.Select(IpodFormatChoices.Key)));
        t.Equal("choices: drop-down order", "alac,aac320,aac256,aac192,aac128,mp3320,mp3256,mp3192,mp3128",
            string.Join(",", IpodFormatChoices.Offered.Select(IpodFormatChoices.Key)));
        t.True("choices: AAC beats MP3 at the same bitrate",
            IpodFormatChoices.Rank(IpodFormatChoice.Aac256) > IpodFormatChoices.Rank(IpodFormatChoice.Mp3256));
        t.True("choices: MP3 320 beats AAC 256",
            IpodFormatChoices.Rank(IpodFormatChoice.Mp3320) > IpodFormatChoices.Rank(IpodFormatChoice.Aac256));
        t.True("choices: ALAC is best", IpodFormatChoices.ByQuality[0] == IpodFormatChoice.Alac);
        t.Equal("choices: label ALAC", "ALAC – lossless", IpodFormatChoices.Label(IpodFormatChoice.Alac));
        t.Equal("choices: label AAC 256", "AAC 256 kbps", IpodFormatChoices.Label(IpodFormatChoice.Aac256));
        t.Equal("choices: label MP3 128", "MP3 128 kbps", IpodFormatChoices.Label(IpodFormatChoice.Mp3128));
        t.Equal("choices: kbps", 192, IpodFormatChoices.Kbps(IpodFormatChoice.Mp3192));
        t.Equal("choices: ALAC kbps", 0, IpodFormatChoices.Kbps(IpodFormatChoice.Alac));
        foreach (var c in IpodFormatChoices.Offered)
            t.Equal($"choices: key round trip {c}", c, IpodFormatChoices.Parse(IpodFormatChoices.Key(c)));
        t.Equal("choices: unknown key = ALAC", IpodFormatChoice.Alac, IpodFormatChoices.Parse("nonsense"));
        t.Equal("choices: null key = ALAC", IpodFormatChoice.Alac, IpodFormatChoices.Parse(null));
        t.Equal("choices: best of two", IpodFormatChoice.Aac256,
            IpodFormatChoices.Best(IpodFormatChoice.Mp3256, IpodFormatChoice.Aac256));
    }

    private static Track Song(AudioFormat f, string ext, int kbps = 0, int bits = 0, int rate = 44100) => new()
    {
        Path = @"C:\m\song" + ext, Format = f, Bitrate = kbps, BitsPerSample = bits, SampleRate = rate,
        Channels = 2, DurationMs = 200_000, FileSize = 10_000_000,
    };

    private static string P(Track s, IpodFormatChoice c = IpodFormatChoice.Alac, bool shrink = false)
    {
        var p = FormatInfo.PlanForIpod(s, c, shrink);
        return $"{p.Action} {p.TargetFormat} {p.TargetBitrate} {FormatInfo.SentAsKey(p)}";
    }

    private static void Rules(Check t)
    {
        var flac = Song(AudioFormat.Flac, ".flac", bits: 16);
        var flac24 = Song(AudioFormat.Flac, ".flac", bits: 24, rate: 96000);
        var alacM4a = Song(AudioFormat.Alac, ".m4a", bits: 16);
        var mp3 = Song(AudioFormat.Mp3, ".mp3", kbps: 320);
        var mp3low = Song(AudioFormat.Mp3, ".mp3", kbps: 128);
        var aac = Song(AudioFormat.Aac, ".m4a", kbps: 256);
        var adts = Song(AudioFormat.Aac, ".aac", kbps: 128);
        var ogg = Song(AudioFormat.Ogg, ".ogg", kbps: 192);
        var wav = Song(AudioFormat.Wav, ".wav", bits: 16);

        // Default (ALAC): unchanged from before this feature.
        t.Equal("rules: FLAC → ALAC", "ToAlac Alac 0 alac", P(flac));
        t.Equal("rules: 24/96 FLAC → ALAC 16", "ToAlacDownsampled Alac 0 alac16", P(flac24));
        t.Equal("rules: ALAC m4a copied", "Copy Alac 0 copy", P(alacM4a));
        t.Equal("rules: MP3 copied", "Copy Mp3 320 copy", P(mp3));
        t.Equal("rules: AAC copied", "Copy Aac 256 copy", P(aac));
        t.Equal("rules: ADTS repackaged", "Rewrap Aac 128 copy", P(adts));
        t.Equal("rules: Ogg → AAC 192", "ToAac Aac 192 aac192", P(ogg));
        t.Equal("rules: WAV → ALAC", "ToAlac Alac 0 alac", P(wav));
        t.Equal("rules: one-argument call = ALAC", P(flac24), $"{FormatInfo.PlanForIpod(flac24).Action} Alac 0 alac16");

        // A lossy choice.
        t.Equal("rules: FLAC → AAC 256", "ToAac Aac 256 aac256", P(flac, IpodFormatChoice.Aac256));
        t.Equal("rules: 24/96 FLAC → MP3 192", "ToMp3 Mp3 192 mp3192", P(flac24, IpodFormatChoice.Mp3192));
        t.Equal("rules: ALAC m4a → AAC 128", "ToAac Aac 128 aac128", P(alacM4a, IpodFormatChoice.Aac128));
        t.Equal("rules: MP3 320 kept without shrink", "Copy Mp3 320 copy", P(mp3, IpodFormatChoice.Aac256));
        t.Equal("rules: MP3 320 shrunk to AAC 256", "ToAac Aac 256 aac256", P(mp3, IpodFormatChoice.Aac256, shrink: true));
        t.Equal("rules: MP3 128 never grown", "Copy Mp3 128 copy", P(mp3low, IpodFormatChoice.Aac256, shrink: true));
        t.Equal("rules: AAC 256 at AAC 256 kept (tolerance)", "Copy Aac 256 copy", P(aac, IpodFormatChoice.Aac256, shrink: true));
        t.Equal("rules: shrink ignored for ALAC choice", "Copy Mp3 320 copy", P(mp3, IpodFormatChoice.Alac, shrink: true));
        t.Equal("rules: ADTS 128 repackaged under AAC 256", "Rewrap Aac 128 copy", P(adts, IpodFormatChoice.Aac256, shrink: true));
        t.Equal("rules: Ogg 192 capped at AAC 128", "ToAac Aac 128 aac128", P(ogg, IpodFormatChoice.Aac128));
        t.Equal("rules: Ogg 192 under AAC 256 stays 192", "ToAac Aac 192 aac192", P(ogg, IpodFormatChoice.Aac256));
        t.Equal("rules: Ogg under MP3 320 → MP3 192", "ToMp3 Mp3 192 mp3192", P(ogg, IpodFormatChoice.Mp3320));
        t.Equal("rules: DRM refused", "Unsupported Unknown 0 none",
            P(Song(AudioFormat.Aac, ".m4p", kbps: 128), IpodFormatChoice.Aac128));
        t.True("rules: needs conversion", FormatInfo.NeedsConversion(FormatInfo.PlanForIpod(flac))
            && FormatInfo.NeedsConversion(FormatInfo.PlanForIpod(adts)) && !FormatInfo.NeedsConversion(FormatInfo.PlanForIpod(mp3)));
        t.Equal("rules: output extension ALAC", ".m4a", FormatInfo.OutputExtension(FormatInfo.PlanForIpod(flac)));
        t.Equal("rules: output extension MP3", ".mp3", FormatInfo.OutputExtension(FormatInfo.PlanForIpod(flac, IpodFormatChoice.Mp3256)));
    }

    private static void Estimates(Check t)
    {
        var flac = Song(AudioFormat.Flac, ".flac", bits: 16);                 // 10 MB, 200 s
        var flac24 = Song(AudioFormat.Flac, ".flac", bits: 24, rate: 96000);   // 10 MB, 200 s
        var wav = Song(AudioFormat.Wav, ".wav", bits: 16);
        var mp3 = Song(AudioFormat.Mp3, ".mp3", kbps: 320);
        long E(Track s, IpodFormatChoice c = IpodFormatChoice.Alac) => FormatInfo.EstimateIpodBytes(s, FormatInfo.PlanForIpod(s, c));
        t.Equal("estimate: copy = file size", 10_000_000L, E(mp3));
        t.Equal("estimate: FLAC → ALAC ≈ +5%", 10_500_000L, E(flac));
        t.Equal("estimate: 24/96 → 16/48 scales by 16/24 × 48/96", 3_500_000L, E(flac24));
        // 200 s × 44100 × 2 ch × 2 bytes × 0.6
        t.Equal("estimate: WAV → ALAC from PCM", 21_168_000L, E(wav));
        // 200 s × 256 kbps / 8 × 1.01
        t.Equal("estimate: AAC 256", 6_464_000L, E(flac, IpodFormatChoice.Aac256));
        t.Equal("estimate: unsupported = 0", 0L,
            FormatInfo.EstimateIpodBytes(Song(AudioFormat.Aac, ".m4p"), FormatInfo.PlanForIpod(Song(AudioFormat.Aac, ".m4p"))));
    }
}
