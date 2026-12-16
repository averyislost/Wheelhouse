namespace Wheelhouse.Core.Playback;

/// <summary>
/// A song that isn't a file, such as a track on an audio CD: 44.1 kHz, 16-bit, stereo samples (4 bytes a frame, little
/// endian). Its source may be slow, so no member ever waits for it: the player calls these on its audio thread.
/// </summary>
public interface IPcmStream : IDisposable
{
    /// <summary>The song's length in frames (44,100 a second).</summary>
    long LengthFrames { get; }

    /// <summary>The next frame to be read. Setting it seeks (kept between 0 and the length). Silence given while waiting
    /// for the source doesn't move it.</summary>
    long PositionFrames { get; set; }

    /// <summary>
    /// Fills the buffer (whole frames) with the sound that follows. What the source hasn't delivered yet is silence, so the
    /// answer is shorter than asked only at the song's end, and 0 after it. Throws when the source is gone for good (the
    /// CD was taken out); the message can be shown.
    /// </summary>
    int Read(Span<byte> buffer);
}
