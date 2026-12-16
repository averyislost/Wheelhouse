using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Wheelhouse.Cd.Windows;

/// <summary>The Windows calls, codes and structs <see cref="WindowsCdDrive"/> uses (winioctl.h, ntddcdrm.h,
/// ntddscsi.h). Every one of them only reads, except the eject and the reading speed; none writes to a
/// disc. The self-test checks the codes and sizes.</summary>
internal static unsafe partial class NativeCd
{
    public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    public const uint ShareReadWrite = 0x3, OpenExisting = 3;

    public const uint IoctlCdromReadTocEx = 0x00024054;
    public const uint IoctlCdromRawRead = 0x0002403E;
    public const uint IoctlCdromSetSpeed = 0x00024060;
    public const uint IoctlStorageEjectMedia = 0x002D4808;
    public const uint IoctlScsiPassThroughDirect = 0x0004D014;

    /// <summary>CDROM_READ_TOC_EX_FORMAT_CDTEXT, for <see cref="ReadTocEx.FormatAndMsf"/>.</summary>
    public const byte TocFormatCdText = 5;

    public const int TrackModeCdda = 2;
    public const byte ScsiDataIn = 1;

    /// <summary>CDROM_READ_TOC_EX. <see cref="FormatAndMsf"/>: the format in the low 4 bits (0 = the plain TOC, 5 = CD-Text), the top
    /// bit = addresses as minutes/seconds/frames (0 = as sector numbers).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ReadTocEx
    {
        public byte FormatAndMsf, SessionTrack, Reserved2, Reserved3;
    }

    /// <summary>RAW_READ_INFO. The offset counts 2048 bytes a sector, whatever is read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RawReadInfo
    {
        public long DiskOffset;
        public uint SectorCount;
        public int TrackMode;
    }

    /// <summary>CDROM_SET_SPEED. All zero but the speeds (kB/s, 0xFFFF = full speed): CdromSetSpeed, CdromDefaultRotation.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SetSpeed
    {
        public int RequestType;
        public ushort ReadSpeed, WriteSpeed;
        public int RotationControl;
    }

    /// <summary>SCSI_PASS_THROUGH_DIRECT (as in Wheelhouse.IPod's <c>WindowsScsiInquiry</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ScsiPassThroughDirect
    {
        public ushort Length;
        public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseInfoLength, DataIn;
        public uint DataTransferLength, TimeOutValue;
        public nint DataBuffer;
        public uint SenseInfoOffset;
        public Cdb16 Cdb;
    }

    [InlineArray(16)]
    public struct Cdb16
    {
        private byte _element0;
    }

    /// <summary>For the self-test: the four structs' sizes, and where the pass-through's data pointer sits.</summary>
    public static (int Toc, int RawRead, int Speed, int Scsi, int ScsiBufferAt) StructSizes =>
        (sizeof(ReadTocEx), sizeof(RawReadInfo), sizeof(SetSpeed), sizeof(ScsiPassThroughDirect), (int)Marshal.OffsetOf<ScsiPassThroughDirect>(nameof(ScsiPassThroughDirect.DataBuffer)));

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* inBuffer, int inSize, void* outBuffer, int outSize, out int returned, nint overlapped);
}

/// <summary>What the drive's bytes and Windows' error numbers mean: pure, so it is checked without a drive.</summary>
internal static class CdDriveData
{
    /// <summary>CDROM_TOC: a 4-byte header and at most 100 entries of 8 bytes.</summary>
    public const int TocBytes = 4 + 100 * 8;
    /// <summary>Only the standard INQUIRY fields. What follows them is the maker's own and can hold a serial number.</summary>
    public const int InquiryBytes = 36;

    /// <summary>INQUIRY for the standard page (EVPD = 0); never the serial number page.</summary>
    public static ReadOnlySpan<byte> InquiryCdb => [0x12, 0, 0, 0, InquiryBytes, 0];

    /// <summary>The letter in "D", "D:" or "D:\", if it is a CD drive. Anything else is refused before any drive is opened.</summary>
    /// <exception cref="ArgumentException">Not a drive letter, or not a CD drive; the message can be shown.</exception>
    public static char DriveLetter(string? drive, Func<char, DriveType> typeOf)
    {
        if (drive is not { Length: >= 1 and <= 3 } || !char.IsAsciiLetter(drive[0]) || drive[1..] is not ("" or ":" or @":\"))
            throw new ArgumentException($"\"{drive}\" isn't a drive letter (for example D:).");
        var letter = char.ToUpperInvariant(drive[0]);
        if (typeOf(letter) != DriveType.CDRom) throw new ArgumentException($"{letter}: isn't a CD drive.");
        return letter;
    }

    /// <summary>"As fast as the drive can", for <see cref="NativeCd.SetSpeed"/>.</summary>
    public const ushort FullSpeed = 0xFFFF;

    /// <summary>A multiple of playing speed (1x = 176.4 kB/s) as the drive wants it, in whole kB/s: at least 1x, and null or
    /// more than fits = full speed.</summary>
    public static ushort SpeedKBps(int? times) => times is { } x ? (ushort)Math.Min(Math.Max(x, 1) * 1764L / 10, FullSpeed) : FullSpeed;

    public static void CheckRead(int lba, int count, int bufferBytes)
    {
        if (lba < 0) throw new ArgumentOutOfRangeException(nameof(lba));
        if (count is < 1 or > SecureReader.BlockSectors) throw new ArgumentOutOfRangeException(nameof(count), $"1 to {SecureReader.BlockSectors} sectors at a time.");
        if (bufferBytes < count * CdAudio.SectorBytes) throw new ArgumentException("The buffer is too small for these sectors.");
    }

    /// <summary>
    /// Reads a TOC answer (format 0, sector addresses): a big-endian length (of what follows it), the first and last track
    /// number, then 8 bytes per track (reserved, ADR/control, number, reserved, big-endian start) and the lead-out as
    /// number 0xAA. Control bit 2 = a data track. Anything that can't be a disc is refused.
    /// </summary>
    /// <exception cref="FormatException">It isn't a usable table of contents.</exception>
    public static CdToc ParseToc(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4) throw new FormatException("cut off");
        var length = BinaryPrimitives.ReadUInt16BigEndian(bytes) + 2;
        if (length > bytes.Length) throw new FormatException("cut off");
        int first = bytes[2], last = bytes[3];
        var tracks = new List<CdTrack>();
        int? leadOut = null;
        for (var at = 4; at + 8 <= length && leadOut is null; at += 8)
        {
            int number = bytes[at + 2];
            var start = BinaryPrimitives.ReadInt32BigEndian(bytes[(at + 4)..]);
            if (start < 0 || tracks.Count > 0 && start <= tracks[^1].StartLba) throw new FormatException("the tracks' starts are out of order");
            if (number == 0xAA) leadOut = start;
            else if (number != first + tracks.Count || number is < 1 or > 99) throw new FormatException("the track numbers are out of order");
            else tracks.Add(new CdTrack(number, start, (bytes[at + 1] & 0x04) == 0));
        }
        if (tracks.Count == 0 || tracks[^1].Number != last) throw new FormatException("tracks are missing");
        if (leadOut is null) throw new FormatException("the lead-out is missing");
        var toc = new CdToc(tracks, leadOut.Value);
        if (toc.LastAudio is { } audio && toc.LengthSectors(audio.Number) <= 0) throw new FormatException("the data track starts too soon after the songs");
        return toc;
    }

    /// <summary>Vendor (8 bytes), model (16) and revision (4) from a standard INQUIRY answer, as plain text.</summary>
    public static DriveIdentity ParseInquiry(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < InquiryBytes) return DriveIdentity.Unknown;
        static string Text(ReadOnlySpan<byte> field)
        {
            var b = new StringBuilder(field.Length);
            foreach (var ch in field) b.Append(ch is > 0x20 and < 0x7F ? (char)ch : ' ');
            return b.ToString().Trim();
        }
        return new DriveIdentity(Text(bytes[8..16]), Text(bytes[16..32]), Text(bytes[32..36]));
    }

    /// <summary>What a Windows error number means for an import. An unknown one counts as a bad sector: the reader tries
    /// again, checks that the disc is still there, and then reports it as unreadable, so nothing is hidden. "Access
    /// denied" (5) counts as the drive going away: Windows let us open it, so a refusal afterwards means it is being
    /// removed. When opening it fails that way, <see cref="WindowsCdDrive.Open"/>'s message says it couldn't be opened.</summary>
    public static CdReadErrorKind KindOf(int win32Error) => win32Error switch
    {
        21 or 34 or 1006 or 1110 or 1112 or 1785 =>                    // not ready, wrong disk, volume changed, media changed,
            CdReadErrorKind.NoDisc,                                    // no media in drive, unrecognised media
        2 or 3 or 5 or 6 or 15 or 20 or 22 or 55 or 433 or 1167 or 1617 => // not found, access denied, invalid handle/drive, bad unit, bad
            CdReadErrorKind.DriveGone,                                 // command, device not there, no such device, not connected, removed
        _ => CdReadErrorKind.SectorError,
    };
}
