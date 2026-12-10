// Ported from iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod) src/storage/platform/windows.py
// (WindowsPlatformAdapter.probe, _scsi_inquiry) at a03fa8d44f1d90c7281723aa54321c08608937fe.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// Sends EVPD INQUIRY to a drive through IOCTL_SCSI_PASS_THROUGH_DIRECT. Windows needs read+write access on the
/// volume handle for pass-through, but the only command this class can send is <see cref="IpodDescription.InquiryCdb"/>
/// (data in, nothing is ever written). Works as a normal user on averyislost's iPod (tested Dec 10 2026).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsScsiInquiry : IScsiInquiry, IDisposable
{
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 0x3, OpenExisting = 3;
    private const uint IoctlScsiPassThroughDirect = 0x0004D014;
    private const byte ScsiIoctlDataIn = 1;
    private const uint TimeoutSeconds = 10;

    private readonly SafeFileHandle _handle;

    private WindowsScsiInquiry(SafeFileHandle handle) => _handle = handle;

    /// <summary>Opens \\.\E: for drive letter "E"; null if Windows refuses (no error is shown).</summary>
    public static WindowsScsiInquiry? Open(string driveLetter)
    {
        var handle = CreateFile(@"\\.\" + driveLetter + ":", GenericRead | GenericWrite, ShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid) { handle.Dispose(); return null; }
        return new WindowsScsiInquiry(handle);
    }

    public unsafe byte[]? Inquire(byte page)
    {
        // A short transfer is safe: the buffer starts zeroed and IpodDescription's Payload caps the length to what the
        // 4-byte header says and to the buffer's size.
        var buffer = new byte[IpodDescription.AllocationLength];
        fixed (byte* data = buffer)
        {
            var request = new ScsiPassThroughDirect
            {
                Length = (ushort)sizeof(ScsiPassThroughDirect),
                CdbLength = 6,
                DataIn = ScsiIoctlDataIn,
                DataTransferLength = (uint)buffer.Length,
                TimeOutValue = TimeoutSeconds,
                DataBuffer = (nint)data,
            };
            IpodDescription.InquiryCdb(page).CopyTo((Span<byte>)request.Cdb);
            // One struct on the stack (already fixed), the same pointer for the in and the out buffer: nothing is copied.
            var size = sizeof(ScsiPassThroughDirect);
            if (!DeviceIoControl(_handle, IoctlScsiPassThroughDirect, &request, size, &request, size, out _, 0)) return null;
            return request.ScsiStatus == 0 ? buffer : null;
        }
    }

    public void Dispose() => _handle.Dispose();

    /// <summary>SCSI_PASS_THROUGH_DIRECT; blittable (the CDB is an inline array), 56 bytes on x64.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ScsiPassThroughDirect
    {
        public ushort Length;
        public byte ScsiStatus, PathId, TargetId, Lun, CdbLength, SenseInfoLength, DataIn;
        public uint DataTransferLength, TimeOutValue;
        public nint DataBuffer;
        public uint SenseInfoOffset;
        public Cdb16 Cdb;
    }

    [InlineArray(16)]
    private struct Cdb16
    {
        private byte _element0;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint code, ScsiPassThroughDirect* inBuffer, int inSize,
        ScsiPassThroughDirect* outBuffer, int outSize, out int returned, nint overlapped);
}
