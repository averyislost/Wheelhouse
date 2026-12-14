using System.ComponentModel;
using System.Diagnostics;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.Presentation.Cd;

/// <summary>A song that couldn't be converted; <see cref="Exception.Message"/> is a short reason for the Status column.</summary>
public sealed class RipEncodeException(string reason) : Exception(reason);

/// <summary>Turns a ripped song's WAV into the import format and tags it (ffmpeg + TagLib in the app; a fake in the
/// tests). <see cref="Encode"/> throws <see cref="RipEncodeException"/> when it fails, and
/// <see cref="OperationCanceledException"/> on Stop (leaving no output file).</summary>
public interface IRipEncoder
{
    void Encode(string wavPath, string outputPath, RipFormat format, CancellationToken ct);
    void Tag(string path, ImportTags tags);
}

/// <summary>
/// The real encoder: ffmpeg (found by <see cref="FfmpegLocator"/>, arguments from <see cref="RipArguments"/>, passed one
/// by one, never through a shell) and <see cref="TagWriter.WriteImported"/>.
/// </summary>
public sealed class FfmpegRipEncoder(string ffmpegPath, TimeSpan? perSongTimeout = null) : IRipEncoder
{
    private readonly TimeSpan _timeout = perSongTimeout ?? TimeSpan.FromMinutes(10);

    /// <summary>The encoder, or null when ffmpeg isn't there (the page then refuses to import, see
    /// <see cref="CdRipper.ConverterMissing"/>).</summary>
    public static FfmpegRipEncoder? TryCreate() => FfmpegLocator.Find() is { } path ? new FfmpegRipEncoder(path) : null;

    public void Encode(string wavPath, string outputPath, RipFormat format, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in RipArguments.For(format, wavPath, outputPath)) psi.ArgumentList.Add(a);

        string? lastError = null;
        using var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data; };
        process.OutputDataReceived += (_, _) => { };
        try { process.Start(); }
        catch (Win32Exception) { throw new RipEncodeException("ffmpeg couldn't be started"); }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        using var timeout = new CancellationTokenSource(_timeout);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            process.WaitForExitAsync(both.Token).GetAwaiter().GetResult();
            process.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
            try { process.WaitForExit(5000); } catch (InvalidOperationException) { }
            TryDelete(outputPath);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new RipEncodeException("it took too long to convert");
        }
        if (process.ExitCode != 0 || !File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            TryDelete(outputPath);
            var reason = (lastError ?? "no reason given").Replace(wavPath, Path.GetFileName(wavPath), StringComparison.OrdinalIgnoreCase)
                .Replace(outputPath, Path.GetFileName(outputPath), StringComparison.OrdinalIgnoreCase);
            throw new RipEncodeException("ffmpeg couldn't convert it: " + (reason.Length > 200 ? reason[..200] : reason));
        }
    }

    public void Tag(string path, ImportTags tags) => TagWriter.WriteImported(path, tags);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
