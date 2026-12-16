using NAudio.Wave;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Playback;

/// <summary>An <see cref="IPcmStream"/> (a song on an audio CD) as the player's chain reads any other song.</summary>
internal sealed class PcmWaveStream(IPcmStream source) : WaveStream
{
    public const int Rate = 44100;
    private const int BytesPerFrame = 4;

    public override WaveFormat WaveFormat { get; } = new(Rate, 16, 2);
    public override long Length => source.LengthFrames * BytesPerFrame;

    /// <summary>The next frame to be read; silence given while waiting for the CD doesn't move it.</summary>
    public long PositionFrames => source.PositionFrames;

    public override long Position
    {
        get => source.PositionFrames * BytesPerFrame;
        set => source.PositionFrames = Math.Clamp(value, 0, Length) / BytesPerFrame;
    }

    public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer.AsSpan(offset, count / BytesPerFrame * BytesPerFrame));

    protected override void Dispose(bool disposing)
    {
        if (disposing) source.Dispose();
        base.Dispose(disposing);
    }
}
