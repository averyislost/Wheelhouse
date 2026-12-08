// Follows iOpenPod's Library save flow (src/iOpenPod/app/services/library_resources.py capture/transaction,
// _capture_sidecars), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>A song to copy onto the iPod: the file on this PC (already in an iPod-ready format) and its details.</summary>
/// <param name="Track">Details for the database. Its <see cref="NewIpodTrack.Location"/> is filled in by the save.</param>
public sealed record IpodSongToAdd(string SourceFile, NewIpodTrack Track);

/// <summary>What a save did.</summary>
public sealed record IpodSaveResult(int PlayCountsMerged, IReadOnlyList<AddedIpodTrack> Added, IReadOnlyList<string> RemovedFiles, byte[] Database);

/// <summary>
/// One save to the iPod, the way iOpenPod publishes a Library write:
/// read the database (and any pending Play Counts file) → merge play counts → remove/add songs → sign →
/// copy song files and the new database in one <see cref="IpodTransaction"/> (songs first, database last),
/// keeping the consumed Play Counts as "Play Counts.bak" and removing the old song files only at the end.
/// Back up the iPod (<see cref="IpodBackup"/>) before calling this.
/// </summary>
public sealed partial class IpodLibrarySave
{
    private const string ITunesDir = "iPod_Control/iTunes";
    private const string DatabaseRel = ITunesDir + "/iTunesDB";
    private const string PlayCountsRel = ITunesDir + "/" + PlayCountsFile.FileName;

    private readonly string _root;
    private readonly byte[] _database;
    private readonly byte[]? _playCounts;

    public ITunesDbDocument Document { get; }

    [GeneratedRegex(@"^F(\d\d)$", RegexOptions.IgnoreCase)]
    private static partial Regex MusicFolder();

    private IpodLibrarySave(string root, byte[] database, byte[]? playCounts)
    {
        _root = root;
        _database = database;
        _playCounts = playCounts;
        Document = ITunesDbDocument.Load(database);
    }

    /// <summary>Read the iPod's database. Refuses play-history files that aren't ported yet (they'd be lost).</summary>
    public static IpodLibrarySave Open(string ipodRoot)
    {
        var tx = Path.Combine(ipodRoot, IpodTransaction.RecoveryFolder);
        if (Directory.Exists(tx) && Directory.EnumerateFileSystemEntries(tx).Any())
            IpodTransaction.Recover(ipodRoot);
        var itunes = Path.Combine(ipodRoot, "iPod_Control", "iTunes");
        foreach (var file in Directory.EnumerateFiles(itunes))
        {
            var name = Path.GetFileName(file).ToLowerInvariant();
            if (name.EndsWith(".bak") || name.EndsWith(".backup") || name == "play counts") continue;
            if (name.StartsWith("playcounts") || name.StartsWith("itunesstats") || name.StartsWith("otgplaylist")
                || name.StartsWith("on-the-go") || Regex.IsMatch(name, @"^geniusplaylist_[1-9][0-9]*\.plist$"))
                throw new NotSupportedException($"The iPod has a \"{Path.GetFileName(file)}\" file (play history or an On-The-Go/Genius playlist) that Wheelhouse can't merge yet. Nothing was changed.");
        }
        var playCounts = Path.Combine(itunes, PlayCountsFile.FileName);
        return new IpodLibrarySave(ipodRoot, File.ReadAllBytes(Path.Combine(itunes, "iTunesDB")),
            File.Exists(playCounts) ? File.ReadAllBytes(playCounts) : null);
    }

    public bool HasPendingPlayCounts => _playCounts is not null;

    /// <summary>Test hook passed to the transaction (see <see cref="IpodTransaction.BeforePublishStep"/>).</summary>
    public Action<int>? BeforePublishStep { get; set; }
    /// <summary>Test hook (see <see cref="IpodTransaction.SimulateCrash"/>).</summary>
    public bool SimulateCrash { get; set; }

    /// <summary>
    /// Apply the changes and save them to the iPod. <paramref name="firewireGuid"/> signs the database (iPod classic
    /// needs it). <paramref name="pathStart"/> fixes where file naming starts (tests only). <paramref name="dryRun"/>
    /// does everything in memory and checks the preconditions' inputs, but writes nothing to the iPod.
    /// </summary>
    public IpodSaveResult Save(IReadOnlyCollection<uint> removeTrackIds, IReadOnlyList<IpodSongToAdd> add, byte[]? firewireGuid,
        TimeZoneInfo? deviceZone = null, int? pathStart = null, bool dryRun = false)
    {
        // A signed database must be re-signed with the same GUID, or the iPod would show no songs.
        if (_database.Length >= 0x32 && BitConverter.ToUInt16(_database, 0x30) == 1)
        {
            if (firewireGuid is null)
                throw new InvalidOperationException("This iPod's database is signed, but its FireWire GUID wasn't found. Nothing was changed.");
            if (!Hash58.Verify(_database, firewireGuid))
                throw new InvalidOperationException("The FireWire GUID doesn't match this iPod's database signature. Nothing was changed.");
        }
        var merged = _playCounts is null ? 0 : Document.MergePlayCounts(_playCounts);
        var removedLocations = removeTrackIds.Count > 0 ? Document.RemoveTracks(removeTrackIds) : [];

        // Name new files: never reuse a name a current or just-removed song uses, or that already exists on disk.
        var occupied = Document.Tracks
            .Select(t => t.ChildrenWith("mhod").FirstOrDefault(m => m.MhodType == MhodType.Location)?.StringValue())
            .OfType<string>().Concat(removedLocations).ToList();
        var allocator = new MusicPathAllocator(MusicFolderCount(), occupied,
            rel => File.Exists(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar))), pathStart);
        var tracks = new List<NewIpodTrack>();
        var tx = new IpodTransaction(_root) { BeforePublishStep = BeforePublishStep, SimulateCrash = SimulateCrash };
        foreach (var song in add)
        {
            if (!File.Exists(song.SourceFile)) throw new FileNotFoundException("A song file to copy is missing.", song.SourceFile);
            var size = new FileInfo(song.SourceFile).Length;
            if (size != song.Track.SizeBytes) throw new ArgumentException($"\"{song.Track.Title}\": the size given doesn't match the file.");
            var ext = Path.GetExtension(song.SourceFile).TrimStart('.');
            var location = allocator.Allocate(ext.Length > 0 ? ext : IpodAudioFormats.Extension(song.Track.Encoding));
            tracks.Add(song.Track with { Location = location });
            tx.Writes.Add(new IpodWrite(location, SourceFile: song.SourceFile));
        }
        var added = tracks.Count > 0 ? Document.AddTracks(tracks, deviceZone) : [];

        var database = Document.Write(firewireGuid);
        if (_playCounts is not null) tx.Writes.Add(new IpodWrite(PlayCountsRel + ".bak", Data: _playCounts));
        tx.Writes.Add(new IpodWrite(DatabaseRel, Data: database));      // the database goes last

        tx.Preconditions.Add(new IpodPrecondition(DatabaseRel, Hash(_database)));
        if (_playCounts is null) tx.Preconditions.Add(new IpodPrecondition(PlayCountsRel, null));
        else tx.Removals.Add(new IpodPrecondition(PlayCountsRel, Hash(_playCounts)));
        var removedFiles = new List<string>();
        foreach (var location in removedLocations)
        {
            var rel = location.TrimStart(':').Replace(':', '/');
            var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) continue;   // already gone: nothing to remove
            tx.Removals.Add(new IpodPrecondition(rel, IpodTransaction.Sha256Of(full)));
            removedFiles.Add(rel);
        }
        if (!dryRun) tx.Execute();
        return new IpodSaveResult(merged, added, removedFiles, database);
    }

    private int MusicFolderCount()
    {
        var music = Path.Combine(_root, "iPod_Control", "Music");
        var highest = Directory.Exists(music)
            ? Directory.EnumerateDirectories(music).Select(d => MusicFolder().Match(Path.GetFileName(d)))
                .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(-1).Max()
            : -1;
        return highest >= 0 ? highest + 1 : 50;   // iPod classic default: F00–F49
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
