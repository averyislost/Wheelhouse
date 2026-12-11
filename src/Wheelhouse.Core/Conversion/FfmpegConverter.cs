using System.ComponentModel;
using System.Diagnostics;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.Core.Conversion;

/// <summary>
/// Converts one song with ffmpeg (a child process, arguments passed one by one, never through a shell), then reads the
/// new file back and checks it is what the plan asked for. Reasons never name anything but the song's own file name.
/// </summary>
public sealed class FfmpegConverter : IAudioConverter
{
    private readonly string _ffmpegPath;
    private readonly TimeSpan _timeout;

    public FfmpegConverter(string ffmpegPath, TimeSpan? perSongTimeout = null)
    {
        _ffmpegPath = ffmpegPath;
        _timeout = perSongTimeout ?? TimeSpan.FromMinutes(10);
    }

    public ConversionResult Convert(Track source, IpodPlan plan, string outputPath, CancellationToken ct)
    {
        if (!FormatInfo.NeedsConversion(plan)) throw new ArgumentException($"Nothing to convert for {plan.Action}.", nameof(plan));
        ct.ThrowIfCancellationRequested();
        var folder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

        var run = Run(FfmpegArguments.For(source, plan, source.Path, outputPath, withCover: true), outputPath, ct);
        if (run.StartFailed) return ConversionResult.Fail("ffmpeg couldn't be started");
        if (run.TimedOut) return ConversionResult.Fail("it took too long to convert");
        if (run.ExitCode != 0 && plan.Action != IpodAction.Rewrap)
        {
            // Some covers can't go into the new file: try once more without the picture.
            TryDelete(outputPath);
            run = Run(FfmpegArguments.For(source, plan, source.Path, outputPath, withCover: false), outputPath, ct);
            if (run.StartFailed) return ConversionResult.Fail("ffmpeg couldn't be started");
            if (run.TimedOut) return ConversionResult.Fail("it took too long to convert");
        }
        if (run.ExitCode != 0 || !File.Exists(outputPath))
        {
            TryDelete(outputPath);
            return ConversionResult.Fail("ffmpeg couldn't convert it: " + Reason(run.LastError, source.Path, outputPath));
        }

        try
        {
            var made = TagReader.Read(outputPath); // fills BitsPerSample for ALAC .m4a (TagReader.Mp4SampleSize)
            var problem = Check(source, plan, made);
            if (problem is not null)
            {
                TryDelete(outputPath);
                return ConversionResult.Fail("the converted file didn't check out (" + problem + ")");
            }
            var gapless = Gapless(outputPath, made.Format, plan.Action);
            return new ConversionResult(new ConvertedAudio(outputPath, made.Format, new FileInfo(outputPath).Length, made.Bitrate,
                made.SampleRate, made.BitsPerSample, made.DurationMs, gapless.Pregap, gapless.SampleCount, gapless.Postgap), null);
        }
        catch
        {
            TryDelete(outputPath);
            throw;
        }
    }

    /// <summary>
    /// The converted file's gapless values (all 0 when they can't be read: the song still syncs, just without them).
    /// Raw AAC (ADTS) repackaged into .m4a is all 0 too: ADTS says nothing about the encoder's priming, so ffmpeg's edit
    /// list starts at 0 and the "sample count" would wrongly include the priming and padding.
    /// </summary>
    public static GaplessValues Gapless(string path, AudioFormat format, IpodAction action) => format switch
    {
        AudioFormat.Aac when action == IpodAction.Rewrap => GaplessValues.None,
        AudioFormat.Aac or AudioFormat.Alac => Mp4AudioInfo.Read(path),
        AudioFormat.Mp3 => Mp3GaplessInfo.Read(path),
        _ => GaplessValues.None,
    };

    /// <summary>How far the converted length may be from the source's: 100 ms, or 0.5% for songs over 20 s.</summary>
    public static long LengthTolerance(long sourceMs) => Math.Max(100, sourceMs / 200);

    /// <summary>What's wrong with the converted file, or null when it is what the plan asked for.</summary>
    private static string? Check(Track source, IpodPlan plan, Track made)
    {
        if (made.ReadFailed) return "it couldn't be read back";
        if (made.Format != plan.TargetFormat)
            return $"it is {FormatInfo.ShortName(made.Format)}, not {FormatInfo.ShortName(plan.TargetFormat)}";
        if (plan.TargetFormat == AudioFormat.Alac && made.BitsPerSample != 16) return $"{made.BitsPerSample}-bit, not 16-bit";
        var rate = plan.Action == IpodAction.Rewrap ? source.SampleRate : FormatInfo.DownsampleTarget(source.SampleRate);
        if (rate > 0 && made.SampleRate != rate) return $"{made.SampleRate} Hz, not {rate} Hz";
        // A raw AAC (ADTS) file has no length in it: the source's length is only a guess, so it can't be compared.
        var sourceLengthKnown = source.DurationMs > 0 && !Path.GetExtension(source.Path).Equals(".aac", StringComparison.OrdinalIgnoreCase);
        if (sourceLengthKnown && made.DurationMs > 0 && Math.Abs(made.DurationMs - source.DurationMs) > LengthTolerance(source.DurationMs))
            return $"it lasts {made.DurationMs} ms, not {source.DurationMs} ms";
        return null;
    }

    private sealed record RunResult(int ExitCode, bool TimedOut, string? LastError, bool StartFailed = false);

    private RunResult Run(IReadOnlyList<string> arguments, string outputPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        string? lastError = null;
        using var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data; };
        process.OutputDataReceived += (_, _) => { };
        try { process.Start(); }
        catch (Win32Exception) { return new RunResult(-1, false, null, StartFailed: true); }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        using var timeout = new CancellationTokenSource(_timeout);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            process.WaitForExitAsync(both.Token).GetAwaiter().GetResult();
            process.WaitForExit(); // lets the output readers finish
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
            var exited = true;
            try { exited = process.WaitForExit(5000); } catch (InvalidOperationException) { }
            TryDelete(outputPath);
            if (!exited || File.Exists(outputPath))
            {
                // Still holding the file: give it a moment more, then try once again.
                Thread.Sleep(500);
                TryDelete(outputPath);
            }
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            return new RunResult(-1, true, lastError);
        }
        return new RunResult(process.ExitCode, false, lastError);
    }

    /// <summary>ffmpeg's last complaint, with full paths cut down to file names, at most 200 characters.</summary>
    private static string Reason(string? lastError, string sourcePath, string outputPath)
    {
        var text = (lastError ?? "no reason given").Trim();
        text = text.Replace(sourcePath, Path.GetFileName(sourcePath), StringComparison.OrdinalIgnoreCase)
                   .Replace(outputPath, Path.GetFileName(outputPath), StringComparison.OrdinalIgnoreCase);
        return text.Length > 200 ? text[..200] : text;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
