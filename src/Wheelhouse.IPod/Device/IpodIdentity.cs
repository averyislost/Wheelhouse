// Ported in spirit from iOpenPod (src/storage/_writer_lock.py: the lock is named by a hash of the volume's identity),
// Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// How Wheelhouse tells one iPod from another: the FireWire GUID when known, otherwise the volume serial number.
/// An identity is private: it is hashed for file names and never shown or logged.
/// </summary>
public static class IpodIdentity
{
    public static string For(string? firewireGuidHex, string? volumeSerial)
    {
        if (!string.IsNullOrWhiteSpace(firewireGuidHex)) return "guid:" + firewireGuidHex.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(volumeSerial)) return "volume:" + volumeSerial.Trim();
        throw new InvalidOperationException(
            "Wheelhouse can't tell which iPod this is (no FireWire GUID or volume serial). Nothing was changed.");
    }

    /// <summary>A file-name-safe key for an identity: lowercase SHA-256 hex.</summary>
    public static string FileKey(string identity)
    {
        ArgumentException.ThrowIfNullOrEmpty(identity);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }

    /// <summary>The volume serial number of the drive holding <paramref name="root"/> as 8 uppercase hex digits; null off Windows or on failure.</summary>
    public static string? VolumeSerial(string root)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(root)) return null;
        try
        {
            var drive = Path.GetPathRoot(Path.GetFullPath(root));
            if (string.IsNullOrEmpty(drive)) return null;
            return GetVolumeInformationW(drive, null, 0, out var serial, out _, out _, null, 0)
                ? serial.ToString("X8") : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string rootPathName, StringBuilder? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer, int fileSystemNameSize);
}
