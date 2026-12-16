using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The ffmpeg converter on real (tiny, ffmpeg-made) files. Sources are only read from the media folder; every output
/// goes into a fresh folder under <c>work</c>.
/// </summary>
public static class ConversionMediaTests
{
    private sealed record Case(string File, IpodFormatChoice Choice, bool Shrink, AudioFormat Format, int Bits, int Rate, int Kbps);

    public static void RunMedia(Check t, string mediaRoot, string work)
    {
        Console.WriteLine("Format conversion (ffmpeg):");
        // The one on PATH makes test files (a full build). The one that's tested is WHEELHOUSE_FFMPEG when that's set.
        var maker = FindFfmpegOnPath();
        if (maker is null)
        {
            t.True("conversion: ffmpeg found", false, "ffmpeg.exe isn't on PATH");
            return;
        }

        // The app never searches PATH: point WHEELHOUSE_FFMPEG at the test's copy and check the locator finds it.
        var oldEnv = Environment.GetEnvironmentVariable("WHEELHOUSE_FFMPEG");
        var ffmpeg = string.IsNullOrWhiteSpace(oldEnv) ? maker : Path.GetFullPath(oldEnv);
        Console.WriteLine($"   testing {ffmpeg}");
        Environment.SetEnvironmentVariable("WHEELHOUSE_FFMPEG", ffmpeg);
        try
        {
            var located = FfmpegLocator.Find();
            t.True("conversion: locator finds WHEELHOUSE_FFMPEG", located is not null
                && string.Equals(Path.GetFullPath(located), Path.GetFullPath(ffmpeg), StringComparison.OrdinalIgnoreCase), located);
            Run(t, mediaRoot, work, located ?? ffmpeg, maker);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WHEELHOUSE_FFMPEG", oldEnv);
        }
    }

    private static void Run(Check t, string mediaRoot, string work, string ffmpeg, string maker)
    {
        var converter = new FfmpegConverter(ffmpeg);
        var lib = Path.Combine(mediaRoot, "Library");
        string Src(string relative) => relative.StartsWith("tagged/") ? Path.Combine(mediaRoot, relative) : Path.Combine(lib, relative);
        const string welcome = "Pink Floyd/Wish You Were Here/02 Welcome to the Machine.flac";
        const string cigar = "Pink Floyd/Wish You Were Here/03 Have a Cigar.flac";
        Case[] cases =
        [
            new(welcome, IpodFormatChoice.Alac, false, AudioFormat.Alac, 16, 44100, 0),
            new(cigar, IpodFormatChoice.Alac, false, AudioFormat.Alac, 16, 48000, 0),
            new(cigar, IpodFormatChoice.Aac256, false, AudioFormat.Aac, 0, 48000, 256),
            new(welcome, IpodFormatChoice.Mp3192, false, AudioFormat.Mp3, 0, 44100, 192),
            new("Various/Hits/01 Song One.ogg", IpodFormatChoice.Alac, false, AudioFormat.Aac, 0, 44100, 192),
            new("Various/Hits/02 Song Two.opus", IpodFormatChoice.Alac, false, AudioFormat.Aac, 0, 48000, 160),
            new("Various/Hits/03 Song Three.wma", IpodFormatChoice.Alac, false, AudioFormat.Aac, 0, 44100, 192),
            new("Misc/untagged recording.wav", IpodFormatChoice.Alac, false, AudioFormat.Alac, 16, 44100, 0),
            new("The Beatles/Abbey Road/01 Come Together.mp3", IpodFormatChoice.Aac128, true, AudioFormat.Aac, 0, 44100, 128),
            new("tagged/raw.aac", IpodFormatChoice.Alac, false, AudioFormat.Aac, 0, 44100, 128),
        ];

        var outDir = Path.Combine(work, "conversion-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outDir);
        var n = 0;
        foreach (var c in cases)
        {
            var path = Src(c.File);
            var name = $"{Path.GetFileName(c.File)} → {IpodFormatChoices.Key(c.Choice)}{(c.Shrink ? " (shrink)" : "")}";
            if (!File.Exists(path)) { t.True($"conversion: {name}: source exists", false, "make the media again"); continue; }
            var source = TagReader.Read(path);
            var plan = FormatInfo.PlanForIpod(source, c.Choice, c.Shrink);
            var output = Path.Combine(outDir, $"{n++:00}{FormatInfo.OutputExtension(plan)}");
            var result = converter.Convert(source, plan, output, CancellationToken.None);
            t.True($"conversion: {name}: ok", result.Ok, result.Error);
            if (result.Audio is not { } a) continue;
            t.Equal($"conversion: {name}: format", c.Format, a.Format);
            if (c.Bits > 0) t.Equal($"conversion: {name}: bits", c.Bits, a.BitsPerSample);
            t.Equal($"conversion: {name}: sample rate", c.Rate, a.SampleRate);
            // ffmpeg's AAC encoder spends fewer bits than asked on a pure sine tone (the test media): 192k gives about
            // 140–165 kbps here, but about 191 kbps on noise. So: never above the target, and not far below it.
            if (c.Kbps > 0)
                t.True($"conversion: {name}: bitrate ≈ {c.Kbps}", a.BitrateKbps <= c.Kbps + 16 && a.BitrateKbps >= c.Kbps * 0.65,
                    $"{a.BitrateKbps} kbps");
            // Raw AAC (ADTS) has no length in the file, so TagLib#'s figure for the source is a guess; make-test-media.sh
            // makes raw.aac 3 s long.
            var expectedMs = c.File.EndsWith(".aac") ? 3000 : source.DurationMs;
            t.True($"conversion: {name}: length kept", Math.Abs(a.DurationMs - expectedMs) <= FfmpegConverter.LengthTolerance(expectedMs),
                $"{a.DurationMs} ms vs {expectedMs} ms");
            // Gapless values were read from the new file (covers in the tags included) and give the source's length (the
            // file's own length as TagLib# reads it still counts the encoder's delay and padding).
            if (!(plan.Action == IpodAction.Rewrap && a.Format == AudioFormat.Aac))
            {
                t.True($"conversion: {name}: gapless sample count gives the source's length",
                    a.SampleCount > 0 && Math.Abs((double)a.SampleCount * 1000 / a.SampleRate - expectedMs) <= FfmpegConverter.LengthTolerance(expectedMs),
                    $"{a.SampleCount} samples at {a.SampleRate} Hz vs {expectedMs} ms");
                GaplessAddsUp(t, $"conversion: {name}", a);
            }
            else
            {
                // ADTS carries no priming info: the .m4a's edit list starts at 0, so nothing is claimed.
                t.True($"conversion: {name}: repackaged raw AAC has no gapless values", a is { Pregap: 0, SampleCount: 0, Postgap: 0 },
                    $"{a.Pregap}/{a.SampleCount}/{a.Postgap}");
            }
            var back = TagReader.Read(a.Path);
            t.True($"conversion: {name}: tags kept", back.Title == source.Title && back.Artist == source.Artist && back.Album == source.Album,
                $"[{back.Title}|{back.Artist}|{back.Album}] vs [{source.Title}|{source.Artist}|{source.Album}]");
            if (c.File == welcome && c.Choice == IpodFormatChoice.Alac)
                t.True($"conversion: {name}: cover kept", back.HasEmbeddedArtwork);
            if (c.Format is AudioFormat.Aac or AudioFormat.Mp3 && plan.Action is IpodAction.ToAac or IpodAction.ToMp3)
            {
                var estimate = FormatInfo.EstimateIpodBytes(source, plan);
                // Tiny files carry container overhead, and the sine tones undershoot (above): at most 25% over the
                // estimate, at least 60% of it.
                t.True($"conversion: {name}: estimate close", a.SizeBytes <= estimate * 1.25 && a.SizeBytes >= estimate * 0.6,
                    $"estimate {estimate} bytes, real {a.SizeBytes} bytes");
            }
        }

        // Cancelled before it starts: nothing is left behind.
        var flac = TagReader.Read(Src(welcome));
        var cancelledOut = Path.Combine(outDir, "cancelled.m4a");
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var threw = false;
            try { converter.Convert(flac, FormatInfo.PlanForIpod(flac), cancelledOut, cts.Token); }
            catch (OperationCanceledException) { threw = true; }
            t.True("conversion: a cancelled conversion throws", threw);
            t.True("conversion: a cancelled conversion leaves no file", !File.Exists(cancelledOut));
        }

        // A broken source: a plain reason, no file.
        var broken = new Track
        {
            Path = Src("Misc/broken.mp3"), Format = AudioFormat.Flac, BitsPerSample = 16, SampleRate = 44100, Channels = 2,
            DurationMs = 5000, FileSize = new FileInfo(Src("Misc/broken.mp3")).Length,
        };
        var brokenOut = Path.Combine(outDir, "broken.m4a");
        var bad = converter.Convert(broken, FormatInfo.PlanForIpod(broken), brokenOut, CancellationToken.None);
        t.True("conversion: a broken file fails", !bad.Ok);
        t.True("conversion: a broken file gives a reason", !string.IsNullOrWhiteSpace(bad.Error), bad.Error);
        t.True("conversion: the reason names no folders", bad.Error is null || !bad.Error.Contains(mediaRoot.Replace('/', '\\'))
            && !bad.Error.Contains(mediaRoot), bad.Error);
        t.True("conversion: a broken file leaves no file", !File.Exists(brokenOut));
        Console.WriteLine($"   broken file reason: {bad.Error}");

        // ffmpeg missing: a plain reason without paths.
        var missing = new FfmpegConverter(Path.Combine(outDir, "no-such-ffmpeg.exe"))
            .Convert(flac, FormatInfo.PlanForIpod(flac), Path.Combine(outDir, "missing.m4a"), CancellationToken.None);
        t.Equal("conversion: ffmpeg that can't start is explained", "ffmpeg couldn't be started", missing.Error);

        // Too slow: the run is stopped, explained, and nothing is left behind.
        var hiRes = TagReader.Read(Src(cigar));
        var slowOut = Path.Combine(outDir, "slow.m4a");
        var slow = new FfmpegConverter(ffmpeg, TimeSpan.FromMilliseconds(1))
            .Convert(hiRes, FormatInfo.PlanForIpod(hiRes), slowOut, CancellationToken.None);
        t.True("conversion: a too-slow conversion fails", !slow.Ok && slow.Error is not null && slow.Error.Contains("too long"), slow.Error);
        t.True("conversion: a too-slow conversion leaves no file", !File.Exists(slowOut));

        // Cancelled while ffmpeg runs.
        var midOut = Path.Combine(outDir, "mid.m4a");
        using (var cts = new CancellationTokenSource())
        {
            cts.CancelAfter(20);
            var threw = false;
            try { converter.Convert(hiRes, FormatInfo.PlanForIpod(hiRes), midOut, cts.Token); }
            catch (OperationCanceledException) { threw = true; }
            t.True("conversion: cancelling mid-run throws", threw);
            t.True("conversion: cancelling mid-run leaves no file", !File.Exists(midOut));
        }

        HiResAlac(t, maker, outDir, Src(cigar));
        Noise(t, maker, outDir, converter);
        Gapless(t, maker, outDir, converter);

        try { Directory.Delete(outDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A 24-bit ALAC .m4a (made here from the 24/96 FLAC) reads as 24-bit and is planned for downsampling.</summary>
    private static void HiResAlac(Check t, string ffmpeg, string outDir, string hiResFlac)
    {
        var path = Path.Combine(outDir, "alac24.m4a");
        var made = Ffmpeg(ffmpeg, "-i", hiResFlac, "-map", "0:a:0", "-c:a", "alac", "-sample_fmt", "s32p", "-f", "mp4", path);
        t.True("conversion: 24-bit ALAC made", made && File.Exists(path));
        if (!File.Exists(path)) return;
        var song = TagReader.Read(path);
        t.Equal("tags: 24-bit ALAC .m4a reads as ALAC", AudioFormat.Alac, song.Format);
        t.Equal("tags: 24-bit ALAC .m4a reads as 24-bit", 24, song.BitsPerSample);
        t.Equal("tags: 24/96 ALAC .m4a reads as 96000 Hz", 96000, song.SampleRate);
        t.Equal("rules: 24-bit ALAC .m4a is downsampled", IpodAction.ToAlacDownsampled, FormatInfo.PlanForIpod(song).Action);

        // 16-bit but 96 kHz: only the true rate (from the ALAC settings block) shows it must be downsampled.
        var path16 = Path.Combine(outDir, "alac16-96.m4a");
        var made16 = Ffmpeg(ffmpeg, "-i", hiResFlac, "-map", "0:a:0", "-c:a", "alac", "-sample_fmt", "s16p", "-ar", "96000", "-f", "mp4", path16);
        t.True("conversion: 16/96 ALAC made", made16 && File.Exists(path16));
        if (!File.Exists(path16)) return;
        var song16 = TagReader.Read(path16);
        t.Equal("tags: 16/96 ALAC .m4a reads as 16-bit", 16, song16.BitsPerSample);
        t.Equal("tags: 16/96 ALAC .m4a reads as 96000 Hz", 96000, song16.SampleRate);
        t.Equal("rules: 16/96 ALAC .m4a is downsampled", IpodAction.ToAlacDownsampled, FormatInfo.PlanForIpod(song16).Action);
    }

    /// <summary>
    /// A 10 s noise FLAC (made here): unlike the sine tones, the encoders hit the asked bitrate, so the size estimate
    /// can be checked closely.
    /// </summary>
    private static void Noise(Check t, string ffmpeg, string outDir, FfmpegConverter converter)
    {
        var path = Path.Combine(outDir, "noise.flac");
        var made = Ffmpeg(ffmpeg, "-f", "lavfi", "-i", "anoisesrc=d=10:c=pink:a=0.3", "-ac", "2", "-ar", "44100",
            "-c:a", "flac", "-metadata", "title=Noise", path);
        t.True("conversion: noise FLAC made", made && File.Exists(path));
        if (!File.Exists(path)) return;
        var source = TagReader.Read(path);
        foreach (var (choice, kbps) in new[] { (IpodFormatChoice.Aac256, 256), (IpodFormatChoice.Mp3192, 192) })
        {
            var plan = FormatInfo.PlanForIpod(source, choice);
            var result = converter.Convert(source, plan, Path.Combine(outDir, "noise-" + IpodFormatChoices.Key(choice) + FormatInfo.OutputExtension(plan)),
                CancellationToken.None);
            var name = $"noise → {IpodFormatChoices.Key(choice)}";
            t.True($"conversion: {name}: ok", result.Ok, result.Error);
            if (result.Audio is not { } a) continue;
            t.True($"conversion: {name}: bitrate within 16 kbps", Math.Abs(a.BitrateKbps - kbps) <= 16, $"{a.BitrateKbps} kbps");
            var estimate = FormatInfo.EstimateIpodBytes(source, plan);
            t.True($"conversion: {name}: estimate within 15%", Math.Abs(estimate - a.SizeBytes) <= estimate * 0.15,
                $"estimate {estimate} bytes, real {a.SizeBytes} bytes");
        }
    }

    /// <summary>
    /// A 6 s 44.1 kHz FLAC (made here, 264600 samples) converted three ways: the gapless values read from each new file
    /// give back its true length.
    /// </summary>
    private static void Gapless(Check t, string ffmpeg, string outDir, FfmpegConverter converter)
    {
        const ulong samples = 6 * 44100;
        var path = Path.Combine(outDir, "six-seconds.flac");
        var made = Ffmpeg(ffmpeg, "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=44100:duration=6", "-ac", "2",
            "-c:a", "flac", "-sample_fmt", "s16", "-metadata", "title=Six", path);
        t.True("gapless: 6 s FLAC made", made && File.Exists(path));
        if (!File.Exists(path)) return;
        var source = TagReader.Read(path);
        foreach (var choice in new[] { IpodFormatChoice.Aac256, IpodFormatChoice.Alac, IpodFormatChoice.Mp3192 })
        {
            var plan = FormatInfo.PlanForIpod(source, choice);
            var name = $"gapless: 6 s FLAC → {IpodFormatChoices.Key(choice)}";
            var result = converter.Convert(source, plan, Path.Combine(outDir, "six-" + IpodFormatChoices.Key(choice) + FormatInfo.OutputExtension(plan)),
                CancellationToken.None);
            t.True($"{name}: ok", result.Ok, result.Error);
            if (result.Audio is not { } a) continue;
            Console.WriteLine($"   {name}: pregap {a.Pregap}, samples {a.SampleCount}, postgap {a.Postgap}");
            var tolerance = choice == IpodFormatChoice.Mp3192 ? 1152UL : 1UL;
            var off = a.SampleCount > samples ? a.SampleCount - samples : samples - a.SampleCount;
            t.True($"{name}: sample count within {tolerance} of {samples}", off <= tolerance, $"{a.SampleCount}");
            GaplessAddsUp(t, name, a);
            switch (choice)
            {
                case IpodFormatChoice.Aac256:
                    t.True($"{name}: pregap > 0 (encoder priming)", a.Pregap > 0, $"{a.Pregap}");
                    break;
                case IpodFormatChoice.Alac:
                    t.Equal($"{name}: pregap 0", 0u, a.Pregap);
                    t.Equal($"{name}: postgap 0", 0u, a.Postgap);
                    break;
                case IpodFormatChoice.Mp3192:
                    t.True($"{name}: pregap is the encoder delay + 529", a.Pregap > Mp3GaplessInfo.DecoderDelay, $"{a.Pregap}");
                    break;
            }
        }
    }

    /// <summary>
    /// The three gapless values add up to the whole decoded length: for .m4a the stts total (read separately), for MP3
    /// a whole number of 1152-sample frames (MPEG-1 at 32–48 kHz).
    /// </summary>
    private static void GaplessAddsUp(Check t, string name, ConvertedAudio a)
    {
        var sum = a.Pregap + a.SampleCount + a.Postgap;
        if (a.Format is AudioFormat.Aac or AudioFormat.Alac)
        {
            // Postgap is derived from the stts total, so this mainly proves the values and the total were really read.
            var decoded = Mp4AudioInfo.ReadDetailed(a.Path).Decoded;
            t.True($"{name}: pregap + samples + postgap = the stts total", decoded > 0 && sum == decoded,
                $"{a.Pregap} + {a.SampleCount} + {a.Postgap} = {sum} vs stts {decoded}");
        }
        else if (a.Format == AudioFormat.Mp3)
        {
            // Postgap is padding − 529 floored at 0, so with padding under 529 the sum overshoots a whole frame.
            t.True($"{name}: pregap + samples + postgap = whole 1152-sample frames",
                a.SampleRate >= 32000 && sum > 0 && (sum % 1152 == 0 || a.Postgap == 0),
                $"{a.Pregap} + {a.SampleCount} + {a.Postgap} = {sum} at {a.SampleRate} Hz");
        }
    }

    /// <summary>Runs the test's ffmpeg (arguments one by one, no shell) to make a test file; true when it worked.</summary>
    private static bool Ffmpeg(string ffmpeg, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        foreach (var a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var errors = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) Console.WriteLine($"   ffmpeg failed: {errors.Result.Trim()}");
        return p.ExitCode == 0;
    }

    /// <summary>Test-only: the self-test's media run has ffmpeg on PATH (the app itself never looks there).</summary>
    private static string? FindFfmpegOnPath()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
