using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>Why a backup was made. Unknown: made before backups were labelled.</summary>
public enum IpodBackupReason { Unknown, Sync, Removal, Restore, Manual }

/// <summary>
/// What <c>wheelhouse-backup.json</c> in a backup says. <see cref="Owner"/> is <see cref="IpodIdentity.FileKey"/> (a hash, as the
/// device records are named by): never a serial number or GUID.
/// </summary>
public sealed class IpodBackupLabel
{
    public int Version { get; set; } = 1;
    public string? Owner { get; set; }
    /// <summary>"iPod classic 160 GB (7th generation), Black"; null = not known.</summary>
    public string? Model { get; set; }
    public IpodBackupReason Reason { get; set; }
    /// <summary>Everything in the song list, podcast episodes and audiobooks too.</summary>
    public int? Songs { get; set; }
    /// <summary>How many of <see cref="Songs"/> are podcast episodes; null in labels from before these were counted apart.</summary>
    public int? PodcastEpisodes { get; set; }
    public int? AudiobookFiles { get; set; }
    public int? Playlists { get; set; }
    /// <summary>Marked Keep: never cleaned up.</summary>
    public bool Kept { get; set; }
}

/// <summary>One backup on this PC.</summary>
/// <param name="Made">From the folder's name (local time).</param>
public sealed record IpodBackupInfo(string Folder, DateTime Made, long Bytes, IpodBackupLabel Label)
{
    /// <summary>Made since Wheelhouse was started: not cleaned up yet.</summary>
    public bool MadeThisRun { get; init; }
}

/// <summary>
/// The backups folder: lists the backups, keeps their labels, and deletes. Only a folder directly inside it, with a backup's name
/// and nothing in it but what a backup has, is ever deleted.
/// </summary>
public sealed partial class IpodBackupStore(string? root = null)
{
    public const string LabelFile = "wheelhouse-backup.json";
    private const string Deleting = ".deleting";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly ConcurrentDictionary<string, bool> MadeNow = new(StringComparer.OrdinalIgnoreCase);

    public string Root { get; } = Path.GetFullPath(root ?? IpodBackup.DefaultBackupRoot);

    [GeneratedRegex(@"^(\d{4}-\d\d-\d\d \d{6})(?: \(\d+\))?$")]
    private static partial Regex BackupName();

    /// <summary>When the backup with this folder name was made, or null if it isn't a backup's name.</summary>
    public static DateTime? MadeOf(string name) => BackupName().Match(name) is { Success: true } m
        && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var made) ? made : null;

    internal static void NoteMade(string folder) => MadeNow[Path.GetFullPath(folder)] = true;
    /// <summary>Tests: as if Wheelhouse had been started again.</summary>
    internal static void ForgetMade() => MadeNow.Clear();

    /// <summary>
    /// Every backup, newest first. One without an owner is given its label when <paramref name="isMine"/> says that its song list
    /// belongs to the connected iPod. Unfinished and unreadable folders are left out.
    /// </summary>
    /// <param name="isMine">Given the song list's bytes; null = no iPod to compare with.</param>
    public IReadOnlyList<IpodBackupInfo> List(string? identity = null, string? model = null, Func<byte[], bool>? isMine = null)
    {
        var list = new List<IpodBackupInfo>();
        if (!Directory.Exists(Root)) return list;
        foreach (var folder in Directory.GetDirectories(Root))
        {
            if (MadeOf(Path.GetFileName(folder)) is not { } made || !LooksLikeBackup(folder)) continue;
            try
            {
                var label = ReadLabel(folder) ?? new IpodBackupLabel();
                var changed = false;
                if (label.Owner is null || label.Songs is null || label.PodcastEpisodes is null)
                {
                    var songList = ReadSongList(folder);
                    if (label.Owner is null && identity is not null && songList is not null && isMine?.Invoke(songList) == true)
                    {
                        (label.Owner, label.Model) = (IpodIdentity.FileKey(identity), model);
                        changed = true;
                    }
                    // Saved only for a backup known to be this iPod's; the others are left as they are and counted each time.
                    if ((label.Songs is null || label.PodcastEpisodes is null) && Count(songList, label) && identity is not null && label.Owner == IpodIdentity.FileKey(identity)) changed = true;
                }
                if (changed) TryWriteLabel(folder, label);
                list.Add(new IpodBackupInfo(folder, made, SizeOf(folder), label) { MadeThisRun = MadeNow.ContainsKey(folder) });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(b => b.Made).ThenByDescending(b => b.Folder, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Labels a backup just made. A label that can't be written costs nothing but the label.</summary>
    public static void LabelNew(string folder, string identity, string? model, IpodBackupReason reason)
    {
        try
        {
            var label = new IpodBackupLabel { Owner = IpodIdentity.FileKey(identity), Model = model, Reason = reason };
            Count(ReadSongList(folder), label);
            TryWriteLabel(folder, label);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Marks a backup Keep, or not. Throws when that can't be saved.</summary>
    public void SetKept(string folder, bool kept)
    {
        Require(folder);
        var label = ReadLabel(folder) ?? new IpodBackupLabel();
        label.Kept = kept;
        WriteLabel(folder, label);
    }

    /// <summary>
    /// The backups of one iPod that a cleanup deletes: all but the 10 newest, the newest of each month, those marked Keep and those
    /// made since Wheelhouse was started. Pure.
    /// </summary>
    public static IReadOnlyList<IpodBackupInfo> ToCleanUp(IReadOnlyList<IpodBackupInfo> all, string identity)
    {
        var owner = IpodIdentity.FileKey(identity);
        var mine = all.Where(b => b.Label.Owner == owner).OrderByDescending(b => b.Made).ThenByDescending(b => b.Folder, StringComparer.OrdinalIgnoreCase).ToList();
        var stays = mine.Take(NewestKept).Concat(mine.GroupBy(b => (b.Made.Year, b.Made.Month)).Select(g => g.First())).ToHashSet();
        return mine.Where(b => !stays.Contains(b) && !b.Label.Kept && !b.MadeThisRun).ToList();
    }

    public const int NewestKept = 10;

    /// <summary>Deletes a backup for good. Throws if it isn't one, or can't be deleted.</summary>
    public void Delete(string folder)
    {
        Require(folder);
        // Renamed first: one that is only half deleted must not look like a good backup.
        var going = folder + Deleting;
        Directory.Move(folder, going);
        DeleteTree(going);
    }

    /// <summary>Deletes what an interrupted <see cref="Delete"/> left behind.</summary>
    public void FinishDeleting()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.GetDirectories(Root, "*" + Deleting))
        {
            if (MadeOf(Path.GetFileName(folder)[..^Deleting.Length]) is null || IsLink(folder)) continue;
            try { DeleteTree(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void DeleteTree(string folder)
    {
        // Files copied off an iPod can be read-only, which would stop the deletion half way.
        foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    private void Require(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Root), StringComparison.OrdinalIgnoreCase)
            || MadeOf(Path.GetFileName(full)) is null || !LooksLikeBackup(full))
            throw new ArgumentException("That folder isn't one of Wheelhouse's iPod backups, so it was left alone.");
    }

    /// <summary>Holds iPod_Control with only the backed up folders, and at most the label beside it.</summary>
    private static bool LooksLikeBackup(string folder)
    {
        try
        {
            var control = Path.Combine(folder, "iPod_Control");
            return Directory.Exists(Path.Combine(control, "iTunes")) && !IsLink(folder) && !IsLink(control)
                && Directory.EnumerateFileSystemEntries(folder).All(e => Path.GetFileName(e) is var n
                    && (n.Equals("iPod_Control", StringComparison.OrdinalIgnoreCase) || n.Equals(LabelFile, StringComparison.OrdinalIgnoreCase)
                        || n.Equals(LabelFile + ".tmp", StringComparison.OrdinalIgnoreCase)))
                && Directory.EnumerateFileSystemEntries(control).All(e => IpodBackup.Folders.Contains(Path.GetFileName(e), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsLink(string folder) => (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0;

    private static long SizeOf(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    private static byte[]? ReadSongList(string folder) => IpodSongList.PathOn(folder) is var path && File.Exists(path) ? File.ReadAllBytes(path) : null;

    /// <summary>Fills in the label's counts. False when the song list can't be read: then they stay as they were.</summary>
    private static bool Count(byte[]? songList, IpodBackupLabel label)
    {
        if (songList is null) return false;
        try
        {
            var db = ITunesDbReader.Read(songList);
            (label.Songs, label.Playlists) = (db.Tracks.Count, db.Playlists.Where(p => !p.IsMaster).Select(p => p.PlaylistId).Distinct().Count());
            (label.PodcastEpisodes, label.AudiobookFiles) = (db.Tracks.Count(t => t.Kind == IpodMediaKind.Podcast), db.Tracks.Count(t => t.Kind == IpodMediaKind.Audiobook));
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }     // damaged: listed without its counts
    }

    private static IpodBackupLabel? ReadLabel(string folder)
    {
        var file = Path.Combine(folder, LabelFile);
        try { return File.Exists(file) ? JsonSerializer.Deserialize<IpodBackupLabel>(File.ReadAllBytes(file), Json) : null; }
        catch (JsonException) { return null; }
    }

    private static void WriteLabel(string folder, IpodBackupLabel label)
    {
        var file = Path.Combine(folder, LabelFile);
        File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(label, Json));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    private static void TryWriteLabel(string folder, IpodBackupLabel label)
    {
        try { WriteLabel(folder, label); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
