using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>Whether the iPod's own database signature confirms a FireWire GUID.</summary>
public enum GuidCheck
{
    /// <summary>The iPod's current database is HASH58-signed with this GUID: safe to sign with it.</summary>
    MatchesSignature,
    /// <summary>The current database isn't HASH58-signed (nothing to check against).</summary>
    Unchecked,
    /// <summary>The current database is signed with a different GUID: don't write.</summary>
    Mismatch,
}

public sealed record IpodGuid(string Hex, string Source, GuidCheck Check)
{
    public byte[] Bytes => Hash58.ParseGuid(Hex);
}

public sealed partial class IpodDevice
{
    /// <summary>
    /// Find the FireWire GUID that signs this iPod's database: SysInfo, then SysInfoExtended, then (Windows) the serial
    /// number of each connected iPod (on an iPod classic it's the same 16 hex digits; iOpenPod reads the same value
    /// through SCSI, which needs administrator rights on Windows). Each candidate is checked against the signature
    /// already on the iPod's database, which also picks the right iPod when several are plugged in. An unsigned
    /// database accepts a USB serial only when exactly one iPod is connected. Returns null when no source has one;
    /// a candidate that doesn't match is returned as <see cref="GuidCheck.Mismatch"/>.
    /// </summary>
    public IpodGuid? ResolveFirewireGuid() => ResolveFirewireGuid(AppleUsbSerials());

    /// <summary>Same, with the connected iPods' USB serials supplied (tests).</summary>
    public IpodGuid? ResolveFirewireGuid(IReadOnlyList<string> usbSerials)
    {
        var db = File.ReadAllBytes(DatabasePath);
        // 1 = HASH58; 3 = HASHAB (nano 6th and 7th generation). Others say nothing about the GUID.
        var scheme = db.Length >= 0x32 ? BinaryPrimitives.ReadUInt16LittleEndian(db.AsSpan(0x30)) : 0;
        var signed = scheme is 1 or 3;
        var deviceDir = Path.Combine(ControlDir, "Device");
        var candidates = new List<(string? Hex, string Source)>
        {
            (FirewireGuidFromSysInfo(ReadIfExists(Path.Combine(deviceDir, "SysInfo"))), "SysInfo"),
            (FirewireGuidFromSysInfoExtended(ReadIfExists(Path.Combine(deviceDir, "SysInfoExtended"))), "SysInfoExtended"),
        };
        candidates.AddRange(usbSerials.Select(s => ((string?)Normalize(s), "USB serial number")));

        IpodGuid? mismatch = null;
        foreach (var (hex, source) in candidates)
        {
            if (hex is null) continue;
            if (!signed)
            {
                if (source.StartsWith("USB") && usbSerials.Count != 1) continue;   // can't tell which iPod this is
                return new IpodGuid(hex, source, GuidCheck.Unchecked);
            }
            if (scheme == 3 ? Nano.HashAb.Verify(db, Hash58.ParseGuid(hex)) : Hash58.Verify(db, Hash58.ParseGuid(hex))) return new IpodGuid(hex, source, GuidCheck.MatchesSignature);
            mismatch ??= new IpodGuid(hex, source, GuidCheck.Mismatch);
        }
        return mismatch;
    }

    /// <summary>
    /// The FireWire GUID in a Windows device instance id, or null. Two places carry it: the USB device,
    /// <c>USB\VID_05AC&amp;PID_1261\000A27001C3D4E5F</c> (Apple iPod PIDs 0x12xx only), and the iPod's disk,
    /// <c>USBSTOR\DISK&amp;VEN_APPLE&amp;PROD_IPOD&amp;REV_1.62\7&amp;2C5D2BAD&amp;0&amp;000A27001C3D4E5F&amp;0</c> (the part
    /// before the GUID is optional). Windows sometimes gives the USB device a made-up id instead of its serial
    /// (seen after re-plugging); the disk id still has it.
    /// </summary>
    public static string? FirewireGuidFromUsbInstanceId(string instanceId)
    {
        var m = UsbInstanceId().Match(instanceId);
        if (!m.Success) m = UsbStorInstanceId().Match(instanceId);
        return m.Success ? Normalize(m.Groups[1].Value) : null;
    }

    [GeneratedRegex(@"^USB\\VID_05AC&PID_12[0-9A-F]{2}\\([0-9A-F]{16})$", RegexOptions.IgnoreCase)]
    private static partial Regex UsbInstanceId();

    [GeneratedRegex(@"^USBSTOR\\DISK&VEN_APPLE&PROD_IPOD[^\\]*\\(?:[^\\]*&)?([0-9A-F]{16})&[0-9]+$", RegexOptions.IgnoreCase)]
    private static partial Regex UsbStorInstanceId();

    /// <summary>
    /// GUIDs of every connected iPod, from its USB device id or its disk id (Windows; empty elsewhere), one entry per
    /// iPod. Needs no administrator rights.
    /// </summary>
    public static IReadOnlyList<string> AppleUsbSerials()
    {
        if (!OperatingSystem.IsWindows()) return [];
        return PresentDeviceIds("USB").Concat(PresentDeviceIds("USBSTOR"))
            .Select(FirewireGuidFromUsbInstanceId).OfType<string>().Distinct().ToList();
    }

    /// <summary>
    /// The USB product id (0x12xx) of the connected iPod, as Windows reports it (even one not in iOpenPod's list: the
    /// identifier decides what it means). It is the Apple USB device whose id carries <paramref name="guidHex"/>, or
    /// else the only Apple 0x12xx device present (Windows sometimes gives the USB device a made-up id after a re-plug).
    /// When several are present, only product ids in iOpenPod's model list are considered, so an iPhone or other Apple
    /// device plugged in at the same time doesn't get in the way. When the GUID is known, a device whose id is a
    /// different GUID is another iPod and never chosen. Null when it can't tell.
    /// </summary>
    public static int? UsbProductId(IEnumerable<string> usbInstanceIds, string? guidHex)
    {
        var devices = usbInstanceIds.Select(id => UsbProduct().Match(id)).Where(m => m.Success)
            .Select(m => (Pid: Convert.ToInt32(m.Groups[1].Value, 16), Serial: m.Groups[2].Value)).ToList();
        if (guidHex is not null)
            foreach (var (pid, serial) in devices)
                if (string.Equals(serial, guidHex, StringComparison.OrdinalIgnoreCase))
                    return pid;
        var choices = devices.Count == 1 ? devices : devices.Where(d => Models.IpodModelCatalog.IsKnownProduct(d.Pid)).ToList();
        if (guidHex is not null) choices = choices.Where(d => !GuidSerial().IsMatch(d.Serial)).ToList();
        return choices.Count == 1 ? choices[0].Pid : null;
    }

    /// <summary>A USB device id that is a real 16-hex-digit GUID (a made-up one after a re-plug contains '&amp;').</summary>
    [GeneratedRegex("^[0-9A-F]{16}$", RegexOptions.IgnoreCase)]
    private static partial Regex GuidSerial();

    /// <summary>This machine's present USB device ids (Windows; empty elsewhere).</summary>
    public static IReadOnlyList<string> PresentUsbIds() => OperatingSystem.IsWindows() ? PresentDeviceIds("USB") : [];

    [GeneratedRegex(@"^USB\\VID_05AC&PID_(12[0-9A-F]{2})\\(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex UsbProduct();

    private static string[] PresentDeviceIds(string enumerator)
    {
        const uint flags = 0x1 | 0x100;   // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
        if (CM_Get_Device_ID_List_Size(out var length, enumerator, flags) != 0 || length <= 1) return [];
        var buffer = new char[length];
        if (CM_Get_Device_ID_List(enumerator, buffer, length, flags) != 0) return [];
        return new string(buffer).Split(char.MinValue, StringSplitOptions.RemoveEmptyEntries);
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CM_Get_Device_ID_List_Size(out int length, string filter, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, int length, uint flags);
}
