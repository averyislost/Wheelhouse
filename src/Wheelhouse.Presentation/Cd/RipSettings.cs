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
        var codec = s.RipFormat ?? RipFormat.Default.Codec;
        var bitrate = s.RipBitrate is { } b && RipFormat.Bitrates.Contains(b) ? b : 256;
        return new RipFormat(codec, bitrate);
    }

    public static void SetFormat(AppSettings s, RipFormat format)
    {
        s.RipFormat = format.Codec;
        if (!format.IsLossless) s.RipBitrate = format.Bitrate;
    }

    public static RipAccuracy Accuracy(AppSettings s) => s.RipAccuracy ?? RipAccuracy.CarefulChecked;

    /// <summary>The chosen folder, else the first watched music folder, else null (the page then asks for one).</summary>
    public static string? Folder(AppSettings s, IReadOnlyList<string> watchFolders) =>
        !string.IsNullOrWhiteSpace(s.RipFolder) ? s.RipFolder : watchFolders.FirstOrDefault();

    /// <summary>The folders inside <see cref="Folder"/>.</summary>
    public static RipFolderLayout FolderLayout(AppSettings s) => s.RipFolderLayout is { } l && Enum.IsDefined(l) ? l : RipFolderLayout.ArtistAlbum;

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

    /// <summary>
    /// A disc gave this offset for the drive. With nothing saved yet it is saved at once. A saved one is replaced only
    /// when two different discs agree on the new one: the CUETools Database may know a shifted pressing of a disc but not the disc's
    /// own, and one such disc would replace a right offset. Until then the new one is only noted; the import that found it
    /// used it for that disc.
    /// </summary>
    /// <param name="discId">Which disc, from its table of contents (<see cref="DiscIds.MusicBrainz"/>).</param>
    public static void OffsetFound(AppSettings s, string driveKey, int offset, string discId)
    {
        if (!IsUsable(offset) || !NamesADrive(driveKey)) return;
        var saved = s.DriveOffsets is { } map && map.TryGetValue(driveKey, out var o) && IsUsable(o) ? o : (int?)null;
        var noted = s.DriveOffsetDoubts?.GetValueOrDefault(driveKey);
        if (saved is null || saved == offset || (noted?.Offset == offset && noted.DiscId != discId))
        {
            SetOffset(s, driveKey, offset);
            s.DriveOffsetDoubts?.Remove(driveKey);
        }
        else if (noted?.Offset != offset) (s.DriveOffsetDoubts ??= new())[driveKey] = new DoubtedOffset(offset, discId);
    }

    /// <summary>A song matched the CUETools Database at the saved offset: what another disc said against it no longer counts.</summary>
    public static void OffsetConfirmed(AppSettings s, string driveKey) => s.DriveOffsetDoubts?.Remove(driveKey);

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
                if (!NamesADrive(key) || !IsUsable(map[key])) map.Remove(key);
        if (s.DriveOffsetDoubts is { } doubts)
            foreach (var (key, doubt) in doubts.ToList())
                if (!NamesADrive(key) || doubt is null || !IsUsable(doubt.Offset) || string.IsNullOrWhiteSpace(doubt.DiscId)) doubts.Remove(key);
    }
}

/// <summary>An offset that one disc gave for a drive whose saved one is different, and which disc that was.</summary>
public sealed record DoubtedOffset(int Offset, string DiscId);
