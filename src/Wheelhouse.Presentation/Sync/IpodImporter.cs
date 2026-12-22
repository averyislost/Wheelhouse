using Wheelhouse.Cd;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What to bring from an iPod into the library.</summary>
/// <param name="Contents">What the page showed, made from <paramref name="Snapshot"/>.</param>
/// <param name="Songs">iPod songs to copy (persistent ids), in this order.</param>
/// <param name="Playlists">Playlists to make once the songs are copied.</param>
/// <param name="Complete">The person wants the playlists whole (the songs they need are in <paramref name="Songs"/>); false =
/// only with what the library has.</param>
/// <param name="Folder">The music folder the songs go in; null is fine when there are none.</param>
public sealed record IpodImportRequest(IpodSnapshot Snapshot, IpodContents Contents, IReadOnlyList<ulong> Songs,
    IReadOnlyList<IpodListedPlaylist> Playlists, bool Complete, string? Folder, RipFolderLayout Layout, TimeZoneInfo? DeviceZone);

/// <param name="Notes">For the iPod's record (<see cref="IIpodAccess.SaveImported"/>).</param>
public sealed record IpodImportOutcome(IpodWorkResult Result, IpodImportNotes Notes);

/// <summary>
/// Copies songs from an iPod into the music folder and the library, and makes library playlists from the iPod's. Only reads the
/// iPod. A song is copied under a name the scanner ignores and then renamed, never over another file. One song that fails
/// is listed and the rest goes on; Stop, a full disk or an unplugged iPod end it, and what was copied stays.
/// </summary>
public sealed class IpodImporter(MusicLibrary library, IIpodAccess access)
{
    public const string NothingCopied = "Nothing was copied.";
    private const int AddEvery = 2000;   // ms between additions to the library, so that a big import doesn't redraw the lists all the time

    /// <summary>The free bytes where a folder is, or null when Windows won't say (a network folder). Tests replace it.</summary>
    internal Func<string, long?> FreeSpace { get; init; } = folder =>
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    };

    public IpodImportOutcome Run(IpodImportRequest request, IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default)
    {
        var songs = request.Contents.OnlyOnIpod.ToDictionary(s => s.Id);
        var wanted = request.Songs.Distinct().Where(id => songs.TryGetValue(id, out var s) && s.CanCopy).Select(id => songs[id].Song).ToList();
        if (wanted.Count > 0 && WhyNotThere(request, wanted) is { } reason)
            return new IpodImportOutcome(IpodWorkResult.Refused(reason + " " + NothingCopied), new IpodImportNotes([], [], []));

        var run = new Job(this, request, progress);
        var stopped = run.Copy(wanted, ct);
        if (stopped is null) run.MakePlaylists(songs);
        return run.Finish(stopped, wanted.Count);
    }

    /// <summary>Why nothing can be copied to the folder, or null.</summary>
    private string? WhyNotThere(IpodImportRequest request, List<IpodTrack> songs)
    {
        if (request.Folder is not { Length: > 0 } folder) return "Choose a folder for the songs first.";
        if (IsInside(request.Snapshot.Root, folder))
            return "That folder is on the iPod itself. Choose one on this PC.";
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return $"Wheelhouse can't use the folder \"{folder}\". Choose another one.";
        }
        var bytes = songs.Sum(s => (long)s.Size);
        return FreeSpace(folder) is { } free && free < bytes
            ? $"There isn't enough room: the songs need {TimeFormat.Size(bytes)}, and {TimeFormat.Size(free)} is free on that drive." : null;
    }

    private sealed class Job(IpodImporter importer, IpodImportRequest request, IProgress<IpodSyncProgress>? progress)
    {
        private readonly MusicLibrary _library = importer._library;
        private readonly List<string> _problems = [];
        private readonly List<(IpodTrack Song, IpodCopyFailure Why)> _failed = [];
        private readonly List<IpodSongLink> _links = [];
        private readonly List<(Track Track, IpodTrack Song, SideValues Plays)> _waiting = [];
        private readonly Dictionary<ulong, long> _copied = [];
        private readonly List<IpodPlaylistLink> _lists = [];
        private readonly List<long> _keptOff = [];
        private readonly List<string> _made = [];
        private long _lastAdded = Environment.TickCount64;

        /// <summary>Copies the songs. Returns why it ended early, or null when it went through all of them.</summary>
        public string? Copy(List<IpodTrack> songs, CancellationToken ct)
        {
            try
            {
                for (var i = 0; i < songs.Count; i++)
                {
                    if (ct.IsCancellationRequested) return "Stopped.";
                    var song = songs[i];
                    progress?.Report(new IpodSyncProgress("Copying from your iPod", i, songs.Count, IpodImportFailures.NameOf(song)));
                    try { CopyOne(song, ct); }
                    catch (OperationCanceledException) { return "Stopped."; }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        if (!importer._access.IsPresent(request.Snapshot.Root)) return "The iPod was unplugged.";
                        if (IsDiskFull(e)) return "The disk is full.";
                        _failed.Add((song, Reason(e)));
                    }
                    if (Environment.TickCount64 - _lastAdded >= AddEvery) AddToLibrary();
                }
                progress?.Report(new IpodSyncProgress("Copying from your iPod", songs.Count, songs.Count, null));
                return null;
            }
            finally
            {
                AddToLibrary();
                _problems.AddRange(IpodImportFailures.Lines(_failed, songs));
            }
        }

        private void CopyOne(IpodTrack song, CancellationToken ct)
        {
            var source = SourceOf(song);
            var extension = Path.GetExtension(source).ToLowerInvariant();
            // What the song will be called: the file's own tags, and the iPod's song list where the file has none.
            var known = TagReader.Read(source);
            if (known.ReadFailed) known.Title = "";   // the iPod's file name says nothing
            Fill(known, song);
            var plays = new SideValues(song.Rating, (int)Math.Min(song.PlayCount, int.MaxValue),
                Unix(song.LastPlayedRaw));

            var wanted = RipNaming.PathFor(request.Folder!, FileInfoFor(known), extension, request.Layout);
            var folder = Path.GetDirectoryName(wanted)!;
            Directory.CreateDirectory(folder);
            var part = Path.Combine(folder, "~" + Guid.NewGuid().ToString("N")[..8] + ".part");   // the scanner ignores this ending
            string path;
            try
            {
                CopyFile(source, part, ct);
                try { TagWriter.FillMissing(part, extension, known, plays.Rating); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException) && !IsDiskFull(e))
                {
                    CopyFile(source, part, ct);   // tags that can't be written: the song as it was; the library still knows its names
                }
                path = MoveIn(part, wanted);
            }
            catch
            {
                TryDelete(part);
                throw;
            }

            var track = TagReader.Read(path);
            if (track.ReadFailed) track.Title = "";
            Fill(track, song);
            SetPlays(track, song, plays, Unix(song.DateAddedRaw));
            _waiting.Add((track, song, plays));
        }

        private long Unix(uint raw) => MacTime.ToUnix(raw, request.DeviceZone, request.Snapshot.HeaderTimeZoneOffset);

        /// <summary>The song's file, which must really be on the iPod.</summary>
        private string SourceOf(IpodTrack song)
        {
            var path = Path.GetFullPath(IpodDevice.LocationToPath(request.Snapshot.Root, song.Location ?? ""));
            if (!IsInside(request.Snapshot.Root, path) || !File.Exists(path)) throw new FileNotFoundException();
            return path;
        }

        private static void CopyFile(string source, string target, CancellationToken ct)
        {
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = from.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    to.Write(buffer, 0, n);
                }
            }
        }

        /// <summary>Renames the finished copy to <paramref name="wanted"/>, or to a free name beside it.</summary>
        private static string MoveIn(string part, string wanted)
        {
            for (var attempt = 1; ; attempt++)
            {
                var path = RipNaming.MakeUnique(wanted, Path.Exists);
                try
                {
                    File.Move(part, path, overwrite: false);
                    return path;
                }
                catch (IOException) when (attempt < 20 && Path.Exists(path)) { }   // taken in the meantime: another name
            }
        }

        private void AddToLibrary()
        {
            _lastAdded = Environment.TickCount64;
            if (_waiting.Count == 0) return;
            _library.AddOrUpdateFromScan(_waiting.Select(w => w.Track).ToList());
            foreach (var (track, song, plays) in _waiting)
            {
                if (_library.GetByPath(track.Path) is not { } added) continue;
                // The folder watcher may have been quicker: then the library has the file, but not what only the iPod knew.
                if (!ReferenceEquals(added, track))
                    _library.Update([added.Id], t => { Fill(t, song); SetPlays(t, song, plays, Unix(song.DateAddedRaw)); });
                string? cover = null;
                try { cover = importer._access.CoverHash(added) ?? IpodSongLink.NoCover; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                var link = IpodSyncPlanner.Facts(added, song.DbTrackId, cover);
                // What the iPod has now: plays from here on count as new, on either side.
                (link.Rating, link.PlayCount, link.LastPlayedUnix) = (plays.Rating, plays.PlayCount, plays.LastPlayedUnix);
                _links.Add(link);
                _copied[song.DbTrackId] = added.Id;
            }
            _waiting.Clear();
        }

        public void MakePlaylists(Dictionary<ulong, IpodOnlySong> missing)
        {
            foreach (var list in request.Playlists)
            {
                progress?.Report(new IpodSyncProgress("Making the playlists", 0, 0, list.Name));
                var ids = list.Songs.Select(Resolve).OfType<long>().ToList();
                var left = list.Songs.Count - ids.Count;
                if (ids.Count == 0 && list.Songs.Count > 0)
                {
                    _problems.Add($"\"{list.Name}\" wasn't imported: none of its songs are in your library.");
                    continue;
                }
                var made = _library.CreatePlaylist(string.IsNullOrWhiteSpace(list.Name) ? "iPod playlist" : list.Name.Trim());
                _library.AddToPlaylist(made.Id, ids);
                _made.Add(made.Name);
                // Linked, a sync makes the iPod's playlist the same as this one. Not when Wheelhouse can't change it there, and not
                // when songs are lacking that the person wanted: the iPod's would lose them.
                if (list.CanLink && (left == 0 || !request.Complete)) _lists.Add(new IpodPlaylistLink { IpodPlaylistId = list.Id, LibraryPlaylistId = made.Id });
                else _keptOff.Add(made.Id);
                if (left > 0 && request.Complete)
                    _problems.Add($"\"{made.Name}\" is without {Songs(left)} that couldn't be copied. The playlist on your iPod stays as it is.");
            }

            long? Resolve(ulong id)
            {
                if (_copied.TryGetValue(id, out var copied)) return copied;
                if (request.Contents.InLibrary.TryGetValue(id, out var known)) return _library.Get(known)?.Id;
                if (!missing.TryGetValue(id, out var song)) return null;
                if (song.StandIn is { } like && _library.Get(like.Id) is { } same) return same.Id;
                return song.CopyOf != 0 && _copied.TryGetValue(song.CopyOf, out var first) ? first : null;
            }
        }

        public IpodImportOutcome Finish(string? stopped, int wanted)
        {
            var parts = new List<string>();
            if (stopped is not null) parts.Add(stopped);
            if (stopped is not null && _copied.Count == 0) parts.Add(NothingCopied);
            else if (stopped is not null) parts.Add($"{Songs(_copied.Count)} of {wanted:N0} {(_copied.Count == 1 ? "was" : "were")} copied and {(_copied.Count == 1 ? "stays" : "stay")} in your library.");
            else if (_copied.Count > 0 || wanted > 0) parts.Add($"Copied {Songs(_copied.Count)} from your iPod.");
            if (stopped is not null && request.Playlists.Count > 0) parts.Add("No playlists were imported.");
            else if (_made.Count == 1) parts.Add($"Imported the playlist \"{_made[0]}\".");
            else if (_made.Count > 1) parts.Add($"Imported {_made.Count} playlists.");
            else if (request.Playlists.Count > 0) parts.Add("No playlists were imported.");
            return new IpodImportOutcome(new IpodWorkResult(_copied.Count + _made.Count > 0, string.Join(" ", parts), _problems),
                new IpodImportNotes(_links, _lists, _keptOff));
        }

        private static string Songs(int n) => n == 1 ? "1 song" : $"{n:N0} songs";
    }

    private readonly MusicLibrary _library = library;
    private readonly IIpodAccess _access = access;

    /// <summary>What <paramref name="track"/>'s file is named after. Disc 2 of an album that doesn't say how many it has still gets "2-01".</summary>
    internal static RipTrackInfo FileInfoFor(Track track) => new(track.EffectiveAlbumArtist, track.Album, track.Title, track.TrackNumber,
        track.DiscNumber, Math.Max(track.DiscCount, track.DiscNumber), track.Compilation, track.Year);

    /// <summary>The details a file doesn't have, from the iPod's song list. What it has stays.</summary>
    internal static void Fill(Track t, IpodTrack p)
    {
        static string Or(string now, string? other) => string.IsNullOrWhiteSpace(now) ? (other ?? "").Trim() : now;
        static int OrNumber(int now, uint other, int max) => now > 0 ? now : (int)Math.Min(other, (uint)max);
        t.Title = Or(t.Title, p.Title);
        t.Artist = Or(t.Artist, p.Artist);
        t.AlbumArtist = Or(t.AlbumArtist, p.AlbumArtist);
        t.Album = Or(t.Album, p.Album);
        t.Genre = Or(t.Genre, p.Genre);
        t.Composer = Or(t.Composer, p.Composer);
        t.Year = OrNumber(t.Year, p.Year, 9999);
        t.TrackNumber = OrNumber(t.TrackNumber, p.TrackNumber, 999);
        t.TrackCount = OrNumber(t.TrackCount, p.TotalTracks, 999);
        t.DiscNumber = OrNumber(t.DiscNumber, p.DiscNumber, 99);
        t.DiscCount = OrNumber(t.DiscCount, p.TotalDiscs, 99);
        t.Compilation |= p.Compilation;
        if (t.DurationMs <= 0) t.DurationMs = p.LengthMs;
    }

    private static void SetPlays(Track t, IpodTrack p, SideValues plays, long addedUnix)
    {
        if (plays.Rating > 0) t.Rating = plays.Rating;
        t.PlayCount = plays.PlayCount;
        t.SkipCount = (int)Math.Min(p.SkipCount, int.MaxValue);
        t.LastPlayedUtc = plays.LastPlayedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(plays.LastPlayedUnix).UtcDateTime : null;
        if (addedUnix > 0 && DateTimeOffset.FromUnixTimeSeconds(addedUnix).UtcDateTime is var added && added <= DateTime.UtcNow) t.DateAddedUtc = added;
    }

    /// <summary>Whether a path is the folder <paramref name="root"/> or in it. A real iPod's root is a whole drive ("E:\"), which
    /// keeps its separator when trimmed.</summary>
    internal static bool IsInside(string root, string path)
    {
        static string Closed(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Closed(path).StartsWith(Closed(root), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDiskFull(Exception e) => e is IOException && (e.HResult & 0xFFFF) is 112 or 39;   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    private static IpodCopyFailure Reason(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => new("its file is missing on the iPod", "their files are missing on the iPod"),
        PathTooLongException => new("the folder is too deep"),
        UnauthorizedAccessException => new("Windows didn't allow writing there"),
        IOException => new("the file couldn't be read or written", "the files couldn't be read or written"),
        _ => new("something went wrong"),
    };

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
