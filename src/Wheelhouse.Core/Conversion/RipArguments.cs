namespace Wheelhouse.Core.Conversion;

/// <summary>What a CD is imported as.</summary>
public enum RipCodec { Alac, Aac, Mp3, Flac }

/// <summary>The CD import format: FLAC (the default), ALAC, or AAC / MP3 at one of <see cref="Bitrates"/> kbps. For the
/// lossless ones the bit rate is always 0, whatever is passed, so that they compare equal (saved settings compare cleanly).
/// The rule is in the getter and in equality, so <c>with</c> (on either property) can't get round it.</summary>
public sealed record RipFormat(RipCodec Codec, int Bitrate = 256)
{
    private readonly int _bitrate = Bitrate;

    public int Bitrate
    {
        get => IsLossless ? 0 : _bitrate;
        init => _bitrate = value;
    }

    public bool Equals(RipFormat? other) => other is not null && Codec == other.Codec && Bitrate == other.Bitrate;
    public override int GetHashCode() => HashCode.Combine(Codec, Bitrate);

    public static readonly IReadOnlyList<int> Bitrates = [320, 256, 192, 128];
    public static RipFormat Default => new(RipCodec.Flac);
    public bool IsLossless => Codec is RipCodec.Alac or RipCodec.Flac;
    public string Extension => Codec switch { RipCodec.Mp3 => ".mp3", RipCodec.Flac => ".flac", _ => ".m4a" };
}

/// <summary>The exact ffmpeg arguments for turning a ripped track's WAV into the import format (pure, so they can be
/// checked without ffmpeg). Tags and the cover are written afterwards with TagWriter. The .m4a files are made with
/// "-f ipod" (the "M4A " kind of MP4): Windows' own tag reader doesn't read ALAC in a "-f mp4" file, so File Explorer would
/// show no title, artist or length.</summary>
public static class RipArguments
{
    public static IReadOnlyList<string> For(RipFormat format, string inputWav, string output)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", inputWav, "-map", "0:a:0" };
        if (!format.IsLossless && !RipFormat.Bitrates.Contains(format.Bitrate))
            throw new ArgumentException($"{format.Bitrate} kbps isn't one of the import bit rates.", nameof(format));
        switch (format.Codec)
        {
            case RipCodec.Alac:
                a.AddRange(["-c:a", "alac", "-f", "ipod"]);
                break;
            case RipCodec.Flac:
                a.AddRange(["-c:a", "flac", "-compression_level", "8", "-f", "flac"]);   // 8 = the flac tool's best; still quick
                break;
            case RipCodec.Aac:
                a.AddRange(["-c:a", "aac", "-b:a", $"{format.Bitrate}k", "-f", "ipod"]);
                break;
            case RipCodec.Mp3:
                a.AddRange(["-c:a", "libmp3lame", "-b:a", $"{format.Bitrate}k", "-write_xing", "1", "-f", "mp3"]);
                break;
            default:
                throw new ArgumentException($"Unknown codec {format.Codec}.", nameof(format));
        }
        a.Add(output);
        return a;
    }
}
