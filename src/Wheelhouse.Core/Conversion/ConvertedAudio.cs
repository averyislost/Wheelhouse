using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Conversion;

/// <summary>
/// A converted file ready to copy: its path and what it actually is (read back from the file, not assumed).
/// Gapless values are in samples at <see cref="SampleRate"/>; all 0 when unknown.
/// </summary>
public sealed record ConvertedAudio(string Path, AudioFormat Format, long SizeBytes, int BitrateKbps, int SampleRate,
    int BitsPerSample, long DurationMs, uint Pregap = 0, ulong SampleCount = 0, uint Postgap = 0);

/// <summary>
/// A file's gapless values in samples: the encoder's delay at the start (<see cref="Pregap"/>), the real audio
/// (<see cref="SampleCount"/>) and the padding at the end (<see cref="Postgap"/>). All 0 when unknown.
/// </summary>
public readonly record struct GaplessValues(uint Pregap, ulong SampleCount, uint Postgap)
{
    public static GaplessValues None => default;
}

/// <summary>Ok with <see cref="Audio"/>, or a short reason in plain words.</summary>
public sealed record ConversionResult(ConvertedAudio? Audio, string? Error)
{
    public bool Ok => Audio is not null;
    public static ConversionResult Fail(string why) => new(null, why);
}

/// <summary>Converts one song to what its <see cref="IpodPlan"/> says (no iPod knowledge: reusable for other targets).</summary>
public interface IAudioConverter
{
    ConversionResult Convert(Track source, IpodPlan plan, string outputPath, CancellationToken ct);
}
