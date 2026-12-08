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

    public bool IsEmpty => !ChangesTags && Stars is null;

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
        t.InvalidateCaches();
    }
}

public sealed class TagEditResult
{
    public int Succeeded { get; init; }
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

    public TagEditor(MusicLibrary library, Action<Track>? writeFile = null)
    {
        _library = library;
        _writeFile = writeFile ?? TagWriter.Write;
    }

    public bool CanUndo
    {
        get { lock (_lock) return _undo.Count > 0; }
    }

    public string? UndoDescription
    {
        get { lock (_lock) return _undo.Count > 0 ? _undo.Peek().Description : null; }
    }

    public event EventHandler? UndoStateChanged;

    public Task<TagEditResult> ApplyAsync(IReadOnlyList<long> trackIds, TagEdit edit, CancellationToken ct = default) =>
        Task.Run(() => Apply(trackIds, edit, ct), ct);

    public TagEditResult Apply(IReadOnlyList<long> trackIds, TagEdit edit, CancellationToken ct = default)
    {
        if (edit.IsEmpty || trackIds.Count == 0) return new TagEditResult();
        _gate.Wait(ct);
        try
        {
            return ApplyCore(trackIds, edit, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private TagEditResult ApplyCore(IReadOnlyList<long> trackIds, TagEdit edit, CancellationToken ct)
    {
        var before = trackIds.Select(_library.Get).OfType<Track>().Select(t => t.Clone()).ToList();
        _library.Update(trackIds, edit.ApplyTo);

        var result = edit.ChangesTags ? WriteFiles(trackIds, ct) : new TagEditResult { Succeeded = trackIds.Count };

        lock (_lock)
        {
            _undo.Push(new UndoStep(before, edit.ChangesTags, edit.ChangesTags ? (trackIds.Count == 1 ? "Edit Song Info" : $"Edit Info for {trackIds.Count} Songs") : "Rating"));
            while (_undo.Count > MaxUndo)
            {
                var keep = _undo.Take(MaxUndo).Reverse().ToList();
                _undo.Clear();
                foreach (var k in keep) _undo.Push(k);
            }
        }
        UndoStateChanged?.Invoke(this, EventArgs.Empty);
        return result;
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

        var byId = step.Before.ToDictionary(t => t.Id);
        _library.Update(byId.Keys, t =>
        {
            var old = byId[t.Id];
            t.CopyTagsFrom(old);
            t.Rating = old.Rating;
        });
        var result = step.ChangedTags ? WriteFiles(byId.Keys.ToList(), CancellationToken.None) : new TagEditResult { Succeeded = byId.Count };
        UndoStateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private TagEditResult WriteFiles(IReadOnlyCollection<long> ids, CancellationToken ct)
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
                // Write a copy so the file write happens outside the library lock.
                var copy = t.Clone();
                _writeFile(copy);
                _library.Update(new[] { id }, x => { x.FileSize = copy.FileSize; x.FileModifiedUtc = copy.FileModifiedUtc; }, LibraryChangeKind.StatsUpdated);
                ok++;
            }
            catch (Exception ex)
            {
                failures.Add((t.Path, ex.Message));
            }
        }
        return new TagEditResult { Succeeded = ok, Failures = failures };
    }

    private sealed record UndoStep(List<Track> Before, bool ChangedTags, string Description);
}
