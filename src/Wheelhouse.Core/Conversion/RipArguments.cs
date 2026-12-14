namespace Wheelhouse.Core.Conversion;

/// <summary>What a CD is imported as.</summary>
public enum RipCodec { Alac, Aac, Mp3 }

/// <summary>The CD import format: ALAC (the default), or AAC / MP3 at one of <see cref="Bitrates"/> kbps. For ALAC
/// the bit rate is always 0, whatever is passed, so ALAC formats compare equal (saved settings compare cleanly). The rule
/// is in the getter and in equality, so <c>with</c> (on either property) can't get round it.</summary>
public sealed record RipFormat(RipCodec Codec, int Bitrate = 256)
{
    private readonly int _bitrate = Bitrate;

    public int Bitrate
    {
        get => Codec == RipCodec.Alac ? 0 : _bitrate;
        init => _bitrate = value;
    }

    public bool Equals(RipFormat? other) => other is not null && Codec == other.Codec && Bitrate == other.Bitrate;
    public override int GetHashCode() => HashCode.Combine(Codec, Bitrate);

    public static readonly IReadOnlyList<int> Bitrates = [320, 256, 192, 128];
    public static RipFormat Default => new(RipCodec.Alac);
    public string Extension => Codec == RipCodec.Mp3 ? ".mp3" : ".m4a";
}

/// <summary>The exact ffmpeg arguments for turning a ripped track's WAV into the import format (pure, so they can be
/// checked without ffmpeg). Tags and the cover are written afterwards with TagWriter.</summary>
public static class RipArguments
{
    public static IReadOnlyList<string> For(RipFormat format, string inputWav, string output)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", inputWav, "-map", "0:a:0" };
        if (format.Codec != RipCodec.Alac && !RipFormat.Bitrates.Contains(format.Bitrate))
            throw new ArgumentException($"{format.Bitrate} kbps isn't one of the import bit rates.", nameof(format));
        switch (format.Codec)
        {
            case RipCodec.Alac:
                a.AddRange(["-c:a", "alac", "-f", "mp4"]);
                break;
            case RipCodec.Aac:
                a.AddRange(["-c:a", "aac", "-b:a", $"{format.Bitrate}k", "-f", "mp4"]);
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
