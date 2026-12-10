namespace Wheelhouse.Core.Library;

/// <summary>Small helpers for safe file saves: write a temp file, then swap it in, and rotate backups.</summary>
public static class AtomicFile
{
    /// <summary>Writes <paramref name="temp"/> and flushes it to disk, so a crash never leaves a half-written file behind.</summary>
    public static void WriteTemp(string temp, Action<Stream> write)
    {
        using var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        write(stream);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Swaps <paramref name="temp"/> in as <paramref name="path"/>. If a file is already there and
    /// <paramref name="previousPath"/> is given, the old one is kept under that name. File.Replace does it in one
    /// step on Windows, so there's never a moment without a file.
    /// </summary>
    public static void Swap(string temp, string path, string? previousPath = null)
    {
        if (File.Exists(path)) File.Replace(temp, path, previousPath, ignoreMetadataErrors: true);
        else File.Move(temp, path);
    }

    /// <summary>
    /// Shifts backups up by one (backup 1 is newest, the oldest of <paramref name="count"/> is dropped) and copies
    /// <paramref name="source"/> in as backup 1.
    /// </summary>
    public static void RotateBackups(string source, Func<int, string> backupPath, int count)
    {
        var oldest = backupPath(count);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (var n = count - 1; n >= 1; n--)
        {
            var from = backupPath(n);
            if (File.Exists(from)) File.Move(from, backupPath(n + 1));
        }
        var newest = backupPath(1);
        File.Copy(source, newest);
        File.SetLastWriteTimeUtc(newest, DateTime.UtcNow);
    }
}
