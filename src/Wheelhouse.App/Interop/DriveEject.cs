using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.App.Interop;

/// <summary>
/// Ejects a drive the way Windows' "Eject" does for a USB disk: flush, lock, dismount, allow removal, eject. The order
/// of steps and the messages are <see cref="DriveEjector"/> (checked by the self-test on a fake); this file only makes
/// the Windows calls, so it can only be checked on real hardware (stage 4).
/// </summary>
internal static class DriveEject
{
    /// <summary>Folders whose drives are never ejected (Wheelhouse's data folder and the music folders). The App sets it.</summary>
    public static Func<IEnumerable<string>> ProtectedPaths { get; set; } = () => [];

    private static readonly DriveEjector Ejector = new(Open, protectedPaths: () => ProtectedPaths?.Invoke() ?? []);

    /// <summary>Flushes and ejects the drive at <paramref name="root"/> ("E:\"). Null = done; otherwise a plain message.</summary>
    public static string? Eject(string root) => Ejector.Eject(root);

    private static (IEjectVolume? Volume, int Error) Open(string devicePath)
    {
        var handle = CreateFile(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            return (null, error);
        }
        return (new Volume(handle), 0);
    }

    private sealed class Volume(SafeFileHandle handle) : IEjectVolume
    {
        public int Flush() => FlushFileBuffers(handle) ? 0 : Marshal.GetLastWin32Error();
        public int Lock() => Control(FSCTL_LOCK_VOLUME);
        public int Dismount() => Control(FSCTL_DISMOUNT_VOLUME);

        public int AllowRemoval()
        {
            var prevent = new byte[1];   // PREVENT_MEDIA_REMOVAL { BOOLEAN PreventMediaRemoval = FALSE }
            return Control(IOCTL_STORAGE_MEDIA_REMOVAL, prevent);
        }

        public int Eject() => Control(IOCTL_STORAGE_EJECT_MEDIA);

        public void Dispose() => handle.Dispose();

        private int Control(uint code, byte[]? input = null) =>
            DeviceIoControl(handle, code, input, input?.Length ?? 0, null, 0, out _, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();
    }

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;
    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint ioControlCode, byte[]? inBuffer, int inBufferSize,
        byte[]? outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);
}
