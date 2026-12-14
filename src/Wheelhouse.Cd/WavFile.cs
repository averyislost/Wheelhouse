using System.Buffers.Binary;

namespace Wheelhouse.Cd;

/// <summary>Writes CD audio (16-bit stereo 44.1 kHz PCM, little-endian) as a plain WAV file for ffmpeg.</summary>
public static class WavFile
{
    public const int HeaderBytes = 44;

    public static byte[] Header(int dataBytes)
    {
        var h = new byte[HeaderBytes];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), (uint)(36 + dataBytes));
        "WAVEfmt "u8.CopyTo(h.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), 16);                 // fmt chunk size
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(20), 1);                  // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(22), 2);                  // channels
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(24), 44100);              // sample rate
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(28), 44100 * 4);          // bytes per second
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(32), 4);                  // block align
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(34), 16);                 // bits per sample
        "data"u8.CopyTo(h.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(40), (uint)dataBytes);
        return h;
    }

    public static void Write(string path, ReadOnlySpan<byte> pcm)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(Header(pcm.Length));
        stream.Write(pcm);
    }
}
