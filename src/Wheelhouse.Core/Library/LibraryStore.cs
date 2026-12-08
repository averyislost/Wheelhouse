using System.Text.Json;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Library;

/// <summary>
/// Saves and loads library.json safely:
/// - writes to a temporary file first, flushes it to disk, then swaps it in, so a crash or power
///   cut mid-save never leaves a half-written library;
/// - keeps rotating backups (library.bak1.json is newest) and falls back to them if the main file
///   is damaged.
/// </summary>
public sealed class LibraryStore
{
    public const int BackupCount = 5;
    private static readonly TimeSpan BackupInterval = TimeSpan.FromHours(6);

    private readonly string _folder;
    private readonly object _ioLock = new();

    public LibraryStore(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
    }

    public string LibraryPath => Path.Combine(_folder, "library.json");

    /// <summary>The library as it was before the most recent save.</summary>
    public string PreviousPath => Path.Combine(_folder, "library.prev.json");

    public string BackupPath(int n) => Path.Combine(_folder, $"library.bak{n}.json");

    /// <summary>Set when the main file could not be read and a backup was used instead.</summary>
    public string? RecoveredFrom { get; private set; }

    public LibraryData Load()
    {
        lock (_ioLock)
        {
            RecoveredFrom = null;
            var candidates = new[] { LibraryPath, PreviousPath }.Concat(Enumerable.Range(1, BackupCount).Select(BackupPath)).ToList();
            if (!candidates.Any(File.Exists))
                return new LibraryData();

            foreach (var candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    using var stream = File.OpenRead(candidate);
                    var data = JsonSerializer.Deserialize(stream, LibraryJsonContext.Default.LibraryData);
                    if (data is null) continue;
                    if (candidate != LibraryPath) RecoveredFrom = candidate;
                    Normalize(data);
                    return data;
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    // Damaged or locked: try the next backup.
                }
            }

            throw new InvalidDataException("The library file and all of its backups could not be read.");
        }
    }

    public void Save(LibraryData data)
    {
        lock (_ioLock)
        {
            var temp = LibraryPath + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                JsonSerializer.Serialize(stream, data, LibraryJsonContext.Default.LibraryData);
                stream.Flush(flushToDisk: true);
            }

            RotateBackupsIfDue();
            // Swap the new file in and keep the last good one as library.prev.json. File.Replace does both
            // in one step on Windows, so there's never a moment without a library file.
            if (File.Exists(LibraryPath)) File.Replace(temp, LibraryPath, PreviousPath, ignoreMetadataErrors: true);
            else File.Move(temp, LibraryPath);
        }
    }

    private void RotateBackupsIfDue()
    {
        if (!File.Exists(LibraryPath)) return;
        var newest = BackupPath(1);
        if (File.Exists(newest) && DateTime.UtcNow - File.GetLastWriteTimeUtc(newest) < BackupInterval) return;

        var oldest = BackupPath(BackupCount);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (var n = BackupCount - 1; n >= 1; n--)
        {
            var from = BackupPath(n);
            if (File.Exists(from)) File.Move(from, BackupPath(n + 1));
        }
        File.Copy(LibraryPath, newest);
        File.SetLastWriteTimeUtc(newest, DateTime.UtcNow);
    }

    private static void Normalize(LibraryData data)
    {
        data.Tracks ??= new();
        data.Playlists ??= new();
        data.WatchFolders ??= new();
        var maxId = 0L;
        foreach (var t in data.Tracks) maxId = Math.Max(maxId, t.Id);
        foreach (var p in data.Playlists)
        {
            maxId = Math.Max(maxId, p.Id);
            p.TrackIds ??= new();
        }
        if (data.NextId <= maxId) data.NextId = maxId + 1;
    }
}
