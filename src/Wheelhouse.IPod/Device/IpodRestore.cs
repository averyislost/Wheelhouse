using System.Security.Cryptography;
using Wheelhouse.IPod.ArtworkDb;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;
using static Wheelhouse.IPod.ITunesDb.ITunesDbDocument;   // NothingChanged

namespace Wheelhouse.IPod.Device;

/// <summary>What restoring a backup would do to the iPod's song list.</summary>
public sealed record IpodRestorePlan(string BackupFolder)
{
    /// <summary>The backup's songs whose music file is on the iPod: the song list afterwards.</summary>
    public required IReadOnlyList<IpodTrack> Songs { get; init; }
    /// <summary>Those of <see cref="Songs"/> that aren't in the iPod's list now.</summary>
    public required IReadOnlyList<IpodTrack> ComesBack { get; init; }
    /// <summary>Songs of the backup whose file is gone, or is another file now.</summary>
    public required IReadOnlyList<IpodTrack> LeftOut { get; init; }
    /// <summary>Songs on the iPod now that the backup doesn't have.</summary>
    public required IReadOnlyList<IpodTrack> Leaves { get; init; }
    /// <summary>The playlists afterwards, without the iPod's own list of everything.</summary>
    public required IReadOnlyList<IpodPlaylist> Playlists { get; init; }
    /// <summary>Plays made on the iPod since its last sync: they are lost.</summary>
    public int PlaysLost { get; init; }
    /// <summary>Persistent ids of songs that get another cover (or none) than they have now.</summary>
    public required IReadOnlySet<ulong> OtherCovers { get; init; }
}

/// <summary>
/// Puts a backup's song list, playlists and covers back on the iPod it came from. A backup holds no music, so only songs whose file
/// is still there come back. Everything is one <see cref="IpodTransaction"/>, the song list last. Back up the iPod first.
/// </summary>
public sealed class IpodRestore
{
    private const string ITunesDir = "iPod_Control/iTunes", ArtworkDir = "iPod_Control/Artwork";
    private readonly string _root, _backup;
    private readonly byte[] _now, _then;
    private readonly byte[]? _artworkNow, _artworkThen;
    private readonly (string Name, byte[] Data)? _plays;

    public IpodRestorePlan Plan { get; }

    /// <summary>Test hooks (see <see cref="IpodTransaction"/>).</summary>
    public Action<int>? BeforePublishStep { get; set; }
    public bool SimulateCrash { get; set; }

    /// <summary>Reads both song lists and compares them. Writes nothing.</summary>
    public static IpodRestore Open(string ipodRoot, string backupFolder) => new(ipodRoot, backupFolder);

    private IpodRestore(string root, string backup)
    {
        (_root, _backup) = (root, backup);
        if (IpodSongList.Locate(root) != IpodSongList.Plain || IpodSongList.Locate(backup) != IpodSongList.Plain)
            throw new NotSupportedException($"Wheelhouse can't restore this iPod's kind of song list yet. {NothingChanged}");
        _now = File.ReadAllBytes(IpodSongList.PathOn(root));
        _then = File.ReadAllBytes(IpodSongList.PathOn(backup));
        _plays = IpodSongList.ReadPlays(Path.Combine(root, "iPod_Control", "iTunes"));
        _artworkNow = ReadArtwork(root);
        _artworkThen = ReadArtwork(backup);

        var now = ITunesDbReader.Read(_now);
        var then = ITunesDbReader.Read(_then);
        var files = MusicFiles();
        var nowAt = now.Tracks.Where(t => !string.IsNullOrEmpty(t.Location)).GroupBy(t => Key(t.Location!)).ToDictionary(g => g.Key, g => g.First());
        List<IpodTrack> songs = [], leftOut = [];
        foreach (var t in then.Tracks)
        {
            // The same song in the same place in both lists is the same file, whatever size the list says (some programs note it wrongly).
            var ok = !string.IsNullOrEmpty(t.Location) && files.TryGetValue(Key(t.Location), out var size)
                && (size == t.Size || nowAt.TryGetValue(Key(t.Location), out var same) && same.DbTrackId == t.DbTrackId && same.Size == t.Size);
            (ok ? songs : leftOut).Add(t);
        }
        var staying = songs.Select(t => Key(t.Location!)).ToHashSet();
        var lost = leftOut.Select(t => t.DbTrackId).ToHashSet();
        var pending = 0L;
        if (_plays is var (name, data))
        {
            var merged = ITunesDbDocument.Load(_now);
            merged.MergePlays(name, data);
            pending = ITunesDbReader.Read(merged.Write()).Tracks.Sum(t => (long)t.PlayCount) - now.Tracks.Sum(t => (long)t.PlayCount);
        }
        Plan = new IpodRestorePlan(backup)
        {
            Songs = songs, LeftOut = leftOut,
            ComesBack = songs.Where(t => !nowAt.ContainsKey(Key(t.Location!))).ToList(),
            // A song whose file is missing already is only among those that can't come back.
            Leaves = now.Tracks.Where(t => string.IsNullOrEmpty(t.Location) || !staying.Contains(Key(t.Location))
                && (files.ContainsKey(Key(t.Location)) || !lost.Contains(t.DbTrackId))).ToList(),
            Playlists = then.Playlists.Where(p => !p.IsMaster).GroupBy(p => p.PlaylistId).Select(g => g.First()).ToList(),
            PlaysLost = (int)Math.Clamp(pending, 0, int.MaxValue),
            OtherCovers = OtherCovers(now.Tracks, songs),
        };
    }

    /// <summary>
    /// Writes the backup's song list. Files of <paramref name="deleteFilesOf"/> (persistent ids, only from <see cref="IpodRestorePlan.Leaves"/>)
    /// are deleted in the same change; every other file stays.
    /// </summary>
    public void Save(byte[] firewireGuid, IpodCapabilities capabilities, IReadOnlySet<ulong> deleteFilesOf, IProgress<IpodCopyProgress>? progress = null, CancellationToken ct = default)
    {
        if (WhyNot(capabilities) is { } why) throw new NotSupportedException(why + " " + NothingChanged);
        if (Plan.Songs.Count == 0) throw new InvalidOperationException($"Nothing in this backup is on the iPod any more, so there is nothing to restore. {NothingChanged}");
        var guid = capabilities.Checksum == IpodChecksum.None ? null : firewireGuid;
        var tx = new IpodTransaction(_root) { BeforePublishStep = BeforePublishStep, SimulateCrash = SimulateCrash };

        // The plays waiting in the backup aren't merged: a sync made after it has counted them already.
        var document = ITunesDbDocument.Load(_then);
        var removing = Plan.LeftOut.Select(t => t.TrackId).ToHashSet();
        var owners = removing.Count > 0 ? document.PersistentIds(removing).Values.ToHashSet() : [];
        document.Apply(removing, [], [], []);

        if (_artworkThen is not null)
        {
            AddPictures(tx);
            var artwork = ArtworkDbDocument.Parse(_artworkThen);
            if (owners.Count > 0) artwork.ClearTrackLinks(owners);
            var bytes = artwork.Serialize();
            if (_artworkNow is null || !bytes.AsSpan().SequenceEqual(_artworkNow))
            {
                tx.Writes.Add(new IpodWrite(ArtworkDir + "/ArtworkDB", Data: bytes));
                tx.Preconditions.Add(new IpodPrecondition(ArtworkDir + "/ArtworkDB", _artworkNow is null ? null : Hash(_artworkNow)));
            }
        }

        // Plays are stored by position in the list as it is now: they would land on the wrong songs of the restored one.
        if (_plays is var (name, data))
        {
            tx.Writes.Add(new IpodWrite($"{ITunesDir}/{name}.bak", Data: data));
            tx.Removals.Add(new IpodPrecondition($"{ITunesDir}/{name}", Hash(data)));
        }
        else tx.Preconditions.Add(new IpodPrecondition($"{ITunesDir}/{PlayCountsFile.FileName}", null));

        tx.Writes.Add(new IpodWrite(IpodSongList.Plain, Data: document.Write(guid)));      // the song list goes last
        tx.Preconditions.Add(new IpodPrecondition(IpodSongList.Plain, Hash(_now)));

        var staying = Plan.Songs.Select(t => Key(t.Location!)).ToHashSet();
        var going = new HashSet<string>();
        foreach (var t in Plan.Leaves.Where(t => deleteFilesOf.Contains(t.DbTrackId) && !string.IsNullOrEmpty(t.Location)))
        {
            var key = Key(t.Location!);
            // Only music files, and never one that a song still uses.
            if (!key.StartsWith("ipod_control/music/", StringComparison.Ordinal) || staying.Contains(key) || !going.Add(key)) continue;
            var relative = t.Location!.TrimStart(':').Replace(':', '/');
            if (relative.Split('/').Any(p => p is "" or "." or "..") || relative.Contains('\\')) continue;
            var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full)) tx.Removals.Add(new IpodPrecondition(relative, IpodTransaction.Sha256Of(full)));
        }
        tx.Execute(progress, ct);
    }

    /// <summary>Why backups of this iPod model can't be restored, or null.</summary>
    public static string? WhyNot(IpodCapabilities? capabilities) =>
        capabilities is null || !capabilities.Supported ? "Wheelhouse can't write to this iPod model."
        : capabilities.UsesCompressedDatabase || capabilities.Checksum is IpodChecksum.Hash72 or IpodChecksum.HashAB
            ? "This iPod nano keeps a second song database that Wheelhouse can't restore yet." : null;

    /// <summary>
    /// Picture files only ever grow, so the iPod's own usually start with all of the backup's and can stay as they are. One that
    /// doesn't is put back from the backup.
    /// </summary>
    private void AddPictures(IpodTransaction tx)
    {
        foreach (var saved in Directory.EnumerateFiles(Path.Combine(_backup, "iPod_Control", "Artwork"), "*.ithmb"))
        {
            var relative = ArtworkDir + "/" + Path.GetFileName(saved);
            var onIpod = Path.Combine(_root, "iPod_Control", "Artwork", Path.GetFileName(saved));
            if (StartsWith(onIpod, saved)) continue;
            tx.Writes.Add(new IpodWrite(relative, SourceFile: saved));
            tx.Preconditions.Add(new IpodPrecondition(relative, File.Exists(onIpod) ? IpodTransaction.Sha256Of(onIpod) : null));
        }
    }

    private static bool StartsWith(string file, string beginning)
    {
        if (!File.Exists(file)) return false;
        using var a = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var b = new FileStream(beginning, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        if (a.Length < b.Length) return false;
        byte[] x = new byte[1 << 20], y = new byte[1 << 20];
        while (true)
        {
            var n = b.ReadAtLeast(y, y.Length, throwOnEndOfStream: false);
            if (n == 0) return true;
            a.ReadExactly(x, 0, n);
            if (!x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) return false;
        }
    }

    private IReadOnlySet<ulong> OtherCovers(IReadOnlyList<IpodTrack> now, IReadOnlyList<IpodTrack> songs)
    {
        var (a, b) = (Images(_artworkNow), Images(_artworkThen ?? _artworkNow));
        var before = now.GroupBy(t => t.DbTrackId).ToDictionary(g => g.Key, g => a(g.First()));
        return songs.Where(t => before.TryGetValue(t.DbTrackId, out var image) && image != b(t)).Select(t => t.DbTrackId).ToHashSet();

        static Func<IpodTrack, uint> Images(byte[]? data)
        {
            if (data is null) return _ => 0;
            // As ArtworkDbDocument.ResolveImageId, without going through every cover for every song.
            var images = ArtworkDbDocument.Parse(data).Images;
            var ids = images.Select(i => i.ImageId).ToHashSet();
            var owned = images.Where(i => i.DbTrackId != 0).GroupBy(i => i.DbTrackId).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().ImageId);
            return t => t.ArtworkIdRef != 0 ? (ids.Contains(t.ArtworkIdRef) ? t.ArtworkIdRef : 0) : owned.GetValueOrDefault(t.DbTrackId);
        }
    }

    /// <summary>The size of every file under iPod_Control\Music (one look at the folders, not one per song).</summary>
    private Dictionary<string, long> MusicFiles()
    {
        var music = new DirectoryInfo(Path.Combine(_root, "iPod_Control", "Music"));
        if (!music.Exists) return [];
        return music.EnumerateFiles("*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(_root, f.FullName).Replace('\\', '/').ToLowerInvariant(), f => f.Length);
    }

    /// <summary>":iPod_Control:Music:F01:ABCD.mp3" → "ipod_control/music/f01/abcd.mp3".</summary>
    private static string Key(string location) => location.TrimStart(':').Replace(':', '/').ToLowerInvariant();

    private static byte[]? ReadArtwork(string root) =>
        Path.Combine(root, "iPod_Control", "Artwork", "ArtworkDB") is var path && File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
