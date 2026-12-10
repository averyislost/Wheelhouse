namespace Wheelhouse.Core.Formats;

/// <summary>What lossless songs are converted to for one iPod (spec "The format setting").</summary>
public enum IpodFormatChoice { Alac, Aac320, Aac256, Aac192, Aac128, Mp3320, Mp3256, Mp3192, Mp3128 }

public static class IpodFormatChoices
{
    /// <summary>The order shown in the drop-down.</summary>
    public static readonly IReadOnlyList<IpodFormatChoice> Offered =
    [
        IpodFormatChoice.Alac, IpodFormatChoice.Aac320, IpodFormatChoice.Aac256, IpodFormatChoice.Aac192, IpodFormatChoice.Aac128,
        IpodFormatChoice.Mp3320, IpodFormatChoice.Mp3256, IpodFormatChoice.Mp3192, IpodFormatChoice.Mp3128,
    ];

    /// <summary>Best first (see <see cref="Rank"/>).</summary>
    public static readonly IReadOnlyList<IpodFormatChoice> ByQuality = Offered.OrderByDescending(Rank).ToList();

    /// <summary>ALAC above everything; otherwise by bitrate, AAC just above MP3 at the same bitrate.</summary>
    public static int Rank(IpodFormatChoice c) => c == IpodFormatChoice.Alac ? 10_000 : Kbps(c) * 2 + (IsAac(c) ? 1 : 0);

    public static IpodFormatChoice Best(IpodFormatChoice a, IpodFormatChoice b) => Rank(a) >= Rank(b) ? a : b;

    public static bool IsLossy(IpodFormatChoice c) => c != IpodFormatChoice.Alac;
    public static bool IsAac(IpodFormatChoice c) => c is IpodFormatChoice.Aac320 or IpodFormatChoice.Aac256 or IpodFormatChoice.Aac192 or IpodFormatChoice.Aac128;
    public static bool IsMp3(IpodFormatChoice c) => c is IpodFormatChoice.Mp3320 or IpodFormatChoice.Mp3256 or IpodFormatChoice.Mp3192 or IpodFormatChoice.Mp3128;

    public static int Kbps(IpodFormatChoice c) => c switch
    {
        IpodFormatChoice.Aac320 or IpodFormatChoice.Mp3320 => 320,
        IpodFormatChoice.Aac256 or IpodFormatChoice.Mp3256 => 256,
        IpodFormatChoice.Aac192 or IpodFormatChoice.Mp3192 => 192,
        IpodFormatChoice.Aac128 or IpodFormatChoice.Mp3128 => 128,
        _ => 0,
    };

    public static string Label(IpodFormatChoice c) =>
        c == IpodFormatChoice.Alac ? "ALAC – lossless" : $"{(IsAac(c) ? "AAC" : "MP3")} {Kbps(c)} kbps";

    /// <summary>Stable text stored in the device record: "alac", "aac256", "mp3320".</summary>
    public static string Key(IpodFormatChoice c) => c == IpodFormatChoice.Alac ? "alac" : $"{(IsAac(c) ? "aac" : "mp3")}{Kbps(c)}";

    /// <summary>A stored key back to a choice; anything unknown is ALAC (the default).</summary>
    public static IpodFormatChoice Parse(string? key)
    {
        foreach (var c in Offered) if (string.Equals(Key(c), key, StringComparison.OrdinalIgnoreCase)) return c;
        return IpodFormatChoice.Alac;
    }
}
