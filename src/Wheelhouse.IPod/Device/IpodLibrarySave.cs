// Follows iOpenPod's Library save flow (src/iOpenPod/app/services/library_resources.py capture/transaction,
// _capture_sidecars), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Wheelhouse.IPod.ArtworkDb;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>A song to copy onto the iPod: the file on this PC (already in an iPod-ready format) and its details.</summary>
/// <param name="Track">Details for the database. Its <see cref="NewIpodTrack.Location"/> is filled in by the save.</param>
/// <param name="Cover">The song's cover image file (JPEG/PNG bytes, e.g. its embedded picture), or null for none.
/// Songs with identical cover bytes share one cover entry on the iPod.</param>
public sealed record IpodSongToAdd(string SourceFile, NewIpodTrack Track, byte[]? Cover = null);

/// <summary>What a save did.</summary>
public sealed record IpodSaveResult(int PlayCountsMerged, IReadOnlyList<AddedIpodTrack> Added, IReadOnlyList<string> RemovedFiles, byte[] Database,
    byte[]? Artwork = null, int CoversAdded = 0);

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
    private const string ArtworkDir = "iPod_Control/Artwork";
    private const string ArtworkRel = ArtworkDir + "/ArtworkDB";

    private readonly string _root;
    private readonly byte[] _database;
    private readonly byte[]? _playCounts;
    private readonly byte[]? _artwork;

    public ITunesDbDocument Document { get; }

    [GeneratedRegex(@"^F(\d\d)$", RegexOptions.IgnoreCase)]
    private static partial Regex MusicFolder();

    private IpodLibrarySave(string root, byte[] database, byte[]? playCounts, byte[]? artwork)
    {
        _root = root;
        _database = database;
        _playCounts = playCounts;
        _artwork = artwork;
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
        var artwork = Path.Combine(ipodRoot, "iPod_Control", "Artwork", "ArtworkDB");
        return new IpodLibrarySave(ipodRoot, File.ReadAllBytes(Path.Combine(itunes, "iTunesDB")),
            File.Exists(playCounts) ? File.ReadAllBytes(playCounts) : null,
            File.Exists(artwork) ? File.ReadAllBytes(artwork) : null);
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
    /// Covers (<see cref="IpodSongToAdd.Cover"/>) are written in <paramref name="coverFormats"/> (default: iPod classic).
    /// Existing covers are never changed; removed songs only lose their cover's link back to them.
    /// </summary>
    public IpodSaveResult Save(IReadOnlyCollection<uint> removeTrackIds, IReadOnlyList<IpodSongToAdd> add, byte[]? firewireGuid,
        TimeZoneInfo? deviceZone = null, int? pathStart = null, bool dryRun = false, IReadOnlyList<IthmbFormat>? coverFormats = null)
    {
        // A signed database must be re-signed with the same GUID, or the iPod would show no songs.
        if (_database.Length >= 0x32 && BitConverter.ToUInt16(_database, 0x30) == 1)
        {
            if (firewireGuid is null)
                throw new InvalidOperationException("This iPod's database is signed, but its FireWire GUID wasn't found. Nothing was changed.");
            if (!Hash58.Verify(_database, firewireGuid))
                throw new InvalidOperationException("The FireWire GUID doesn't match this iPod's database signature. Nothing was changed.");
        }
        coverFormats ??= CoverArt.ClassicFormats;
        var artwork = _artwork is null ? null : ArtworkDbDocument.Parse(_artwork);
        var hasCovers = add.Any(s => s.Cover is not null);
        if (hasCovers && artwork is not null)
        {
            var unknown = artwork.Formats.Select(f => f.FormatId).Except(coverFormats.Select(f => f.FormatId)).ToList();
            if (unknown.Count > 0)
                throw new NotSupportedException($"This iPod stores covers in a format Wheelhouse doesn't know ({string.Join(", ", unknown)}). Nothing was changed.");
        }
        // Prepare covers before touching anything, so a bad image stops the save early.
        var covers = new Dictionary<string, RgbImage>();
        foreach (var song in add.Where(s => s.Cover is not null))
        {
            var key = Hash(song.Cover!);
            if (!covers.ContainsKey(key)) covers[key] = CoverArt.Prepare(song.Cover!, coverFormats.Max(f => Math.Max(f.Width, f.Height)));
        }

        var merged = _playCounts is null ? 0 : Document.MergePlayCounts(_playCounts);
        var removedOwners = removeTrackIds.Count > 0 ? Document.PersistentIds(removeTrackIds) : new Dictionary<uint, ulong>();
        var removedLocations = removeTrackIds.Count > 0 ? Document.RemoveTracks(removeTrackIds) : [];
        if (artwork is not null && removedOwners.Count > 0) artwork.ClearTrackLinks(removedOwners.Values.ToHashSet());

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

        // Covers: pictures are appended to the .ithmb files (existing bytes never change), then ArtworkDB is written.
        var coversAdded = 0;
        if (hasCovers)
        {
            artwork ??= ArtworkDbDocument.CreateEmpty();
            var links = new List<CoverLink>();
            for (var i = 0; i < add.Count; i++)
                if (add[i].Cover is { } c) links.Add(new CoverLink(added[i].PersistentId, Hash(c)));
            var artworkFull = Path.Combine(_root, ArtworkDir.Replace('/', Path.DirectorySeparatorChar));
            var onIpod = Directory.Exists(artworkFull)
                ? Directory.EnumerateFiles(artworkFull, "*.ithmb").ToDictionary(f => Path.GetFileName(f), f => new FileInfo(f).Length, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var appender = new IthmbAppender(onIpod, artwork.ReferencedExtents());
            var before = artwork.Images.Count;
            var map = artwork.AddCovers(links, covers, coverFormats, appender, Document.MaxArtworkIdRef);
            coversAdded = artwork.Images.Count - before;
            foreach (var a in added.Where(a => map.ContainsKey(a.PersistentId))) Document.SetArtwork(a.TrackId, map[a.PersistentId]);
            foreach (var append in appender.Appends)
            {
                var rel = ArtworkDir + "/" + append.FileName;
                var full = Path.Combine(artworkFull, append.FileName);
                if (append.PrefixLength > 0)
                {
                    tx.Writes.Add(new IpodWrite(rel, SourceFile: full, Data: append.Added, PrefixLength: append.PrefixLength));
                    tx.Preconditions.Add(new IpodPrecondition(rel, IpodTransaction.Sha256Of(full)));
                }
                else
                {
                    tx.Writes.Add(new IpodWrite(rel, Data: append.Added));
                    tx.Preconditions.Add(new IpodPrecondition(rel, null));
                }
            }
        }
        byte[]? artworkBytes = null;
        if (artwork is not null)
        {
            var bytes = artwork.Serialize();
            if (_artwork is null || !bytes.AsSpan().SequenceEqual(_artwork))
            {
                artworkBytes = bytes;
                tx.Writes.Add(new IpodWrite(ArtworkRel, Data: bytes));        // after its pictures, before the iTunesDB
                tx.Preconditions.Add(new IpodPrecondition(ArtworkRel, _artwork is null ? null : Hash(_artwork)));
            }
        }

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
        return new IpodSaveResult(merged, added, removedFiles, database, artworkBytes, coversAdded);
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
