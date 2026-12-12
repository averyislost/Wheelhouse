using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Library;

/// <summary>
/// "Type to jump": the first row whose value in the sort column starts with the typed text. The values are the sort
/// keys (so "The Beatles" is found by typing "bea", as it is sorted under B). Pure; safe on a background thread.
/// </summary>
public static class TypeToJump
{
    /// <summary>The columns whose sort order is plain text order (so a sorted list can be searched by halving).</summary>
    public static bool IsTextColumn(TrackSortColumn column) =>
        column is TrackSortColumn.Title or TrackSortColumn.Artist or TrackSortColumn.Album or TrackSortColumn.Genre
            or TrackSortColumn.AlbumArtist or TrackSortColumn.Composer;

    /// <summary>The value typing matches against: the column's sort key for a text column, else the song's name
    /// (numbers, dates and ratings can't be typed, so typing finds a song by name there).</summary>
    public static string KeyFor(Track track, TrackSortColumn column) => column switch
    {
        TrackSortColumn.Artist => LibraryQuery.ArtistSortKey(track),
        TrackSortColumn.Album => LibraryQuery.AlbumSortKey(track),
        TrackSortColumn.Genre => track.Genre,
        TrackSortColumn.AlbumArtist => LibraryQuery.AlbumArtistSortKey(track),
        TrackSortColumn.Composer => track.Composer,
        _ => LibraryQuery.TitleSortKey(track),
    };

    /// <summary>
    /// Index of the first row (in list order) whose value starts with <paramref name="prefix"/>, or -1.
    /// <paramref name="sortedByColumn"/> = the list is in <see cref="LibraryQuery.Sort"/> order for this column and
    /// direction: then a text column is searched by halving (about 17 looks for 100,000 songs); otherwise every row is
    /// checked in turn.
    /// </summary>
    public static int Find<T>(IReadOnlyList<T> rows, Func<T, Track> track, TrackSortColumn column, bool ascending, bool sortedByColumn, string prefix)
    {
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(prefix)) return -1;
        if (!sortedByColumn || !IsTextColumn(column))
        {
            for (var i = 0; i < rows.Count; i++)
                if (LibraryQuery.StartsWithText(KeyFor(track(rows[i]), column), prefix)) return i;
            return -1;
        }

        string Key(int i) => KeyFor(track(rows[i]), column);
        // Rows whose key starts with the text sit together. In A→Z order they're the first rows at or after the text;
        // in Z→A order they're the last rows at or after it, so search back from there for where they begin.
        var atOrAfter = FirstWhere(0, rows.Count, i => ascending
            ? LibraryQuery.CompareText(Key(i), prefix) >= 0
            : LibraryQuery.CompareText(Key(i), prefix) < 0);
        if (ascending)
            return atOrAfter < rows.Count && LibraryQuery.StartsWithText(Key(atOrAfter), prefix) ? atOrAfter : -1;

        var last = atOrAfter - 1;   // the last row at or after the text
        if (last < 0 || !LibraryQuery.StartsWithText(Key(last), prefix)) return -1;
        return FirstWhere(0, last, i => LibraryQuery.StartsWithText(Key(i), prefix));
    }

    /// <summary>The column typing looks in first: the sort column if it is a text column, else Name.</summary>
    public static TrackSortColumn SearchColumn(TrackSortColumn sort) => IsTextColumn(sort) ? sort : TrackSortColumn.Title;

    /// <summary>
    /// Where typing looks, in turn: the sort column (or Name), then Artist, Album Artist, Album and Name (each once).
    /// </summary>
    public static IReadOnlyList<TrackSortColumn> SearchOrder(TrackSortColumn sort)
    {
        var first = SearchColumn(sort);
        var order = new List<TrackSortColumn> { first };
        foreach (var c in new[] { TrackSortColumn.Artist, TrackSortColumn.AlbumArtist, TrackSortColumn.Album, TrackSortColumn.Title })
            if (!order.Contains(c)) order.Add(c);
        return order;
    }

    /// <summary>The column's name as its header shows it, for the typed-text note ("Artist: lil").</summary>
    public static string ColumnName(TrackSortColumn column) => column switch
    {
        TrackSortColumn.Artist => "Artist",
        TrackSortColumn.AlbumArtist => "Album Artist",
        TrackSortColumn.Album => "Album",
        TrackSortColumn.Genre => "Genre",
        TrackSortColumn.Composer => "Composer",
        _ => "Name",
    };

    /// <summary>
    /// <see cref="Find{T}"/> in the sort column, and when nothing there starts with the text, in Artist, Album Artist,
    /// Album and then Name (<see cref="SearchOrder"/>). Returns the row (-1 = none anywhere) and the column that matched
    /// (the first column when none did). Only the sort column can be searched by halving; the others are checked row by
    /// row. Pure; meant for a background thread.
    /// </summary>
    public static (int Index, TrackSortColumn Column) FindWithFallback<T>(IReadOnlyList<T> rows, Func<T, Track> track,
        TrackSortColumn sort, bool ascending, bool sortedByColumn, string prefix)
    {
        var order = SearchOrder(sort);
        for (var i = 0; i < order.Count; i++)
        {
            var column = order[i];
            var index = Find(rows, track, column, ascending, sortedByColumn && i == 0 && column == sort, prefix);
            if (index >= 0) return (index, column);
        }
        return (-1, order[0]);
    }

    /// <summary>
    /// The first entry of a column browser list (Genres, Artists, Albums) whose value starts with the text, or -1.
    /// Null values (the "All …" entry) never match. Names are compared as they sort ("The" is skipped).
    /// </summary>
    public static int FindValue(IReadOnlyList<string?> values, string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return -1;
        for (var i = 0; i < values.Count; i++)
            if (values[i] is { } v && LibraryQuery.StartsWithText(LibraryQuery.SortKey("", v), prefix)) return i;
        return -1;
    }

    /// <summary>The first index in [from, to) where <paramref name="test"/> is true, for a test that is false and then
    /// true along the range; <paramref name="to"/> when it is never true.</summary>
    private static int FirstWhere(int from, int to, Func<int, bool> test)
    {
        while (from < to)
        {
            var mid = from + (to - from) / 2;
            if (test(mid)) to = mid;
            else from = mid + 1;
        }
        return from;
    }
}
