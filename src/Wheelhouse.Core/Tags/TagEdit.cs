using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Tags;

/// <summary>
/// A batch edit. Null means "leave each song's own value alone" (the "Mixed" state in Get Info);
/// a value (including an empty string) is applied to every selected song.
/// </summary>
public sealed class TagEdit
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? AlbumArtist { get; set; }
    public string? Album { get; set; }
    public string? Genre { get; set; }
    public string? Composer { get; set; }
    public int? Year { get; set; }
    public int? TrackNumber { get; set; }
    public int? TrackCount { get; set; }
    public int? DiscNumber { get; set; }
    public int? DiscCount { get; set; }
    public bool? Compilation { get; set; }
    public string? SortTitle { get; set; }
    public string? SortArtist { get; set; }
    public string? SortAlbumArtist { get; set; }
    public string? SortAlbum { get; set; }
    public int? Stars { get; set; }

    public bool ChangesTags =>
        Title is not null || Artist is not null || AlbumArtist is not null || Album is not null || Genre is not null ||
        Composer is not null || Year is not null || TrackNumber is not null || TrackCount is not null || DiscNumber is not null ||
        DiscCount is not null || Compilation is not null || SortTitle is not null || SortArtist is not null ||
        SortAlbumArtist is not null || SortAlbum is not null;

    /// <summary>The equalizer preset to set: a name, "" = none, null = leave as it is. Library only.</summary>
    public string? EqPreset { get; set; }

    /// <summary>The media kind to set; null = leave as it is. Library only.</summary>
    public MediaKind? Kind { get; set; }

    /// <summary>Whether music files need writing (tags or rating); a preset or media kind alone writes none.</summary>
    public bool WritesFiles => ChangesTags || Stars is not null;

    public bool IsEmpty => !ChangesTags && Stars is null && EqPreset is null && Kind is null;

    public void ApplyTo(Track t)
    {
        if (Title is not null) t.Title = Title.Trim();
        if (Artist is not null) t.Artist = Artist.Trim();
        if (AlbumArtist is not null) t.AlbumArtist = AlbumArtist.Trim();
        if (Album is not null) t.Album = Album.Trim();
        if (Genre is not null) t.Genre = Genre.Trim();
        if (Composer is not null) t.Composer = Composer.Trim();
        if (Year is not null) t.Year = Year.Value;
        if (TrackNumber is not null) t.TrackNumber = TrackNumber.Value;
        if (TrackCount is not null) t.TrackCount = TrackCount.Value;
        if (DiscNumber is not null) t.DiscNumber = DiscNumber.Value;
        if (DiscCount is not null) t.DiscCount = DiscCount.Value;
        if (Compilation is not null) t.Compilation = Compilation.Value;
        if (SortTitle is not null) t.SortTitle = SortTitle.Trim();
        if (SortArtist is not null) t.SortArtist = SortArtist.Trim();
        if (SortAlbumArtist is not null) t.SortAlbumArtist = SortAlbumArtist.Trim();
        if (SortAlbum is not null) t.SortAlbum = SortAlbum.Trim();
        if (Stars is not null) t.Rating = Math.Clamp(Stars.Value, 0, 5) * 20;
        if (EqPreset is not null) t.EqPreset = EqPreset.Trim().Length == 0 ? null : EqPreset.Trim();
        if (Kind is { } kind) t.KindChoice = kind == t.FileKind && t.Episode is null ? null : kind;
        t.InvalidateCaches();
    }
}

public sealed class TagEditResult
{
    public int Succeeded { get; init; }
    /// <summary>Of those, files in use that get a new cover later.</summary>
    public int Waiting { get; init; }
    public IReadOnlyList<(string path, string error)> Failures { get; init; } = Array.Empty<(string, string)>();
}

/// <summary>Applies batch edits to the library and the files, with an undo history.</summary>
public sealed class TagEditor
{
    private const int MaxUndo = 50;
    private readonly MusicLibrary _library;
    private readonly Action<Track> _writeFile;
    private readonly Stack<UndoStep> _undo = new();
    private readonly object _lock = new();

    // Edits and undos run one at a time, so pressing Ctrl+Z while a big save is still writing files
    // waits for it instead of fighting over the same files.
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly Action<Track> _writeRating;
    private readonly PictureWriter _writePictures;

    /// <summary>Changes the pictures in a song's file and returns those it had.</summary>
    public delegate IReadOnlyList<SongPicture> PictureWriter(Track track, Func<IReadOnlyList<SongPicture>, IReadOnlyList<SongPicture>> change);

    public TagEditor(MusicLibrary library, Action<Track>? writeFile = null, Action<Track>? writeRating = null, PictureWriter? writePictures = null)
    {
        _library = library;
        _writePictures = writePictures ?? TagWriter.ChangePictures;
        _writeFile = writeFile ?? TagWriter.Write;
        // A rating-only edit still goes into the file, but without rewriting the other tags.
        _writeRating = writeRating ?? (writeFile is null ? TagWriter.WriteRating : writeFile);
    }

    /// <summary>
    /// An editor that changes only the library, never the music files (tags and ratings stay as they are on disk).
    /// For the Debug practice modes, which work on a temp copy of the library and must not touch real songs.
    /// </summary>
    public static TagEditor LibraryOnly(MusicLibrary library) => new(library, static _ => { }, static _ => { }, static (_, _) => []);

    public bool CanUndo
    {
        get { lock (_lock) return _undo.Count > 0; }
    }

    public string? UndoDescription
    {
        get { lock (_lock) return _undo.Count > 0 ? _undo.Peek().Description : null; }
    }

    public event EventHandler? UndoStateChanged;

    /// <summary>A song's file has another cover now (its path). Raised on a background thread.</summary>
    public event Action<string>? CoverChanged;

    public Task<TagEditResult> ApplyAsync(IReadOnlyList<long> trackIds, TagEdit edit, CancellationToken ct = default) =>
        Task.Run(() => Apply(trackIds, edit, ct), ct);

    public TagEditResult Apply(IReadOnlyList<long> trackIds, TagEdit edit, CancellationToken ct = default) =>
        Apply(trackIds, edit, recordUndo: true, ct);

    /// <summary>Like <see cref="Apply(IReadOnlyList{long}, TagEdit, CancellationToken)"/>, but with <paramref name="recordUndo"/> false the
    /// edit is not added to the undo history (for changes the app makes itself, such as ratings coming from an iPod sync).</summary>
    public TagEditResult Apply(IReadOnlyList<long> trackIds, TagEdit edit, bool recordUndo, CancellationToken ct = default)
    {
        if (edit.IsEmpty || trackIds.Count == 0) return new TagEditResult();
        _gate.Wait(ct);
        try
        {
            return ApplyCore(trackIds, edit.ApplyTo, edit.ChangesTags,
                !edit.WritesFiles ? (edit.Kind is null ? "Equalizer Preset" : "Media Kind") : !edit.ChangesTags ? "Rating" : trackIds.Count == 1 ? "Edit Song Info" : $"Edit Info for {trackIds.Count} Songs",
                ct, recordUndo, writesFiles: edit.WritesFiles, changesPreset: edit.EqPreset is not null, changesKind: edit.Kind is not null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>An edit of its own for each song (a rename), as one undo step called <paramref name="description"/>.</summary>
    public Task<TagEditResult> ApplyEachAsync(IReadOnlyDictionary<long, TagEdit> edits, string description) => Task.Run(() =>
    {
        var changes = edits.Where(e => !e.Value.IsEmpty).ToDictionary(e => e.Key, e => e.Value);
        if (changes.Count == 0) return new TagEditResult();
        _gate.Wait();
        try { return ApplyCore([.. changes.Keys], t => changes[t.Id].ApplyTo(t), changesTags: true, description, CancellationToken.None); }
        finally { _gate.Release(); }
    });

    private TagEditResult ApplyCore(IReadOnlyList<long> trackIds, Action<Track> apply, bool changesTags, string description, CancellationToken ct,
        bool recordUndo = true, bool writesFiles = true, bool changesPreset = false, bool changesKind = false)
    {
        RetryPendingCore();
        var before = trackIds.Select(_library.Get).OfType<Track>().Select(t => t.Clone()).ToList();
        _library.Update(trackIds, apply);

        // A preset alone is library only: no file is touched.
        var result = writesFiles
            ? WriteFiles(trackIds, changesTags ? _writeFile : _writeRating, ct, ratingOnly: !changesTags)
            : new TagEditResult { Succeeded = trackIds.Count(id => _library.Get(id) is not null) };

        if (recordUndo) PushUndo(new UndoStep(before, changesTags, description, WritesFiles: writesFiles, ChangedPreset: changesPreset, ChangedKind: changesKind));
        return result;
    }

    private void PushUndo(UndoStep step)
    {
        lock (_lock)
        {
            _undo.Push(step);
            while (_undo.Count > MaxUndo)
            {
                var keep = _undo.Take(MaxUndo).Reverse().ToList();
                _undo.Clear();
                foreach (var k in keep) _undo.Push(k);
            }
        }
        UndoStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- Covers ----------

    /// <summary>Makes this the front cover inside each song's file (JPEG or PNG).</summary>
    public Task<TagEditResult> SetCoverAsync(IReadOnlyList<long> trackIds, byte[] cover) => Task.Run(() =>
    {
        _gate.Wait();
        try
        {
            RetryPendingCore();
            var songs = trackIds.Distinct().Select(_library.Get).OfType<Track>().Select(t => t.Clone()).ToList();
            if (songs.Count == 0) return new TagEditResult();
            var step = new UndoStep(songs, ChangedTags: false, "Album Art", new Dictionary<long, IReadOnlyList<SongPicture>>());
            var result = WritePictures(songs, t => new PendingPictures(old => TagWriter.WithFrontCover(old, cover), _ => true, step));
            PushUndo(step);
            return result;
        }
        finally { _gate.Release(); }
    });

    /// <summary>A change of one file's pictures that is to be made: how, whether there is a picture inside afterwards (given the
    /// pictures before), and the undo step that keeps the old ones (null = this is the undo).</summary>
    private sealed record PendingPictures(Func<IReadOnlyList<SongPicture>, IReadOnlyList<SongPicture>> Change, Func<IReadOnlyList<SongPicture>, bool> HasPicture, UndoStep? Step);

    private TagEditResult WritePictures(IReadOnlyCollection<Track> songs, Func<Track, PendingPictures> changeFor)
    {
        var failures = new List<(string, string)>();
        var (ok, waiting) = (0, 0);
        foreach (var song in songs)
        {
            var change = changeFor(song);
            try
            {
                WritePictures(song.Id, change);
                ok++;
            }
            catch (Exception ex) when (IsFileInUse(ex))
            {
                lock (_lock) _pendingPictures[song.Path] = change;
                ok++;   // the file gets it later
                waiting++;
            }
            catch (Exception ex)
            {
                failures.Add((song.Path, ex.Message));
            }
        }
        _library.Update(songs.Select(s => s.Id).ToList(), static _ => { });   // one "these songs changed" for the whole album, when all is ready
        return new TagEditResult { Succeeded = ok, Waiting = waiting, Failures = failures };
    }

    private void WritePictures(long id, PendingPictures change)
    {
        if (_library.Get(id) is not { } t) return;
        var copy = t.Clone();
        var before = _writePictures(copy, change.Change);
        if (change.Step is { } step) step.Pictures![id] = Shared(before, step.Pictures);
        _library.Update([id], x => { (x.FileSize, x.FileModifiedUtc, x.HasEmbeddedArtwork) = (copy.FileSize, copy.FileModifiedUtc, change.HasPicture(before)); }, LibraryChangeKind.StatsUpdated);
        lock (_lock) _pendingPictures.Remove(t.Path);
        CoverChanged?.Invoke(t.Path);
    }

    /// <summary>An album's songs usually hold the same cover: kept once, not once per song.</summary>
    private static IReadOnlyList<SongPicture> Shared(IReadOnlyList<SongPicture> pictures, Dictionary<long, IReadOnlyList<SongPicture>> kept) =>
        pictures.Select(p => kept.Values.SelectMany(k => k).FirstOrDefault(k => k.Type == p.Type && k.Mime == p.Mime && k.Description == p.Description
            && k.Data.AsSpan().SequenceEqual(p.Data)) ?? p).ToList();

    private TagEditResult UndoPictures(UndoStep step)
    {
        // Songs whose cover was still waiting for their file never got it.
        lock (_lock)
            foreach (var path in _pendingPictures.Where(p => ReferenceEquals(p.Value.Step, step)).Select(p => p.Key).ToList()) _pendingPictures.Remove(path);
        return WritePictures(step.Before.Where(t => step.Pictures!.ContainsKey(t.Id)).ToList(), t =>
        {
            var old = step.Pictures![t.Id];
            return new PendingPictures(_ => old, _ => old.Count > 0, null);
        });
    }

    public Task<TagEditResult?> UndoAsync() => Task.Run(Undo);

    public TagEditResult? Undo()
    {
        _gate.Wait();
        try
        {
            return UndoCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    private TagEditResult? UndoCore()
    {
        UndoStep step;
        lock (_lock)
        {
            if (_undo.Count == 0) return null;
            step = _undo.Pop();
        }

        if (step.Pictures is not null)
        {
            var restored = UndoPictures(step);
            UndoStateChanged?.Invoke(this, EventArgs.Empty);
            return restored;
        }

        var byId = step.Before.ToDictionary(t => t.Id);
        _library.Update(byId.Keys, t =>
        {
            var old = byId[t.Id];
            // A preset-only step writes no files, so it must not put back tags or ratings changed since
            // (an iPod sync's ratings, a rescan): library and files would no longer match.
            if (step.WritesFiles) { t.CopyTagsFrom(old); t.Rating = old.Rating; }
            // Only a step that set a preset puts the old one back (a preset changed or cleared since must not come back with a tag undo).
            if (step.ChangedPreset) t.EqPreset = old.EqPreset;
            if (step.ChangedKind) t.KindChoice = old.KindChoice;
        });
        var result = step.WritesFiles
            ? WriteFiles(byId.Keys.ToList(), step.ChangedTags ? _writeFile : _writeRating, CancellationToken.None, ratingOnly: !step.ChangedTags)
            : new TagEditResult { Succeeded = byId.Count };
        UndoStateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    // Ratings that couldn't be written because the file was in use (the playing song, usually): path → rating
    // (0-100). The latest rating for a file wins. They are retried on the next edit or when the song changes.
    private readonly Dictionary<string, int> _pendingRatings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Likewise files whose tags wait (they get what the library says by then) and files whose cover waits.</summary>
    private readonly HashSet<string> _pendingTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingPictures> _pendingPictures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files waiting to be free for any kind of change.</summary>
    public int PendingFileCount
    {
        get { lock (_lock) return _pendingRatings.Keys.Concat(_pendingTags).Concat(_pendingPictures.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count(); }
    }

    /// <summary>Songs whose rating is waiting for the file to be free.</summary>
    public int PendingRatingCount
    {
        get { lock (_lock) return _pendingRatings.Count; }
    }

    /// <summary>Writes what was waiting for files that are free by now.</summary>
    public Task RetryPendingWritesAsync() => Task.Run(RetryPendingWrites);

    public void RetryPendingWrites()
    {
        if (PendingFileCount == 0) return;
        _gate.Wait();
        try
        {
            RetryPendingCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void RetryPendingCore()
    {
        string[] tags;
        KeyValuePair<string, PendingPictures>[] pictures;
        lock (_lock) (tags, pictures) = ([.. _pendingTags], [.. _pendingPictures]);
        foreach (var path in tags)
        {
            try
            {
                if (_library.GetByPath(path) is { } t) WriteFile(t, _writeFile);
                lock (_lock) _pendingTags.Remove(path);
            }
            catch (Exception ex) when (IsFileInUse(ex)) { /* try again later */ }
            catch (Exception) { lock (_lock) _pendingTags.Remove(path); }   // some other problem: don't retry forever
        }
        foreach (var (path, change) in pictures)
        {
            try
            {
                if (_library.GetByPath(path) is { } t)
                {
                    WritePictures(t.Id, change);
                    _library.Update([t.Id], static _ => { });
                }
                lock (_lock) _pendingPictures.Remove(path);
            }
            catch (Exception ex) when (IsFileInUse(ex)) { }
            catch (Exception) { lock (_lock) _pendingPictures.Remove(path); }
        }

        KeyValuePair<string, int>[] pending;
        lock (_lock) pending = _pendingRatings.ToArray();
        foreach (var (path, rating) in pending)
        {
            var t = _library.GetByPath(path);
            if (t is null) { ForgetPending(path, rating); continue; }
            try
            {
                var copy = t.Clone();
                copy.Rating = rating;
                _writeRating(copy);
                _library.Update(new[] { t.Id }, x => { x.FileSize = copy.FileSize; x.FileModifiedUtc = copy.FileModifiedUtc; }, LibraryChangeKind.StatsUpdated);
                ForgetPending(path, rating);
            }
            catch (Exception ex) when (IsFileInUse(ex))
            {
                // Still in use: try again later.
            }
            catch (Exception)
            {
                ForgetPending(path, rating);   // some other problem: don't retry forever
            }
        }
    }

    private void ForgetPending(string path, int rating)
    {
        lock (_lock)
            if (_pendingRatings.TryGetValue(path, out var r) && r == rating) _pendingRatings.Remove(path);
    }

    /// <summary>A sharing or lock violation (another program, or the player, has the file open).</summary>
    private static bool IsFileInUse(Exception ex) => ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33;

    private TagEditResult WriteFiles(IReadOnlyCollection<long> ids, Action<Track> write, CancellationToken ct, bool ratingOnly = false)
    {
        var failures = new List<(string, string)>();
        var ok = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var t = _library.Get(id);
            if (t is null) continue;
            try
            {
                WriteFile(t, write);
                ok++;
            }
            catch (Exception ex) when (IsFileInUse(ex))
            {
                lock (_lock)
                    if (ratingOnly) _pendingRatings[t.Path] = t.Rating;
                    else _pendingTags.Add(t.Path);
                ok++;   // the library has the change; the file gets it later
            }
            catch (Exception ex)
            {
                failures.Add((t.Path, ex.Message));
            }
        }
        return new TagEditResult { Succeeded = ok, Failures = failures };
    }

    private void WriteFile(Track t, Action<Track> write)
    {
        // Write a copy so the file write happens outside the library lock.
        var copy = t.Clone();
        write(copy);
        _library.Update([t.Id], x => { x.FileSize = copy.FileSize; x.FileModifiedUtc = copy.FileModifiedUtc; }, LibraryChangeKind.StatsUpdated);
        lock (_lock) _pendingRatings.Remove(t.Path);
    }

    /// <param name="Pictures">A change of covers: the pictures each changed file had.</param>
    /// <param name="WritesFiles">False for a library-only step (an equalizer preset alone): its undo writes no files.</param>
    /// <param name="ChangedPreset">The step set songs' equalizer preset, so its undo puts the old ones back.</param>
    private sealed record UndoStep(List<Track> Before, bool ChangedTags, string Description, Dictionary<long, IReadOnlyList<SongPicture>>? Pictures = null,
        bool WritesFiles = true, bool ChangedPreset = false, bool ChangedKind = false);
}
