using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// UI polish group B: the clickable Now Playing time and second line, click-to-rate stars in the song list, and
/// "type to jump" in the song list and the column browser.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>True when <see cref="Tracks"/> is in <see cref="LibraryQuery.Sort"/> order for the sort column and
    /// direction it was made with (not an album's songs in Cover Flow, not a playlist in its own order).</summary>
    private bool _tracksSortedByColumn;

    /// <summary>The sort column and direction <see cref="Tracks"/> was made with (not the live settings, which may
    /// already name a newer sort whose list hasn't arrived yet).</summary>
    private TrackSortColumn _tracksSortColumn = TrackSortColumn.None;
    private bool _tracksSortAscending = true;

    // ---------- Now Playing: click the time / the second line ----------

    public NowPlayingTimeMode NowPlayingTime => _settings.NowPlayingTime;
    public NowPlayingLineMode NowPlayingLine => _settings.NowPlayingLine;

    /// <summary>Left of the seek bar: the time played (empty when the right-hand time shows it).</summary>
    public string LeftTimeText => NowPlayingDisplay.LeftTime(_settings.NowPlayingTime, _positionSeconds);

    /// <summary>Right of the seek bar: elapsed, remaining or total, as chosen by clicking it.</summary>
    public string RightTimeText => NowPlayingDisplay.RightTime(_settings.NowPlayingTime, _positionSeconds, _durationSeconds);

    private RelayCommand? _cycleTimeCommand, _cycleLineCommand;

    /// <summary>Click the time: elapsed → remaining → total (remembered).</summary>
    public RelayCommand CycleTimeCommand => _cycleTimeCommand ??= new RelayCommand(CycleTimeDisplay);

    /// <summary>Click the second line: "Artist — Album" → "Album" → "Year · Genre" (remembered).</summary>
    public RelayCommand CycleLineCommand => _cycleLineCommand ??= new RelayCommand(CycleLineDisplay);

    public void CycleTimeDisplay()
    {
        _settings.NowPlayingTime = NowPlayingDisplay.Next(_settings.NowPlayingTime);
        OnPropertyChanged(nameof(NowPlayingTime));
        OnPropertyChanged(nameof(LeftTimeText));
        OnPropertyChanged(nameof(RightTimeText));
        SaveSettings();
    }

    public void CycleLineDisplay()
    {
        if (_nowPlaying is null) return;   // the line is a hint then ("Double-click a song…"): nothing to change
        _settings.NowPlayingLine = NowPlayingDisplay.Next(_settings.NowPlayingLine);
        OnPropertyChanged(nameof(NowPlayingLine));
        OnPropertyChanged(nameof(NowSubtitle));
        SaveSettings();
    }

    // ---------- Click-to-rate ----------

    /// <summary>
    /// A click on the stars of one row: rates that song only (whatever is selected), through the same edit as the
    /// Rating menu (undo, file write). Clicking the rating it already has clears it.
    /// </summary>
    public Task RateRowAsync(TrackRowViewModel? row, int clickedStars)
    {
        if (row is null || clickedStars is < 1 or > 5) return Task.CompletedTask;
        var stars = StarRatingClick.NewStars(row.Stars, clickedStars);
        return RateAsync([row.Id], stars);
    }

    private async Task RateAsync(IReadOnlyList<long> ids, int stars)
    {
        if (ids.Count == 0) return;
        await SaveEditAsync(ids, new TagEdit { Stars = Math.Clamp(stars, 0, 5) });
        OnPropertyChanged(nameof(SelectionStars));
    }

    // ---------- Type to jump ----------

    private int _jumpVersion;

    /// <summary>
    /// The first song in the list whose value in the sort column starts with <paramref name="prefix"/> (sort keys:
    /// "The" is skipped), or null. Runs off the UI thread; a newer search, or a list that changed meanwhile, makes an
    /// older one answer null.
    /// </summary>
    public async Task<TrackRowViewModel?> FindRowAsync(string prefix) => (await JumpAsync(prefix))?.Row;

    /// <summary>The column typing looks in first for the list as it is sorted now, by name ("Name", "Artist"…).</summary>
    public string TypeJumpColumnName => TypeToJump.ColumnName(TypeToJump.SearchColumn(_tracksSortColumn));

    /// <summary>
    /// Type to jump with the fallback: the first song whose sort-column value starts with the text, else the first by
    /// Artist, Album Artist, Album, then Name. The answer names the column that matched (for the "Artist: lil" note);
    /// Row is null when nothing matched. Null altogether when a newer search or a changed list made this one stale.
    /// Runs off the UI thread.
    /// </summary>
    public async Task<TypeJumpResult?> JumpAsync(string prefix)
    {
        var version = ++_jumpVersion;
        var rows = _tracks;
        var column = _tracksSortColumn;
        var ascending = _tracksSortAscending;
        var sorted = _tracksSortedByColumn;
        var (index, matched) = await Task.Run(() => TypeToJump.FindWithFallback(rows, r => r.Track, column, ascending, sorted, prefix));
        if (version != _jumpVersion || !ReferenceEquals(rows, _tracks)) return null;
        return new TypeJumpResult(index >= 0 ? rows[index] : null, TypeToJump.ColumnName(matched), prefix);
    }

    /// <summary>The first entry of a browser column (Genres, Artists, Albums) starting with the text, or null.</summary>
    public async Task<BrowserItem?> FindBrowserItemAsync(IReadOnlyList<BrowserItem> column, string prefix)
    {
        var version = ++_jumpVersion;
        var index = await Task.Run(() => TypeToJump.FindValue(column.Select(i => i.Value).ToList(), prefix));
        if (version != _jumpVersion || index < 0) return null;
        return column[index];
    }
}

/// <summary>What typing in the song list found: the row (null = nothing starts with the text), the column that matched
/// (or the one looked in first) and the text, for the "Artist: lil" note.</summary>
public sealed record TypeJumpResult(TrackRowViewModel? Row, string ColumnName, string Text)
{
    public string Note => Row is null ? $"{ColumnName}: {Text} (no match)" : $"{ColumnName}: {Text}";
}
