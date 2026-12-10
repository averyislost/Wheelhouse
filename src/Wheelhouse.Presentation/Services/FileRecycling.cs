using Wheelhouse.Core.Library;

namespace Wheelhouse.Presentation.Services;

/// <summary>Why a file wasn't moved to the Recycle Bin.</summary>
public enum RecycleFailure
{
    /// <summary>Open in Wheelhouse (e.g. the song playing) or another program.</summary>
    InUse,
    AccessDenied,
    /// <summary>
    /// The drive has no Recycle Bin (network or removable; not attempted), or Windows would have deleted it permanently
    /// instead of recycling it (the recycler refuses that).
    /// </summary>
    NoRecycleBin,
    /// <summary>Together they don't fit in the drive's Recycle Bin (or its free room can't be told), so not attempted.</summary>
    TooBig,
    /// <summary>Gone, but Windows reported no Recycle Bin copy: it was deleted, not recycled. Should never happen.</summary>
    DeletedNotRecycled,
    /// <summary>Windows didn't move it, for a reason Wheelhouse can't tell.</summary>
    Other,
}

/// <summary>What happened to each path given to <see cref="IFileRecycler.Recycle"/>.</summary>
public sealed record RecycleResult(IReadOnlyList<string> Recycled, IReadOnlyList<(string Path, RecycleFailure Why)> Failed);

/// <summary>
/// Moves files or folders to the Recycle Bin. Never deletes permanently. The app supplies the Windows version; tests
/// supply a fake. Called off the UI thread.
/// </summary>
public interface IFileRecycler
{
    RecycleResult Recycle(IReadOnlyList<string> paths);

    /// <summary>
    /// Free room, in bytes, in the Recycle Bin of the drive holding <paramref name="path"/>; null if it can't be told.
    /// A full Recycle Bin makes room by deleting its oldest items for good, so callers only recycle what fits.
    /// </summary>
    long? RecycleBinRoom(string path);

    /// <summary>
    /// Which volume (and so which Recycle Bin) holds the path: its mount point, e.g. "C:\" or a folder another drive is
    /// mounted in. Files are measured against the room per volume.
    /// </summary>
    string VolumeOf(string path);
}

/// <summary>
/// The shared part of a recycler: sends the paths, then retries what's left in halves (skipping files found in use or
/// refused), so one locked file among thousands costs a few extra calls, not thousands. Each path counts as moved only
/// if the system reported no error for it and it is gone; otherwise the reason comes from the system's answer or from
/// trying to open the file (in use, access denied).
/// </summary>
public abstract class FileRecyclerBase : IFileRecycler
{
    /// <summary>HRESULTs the system may report per path.</summary>
    public const int Cancelled = unchecked((int)0x800704C7), Aborted = unchecked((int)0x80004004), AccessDeniedCode = unchecked((int)0x80070005),
        SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

    /// <summary>
    /// Wheelhouse's own code (customer bit set) for "the system reported success but made no Recycle Bin copy": the
    /// item was deleted, not recycled. Reported, never counted as moved.
    /// </summary>
    public const int DeletedNotRecycledCode = unchecked((int)0xA0570001);

    public virtual string VolumeOf(string path) => Path.GetPathRoot(Path.GetFullPath(path)) ?? "";

    /// <summary>
    /// Asks the system to move these paths to the Recycle Bin. Must never delete permanently. May return the system's
    /// result per path (full path → HRESULT; <see cref="Cancelled"/> or <see cref="Aborted"/> = refused because it
    /// would have been a permanent delete); paths not listed are judged by whether they are gone.
    /// </summary>
    protected abstract IReadOnlyDictionary<string, int>? SendToRecycleBin(IReadOnlyList<string> paths);

    public abstract long? RecycleBinRoom(string path);

    public RecycleResult Recycle(IReadOnlyList<string> paths)
    {
        var list = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(Exists).ToList();
        if (list.Count == 0) return new RecycleResult([], []);
        var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Attempt(list, results);
        var recycled = new List<string>();
        var failed = new List<(string, RecycleFailure)>();
        foreach (var p in list)
        {
            var code = results.TryGetValue(p, out var c) ? c : 0;
            if (!Exists(p) && code >= 0) recycled.Add(p);
            else failed.Add((p, Why(p, code)));
        }
        return new RecycleResult(recycled, failed);
    }

    /// <summary>
    /// Sends a batch; what's left and still worth a try goes again. A path the system reported an error for gets one
    /// try of its own; the rest go again whole if this try moved something or set something aside, else in two halves
    /// (when the system doesn't say which path failed). So a few bad files among thousands cost a few extra calls.
    /// </summary>
    private void Attempt(List<string> batch, Dictionary<string, int> results)
    {
        var before = new Dictionary<string, int>(results, StringComparer.OrdinalIgnoreCase);
        Send(batch, results);
        if (batch.Count == 1) return;
        var again = batch.Where(p => Exists(p) && WorthRetrying(p, results)).ToList();
        if (again.Count == 0) return;
        var reported = again.Where(p => results.TryGetValue(p, out var code) && code < 0
                                        && !(before.TryGetValue(p, out var old) && old == code)).ToList();
        if (reported.Count > 0)
        {
            var rest = again.Except(reported, StringComparer.OrdinalIgnoreCase).ToList();
            if (rest.Count > 0) Attempt(rest, results);
            foreach (var p in reported)
                if (Exists(p)) Send([p], results);
            return;
        }
        if (again.Count < batch.Count)
        {
            Attempt(again, results);
            return;
        }
        var half = (again.Count + 1) / 2;
        Attempt(again.GetRange(0, half), results);
        if (again.Count > half) Attempt(again.GetRange(half, again.Count - half), results);
    }

    private static bool WorthRetrying(string path, Dictionary<string, int> results) =>
        !(results.TryGetValue(path, out var code) && Why(path, code) is not RecycleFailure.Other) && WhyStillThere(path) == RecycleFailure.Other;

    private void Send(IReadOnlyList<string> paths, Dictionary<string, int> results)
    {
        try
        {
            if (SendToRecycleBin(paths) is { } codes)
                foreach (var (p, code) in codes) results[p] = code;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* judged by what's left */ }
    }

    private static RecycleFailure Why(string path, int code) => code switch
    {
        DeletedNotRecycledCode => RecycleFailure.DeletedNotRecycled,
        Cancelled or Aborted => RecycleFailure.NoRecycleBin,
        AccessDeniedCode => RecycleFailure.AccessDenied,
        SharingViolation or LockViolation => RecycleFailure.InUse,
        _ => WhyStillThere(path),
    };

    private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// <summary>Why a path that should have gone is still there.</summary>
    public static RecycleFailure WhyStillThere(string path)
    {
        if (!File.Exists(path)) return RecycleFailure.Other;
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return RecycleFailure.Other;
        }
        catch (UnauthorizedAccessException) { return RecycleFailure.AccessDenied; }
        catch (IOException) { return RecycleFailure.InUse; }
    }
}

/// <summary>Which files may go to the Recycle Bin, and tidying the album folders they leave behind.</summary>
public static class FileRecycling
{
    /// <summary>
    /// True for a file on a local fixed drive (internal or external hard drive), which has a Recycle Bin. Network paths,
    /// mapped network drives, USB sticks and card readers have none.
    /// </summary>
    public static bool IsOnLocalFixedDrive(string path)
    {
        try
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Files an emptied album folder may still hold (covers, rip logs, playlists). Anything else keeps the folder.</summary>
    private static readonly HashSet<string> LeftoverExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".txt", ".nfo", ".log", ".cue", ".m3u", ".m3u8", ".pls", ".sfv", ".md5", ".accurip",
    };

    public static bool IsLeftover(string file)
    {
        var name = Path.GetFileName(file);
        return name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || LeftoverExtensions.Contains(Path.GetExtension(name));
    }

    /// <summary>
    /// Whether a folder may be tidied away: strictly inside a watched folder, and not a watched folder, a drive root, or
    /// a folder that holds a watched folder. Folders outside every watched folder (loose files) are never touched.
    /// </summary>
    public static bool MayTidy(string folder, IReadOnlyList<string> watched)
    {
        var full = MusicLibrary.NormalizeFolder(folder);
        if (Path.GetPathRoot(full) is { } driveRoot && MusicLibrary.SameFolder(driveRoot, full)) return false;
        var mine = full + Path.DirectorySeparatorChar;
        var inside = false;
        foreach (var w in watched)
        {
            var root = MusicLibrary.NormalizeFolder(w);
            if (MusicLibrary.SameFolder(root, full)) return false;
            var rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (rootPrefix.StartsWith(mine, StringComparison.OrdinalIgnoreCase)) return false;   // holds a watched folder
            if (full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) inside = true;
        }
        return inside;
    }

    /// <summary>
    /// True if <paramref name="bytes"/> fit in a Recycle Bin with <paramref name="room"/> free, keeping 10% spare.
    /// Unknown room never fits: a full Recycle Bin silently deletes its oldest items for good.
    /// </summary>
    public static bool Fits(long bytes, long? room) => room is { } r && r > 0 && bytes <= r / 10 * 9;

    /// <summary>A removal this big makes Cancel the default button (Enter does nothing harmful).</summary>
    public static bool IsBigRemoval(int songs, long bytes) => songs > BigRemovalSongs || bytes > BigRemovalBytes;

    public const int BigRemovalSongs = 200;
    public const long BigRemovalBytes = 5L * 1024 * 1024 * 1024;

    /// <summary>A folder is only tidied away if what's left in it is at most this many files and this many bytes.</summary>
    public const int TidyMaxFiles = 10;
    public const long TidyMaxBytes = 20L * 1024 * 1024;

    /// <summary>
    /// After files were recycled: each folder that held one is recycled too if it now has no subfolders and only
    /// leftovers (<see cref="IsLeftover"/>, at most <see cref="TidyMaxFiles"/> files and <see cref="TidyMaxBytes"/>,
    /// so a broad folder of photos or notes stays); then its parent, and so on up, only while the parent is completely
    /// empty. Stops at watched folders, drive roots and their ancestors (<see cref="MayTidy"/>), and only recycles what
    /// fits in the Recycle Bin. Returns the folders recycled.
    /// </summary>
    public static List<string> TidyFolders(IEnumerable<string> recycledFiles, IReadOnlyList<string> watched, IFileRecycler recycler)
    {
        var done = new List<string>();
        var folders = recycledFiles.Select(Path.GetDirectoryName).OfType<string>()
            .Select(MusicLibrary.NormalizeFolder).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(f => f.Length).ToList();   // deepest first
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            if (!seen.Add(folder) || LeftoverBytes(folder) is not { } bytes || !MayTidy(folder, watched)) continue;
            if (!Recycle(folder, bytes, recycler)) continue;
            done.Add(folder);
            for (var parent = Path.GetDirectoryName(folder); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                parent = MusicLibrary.NormalizeFolder(parent);
                if (!MayTidy(parent, watched) || !IsEmpty(parent)) break;
                seen.Add(parent);
                if (!Recycle(parent, 0, recycler)) break;
                done.Add(parent);
            }
        }
        return done;
    }

    private static bool Recycle(string folder, long bytes, IFileRecycler recycler) =>
        Fits(bytes, recycler.RecycleBinRoom(folder)) && recycler.Recycle([folder]).Recycled.Count == 1;

    /// <summary>The size of a folder's files if it has no subfolders and only a few small leftovers; otherwise null.</summary>
    private static long? LeftoverBytes(string folder)
    {
        try
        {
            if (!Directory.Exists(folder) || Directory.EnumerateDirectories(folder).Any()) return null;
            var files = new DirectoryInfo(folder).EnumerateFiles().Take(TidyMaxFiles + 1).ToList();
            if (files.Count > TidyMaxFiles || !files.All(f => IsLeftover(f.Name))) return null;
            var bytes = files.Sum(f => f.Length);
            return bytes <= TidyMaxBytes ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsEmpty(string folder)
    {
        try
        {
            return Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
