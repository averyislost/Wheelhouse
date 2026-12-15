using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.Cd;

/// <summary>The CD import settings in <see cref="AppSettings"/> with their defaults filled in, and the saved drive
/// offsets (keyed by <see cref="DriveIdentity.Key"/>: vendor, model and revision only).</summary>
public static class RipSettings
{
    public static RipFormat Format(AppSettings s)
    {
        var codec = s.RipFormat ?? RipCodec.Alac;
        var bitrate = s.RipBitrate is { } b && RipFormat.Bitrates.Contains(b) ? b : 256;
        return new RipFormat(codec, bitrate);
    }

    public static void SetFormat(AppSettings s, RipFormat format)
    {
        s.RipFormat = format.Codec;
        if (format.Codec != RipCodec.Alac) s.RipBitrate = format.Bitrate;
    }

    public static RipAccuracy Accuracy(AppSettings s) => s.RipAccuracy ?? RipAccuracy.CarefulChecked;

    /// <summary>The chosen folder, else the first watched music folder, else null (the page then asks for one).</summary>
    public static string? Folder(AppSettings s, IReadOnlyList<string> watchFolders) =>
        !string.IsNullOrWhiteSpace(s.RipFolder) ? s.RipFolder : watchFolders.FirstOrDefault();

    public static bool EjectWhenDone(AppSettings s) => s.RipEjectWhenDone ?? false;
    public static bool AddToIpod(AppSettings s) => s.RipAddToIpod ?? false;

    /// <summary>The drive's saved read offset, or null. Offsets the reader's margins can't cover are ignored.</summary>
    public static int? OffsetFor(AppSettings s, DriveIdentity drive) =>
        s.DriveOffsets is { } map && map.TryGetValue(drive.Key, out var o) && IsUsable(o) ? o : null;

    public static void SetOffset(AppSettings s, string driveKey, int offset)
    {
        if (!IsUsable(offset) || !NamesADrive(driveKey)) return;
        (s.DriveOffsets ??= new Dictionary<string, int>())[driveKey] = offset;
    }

    public static bool IsUsable(int offset) => Math.Abs(offset) <= OffsetFinder.MaxOffset;

    /// <summary>False for the key all drives share that wouldn't say what they are (<see cref="DriveIdentity.Unknown"/>):
    /// an offset saved under it would be used for another drive.</summary>
    private static bool NamesADrive(string? key) => !string.IsNullOrWhiteSpace(key) && key != DriveIdentity.Unknown.Key;

    /// <summary>Values a hand-edited settings file might hold that mean nothing are read as "not set".</summary>
    internal static void Normalize(AppSettings s)
    {
        if (s.RipFormat is { } f && !Enum.IsDefined(f)) s.RipFormat = null;
        if (s.RipAccuracy is { } a && !Enum.IsDefined(a)) s.RipAccuracy = null;
        if (s.RipBitrate is { } b && !RipFormat.Bitrates.Contains(b)) s.RipBitrate = null;
        if (s.DriveOffsets is { } map)
            foreach (var key in map.Keys.ToList())
                if (!NamesADrive(key) ||!IsUsable(map[key])) map.Remove(key);
    }
}
