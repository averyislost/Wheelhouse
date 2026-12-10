using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.ArtworkDb;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Phase C/D of the iPod plan: add one clearly named test album to a real iPod, or remove it again.
/// Safety rules: the iPod must be a model Wheelhouse can write (<see cref="IpodSyncEligibility"/>); the album name
/// must contain "Wheelhouse Test"; nothing is written unless <c>confirm</c> is true
/// (otherwise it's a dry run that changes nothing); the iPod is backed up first; the signing GUID must match the
/// iPod's own signature; afterwards the database is read back and checked.
/// </summary>
public static class IpodTestAlbum
{
    public const string RequiredName = "Wheelhouse Test";

    public static bool IsTestAlbum(string? album) => album?.Contains(RequiredName, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Add every song in <paramref name="folder"/> (one test album) to the iPod at <paramref name="ipodRoot"/>.
    /// <paramref name="identifyModel"/> says which model it is (default <see cref="IpodDevice.IdentifyModel"/>; tests
    /// pass one that reads only the iPod's files).</summary>
    public static bool Add(string ipodRoot, string folder, bool confirm, Action<string> log,
        string? backupRoot = null, IReadOnlyList<string>? usbSerials = null, int? pathStart = null,
        Func<IpodDevice, IpodModelResult>? identifyModel = null)
    {
        var device = Open(ipodRoot, log);
        if (device is null) return false;
        var files = Directory.EnumerateFiles(folder).Where(FormatInfo.IsAudioFile).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) { log($"No audio files in {folder}."); return false; }
        var songs = files.Select(TagReader.Read).ToList();
        var albums = songs.Select(s => s.Album.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (albums.Count != 1 || !IsTestAlbum(albums[0]))
        {
            log($"Every song must be on one album whose name contains \"{RequiredName}\" (found: {string.Join(", ", albums.Select(a => $"\"{a}\""))}). Nothing was changed.");
            return false;
        }
        var album = albums[0];
        var problems = songs.Select(s => (s, why: IpodTrackMapper.WhyNotCopyable(s))).Where(p => p.why is not null).ToList();
        foreach (var (s, why) in problems) log($"  can't add \"{s.DisplayTitle}\": {why}");
        if (problems.Count > 0) { log("Nothing was changed."); return false; }
        var before = ITunesDbReader.ReadFile(device.DatabasePath);
        if (before.Tracks.Any(t => string.Equals(t.Album, album, StringComparison.OrdinalIgnoreCase)))
        {
            log($"\"{album}\" is already on the iPod. Remove it first. Nothing was changed.");
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        var add = songs.Select(s => IpodTrackMapper.ToIpodSong(s, now)).ToList();
        var withCover = add.Count(a => a.Cover is not null);
        log($"Adding \"{album}\": {add.Count} song(s), {add.Sum(a => (long)a.Track.SizeBytes) / 1048576.0:0.0} MB, "
            + (withCover == 0 ? "no cover." : $"{withCover} with a cover."));
        return Save(device, before.Tracks.Count, [], add, confirm, log, backupRoot, usbSerials, pathStart, identifyModel,
            after => after.Tracks.Count(t => string.Equals(t.Album, album, StringComparison.OrdinalIgnoreCase)) == add.Count);
    }

    /// <summary>Remove every song on the album <paramref name="album"/> (must be a test album) from the iPod.</summary>
    public static bool Remove(string ipodRoot, string album, bool confirm, Action<string> log,
        string? backupRoot = null, IReadOnlyList<string>? usbSerials = null, Func<IpodDevice, IpodModelResult>? identifyModel = null)
    {
        if (!IsTestAlbum(album)) { log($"Only albums whose name contains \"{RequiredName}\" can be removed with this. Nothing was changed."); return false; }
        var device = Open(ipodRoot, log);
        if (device is null) return false;
        var before = ITunesDbReader.ReadFile(device.DatabasePath);
        var ids = before.Tracks.Where(t => string.Equals(t.Album, album, StringComparison.OrdinalIgnoreCase)).Select(t => t.TrackId).ToList();
        if (ids.Count == 0) { log($"\"{album}\" isn't on the iPod. Nothing was changed."); return false; }
        log($"Removing \"{album}\": {ids.Count} song(s).");
        return Save(device, before.Tracks.Count, ids, [], confirm, log, backupRoot, usbSerials, null, identifyModel,
            after => after.Tracks.All(t => !string.Equals(t.Album, album, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Every song that should have a cover points at a cover entry whose pictures all read back. Null = fine.</summary>
    public static string? CheckCovers(string ipodRoot, byte[] database, IReadOnlyList<AddedIpodTrack> covered)
    {
        if (covered.Count == 0) return null;
        var artworkDir = Path.Combine(ipodRoot, "iPod_Control", "Artwork");
        var artworkDb = Path.Combine(artworkDir, "ArtworkDB");
        if (!File.Exists(artworkDb)) return "there's no ArtworkDB on the iPod.";
        var images = ArtworkDbDocument.Parse(File.ReadAllBytes(artworkDb)).Images.ToDictionary(i => i.ImageId);
        var tracks = ITunesDbDocument.Load(database).Tracks.ToDictionary(t => t.U32(0x10));
        foreach (var song in covered)
        {
            if (!tracks.TryGetValue(song.TrackId, out var mhit)) return $"song {song.TrackId} is missing.";
            var imageId = mhit.U32(0x160);
            if (mhit.U8(0xA4) != 1 || !images.TryGetValue(imageId, out var image)) return $"song {song.TrackId} isn't linked to a cover.";
            if (image.Thumbnails.Count == 0) return $"cover {imageId} has no pictures.";
            try { foreach (var thumb in image.Thumbnails) Ithmb.Read(artworkDir, thumb); }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidDataException) { return $"cover {imageId} can't be read: {e.Message}"; }
        }
        return null;
    }

    private static IpodDevice? Open(string ipodRoot, Action<string> log)
    {
        var device = IpodDevice.TryOpen(ipodRoot);
        if (device is null) log($"No iPod at {ipodRoot} (no iPod_Control\\iTunes\\iTunesDB).");
        return device;
    }

    private static bool Save(IpodDevice device, int countBefore, IReadOnlyCollection<uint> remove, IReadOnlyList<IpodSongToAdd> add,
        bool confirm, Action<string> log, string? backupRoot, IReadOnlyList<string>? usbSerials, int? pathStart,
        Func<IpodDevice, IpodModelResult>? identifyModel, Func<ITunesDatabase, bool> albumCheck)
    {
        // Only models Wheelhouse can write (the same rule as the sync page and runner).
        var model = identifyModel is null ? device.IdentifyModel() : identifyModel(device);
        if (IpodSyncEligibility.WhyNot(model) is { } notAllowed)
        {
            log($"{notAllowed} Nothing was changed.");
            return false;
        }
        log($"Model: {model.DisplayName} (from {model.Sources}).");
        var capabilities = model.Capabilities;

        var guid = usbSerials is null ? device.ResolveFirewireGuid() : device.ResolveFirewireGuid(usbSerials);
        var dbBytes = File.ReadAllBytes(device.DatabasePath);
        var signed = dbBytes.Length >= 0x32 && BitConverter.ToUInt16(dbBytes, 0x30) == 1;
        if (signed && guid is not { Check: GuidCheck.MatchesSignature })
        {
            log(guid is null ? "Couldn't find this iPod's FireWire GUID. Nothing was changed."
                : "The FireWire GUID found doesn't match this iPod's signature. Nothing was changed.");
            return false;
        }
        log(guid is null ? "Database isn't signed." : $"Signing GUID from {guid.Source}: confirmed by the iPod's signature.");

        // Dry run first, always: proves the whole change builds before anything touches the iPod.
        var save = IpodLibrarySave.Open(device.Root);
        if (save.HasPendingPlayCounts) log("The iPod's Play Counts will be merged in the same save (kept as Play Counts.bak).");
        var trial = save.Save(remove, add, guid?.Bytes, pathStart: pathStart, dryRun: true, capabilities: capabilities);
        var trialDb = ITunesDbReader.Read(trial.Database);
        var expected = countBefore - remove.Count + add.Count;
        if (trialDb.Tracks.Count != expected || !albumCheck(trialDb) || (guid is not null && signed && !Hash58.Verify(trial.Database, guid.Bytes)))
        {
            log("The prepared database failed its checks. Nothing was changed.");
            return false;
        }
        log($"Dry run OK: {countBefore} → {expected} songs" + (trial.CoversAdded > 0 ? $", {trial.CoversAdded} new cover(s)." : "."));
        if (!confirm) { log("Dry run only: nothing was written. Add --yes to save to the iPod."); return true; }

        var backup = IpodBackup.Create(device, backupRoot);
        log($"Backed up the iPod's database folders to {backup}");

        var result = IpodLibrarySave.Open(device.Root).Save(remove, add, guid?.Bytes, pathStart: pathStart, capabilities: capabilities);
        foreach (var a in result.Added) log($"  copied to {a.Location}");
        foreach (var r in result.RemovedFiles) log($"  removed {r}");

        var written = File.ReadAllBytes(device.DatabasePath);
        var after = ITunesDbReader.Read(written);
        var ok = after.Tracks.Count == expected && albumCheck(after)
            && (guid is null || !signed || Hash58.Verify(written, guid.Bytes))
            && result.Added.All(a => File.Exists(Path.Combine(device.Root, a.Location.Replace('/', Path.DirectorySeparatorChar))));
        var coverProblem = CheckCovers(device.Root, written, result.Added.Where((a, i) => add[i].Cover is not null).ToList());
        if (coverProblem is not null) { log($"  cover check: {coverProblem}"); ok = false; }
        else if (result.CoversAdded > 0) log($"  {result.CoversAdded} cover(s) added and read back.");
        log(ok ? $"Saved and checked: the iPod now has {after.Tracks.Count} songs. Eject it safely before unplugging."
               : $"Saved, but the read-back check failed. The backup is at {backup}.");
        return ok;
    }
}
