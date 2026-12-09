// Ported from iOpenPod (src/storage/_writer_lock.py VolumeWriterLease), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.
using System.Security.Cryptography;
using System.Text;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// One writer per iPod across Wheelhouse windows/processes. The lock is an exclusively opened file in the host's temp
/// folder (named by a hash of the iPod's identity); nothing is created on the iPod. Dispose to release.
/// </summary>
public sealed class IpodWriterLock : IDisposable
{
    private readonly FileStream _file;

    private IpodWriterLock(FileStream file) => _file = file;

    /// <summary>
    /// Identity = the iPod's FireWire GUID (hex) or, without one, its volume serial; it is hashed and never shown or logged.
    /// Throws <see cref="InvalidOperationException"/> when another writer already holds this iPod.
    /// </summary>
    public static IpodWriterLock Acquire(string identity)
    {
        ArgumentException.ThrowIfNullOrEmpty(identity);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        var dir = Path.Combine(Path.GetTempPath(), "wheelhouse-ipod-locks");
        try
        {
            Directory.CreateDirectory(dir);
            // Refuse a lock folder that has been swapped for a link (iOpenPod does the same check).
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The writer lock folder is not a safe folder.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                "Wheelhouse couldn't set up its sync lock in the temp folder. Try again, or restart Wheelhouse. Nothing was changed.");
        }
        var path = Path.Combine(dir, hash + ".lock");
        try
        {
            // FileShare.None is the lock; a crashed process releases it with its handle, so there is no stale-lock state.
            return new IpodWriterLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.DeleteOnClose));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Already syncing this iPod in another Wheelhouse window.");
        }
    }

    public void Dispose() => _file.Dispose();
}
