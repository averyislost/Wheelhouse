using Wheelhouse.Cd;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.Presentation.Podcasts;

public enum EpisodeDownloadState { None, Waiting, Downloading, Failed }

/// <param name="Percent">0-100; -1 while the size isn't known.</param>
public sealed record EpisodeDownload(EpisodeDownloadState State, int Percent = 0, string? Problem = null);

/// <summary>
/// The subscriptions and their downloads, without any window: subscribe, look for new episodes, download one at a time, delete.
/// A downloaded episode is an ordinary file in the podcast folder and a library entry of kind Podcast, named by the feed.
/// All members can be used from any thread; <see cref="Changed"/> comes on any thread.
/// </summary>
public sealed class PodcastLibrary : IDisposable
{
    /// <summary>At most this many new episodes of one show are downloaded by themselves at a time.</summary>
    public const int MaxNewDownloads = 3;
    private const long SpareRoom = 500L * 1024 * 1024;

    private readonly MusicLibrary _library;
    private readonly PodcastStore _store;
    private readonly IPodcastClient _client;
    private readonly Func<string> _folder;
    private readonly object _lock = new();
    private readonly PodcastData _data;
    private readonly List<(string Feed, string Guid)> _waiting = new();
    private readonly Dictionary<(string Feed, string Guid), EpisodeDownload> _downloads = new();
    private readonly CancellationTokenSource _closing = new();
    private (string Feed, string Guid)? _current;
    private CancellationTokenSource? _currentCancel;
    private Task _worker = Task.CompletedTask;

    /// <param name="folder">Where episodes go, asked at each download.</param>
    public PodcastLibrary(MusicLibrary library, PodcastStore store, IPodcastClient client, Func<string> folder)
    {
        _library = library;
        _store = store;
        _client = client;
        _folder = folder;
        _data = store.Load();
    }

    public IPodcastClient Client => _client;

    /// <summary>Makes a cover smaller (null = not a picture); without it covers are kept as they come.</summary>
    public Func<byte[], byte[]?>? ShrinkCover { get; set; }
    public Func<string, long>? FreeSpace { get; set; } = FreeSpaceOf;
    public Action<string, Exception>? OnError { get; set; }

    public event Action? Changed;
    /// <summary>A download's progress; nothing else changed.</summary>
    public event Action<string, string, EpisodeDownload>? Progress;

    /// <summary>Copies, by title.</summary>
    public IReadOnlyList<PodcastShow> Shows
    {
        get
        {
            lock (_lock)
                return _data.Shows.Select(Copy).OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public bool IsSubscribed(string feed) { lock (_lock) return Find(feed) is not null; }
    public string? CoverOf(string feed) => _store.CoverPath(feed) is var path && File.Exists(path) ? path : null;

    /// <summary>The library's downloaded episodes.</summary>
    public Dictionary<(string Feed, string Guid), Track> Downloaded()
    {
        var result = new Dictionary<(string, string), Track>();
        foreach (var t in _library.Snapshot())
            if (t.Episode is { } e) result[(e.Feed, e.Guid)] = t;
        return result;
    }

    public EpisodeDownload DownloadOf(string feed, string guid)
    {
        lock (_lock) return _downloads.GetValueOrDefault((feed, guid)) ?? new EpisodeDownload(EpisodeDownloadState.None);
    }

    // ---------- Subscriptions ----------

    /// <summary>Reads the feed and adds the show. Throws <see cref="PodcastException"/> with a plain reason.</summary>
    public async Task<PodcastShow> SubscribeAsync(string feed, CancellationToken ct = default)
    {
        lock (_lock) if (Find(feed) is { } had) return Copy(had);
        var show = await _client.ReadFeedAsync(feed, ct).ConfigureAwait(false);
        if (show.Episodes.Count == 0) throw new PodcastException("This feed has no episodes with audio in it.");
        show.CheckedUtc = DateTime.UtcNow;
        lock (_lock)
        {
            if (Find(feed) is { } had) return Copy(had);
            _data.Shows.Add(show);
            SaveOrTakeBack(() => _data.Shows.Remove(show));
        }
        Changed?.Invoke();
        await GetCoverAsync(show.Feed, show.ImageUrl, ct).ConfigureAwait(false);
        lock (_lock) return Copy(show);
    }

    private void SaveOrTakeBack(Action takeBack)
    {
        try { _store.Save(_data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            takeBack();
            throw new PodcastException("Wheelhouse couldn't save your podcasts: " + e.Message);
        }
    }

    /// <summary>Forgets the show; its downloads go too when <paramref name="deleteFiles"/>, else they stay in the library.</summary>
    public void Unsubscribe(string feed, bool deleteFiles)
    {
        lock (_lock)
        {
            if (Find(feed) is not { } show) return;
            _waiting.RemoveAll(w => w.Feed == feed);
            if (_current?.Feed == feed) _currentCancel?.Cancel();
            foreach (var key in _downloads.Keys.Where(k => k.Feed == feed).ToList()) _downloads.Remove(key);
            _data.Shows.Remove(show);
            Save();
        }
        if (deleteFiles) DeleteFiles(Downloaded().Where(d => d.Key.Feed == feed).Select(d => d.Value).ToList());
        try { File.Delete(_store.CoverPath(feed)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }

    public void SetDownloadNew(string feed, bool on)
    {
        lock (_lock)
        {
            if (Find(feed) is not { } show || show.DownloadNew == on) return;
            show.DownloadNew = on;
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Reads these shows' feeds again (null = all). Returns the number of new episodes and what couldn't be read, a line each.</summary>
    public async Task<(int New, IReadOnlyList<string> Problems)> CheckAsync(IReadOnlyCollection<string>? feeds = null, CancellationToken ct = default)
    {
        List<PodcastShow> shows;
        lock (_lock) shows = _data.Shows.Where(s => feeds is null || feeds.Contains(s.Feed)).ToList();
        var count = 0;
        var problems = new List<string>();
        foreach (var show in shows)
        {
            ct.ThrowIfCancellationRequested();
            PodcastShow read;
            try { read = await _client.ReadFeedAsync(show.Feed, ct).ConfigureAwait(false); }
            catch (PodcastException e) { problems.Add($"{show.Title}: {e.Message}"); continue; }
            var downloaded = Downloaded();
            IReadOnlyList<PodcastEpisode> fresh;
            bool download, sameCover;
            lock (_lock)
            {
                if (!_data.Shows.Contains(show)) continue;   // unsubscribed meanwhile
                sameCover = show.ImageUrl == read.ImageUrl;
                fresh = PodcastFeed.Merge(show, read, e => downloaded.ContainsKey((show.Feed, e.Guid)));
                show.CheckedUtc = DateTime.UtcNow;
                download = show.DownloadNew;
                Save();
            }
            count += fresh.Count;
            if (download) foreach (var e in fresh.OrderByDescending(e => e.PublishedUtc).Take(MaxNewDownloads)) Download(show.Feed, e.Guid);
            if (!sameCover || CoverOf(show.Feed) is null) await GetCoverAsync(show.Feed, read.ImageUrl, ct).ConfigureAwait(false);
        }
        Changed?.Invoke();
        return (count, problems);
    }

    /// <summary>The shows that download new episodes by themselves and weren't looked at for this long.</summary>
    public IReadOnlyList<string> DueForCheck(TimeSpan every, DateTime nowUtc)
    {
        lock (_lock) return _data.Shows.Where(s => s.DownloadNew && !(nowUtc - s.CheckedUtc < every)).Select(s => s.Feed).ToList();
    }

    private async Task GetCoverAsync(string feed, string? url, CancellationToken ct)
    {
        if (url is null) return;
        try
        {
            var picture = await _client.PictureAsync(url, ct).ConfigureAwait(false);
            if (picture is null) return;
            if (ShrinkCover is { } shrink) picture = await Task.Run(() => shrink(picture), ct).ConfigureAwait(false);
            if (picture is null) return;
            var path = _store.CoverPath(feed);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            AtomicFile.WriteTemp(temp, s => s.Write(picture));
            AtomicFile.Swap(temp, path);
            Changed?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { OnError?.Invoke("Saving a podcast's cover", e); }
    }

    // ---------- Episodes ----------

    /// <summary>Marks episodes as played or not (their play counts follow, so the iPod agrees).</summary>
    public void SetPlayed(string feed, IReadOnlyCollection<string> guids, bool played)
    {
        lock (_lock)
        {
            if (Find(feed) is not { } show) return;
            foreach (var e in show.Episodes.Where(e => guids.Contains(e.Guid))) e.Played = played;
            Save();
        }
        var files = Downloaded().Where(d => d.Key.Feed == feed && guids.Contains(d.Key.Guid)).Select(d => d.Value.Id).ToList();
        _library.Update(files, t =>
        {
            t.ResumeMs = 0;
            t.PlayCount = played ? Math.Max(1, t.PlayCount) : 0;
        }, LibraryChangeKind.StatsUpdated);
        Changed?.Invoke();
    }

    /// <summary>Puts an episode in the line of downloads. Nothing happens if it is there, or downloaded, already.</summary>
    public void Download(string feed, string guid)
    {
        if (Downloaded().TryGetValue((feed, guid), out var have) && File.Exists(have.Path)) return;
        lock (_lock)
        {
            if (_closing.IsCancellationRequested || Find(feed)?.Episodes.Any(e => e.Guid == guid) != true) return;
            if (_current == (feed, guid) || _waiting.Contains((feed, guid))) return;
            _waiting.Add((feed, guid));
            _downloads[(feed, guid)] = new EpisodeDownload(EpisodeDownloadState.Waiting);
            if (_worker.IsCompleted) _worker = Task.Run(WorkAsync);
        }
        Changed?.Invoke();
    }

    public void CancelDownload(string feed, string guid)
    {
        lock (_lock)
        {
            if (_waiting.Remove((feed, guid))) _downloads.Remove((feed, guid));
            else if (_current == (feed, guid)) _currentCancel?.Cancel();
        }
        Changed?.Invoke();
    }

    /// <summary>Completes when nothing is waiting any more (for the tests).</summary>
    internal async Task WhenIdleAsync()
    {
        while (true)
        {
            Task worker;
            lock (_lock) worker = _worker;
            await worker.ConfigureAwait(false);
            lock (_lock) if (_waiting.Count == 0 && _worker.IsCompleted) return;
        }
    }

    public bool IsDownloading { get { lock (_lock) return _current is not null || _waiting.Count > 0; } }

    private async Task WorkAsync()
    {
        while (true)
        {
            (string Feed, string Guid) key;
            PodcastShow show;
            PodcastEpisode episode;
            CancellationTokenSource cancel;
            lock (_lock)
            {
                if (_waiting.Count == 0 || _closing.IsCancellationRequested) { _current = null; return; }
                key = _waiting[0];
                _waiting.RemoveAt(0);
                if (Find(key.Feed) is not { } s || s.Episodes.FirstOrDefault(e => e.Guid == key.Guid) is not { } found)
                {
                    _downloads.Remove(key);
                    continue;
                }
                (show, episode) = (Copy(s), found);
                _current = key;
                _currentCancel = cancel = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            }
            string? problem = null;
            try { await DownloadOneAsync(show, episode, key, cancel.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (PodcastException e) { problem = e.Message; }
            catch (Exception e)
            {
                OnError?.Invoke("Downloading a podcast episode", e);
                problem = e is IOException or UnauthorizedAccessException ? "The episode couldn't be saved: " + e.Message : "Something went wrong with this download.";
            }
            lock (_lock)
            {
                _current = null;
                _currentCancel = null;
                cancel.Dispose();
                if (problem is null || Find(key.Feed) is null) _downloads.Remove(key);
                else _downloads[key] = new EpisodeDownload(EpisodeDownloadState.Failed, Problem: problem);
            }
            Changed?.Invoke();
        }
    }

    private async Task DownloadOneAsync(PodcastShow show, PodcastEpisode episode, (string Feed, string Guid) key, CancellationToken ct)
    {
        void Report(int percent)
        {
            var now = new EpisodeDownload(EpisodeDownloadState.Downloading, percent);
            lock (_lock) _downloads[key] = now;
            Progress?.Invoke(key.Feed, key.Guid, now);
        }
        Report(-1);
        var extension = ExtensionOf(episode) ?? throw new PodcastException("This episode is a video. Wheelhouse plays audio only.");
        var folder = Path.Combine(_folder(), FileName(show.Title, "Podcast"));
        Directory.CreateDirectory(folder);
        if (FreeSpace?.Invoke(folder) is { } free && free < Math.Max(0, episode.Bytes) + SpareRoom) throw new PodcastException("There isn't enough free space on the disk.");
        var date = episode.PublishedUtc is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " " : "";
        var path = RipNaming.MakeUnique(Path.Combine(folder, FileName(date + episode.Title, "Episode") + extension), File.Exists);
        var part = path + ".part";
        try
        {
            var last = -1;
            await _client.DownloadAsync(episode.AudioUrl, part, (done, total) =>
            {
                var percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : -1;
                if (percent == last) return;
                last = percent;
                Report(percent);
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(part, path);
            var track = TagReader.Read(path);
            if (track.ReadFailed || track.DurationMs <= 0)
            {
                File.Delete(path);
                throw new PodcastException("What the show's server sent isn't audio Wheelhouse can play.");
            }
            AddCover(track, show.Feed);
            track.KindChoice = MediaKind.Podcast;
            track.Episode = new EpisodeInfo { Feed = show.Feed, Guid = episode.Guid, PublishedUtc = episode.PublishedUtc, Description = episode.Description };
            track.Title = episode.Title;
            track.Album = show.Title;
            track.Artist = show.Author.Length > 0 ? show.Author : show.Title;
            track.AlbumArtist = "";
            track.Genre = "Podcast";
            track.Year = episode.PublishedUtc?.Year ?? 0;
            (track.DiscNumber, track.TrackNumber, track.DiscCount, track.TrackCount) = (episode.Season, episode.Number, 0, 0);
            (track.SortTitle, track.SortArtist, track.SortAlbum, track.SortAlbumArtist) = ("", "", "", "");
            track.InvalidateCaches();
            Add(track, episode.Played);
        }
        finally
        {
            try { File.Delete(part); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Add(Track track, bool played)
    {
        var path = track.Path;
        // An entry from an earlier download of this episode whose file is gone is replaced.
        var old = Downloaded().GetValueOrDefault((track.Episode!.Feed, track.Episode.Guid));
        if (old is not null && !old.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) _library.Remove([old.Id]);
        _library.AddOrUpdateFromScan([track]);
        // When the podcast folder is inside a music folder, the watcher may have added the file (as music) first.
        if (_library.GetByPath(path) is not { } added) return;
        _library.Update([added.Id], t =>
        {
            t.Episode = track.Episode;
            t.KindChoice = MediaKind.Podcast;
            t.CopyTagsFrom(track);
            if (played) t.PlayCount = Math.Max(1, t.PlayCount);
        });
    }

    /// <summary>Most episodes have no picture of their own: they get the show's, for Now Playing and the iPod.</summary>
    private void AddCover(Track track, string feed)
    {
        if (track.HasEmbeddedArtwork || CoverOf(feed) is not { } cover) return;
        try
        {
            var picture = File.ReadAllBytes(cover);
            TagWriter.ChangePictures(track, had => TagWriter.WithFrontCover(had, picture));
            track.HasEmbeddedArtwork = true;
        }
        catch (Exception e) { OnError?.Invoke("Adding a podcast's cover to an episode", e); }   // it plays without one
    }

    /// <summary>Deletes these downloads (the files Wheelhouse downloaded itself). The episodes stay listed and can be
    /// downloaded again. Returns the names of files that couldn't be deleted.</summary>
    public IReadOnlyList<string> DeleteDownloads(string feed, IReadOnlyCollection<string> guids)
    {
        var tracks = Downloaded().Where(d => d.Key.Feed == feed && guids.Contains(d.Key.Guid)).Select(d => d.Value).ToList();
        lock (_lock)
        {
            if (Find(feed) is { } show)
            {
                var heard = tracks.Where(t => t.PlayCount > 0).Select(t => t.Episode!.Guid).ToHashSet();
                foreach (var e in show.Episodes) if (heard.Contains(e.Guid)) e.Played = true;
                Save();
            }
        }
        var failed = DeleteFiles(tracks);
        Changed?.Invoke();
        return failed;
    }

    private IReadOnlyList<string> DeleteFiles(IReadOnlyList<Track> tracks)
    {
        var failed = new List<string>();
        var gone = new List<long>();
        foreach (var t in tracks)
        {
            try
            {
                File.Delete(t.Path);
                gone.Add(t.Id);
                // The show's folder goes with its last episode (only when nothing else is in it).
                var folder = Path.GetDirectoryName(t.Path)!;
                if (Directory.Exists(folder) && IsInPodcastFolder(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (DirectoryNotFoundException) { gone.Add(t.Id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!gone.Contains(t.Id)) failed.Add(t.DisplayTitle); }
        }
        _library.Remove(gone);
        return failed;
    }

    private bool IsInPodcastFolder(string folder) =>
        Path.GetFullPath(folder).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_folder())) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // ---------- Small things ----------

    /// <summary>The file ending for an episode's audio, from its address or else its type; null for a video.</summary>
    internal static string? ExtensionOf(PodcastEpisode episode)
    {
        if (episode.AudioType.StartsWith("video/", StringComparison.Ordinal)) return null;
        var ending = Uri.TryCreate(episode.AudioUrl, UriKind.Absolute, out var u) ? Path.GetExtension(u.AbsolutePath).ToLowerInvariant() : "";
        if (ending is ".m4v" or ".mov" or ".avi" or ".webm" or ".mkv") return null;
        if (ending == ".mp4" && !episode.AudioType.StartsWith("audio/", StringComparison.Ordinal)) return null;
        if (ending is not (".mp4" or ".m4b") && FormatInfo.IsAudioFile("x" + ending)) return ending;
        return episode.AudioType switch
        {
            "audio/mp4" or "audio/x-m4a" or "audio/m4a" or "audio/x-m4b" or "audio/aac" => ".m4a",
            "audio/ogg" or "application/ogg" => ".ogg",
            "audio/opus" => ".opus",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/flac" => ".flac",
            _ => ending is ".mp4" or ".m4b" ? ".m4a" : ".mp3",
        };
    }

    /// <summary>A name Windows takes for a file or folder.</summary>
    internal static string FileName(string name, string otherwise)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => c is ':' or '/' or '\\' or '|' ? '-' : bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > 100) clean = clean[..(char.IsHighSurrogate(clean[99]) ? 99 : 100)];
        clean = clean.Trim(' ', '.');
        if (clean.Length == 0) return otherwise;
        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3]));
        return reserved ? "_" + clean : clean;
    }

    private static long FreeSpaceOf(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return long.MaxValue; }   // a network folder
    }

    private PodcastShow? Find(string feed) => _data.Shows.FirstOrDefault(s => s.Feed == feed);

    private static PodcastShow Copy(PodcastShow s) => new()
    {
        Feed = s.Feed, Title = s.Title, Author = s.Author, Description = s.Description, ImageUrl = s.ImageUrl,
        CheckedUtc = s.CheckedUtc, DownloadNew = s.DownloadNew, Episodes = s.Episodes.ToList(),
    };

    private void Save()
    {
        try { _store.Save(_data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { OnError?.Invoke("Saving the podcasts", e); }
    }

    /// <summary>Stops the downloads; a half-downloaded file is deleted.</summary>
    public void Dispose()
    {
        Task worker;
        lock (_lock)
        {
            if (_closing.IsCancellationRequested) return;
            _closing.Cancel();
            worker = _worker;
        }
        try { worker.Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { }
        (_client as IDisposable)?.Dispose();
    }
}
