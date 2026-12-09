using System.Security.Cryptography;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>What's on an iPod right now, read without writing anything (no recovery, Play Counts not consumed).</summary>
public sealed class IpodSnapshot
{
    public required string Root { get; init; }
    /// <summary>The database with the iPod's pending Play Counts merged in memory (plays since its last sync included).</summary>
    public required ITunesDatabase Database { get; init; }
    /// <summary>SHA-256 of iTunesDB + "Play Counts" (absent = empty) as read; the runner compares it before saving.</summary>
    public required string Fingerprint { get; init; }
    /// <summary>A .wheelhouse-recovery folder with content exists (an earlier save was interrupted).</summary>
    public required bool NeedsRecovery { get; init; }
    public required bool HasPendingPlayCounts { get; init; }
    public required TimeSpan HeaderTimeZoneOffset { get; init; }
    public required long FreeBytes { get; init; }
    public required long CapacityBytes { get; init; }
    /// <summary>A file Wheelhouse can't merge yet (see <see cref="IpodLibrarySave.Open"/>), or null.</summary>
    public string? Blocker { get; init; }

    public static IpodSnapshot Read(string ipodRoot)
    {
        var itunes = Path.Combine(ipodRoot, "iPod_Control", "iTunes");
        var database = File.ReadAllBytes(Path.Combine(itunes, "iTunesDB"));
        var playCountsPath = Path.Combine(itunes, PlayCountsFile.FileName);
        var playCounts = File.Exists(playCountsPath) ? File.ReadAllBytes(playCountsPath) : null;

        var document = ITunesDbDocument.Load(database);
        var damaged = false;
        if (playCounts is not null)
        {
            try { document.MergePlayCounts(playCounts); }
            catch (ITunesDbFormatException) { damaged = true; }      // a bad file is rejected before any song changes
        }
        // The same no-edit Apply every save runs after the merge: it repairs a dataset 2 that disagrees with dataset 3.
        document.Apply([], [], [], []);
        // Write(null) only serializes in memory (unsigned); nothing goes near the iPod.
        var merged = ITunesDbReader.Read(document.Write(null));

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Each part is length-prefixed so bytes can't shift from one file to the other unnoticed.
        sha.AppendData(BitConverter.GetBytes((long)database.Length));
        sha.AppendData(database);
        sha.AppendData(BitConverter.GetBytes((long)(playCounts?.Length ?? 0)));
        if (playCounts is not null) sha.AppendData(playCounts);

        var recovery = Path.Combine(ipodRoot, IpodTransaction.RecoveryFolder);
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(ipodRoot))!);
        return new IpodSnapshot
        {
            Root = ipodRoot,
            Database = merged,
            Fingerprint = Convert.ToHexString(sha.GetHashAndReset()),
            NeedsRecovery = Directory.Exists(recovery) && Directory.EnumerateFileSystemEntries(recovery).Any(),
            HasPendingPlayCounts = playCounts is not null,
            HeaderTimeZoneOffset = document.HeaderTimeZoneOffset,
            FreeBytes = drive.AvailableFreeSpace,
            CapacityBytes = drive.TotalSize,
            Blocker = IpodLibrarySave.FindBlocker(itunes)
                ?? (damaged ? "The iPod's Play Counts file is damaged, so Wheelhouse can't read the plays made on the iPod. Sync it with MediaMonkey once, then try again. Nothing was changed." : null),
        };
    }
}
