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
        Mp4Gapless(t);
        Mp3Gapless(t);
    }

    private static byte[] Box(string type, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        return [.. U32((uint)(8 + body.Length)), .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
    }

    private static byte[] U32(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    /// <summary>Gapless values from a hand-made moov: mvhd, then trak → edts/elst and mdia → mdhd, hdlr, minf/stbl/stts.</summary>
    private static void Mp4Gapless(Check t)
    {
        static byte[] Header(string type, uint timescale) => Box(type, [0, 0, 0, 0], U32(0), U32(0), U32(timescale), U32(0));
        static byte[] Hdlr(string kind) => Box("hdlr", [0, 0, 0, 0], U32(0), System.Text.Encoding.ASCII.GetBytes(kind), new byte[13]);
        static byte[] Stts(params (uint N, uint Delta)[] e) =>
            Box("stts", [[0, 0, 0, 0], U32((uint)e.Length), .. e.Select(x => U32(x.N).Concat(U32(x.Delta)).ToArray())]);
        static byte[] Elst(params (uint Duration, int MediaTime)[] e) =>
            Box("elst", [[0, 0, 0, 0], U32((uint)e.Length),
                .. e.Select(x => U32(x.Duration).Concat(U32((uint)x.MediaTime)).Concat(new byte[] { 0, 1, 0, 0 }).ToArray())]);
        static byte[] Trak(byte[]? edts, byte[] stts, string kind = "soun", uint mediaScale = 44100) =>
            Box("trak", edts is null ? Array.Empty<byte>() : Box("edts", edts),
                Box("mdia", Header("mdhd", mediaScale), Hdlr(kind), Box("minf", Box("stbl", stts))));
        static byte[] Moov(uint movieScale, params byte[][] traks) => [.. Header("mvhd", movieScale), .. traks.SelectMany(x => x)];
        static Wheelhouse.Core.Conversion.GaplessValues P(byte[] moov) => Wheelhouse.Core.Conversion.Mp4AudioInfo.Parse(moov);
        static Wheelhouse.Core.Conversion.GaplessValues G(uint pre, ulong count, uint post) => new(pre, count, post);
        var none = Wheelhouse.Core.Conversion.GaplessValues.None;

        var aac = Moov(44100, Trak(Elst((441000, 1024)), Stts((432, 1024))));
        t.Equal("mp4 gapless: AAC (elst 441000 from 1024, stts 432 × 1024)", G(1024, 441000, 344), P(aac));
        t.Equal("mp4 gapless: no edit list = the whole stts, no gaps (ALAC)", G(0, 441000, 0), P(Moov(44100, Trak(null, Stts((107, 4096), (1, 2728))))));
        t.Equal("mp4 gapless: segment duration in a 1000/s movie timescale is scaled",
            G(1024, 441000, 344), P(Moov(1000, Trak(Elst((10000, 1024)), Stts((432, 1024))))));
        t.Equal("mp4 gapless: an empty edit first is skipped", G(1024, 441000, 344),
            P(Moov(44100, Trak(Elst((500, -1), (441000, 1024)), Stts((432, 1024))))));
        t.Equal("mp4 gapless: a video track first is passed over", G(1024, 441000, 344),
            P(Moov(44100, Trak(null, Stts((1, 1)), "vide"), Trak(Elst((441000, 1024)), Stts((432, 1024))))));

        // Malformed: all 0, no overflow, no endless loop.
        t.Equal("mp4 gapless: no mvhd", none, P(Trak(Elst((441000, 1024)), Stts((432, 1024)))));
        t.Equal("mp4 gapless: no sound track", none, P(Moov(44100, Trak(null, Stts((432, 1024)), "vide"))));
        t.Equal("mp4 gapless: edit longer than the audio", none, P(Moov(44100, Trak(Elst((442000, 1024)), Stts((432, 1024))))));
        t.Equal("mp4 gapless: only empty edits", none, P(Moov(44100, Trak(Elst((500, -1)), Stts((432, 1024))))));
        t.Equal("mp4 gapless: timescale 0", none, P(Moov(44100, Trak(Elst((441000, 1024)), Stts((432, 1024)), mediaScale: 0))));
        t.Equal("mp4 gapless: cut off", none, P(aac[..(aac.Length - 6)]));
        var lyingStts = Box("stts", [0, 0, 0, 0], U32(0xFFFFFFFF), U32(432), U32(1024));
        t.Equal("mp4 gapless: stts entry count past its end", none, P(Moov(44100, Trak(Elst((441000, 1024)), lyingStts))));
        t.Equal("mp4 gapless: stts total overflowing 64 bits", none,
            P(Moov(44100, Trak(null, Stts((0xFFFFFFFF, 0xFFFFFFFF), (0xFFFFFFFF, 0xFFFFFFFF), (2, 1))))));
        var lyingElst = Box("elst", [0, 0, 0, 0], U32(0x7FFFFFFF), U32(441000), U32(1024));
        t.Equal("mp4 gapless: elst entry count past its end", none, P(Moov(44100, Trak(lyingElst, Stts((432, 1024))))));
        t.Equal("mp4 gapless: elst version 2", none,
            P(Moov(44100, Trak(Box("elst", [2, 0, 0, 0], U32(1), U32(441000), U32(1024), [0, 1, 0, 0]), Stts((432, 1024))))));
        var huge = BitConverter.GetBytes(long.MaxValue - 15); Array.Reverse(huge);
        t.Equal("mp4 gapless: a huge 64-bit box size", none,
            P([.. Header("mvhd", 44100), 0, 0, 0, 1, .. System.Text.Encoding.ASCII.GetBytes("trak"), .. huge, 0, 0, 0, 0]));
        t.Equal("mp4 gapless: a size-0 box inside", none,
            P(Moov(44100, Box("trak", [0, 0, 0, 0, .. System.Text.Encoding.ASCII.GetBytes("mdia"), .. new byte[40]]))));
        var random = new byte[4096]; new Random(14).NextBytes(random);
        t.Equal("mp4 gapless: random bytes", none, P(random));
        t.Equal("mp4 gapless: empty", none, P([]));
        t.Equal("mp4 gapless: a missing file", none, Wheelhouse.Core.Conversion.Mp4AudioInfo.Read(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid() + ".m4a")));
    }

    /// <summary>Gapless values from a hand-made MP3 Info frame with a LAME tag (MPEG-1 Layer III, 128 kbps, 44.1 kHz).</summary>
    private static void Mp3Gapless(Check t)
    {
        // delay 576, padding 1000, 230 frames → 230 × 1152 − 576 − 1000 = 263384; pregap 576 + 529; postgap 1000 − 529.
        static byte[] Frame(uint flags = 0x0F, string id = "Info", string encoder = "LAME3.100", int delay = 576, int padding = 1000,
            uint frames = 230, byte mode = 0x40)
        {
            var f = new byte[417];
            f[0] = 0xFF; f[1] = 0xFB; f[2] = 0x90; f[3] = mode;
            var p = (mode >> 6) == 3 ? 4 + 17 : 4 + 32;
            System.Text.Encoding.ASCII.GetBytes(id).CopyTo(f, p);
            U32(flags).CopyTo(f, p + 4);
            p += 8;
            U32(frames).CopyTo(f, p); p += 4;
            if ((flags & 2) != 0) { U32(417 * frames).CopyTo(f, p); p += 4; }
            if ((flags & 4) != 0) p += 100;
            if ((flags & 8) != 0) p += 4;
            System.Text.Encoding.ASCII.GetBytes(encoder.PadRight(9)[..9]).CopyTo(f, p);
            f[p + 21] = (byte)(delay >> 4);
            f[p + 22] = (byte)(((delay & 0xF) << 4) | (padding >> 8));
            f[p + 23] = (byte)padding;
            return f;
        }
        static byte[] Id3(int size, byte flags = 0) =>
            [.. "ID3"u8, 3, 0, flags, (byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F), .. new byte[size]];
        static Wheelhouse.Core.Conversion.GaplessValues P(byte[] data) => Wheelhouse.Core.Conversion.Mp3GaplessInfo.Parse(data);
        var expected = new Wheelhouse.Core.Conversion.GaplessValues(1105, 263384, 471);
        var none = Wheelhouse.Core.Conversion.GaplessValues.None;
        byte[] next = [0xFF, 0xFB, 0x90, 0x40, .. new byte[413]];

        t.Equal("mp3 gapless: Info frame + LAME tag", expected, P([.. Frame(), .. next]));
        t.Equal("mp3 gapless: after an ID3v2 tag", expected, P([.. Id3(300), .. Frame(), .. next]));
        t.Equal("mp3 gapless: after two ID3v2 tags, one with a footer", expected, P([.. Id3(20, 0x10), .. new byte[10], .. Id3(40), .. Frame()]));
        t.Equal("mp3 gapless: Xing with only a frame count", expected, P(Frame(flags: 1, id: "Xing")));
        t.Equal("mp3 gapless: Lavc encoder name", expected, P(Frame(encoder: "Lavc61.19")));
        t.Equal("mp3 gapless: padding under 529 gives postgap 0", new Wheelhouse.Core.Conversion.GaplessValues(1105, 264960 - 576 - 100, 0),
            P(Frame(padding: 100)));
        t.Equal("mp3 gapless: mono (Xing at 21)", expected, P(Frame(mode: 0xC0)));

        t.Equal("mp3 gapless: no Xing/Info", none, P(Frame(id: "XXXX")));
        t.Equal("mp3 gapless: no frame count", none, P(Frame(flags: 0x0E)));
        t.Equal("mp3 gapless: no LAME tag (zeros)", none, P(Frame(encoder: "\0\0\0\0\0\0\0\0\0")));
        t.Equal("mp3 gapless: delay + padding over the whole length", none, P(Frame(frames: 1, delay: 1000, padding: 1000)));
        t.Equal("mp3 gapless: frame cut off before the LAME tag", none, P(Frame()[..150]));
        t.Equal("mp3 gapless: first frame is plain audio", none, P([.. next, .. Frame()]));
        t.Equal("mp3 gapless: ID3v2 size not syncsafe", none, P([.. "ID3"u8, 3, 0, 0, 0, 0, 0x80, 0, .. Frame()]));
        t.Equal("mp3 gapless: ID3v2 larger than the data", none, P([.. "ID3"u8, 3, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F, .. Frame()]));
        t.Equal("mp3 gapless: reserved MPEG version", none, P([0xFF, 0xEB, 0x90, 0x40, .. Frame()[4..]]));
        var random = new byte[4096]; new Random(14).NextBytes(random);
        t.Equal("mp3 gapless: random bytes", none, P(random));
        t.Equal("mp3 gapless: empty", none, P([]));
        t.Equal("mp3 gapless: a missing file", none, Wheelhouse.Core.Conversion.Mp3GaplessInfo.Read(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid() + ".mp3")));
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

    private static string P(Track s, IpodFormatChoice c = IpodFormatChoice.Alac)
    {
        var p = FormatInfo.PlanForIpod(s, c);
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
        t.Equal("rules: MP3 320 shrunk to AAC 256", "ToAac Aac 256 aac256", P(mp3, IpodFormatChoice.Aac256));
        t.Equal("rules: MP3 128 never grown", "Copy Mp3 128 copy", P(mp3low, IpodFormatChoice.Aac256));
        t.Equal("rules: AAC 256 at AAC 256 kept (tolerance)", "Copy Aac 256 copy", P(aac, IpodFormatChoice.Aac256));
        t.Equal("rules: MP3 kept for the ALAC choice", "Copy Mp3 320 copy", P(mp3, IpodFormatChoice.Alac));
        t.Equal("rules: ADTS 128 repackaged under AAC 256", "Rewrap Aac 128 copy", P(adts, IpodFormatChoice.Aac256));
        t.Equal("rules: Ogg 192 capped at AAC 128", "ToAac Aac 128 aac128", P(ogg, IpodFormatChoice.Aac128));
        t.Equal("rules: Ogg 192 under AAC 256 stays 192", "ToAac Aac 192 aac192", P(ogg, IpodFormatChoice.Aac256));
        t.Equal("rules: Ogg under MP3 320 → MP3 192", "ToMp3 Mp3 192 mp3192", P(ogg, IpodFormatChoice.Mp3320));
        // The edges of "same bitrate", and why a song stays as it is.
        string K(AudioFormat f, int kbps, IpodFormatChoice c) => FormatInfo.KeptAs(Song(f, f == AudioFormat.Mp3 ? ".mp3" : ".m4a", kbps: kbps), c).ToString();
        t.Equal("kept: MP3 265 at AAC 256 is converted", "ToAac Aac 256 aac256", P(Song(AudioFormat.Mp3, ".mp3", kbps: 265), IpodFormatChoice.Aac256));
        t.Equal("kept: so it has no reason to stay", "None", K(AudioFormat.Mp3, 265, IpodFormatChoice.Aac256));
        t.Equal("kept: MP3 264 is the same quality", "SameQuality", K(AudioFormat.Mp3, 264, IpodFormatChoice.Aac256));
        t.Equal("kept: MP3 248 is the same quality", "SameQuality", K(AudioFormat.Mp3, 248, IpodFormatChoice.Aac256));
        t.Equal("kept: MP3 247 is lower", "Lower", K(AudioFormat.Mp3, 247, IpodFormatChoice.Aac256));
        t.Equal("kept: AAC 256 already is the target", "None", K(AudioFormat.Aac, 256, IpodFormatChoice.Aac256));
        t.Equal("kept: AAC 192 is lower", "Lower", K(AudioFormat.Aac, 192, IpodFormatChoice.Aac256));
        t.Equal("kept: AAC 320 at MP3 320 is the same quality", "SameQuality", K(AudioFormat.Aac, 320, IpodFormatChoice.Mp3320));
        t.Equal("kept: any MP3 is lower than ALAC", "Lower", K(AudioFormat.Mp3, 320, IpodFormatChoice.Alac));
        t.Equal("kept: an unknown bitrate gives no reason", "None", K(AudioFormat.Mp3, 0, IpodFormatChoice.Aac256));
        t.Equal("kept: FLAC is converted", "None", FormatInfo.KeptAs(flac, IpodFormatChoice.Aac256).ToString());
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
