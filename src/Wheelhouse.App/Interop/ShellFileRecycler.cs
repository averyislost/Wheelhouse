using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Wheelhouse.App.Services;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Interop;

/// <summary>
/// Moves files and folders to the Recycle Bin with the Windows shell (IFileOperation with FOFX_RECYCLEONDELETE). A
/// permanent delete is impossible: before each item the shell says whether it will be recycled, and anything it would
/// delete for good is refused (it stays, reported as "no Recycle Bin on that drive"). Two more guards: FOF_WANTNUKEWARNING
/// (Windows asks first if the refusal were ever bypassed), and an item reported done without a Recycle Bin copy is
/// reported as deleted, never counted as moved. Retries, and which paths went and
/// why, are <see cref="FileRecyclerBase"/> (checked by the self-test with a fake); this file only makes the Windows calls,
/// so it can only be checked in the real app. Called off the UI thread; the shell work runs on its own STA thread.
/// </summary>
internal sealed class ShellFileRecycler : FileRecyclerBase
{
    /// <summary>The main window's handle, for any shell message (none is expected with these flags).</summary>
    public IntPtr Owner { get; set; }

    protected override IReadOnlyDictionary<string, int>? SendToRecycleBin(IReadOnlyList<string> paths)
    {
        var sink = new DeleteSink();
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { Run(paths, sink); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true, Name = "Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null && error is not COMException) Log.Error("Recycle Bin", error);
        return sink.Results;
    }

    private void Run(IReadOnlyList<string> paths, DeleteSink sink)
    {
        var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidFileOperation)!)!;
        var items = new List<IShellItem>();
        uint cookie = 0;
        var advised = false;
        try
        {
            // FOF_WANTNUKEWARNING is a second guard: if anything got past the sink's refusal, Windows would ask (in
            // front of Wheelhouse) before deleting for good instead of doing it silently.
            op.SetOperationFlags(FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE);
            if (Owner != IntPtr.Zero) op.SetOwnerWindow(Owner);
            op.Advise(sink, out cookie);
            advised = true;
            foreach (var path in paths)
            {
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(Path.GetFullPath(path), IntPtr.Zero, ref iid, out var item) < 0 || item is null) continue;
                items.Add(item);
                op.DeleteItem(item, IntPtr.Zero);
            }
            if (items.Count > 0)
            {
                try { op.PerformOperations(); }
                catch (COMException) { /* a refused or failed item ends the batch; the sink and what's left tell the rest */ }
            }
        }
        finally
        {
            if (advised)
            {
                try { op.Unadvise(cookie); }
                catch (COMException) { }
            }
            foreach (var item in items) Marshal.FinalReleaseComObject(item);
            Marshal.FinalReleaseComObject(op);
        }
    }

    /// <summary>Refuses any delete the shell won't send to the Recycle Bin, and notes each item's result.</summary>
    [ComVisible(true)]
    private sealed class DeleteSink : IFileOperationProgressSink
    {
        public Dictionary<string, int> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            if ((dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0) return S_OK;
            if (PathOf(psiItem) is { } path) Results[path] = Cancelled;
            return Cancelled;   // would be a permanent delete: refuse (this ends the rest of the batch too)
        }

        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            if (PathOf(psiItem) is { } path && !(Results.TryGetValue(path, out var mine) && mine == Cancelled))
                // Success with no Recycle Bin copy means it was deleted, not recycled: reported, never counted as moved.
                Results[path] = hrDelete >= 0 && psiNewlyCreated is null ? DeletedNotRecycledCode : hrDelete;
            if (psiNewlyCreated is not null) Marshal.ReleaseComObject(psiNewlyCreated);
            return S_OK;
        }

        private static string? PathOf(IShellItem item)
        {
            try
            {
                item.GetDisplayName(SIGDN_FILESYSPATH, out var path);
                return path;
            }
            catch (COMException) { return null; }
        }

        public int StartOperations() => S_OK;
        public int FinishOperations(int hrResult) => S_OK;
        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName) => S_OK;
        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName, int hrRename, IShellItem? psiNewlyCreated) => S_OK;
        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, string? pszNewName) => S_OK;
        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated) => S_OK;
        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, string? pszNewName) => S_OK;
        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated) => S_OK;
        public int PreNewItem(uint dwFlags, IShellItem? psiDestinationFolder, string? pszNewName) => S_OK;
        public int PostNewItem(uint dwFlags, IShellItem? psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) => S_OK;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => S_OK;
        public int ResetTimer() => S_OK;
        public int PauseTimer() => S_OK;
        public int ResumeTimer() => S_OK;
    }

    /// <summary>
    /// Free room in the Recycle Bin of the path's drive: its maximum size (per-drive setting, or 5% of the drive when
    /// there is none, which is no more than Windows' own default) minus what it holds now. 0 if the drive is set to
    /// delete files immediately; null if anything can't be read.
    /// </summary>
    public override long? RecycleBinRoom(string path)
    {
        try
        {
            var root = MountPoint(path);
            if (root is null || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var info = new SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBinW(root, ref info) < 0) return null;
            var volume = new char[64];
            if (!GetVolumeNameForVolumeMountPointW(root, volume, (uint)volume.Length)) return null;
            var name = new string(volume).TrimEnd('\0');           // \\?\Volume{guid}\
            var open = name.IndexOf('{');
            var close = name.IndexOf('}');
            if (open < 0 || close < open) return null;
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[open..(close + 1)]);
            if (key?.GetValue("NukeOnDelete") is int nuke && nuke != 0) return 0;
            long max;
            if (key?.GetValue("MaxCapacity") is int mb && mb > 0) max = mb * 1024L * 1024L;
            else if (GetDiskFreeSpaceExW(root, out _, out var total, out _)) max = (long)(total / 20);
            else return null;
            return Math.Max(0, max - info.i64Size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or System.Security.SecurityException or ExternalException)
        {
            return null;
        }
    }

    /// <summary>The volume's mount point (e.g. "C:\" or a folder a drive is mounted in), so each volume's own Recycle Bin is measured.</summary>
    public override string VolumeOf(string path) => MountPoint(path) ?? base.VolumeOf(path);

    private static string? MountPoint(string path)
    {
        try
        {
            var buffer = new char[1024];
            if (!GetVolumePathNameW(Path.GetFullPath(path), buffer, (uint)buffer.Length)) return null;
            var mount = new string(buffer).TrimEnd('\0');
            return mount.Length == 0 ? null : Path.EndsInDirectorySeparator(mount) ? mount : mount + Path.DirectorySeparatorChar;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    // ---- Windows declarations ----

    private const uint FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400,
        FOF_WANTNUKEWARNING = 0x4000, FOFX_RECYCLEONDELETE = 0x00080000, TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x80, SIGDN_FILESYSPATH = 0x80058000;
    private const int S_OK = 0;
    private static readonly Guid ClsidFileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, [Out] char[] lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string lpszFileName, [Out] char[] lpszVolumePathName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string lpDirectoryName, out ulong lpFreeBytesAvailable, out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOperationFlags(uint dwOperationFlags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        void SetProgressDialog(IntPtr popd);
        void SetProperties(IntPtr pproparray);
        void SetOwnerWindow(IntPtr hwndOwner);
        void ApplyPropertiesToItem(IShellItem psiItem);
        void ApplyPropertiesToItems(IntPtr punkItems);
        void RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        void RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        void MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        void CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszCopyName, IntPtr pfopsItem);
        void CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        void DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
        void DeleteItems(IntPtr punkItems);
        void NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IntPtr pfopsItem);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrRename, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrMove, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem? psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem? psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem? psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName,
            [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
