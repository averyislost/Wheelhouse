using System.Text.RegularExpressions;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// A disk-mode iPod found on a drive (e.g. "E:\"). Everything here only reads from the iPod,
/// except <see cref="IpodBackup"/>, which copies files *off* it.
/// </summary>
public sealed partial class IpodDevice
{
    public string Root { get; }
    public string ControlDir => Path.Combine(Root, "iPod_Control");
    /// <summary>Its song list: iTunesDB, or iTunesCDB on the newest nanos.</summary>
    public string DatabasePath => IpodSongList.PathOn(Root);
    public string? VolumeLabel { get; }

    private IpodDevice(string root, string? label) { Root = root; VolumeLabel = label; }

    /// <summary>Every ready drive that has an iPod's song list. CD drives are left alone.</summary>
    public static IReadOnlyList<IpodDevice> FindAll()
    {
        var found = new List<IpodDevice>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // The type first: it comes from Windows alone, while IsReady and the label go to the disc.
                if (!MayBeIpod(drive.DriveType) || !drive.IsReady) continue;
                if (TryOpen(drive.RootDirectory.FullName, drive.VolumeLabel) is { } d) found.Add(d);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>Whether a drive of this type is looked at for an iPod. CD drives never are: asking one whether it is
    /// ready wakes it, and would get in the way of a CD that is being imported.</summary>
    public static bool MayBeIpod(DriveType type) => type != DriveType.CDRom;

    /// <summary>Open a folder laid out like an iPod (a real drive root, or a backup copy).</summary>
    public static IpodDevice? TryOpen(string root, string? label = null) =>
        File.Exists(IpodSongList.PathOn(root)) ? new IpodDevice(root, label) : null;

    public ITunesDatabase ReadDatabase() => ITunesDbReader.ReadFile(DatabasePath);

    /// <summary>
    /// Which iPod model this is. Read-only: the iPod's own description (asked over SCSI INQUIRY, only for a removable
    /// drive root, see <see cref="IpodDescriptionReader"/>), SysInfo, SysInfoExtended and the USB product id Windows
    /// reports. The GUID picks this iPod's USB device when several are plugged in and keys the in-memory cache of the
    /// description; it is never shown or stored.
    /// </summary>
    /// <param name="description">Tests pass a fake; null = <see cref="IpodDescriptionReader.Shared"/>.</param>
    public Models.IpodModelResult IdentifyModel(IIpodDescriptionSource? description = null)
    {
        var usbIds = PresentUsbIds();
        IpodGuid? guid;
        try { guid = ResolveFirewireGuid(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { guid = null; }
        var guidHex = guid?.Check == GuidCheck.Mismatch ? null : guid?.Hex;
        var pid = UsbProductId(usbIds, guidHex);
        var answer = description is null ? IpodDescriptionReader.Shared.Read(Root, guidHex) : description.Read(Root);
        return Models.IpodIdentifier.Identify(Models.IpodEvidence.Read(Root, pid).WithDescription(answer));
    }

    /// <summary>
    /// The FireWire GUID from iPod_Control\Device\SysInfo ("FirewireGuid: 0x…") or SysInfoExtended
    /// (&lt;key&gt;FireWireGUID&lt;/key&gt;&lt;string&gt;…&lt;/string&gt;). Null when neither has it
    /// (then it comes from the USB serial number: see <see cref="ResolveFirewireGuid"/>).
    /// </summary>
    public string? ReadFirewireGuid()
    {
        var deviceDir = Path.Combine(ControlDir, "Device");
        return FirewireGuidFromSysInfo(ReadIfExists(Path.Combine(deviceDir, "SysInfo")))
               ?? FirewireGuidFromSysInfoExtended(ReadIfExists(Path.Combine(deviceDir, "SysInfoExtended")));
    }

    public static string? FirewireGuidFromSysInfo(string? text)
    {
        if (text is null) return null;
        var m = SysInfoGuid().Match(text);
        return m.Success ? Normalize(m.Groups[1].Value) : null;
    }

    public static string? FirewireGuidFromSysInfoExtended(string? xml)
    {
        if (xml is null) return null;
        var m = ExtendedGuid().Match(xml);
        return m.Success ? Normalize(m.Groups[1].Value) : null;
    }

    /// <summary>":iPod_Control:Music:F01:ABCD.mp3" → "E:\iPod_Control\Music\F01\ABCD.mp3".</summary>
    public string ToLocalPath(string ipodLocation) => LocationToPath(Root, ipodLocation);

    public static string LocationToPath(string root, string ipodLocation) =>
        Path.Combine(root, ipodLocation.TrimStart(':').Replace(':', Path.DirectorySeparatorChar));

    private static string? Normalize(string hex)
    {
        hex = hex.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        hex = hex.ToUpperInvariant();
        return hex.Length == 16 && hex.All(Uri.IsHexDigit) && hex.Any(ch => ch != '0') ? hex : null;
    }

    private static string? ReadIfExists(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
    }

    [GeneratedRegex(@"FirewireGuid:\s*(0x[0-9A-Fa-f]+|[0-9A-Fa-f]{16})", RegexOptions.IgnoreCase)]
    private static partial Regex SysInfoGuid();

    [GeneratedRegex(@"<key>\s*FireWireGUID\s*</key>\s*<string>\s*([0-9A-Fa-fx]+)\s*</string>", RegexOptions.IgnoreCase)]
    private static partial Regex ExtendedGuid();
}
