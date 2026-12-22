using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Library;

public enum FolderState { Found, Missing, Unreadable }

/// <summary>A folder and the names of the files in it.</summary>
public sealed record FolderLook(FolderState State, IReadOnlySet<string> Files);

/// <summary>
/// What is on the disk, for the Library Checkup: each folder is read once and remembered, which is far quicker than asking for every
/// song. Only looks. Not for the UI thread, and one thread at a time.
/// </summary>
/// <param name="look">Tests: made-up folders.</param>
/// <param name="folderExists">Tests: made-up drives and folders.</param>
/// <param name="fileExists">Asked before a song is called missing.</param>
public sealed class CheckupFolders(Func<string, FolderLook>? look = null, Func<string, bool>? folderExists = null, Func<string, bool>? fileExists = null)
{
    private static readonly IReadOnlySet<string> NoFiles = new HashSet<string>();
    private readonly Dictionary<string, FolderLook> _looks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _exists = new(StringComparer.OrdinalIgnoreCase);

    public static string FolderOf(Track t) => Path.GetDirectoryName(t.Path) ?? "";

    public FolderLook Look(string folder)
    {
        if (!_looks.TryGetValue(folder, out var found)) _looks[folder] = found = look is not null ? look(folder) : Read(folder);
        return found;
    }

    public bool FolderExists(string folder)
    {
        if (!_exists.TryGetValue(folder, out var there)) _exists[folder] = there = (folderExists ?? Directory.Exists)(folder);
        return there;
    }

    /// <summary>The song's file is surely not there: its folder could be read. Asked once more by name, in case the listing spells it another way.</summary>
    public bool IsGone(Track t) => Look(FolderOf(t)) switch
    {
        { State: FolderState.Missing } => true,
        { State: FolderState.Found } found => !found.Files.Contains(Path.GetFileName(t.Path)) && !(fileExists ?? File.Exists)(t.Path),
        _ => false,
    };

    /// <summary>Reads every folder of the songs that isn't known yet.</summary>
    public void LookAtAll(IEnumerable<Track> songs, Action<int, int>? progress, CancellationToken ct)
    {
        var folders = songs.Select(FolderOf).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !_looks.ContainsKey(f)).ToList();
        for (var i = 0; i < folders.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            // One question for a drive that isn't connected, not one for each of its folders (a network drive answers slowly).
            if (Path.GetPathRoot(folders[i]) is { Length: > 0 } root && !FolderExists(root)) _looks[folders[i]] = new FolderLook(FolderState.Missing, NoFiles);
            else Look(folders[i]);
            progress?.Invoke(i + 1, folders.Count);
        }
    }

    /// <summary>These folders may have changed: they are read again when asked for.</summary>
    public void Forget(IEnumerable<string> folders)
    {
        foreach (var folder in folders) _looks.Remove(folder);
        _exists.Clear();
    }

    public void ForgetAll()
    {
        _looks.Clear();
        _exists.Clear();
    }

    private static FolderLook Read(string folder)
    {
        if (folder.Length == 0) return new FolderLook(FolderState.Unreadable, NoFiles);
        try { return new FolderLook(FolderState.Found, Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase)); }
        catch (DirectoryNotFoundException) { return new FolderLook(FolderState.Missing, NoFiles); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return new FolderLook(FolderState.Unreadable, NoFiles);     // not known, so nothing is said about it
        }
    }
}
