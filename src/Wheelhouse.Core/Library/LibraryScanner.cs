using System.Collections.Concurrent;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.Core.Library;

public sealed record ScanProgress(int FilesFound, int FilesProcessed, int Added, int Updated, int Unchanged, int Removed, string? CurrentFile, bool Finished);

/// <summary>
/// Finds audio files and reads their tags into the library. Incremental: a file whose size and
/// modified time match what the library already has is skipped without opening it, so re-scanning
/// a 50,000-song folder only costs a directory walk.
/// </summary>
public sealed class LibraryScanner
{
    private const int BatchSize = 250;
    private readonly MusicLibrary _library;
    private readonly Func<string, Track> _read;

    public LibraryScanner(MusicLibrary library, Func<string, Track>? reader = null)
    {
        _library = library;
        _read = reader ?? TagReader.Read;
    }

    /// <summary>Scans whole folders, and removes library entries for files that were deleted from them.</summary>
    public Task<ScanProgress> ScanFoldersAsync(IEnumerable<string> folders, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var roots = folders.Select(MusicLibrary.NormalizeFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var files = new List<string>();
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                files.AddRange(EnumerateAudioFiles(root, ct));
                progress?.Report(new ScanProgress(files.Count, 0, 0, 0, 0, 0, null, false));
            }

            var rereadAll = _library.NeedsFullReread;
            var result = Process(files, progress, ct, rereadAll);
            // Only a scan that walked every watch folder (all reachable) counts as the one-time full reread.
            if (rereadAll && !ct.IsCancellationRequested && roots.All(Directory.Exists)
                && _library.WatchFolders.Select(MusicLibrary.NormalizeFolder).All(w => roots.Contains(w, StringComparer.OrdinalIgnoreCase)))
                _library.MarkFullRereadDone();

            // Remove tracks whose files vanished, but only under roots that are currently reachable:
            // an unplugged external drive must never wipe ratings and play counts.
            var present = new HashSet<string>(files.Select(MusicLibrary.NormalizePath), StringComparer.OrdinalIgnoreCase);
            var reachableRoots = roots.Where(Directory.Exists).Select(r => r.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToList();
            var missing = _library.Snapshot()
                .Where(t => reachableRoots.Any(r => t.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase)) && !present.Contains(t.Path) && !File.Exists(t.Path))
                .Select(t => t.Id)
                .ToList();
            var removed = missing.Count > 0 ? _library.Remove(missing) : 0;

            var final = result with { Removed = removed, Finished = true, CurrentFile = null };
            progress?.Report(final);
            return final;
        }, ct);

    /// <summary>Scans specific files (used by the folder watcher and drag-and-drop).</summary>
    public Task<ScanProgress> ScanFilesAsync(IEnumerable<string> paths, IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var files = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p)) files.AddRange(EnumerateAudioFiles(p, ct));
                else if (File.Exists(p) && FormatInfo.IsAudioFile(p)) files.Add(p);
            }
            var result = Process(files, progress, ct) with { Finished = true, CurrentFile = null };
            progress?.Report(result);
            return result;
        }, ct);

    private ScanProgress Process(List<string> files, IProgress<ScanProgress>? progress, CancellationToken ct, bool rereadAll = false)
    {
        int processed = 0, added = 0, updated = 0, unchanged = 0;
        var pending = new ConcurrentQueue<Track>();
        var flushLock = new object();
        var lastReport = DateTime.UtcNow;

        void Flush(bool force)
        {
            if (!force && pending.Count < BatchSize) return;
            lock (flushLock)
            {
                var batch = new List<Track>();
                while (pending.TryDequeue(out var t)) batch.Add(t);
                if (batch.Count == 0) return;
                var (a, u) = _library.AddOrUpdateFromScan(batch);
                Interlocked.Add(ref added, a);
                Interlocked.Add(ref updated, u);
            }
        }

        var options = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6),
        };

        Parallel.ForEach(files, options, path =>
        {
            var existing = _library.GetByPath(path);
            if (existing is not null && !rereadAll)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length == existing.FileSize && info.LastWriteTimeUtc == existing.FileModifiedUtc)
                    {
                        Interlocked.Increment(ref unchanged);
                        Interlocked.Increment(ref processed);
                        return;
                    }
                }
                catch (IOException)
                {
                    // Re-read below.
                }
            }

            pending.Enqueue(_read(path));
            var done = Interlocked.Increment(ref processed);
            Flush(force: false);

            if (progress is not null && (DateTime.UtcNow - lastReport).TotalMilliseconds > 150)
            {
                lastReport = DateTime.UtcNow;
                progress.Report(new ScanProgress(files.Count, done, added, updated, unchanged, 0, path, false));
            }
        });

        Flush(force: true);
        return new ScanProgress(files.Count, processed, added, updated, unchanged, 0, null, false);
    }

    public static IEnumerable<string> EnumerateAudioFiles(string root, CancellationToken ct = default)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };
        foreach (var f in Directory.EnumerateFiles(root, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (FormatInfo.IsAudioFile(f) && !Path.GetFileName(f).StartsWith("._", StringComparison.Ordinal)) yield return f;
        }
    }
}
