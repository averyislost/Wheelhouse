using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Wheelhouse.Cd.Windows;

/// <summary>
/// A real CD drive, through Windows' own CD-ROM driver: the table of contents, CD-Text, raw audio sectors, the reading speed and eject. Opened for
/// reading only and shared with other programs; no administrator rights needed. One call at a time (a lock), so a page
/// and an import can both hold it. The parsing and error rules are in <see cref="CdDriveData"/>, where they are checked.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsCdDrive : ICdDrive, IDisposable
{
    private const uint InquiryTimeoutSeconds = 10;

    private readonly SafeFileHandle _handle;
    private readonly object _lock = new();

    public DriveIdentity Identity { get; }

    private WindowsCdDrive(SafeFileHandle handle, DriveIdentity identity) => (_handle, Identity) = (handle, identity);

    /// <summary>Opens the drive "D", "D:" or "D:\". It works without a disc too; <see cref="ReadToc"/> then says so.</summary>
    /// <exception cref="ArgumentException">Not a CD drive's letter (nothing was opened); the message can be shown.</exception>
    /// <exception cref="CdReadException">Windows wouldn't open it.</exception>
    public static WindowsCdDrive Open(string? drive)
    {
        var letter = CdDriveData.DriveLetter(drive, l => new DriveInfo(l.ToString()).DriveType);
        var path = $@"\\.\{letter}:";
        var handle = NativeCd.CreateFile(path, NativeCd.GenericRead, NativeCd.ShareReadWrite, 0, NativeCd.OpenExisting, 0, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw Error(-1, $"The CD drive {letter}: couldn't be opened", error);
        }
        return new WindowsCdDrive(handle, ReadIdentity(path));
    }

    public CdToc ReadToc()
    {
        var request = new NativeCd.ReadTocEx();   // format 0 (the plain TOC), sector addresses, from the first track
        var buffer = new byte[CdDriveData.TocBytes];
        int returned;
        lock (_lock)
            fixed (byte* to = buffer)
                if (!NativeCd.DeviceIoControl(_handle, NativeCd.IoctlCdromReadTocEx, &request, sizeof(NativeCd.ReadTocEx), to, buffer.Length, out returned, 0))
                    throw Error(-1, "The CD's table of contents couldn't be read", Marshal.GetLastPInvokeError());
        try { return CdDriveData.ParseToc(buffer.AsSpan(0, Math.Clamp(returned, 0, buffer.Length))); }
        catch (FormatException e) { throw new CdReadException(-1, $"The CD's table of contents makes no sense ({e.Message})", inner: e); }
    }

    public CdText? ReadCdText()
    {
        // As the drives' standard has it: the header alone says how much there is, then all of it.
        var header = new byte[CdText.HeaderBytes];
        if (ReadCdText(header) < header.Length) return null;
        var length = BinaryPrimitives.ReadUInt16BigEndian(header) + 2;
        if (length < CdText.HeaderBytes + CdText.PackBytes) return null;
        var answer = new byte[Math.Min(length, CdText.MaxBytes)];
        return CdText.Parse(answer.AsSpan(0, ReadCdText(answer)));
    }

    /// <summary>How many bytes of CD-Text came; 0 when Windows or the drive refuses (a disc without any, mostly).</summary>
    private int ReadCdText(byte[] into)
    {
        var request = new NativeCd.ReadTocEx { FormatAndMsf = NativeCd.TocFormatCdText };
        int returned;
        lock (_lock)
            fixed (byte* to = into)
                if (!NativeCd.DeviceIoControl(_handle, NativeCd.IoctlCdromReadTocEx, &request, sizeof(NativeCd.ReadTocEx), to, into.Length, out returned, 0))
                    return 0;
        return Math.Clamp(returned, 0, into.Length);
    }

    public void ReadSectors(int lba, int count, Span<byte> into)
    {
        CdDriveData.CheckRead(lba, count, into.Length);
        var request = new NativeCd.RawReadInfo { DiskOffset = lba * 2048L, SectorCount = (uint)count, TrackMode = NativeCd.TrackModeCdda };
        var bytes = count * CdAudio.SectorBytes;
        int returned;
        lock (_lock)
            fixed (byte* to = into)
                if (!NativeCd.DeviceIoControl(_handle, NativeCd.IoctlCdromRawRead, &request, sizeof(NativeCd.RawReadInfo), to, bytes, out returned, 0))
                    throw Error(lba, "The CD couldn't be read", Marshal.GetLastPInvokeError());
        if (returned != bytes) throw new CdReadException(lba, $"The drive gave {returned} bytes instead of {bytes}");
    }

    public void Eject()
    {
        lock (_lock)
            if (!NativeCd.DeviceIoControl(_handle, NativeCd.IoctlStorageEjectMedia, null, 0, null, 0, out _, 0))
                throw Error(-1, "The CD couldn't be ejected", Marshal.GetLastPInvokeError());
    }

    public bool TrySetSpeed(int? times)
    {
        var request = new NativeCd.SetSpeed { ReadSpeed = CdDriveData.SpeedKBps(times), WriteSpeed = CdDriveData.FullSpeed };
        lock (_lock)
            return !_handle.IsClosed && NativeCd.DeviceIoControl(_handle, NativeCd.IoctlCdromSetSpeed, &request, sizeof(NativeCd.SetSpeed), null, 0, out _, 0);
    }

    public void Dispose() { lock (_lock) _handle.Dispose(); }

    /// <summary>
    /// Vendor, model and revision from the standard INQUIRY page (never the serial number). Windows wants read and write
    /// access for a pass-through command, so it has a handle of its own for the moment it takes; the command only reads.
    /// If Windows or the drive refuses, the drive still works but is <see cref="DriveIdentity.Unknown"/>.
    /// </summary>
    private static DriveIdentity ReadIdentity(string path)
    {
        using var handle = NativeCd.CreateFile(path, NativeCd.GenericRead | NativeCd.GenericWrite, NativeCd.ShareReadWrite, 0, NativeCd.OpenExisting, 0, 0);
        if (handle.IsInvalid) return DriveIdentity.Unknown;
        // Word-aligned for the adapter; the request is one struct, the same for the way in and out.
        var buffer = NativeMemory.AlignedAlloc(CdDriveData.InquiryBytes, 16);
        try
        {
            new Span<byte>(buffer, CdDriveData.InquiryBytes).Clear();
            var size = sizeof(NativeCd.ScsiPassThroughDirect);
            var request = new NativeCd.ScsiPassThroughDirect
            {
                Length = (ushort)size,
                CdbLength = (byte)CdDriveData.InquiryCdb.Length,
                DataIn = NativeCd.ScsiDataIn,
                DataTransferLength = CdDriveData.InquiryBytes,
                TimeOutValue = InquiryTimeoutSeconds,
                DataBuffer = (nint)buffer,
            };
            CdDriveData.InquiryCdb.CopyTo((Span<byte>)request.Cdb);
            return NativeCd.DeviceIoControl(handle, NativeCd.IoctlScsiPassThroughDirect, &request, size, &request, size, out _, 0) && request.ScsiStatus == 0
                ? CdDriveData.ParseInquiry(new ReadOnlySpan<byte>(buffer, CdDriveData.InquiryBytes))
                : DriveIdentity.Unknown;
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }

    private static CdReadException Error(int lba, string what, int win32Error) =>
        new(lba, $"{what} (Windows error {win32Error})", CdDriveData.KindOf(win32Error));
}
