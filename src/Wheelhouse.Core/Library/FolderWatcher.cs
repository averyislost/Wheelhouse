using Wheelhouse.Core.Formats;

namespace Wheelhouse.Core.Library;

/// <summary>
/// Watches the library folders and feeds changes to the scanner after things settle for a few seconds
/// (copying an album fires hundreds of events; this turns them into one small scan).
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly MusicLibrary _library;
    private readonly LibraryScanner _scanner;
    private readonly TimeSpan _settle;
    private readonly object _lock = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _rescanRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private bool _disposed;

    public FolderWatcher(MusicLibrary library, LibraryScanner scanner, TimeSpan? settle = null)
    {
        _library = library;
        _scanner = scanner;
        _settle = settle ?? TimeSpan.FromSeconds(3);
        _timer = new Timer(_ => _ = FlushAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _library.Changed += (_, e) => { if (e.Kind == LibraryChangeKind.WatchFoldersChanged) Sync(); };
    }

    /// <summary>Raised after the watcher has applied a batch of changes.</summary>
    public event EventHandler<ScanProgress>? Applied;

    public void Start() => Sync();

    private void Sync()
    {
        lock (_lock)
        {
            if (_disposed) return;
            var wanted = _library.WatchFolders.Select(MusicLibrary.NormalizeFolder).Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _watchers.Keys.Where(k => !wanted.Contains(k)).ToList())
            {
                _watchers[gone].Dispose();
                _watchers.Remove(gone);
            }
            foreach (var folder in wanted.Where(f => !_watchers.ContainsKey(f)))
            {
                try
                {
                    var w = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    w.Created += (_, e) => OnChanged(e.FullPath);
                    w.Changed += (_, e) => OnChanged(e.FullPath);
                    w.Deleted += (_, e) => OnDeleted(e.FullPath);
                    w.Renamed += (_, e) => { OnDeleted(e.OldFullPath); OnChanged(e.FullPath); };
                    var root = folder;
                    w.Error += (_, _) => OnOverflow(root);
                    w.EnableRaisingEvents = true;
                    _watchers[folder] = w;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
                {
                    // Network shares and some drives can't be watched; manual rescans still work.
                }
            }
        }
    }

    private void OnChanged(string path)
    {
        // A new folder (e.g. a copied album) is scanned as a whole; plain files only if they're audio.
        if (!Directory.Exists(path) && !FormatInfo.IsAudioFile(path)) return;
        lock (_lock)
        {
            _changed.Add(path);
            _deleted.Remove(path);
            Restart();
        }
    }

    private void OnDeleted(string path)
    {
        lock (_lock)
        {
            _deleted.Add(path);
            _changed.Remove(path);
            Restart();
        }
    }

    private void OnOverflow(string root)
    {
        lock (_lock)
        {
            _rescanRoots.Add(root);
            Restart();
        }
    }

    private void Restart()
    {
        if (!_disposed) _timer.Change(_settle, Timeout.InfiniteTimeSpan);
    }

    private async Task FlushAsync()
    {
        string[] changed, deleted, roots;
        lock (_lock)
        {
            changed = _changed.ToArray();
            deleted = _deleted.ToArray();
            roots = _rescanRoots.ToArray();
            _changed.Clear();
            _deleted.Clear();
            _rescanRoots.Clear();
        }

        try
        {
            var removed = 0;
            if (deleted.Length > 0)
            {
                // A deleted path may be a file or a whole folder.
                var gone = new List<long>();
                foreach (var d in deleted)
                {
                    if (File.Exists(d) || Directory.Exists(d)) continue;
                    var prefix = d.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    gone.AddRange(_library.Snapshot()
                        .Where(t => string.Equals(t.Path, d, StringComparison.OrdinalIgnoreCase) || t.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        .Select(t => t.Id));
                }
                removed = _library.Remove(gone);
            }

            ScanProgress result = new(0, 0, 0, 0, 0, 0, null, true);
            if (roots.Length > 0)
                result = await _scanner.ScanFoldersAsync(roots).ConfigureAwait(false);
            if (changed.Length > 0)
            {
                var r = await _scanner.ScanFilesAsync(changed).ConfigureAwait(false);
                result = result with { Added = result.Added + r.Added, Updated = result.Updated + r.Updated };
            }
            result = result with { Removed = result.Removed + removed };
            if (result.Added + result.Updated + result.Removed > 0) Applied?.Invoke(this, result);
        }
        catch (Exception)
        {
            // Files still being copied can fail to open; they'll be picked up by the next change or rescan.
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }
        _timer.Dispose();
    }
}
