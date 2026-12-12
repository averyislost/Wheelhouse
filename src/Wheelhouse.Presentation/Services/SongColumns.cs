namespace Wheelhouse.Presentation.Services;

/// <summary>One song-list column as remembered in settings.json: which, shown or not, and its width.</summary>
public sealed class SongColumnSetting
{
    public string Id { get; set; } = "";
    public bool Visible { get; set; }
    /// <summary>The width in pixels. Null = the usual width.</summary>
    public double? Width { get; set; }
    /// <summary>Older builds saved some widths as a share of the free room; such a width is forgotten on load (every
    /// column is pixels now, so resizing one pushes the others over instead of growing its neighbour).</summary>
    public bool Star { get; set; }
}

/// <summary>A column the song list can show. Widths are pixels.</summary>
public sealed record SongColumnInfo(string Id, string Name, bool ShownByDefault, double MinWidth, double DefaultWidth, bool CanHide = true);

/// <summary>
/// The song list's columns: a fixed list of ids, so an old or odd settings file can't break the grid. One layout for
/// every list (Music and playlists). The order of the saved list is the order on screen.
/// </summary>
public static class SongColumns
{
    public const string Number = "number";
    public const string Name = "name";
    public const string Time = "time";
    public const string Artist = "artist";
    public const string Album = "album";
    public const string Genre = "genre";
    public const string Year = "year";
    public const string Rating = "rating";
    public const string Plays = "plays";
    public const string SourceFile = "source";
    public const string OnIpod = "ipod";
    public const string DateAdded = "added";
    public const string LastPlayed = "lastplayed";
    public const string Skips = "skips";
    public const string AlbumArtist = "albumartist";
    public const string Composer = "composer";
    public const string Disc = "disc";
    public const string BitRate = "bitrate";
    public const string SampleRate = "samplerate";
    public const string Size = "size";

    /// <summary>Every column, in the usual order (the first eleven are the ones shown before the chooser existed).
    /// The now-playing mark has no id: it is always first and can't be hidden or moved.</summary>
    public static IReadOnlyList<SongColumnInfo> All { get; } =
    [
        // Minimums: short number columns just fit a short header and the sort arrow; text columns a few letters.
        new(Number, "Track Number", true, 28, 40),
        new(Name, "Name", true, 60, 260, CanHide: false),
        new(Time, "Time", true, 36, 58),
        new(Artist, "Artist", true, 48, 190),
        new(Album, "Album", true, 48, 210),
        new(Genre, "Genre", true, 40, 110),
        new(Year, "Year", true, 32, 52),
        new(Rating, "Rating", true, 78, 88), // 5 stars × 14 px + padding: never cut off
        new(Plays, "Plays", true, 32, 56),
        new(SourceFile, "Source file", true, 40, 104),
        new(OnIpod, "On iPod as", true, 40, 118),
        new(AlbumArtist, "Album Artist", false, 48, 170),
        new(Composer, "Composer", false, 48, 150),
        new(Disc, "Disc Number", false, 28, 52),
        new(DateAdded, "Date Added", false, 48, 130),
        new(LastPlayed, "Last Played", false, 48, 130),
        new(Skips, "Skips", false, 32, 52),
        new(BitRate, "Bit Rate", false, 36, 80),
        new(SampleRate, "Sample Rate", false, 36, 90),
        new(Size, "Size", false, 36, 76),
    ];

    public const double MaxWidth = 2000;

    public static SongColumnInfo? Info(string? id) => All.FirstOrDefault(c => c.Id == id);

    /// <summary>The usual layout: the usual columns shown, usual widths.</summary>
    public static List<SongColumnSetting> Defaults() =>
        All.Select(c => new SongColumnSetting { Id = c.Id, Visible = c.ShownByDefault }).ToList();

    /// <summary>
    /// A saved layout made safe: unknown and repeated ids dropped, missing columns added at the end (shown if they
    /// are shown by default), Name always shown, widths that aren't sensible numbers forgotten and the rest kept within
    /// limits. Null or empty = the usual layout.
    /// </summary>
    public static List<SongColumnSetting> Normalize(IEnumerable<SongColumnSetting?>? saved)
    {
        var result = new List<SongColumnSetting>();
        var seen = new HashSet<string>();
        foreach (var s in saved ?? [])
        {
            if (s is null || Info(s.Id) is not { } info || !seen.Add(info.Id)) continue;
            result.Add(new SongColumnSetting
            {
                Id = info.Id,
                Visible = s.Visible || !info.CanHide,
                Width = s.Star ? null : CleanWidth(s.Width, info.MinWidth),   // an old share of the room: the usual width
            });
        }
        if (result.Count == 0) return Defaults();
        foreach (var info in All)
            if (seen.Add(info.Id)) result.Add(new SongColumnSetting { Id = info.Id, Visible = info.ShownByDefault });
        return result;
    }

    private static double? CleanWidth(double? width, double minWidth)
    {
        if (width is not { } w || double.IsNaN(w) || double.IsInfinity(w) || w <= 0) return null;
        return Math.Clamp(Math.Round(w), minWidth, MaxWidth);
    }

    /// <summary>The width a column shows at: its saved width, else its usual one.</summary>
    public static double WidthOf(SongColumnSetting setting) =>
        setting.Width ?? Info(setting.Id)?.DefaultWidth ?? 100;

    /// <summary>Shows or hides a column. Name can't be hidden. Returns whether anything changed.</summary>
    public static bool SetVisible(List<SongColumnSetting> layout, string id, bool visible)
    {
        if (Info(id) is not { } info || (!visible && !info.CanHide)) return false;
        var s = layout.FirstOrDefault(c => c.Id == id);
        if (s is null)
        {
            layout.Add(new SongColumnSetting { Id = id, Visible = visible });
            return true;
        }
        if (s.Visible == visible) return false;
        s.Visible = visible;
        return true;
    }

    /// <summary>
    /// The layout as the grid shows it now: <paramref name="onScreen"/> lists each column's id, its place on screen,
    /// shown or not and its width in pixels. Unknown ids are ignored; the result is normalised.
    /// </summary>
    public static List<SongColumnSetting> Capture(IEnumerable<(string Id, int Place, bool Visible, double Width)> onScreen) =>
        Normalize(onScreen.OrderBy(c => c.Place)
            .Select(c => new SongColumnSetting { Id = c.Id, Visible = c.Visible, Width = c.Width }));

    /// <summary>What a column's header sorts by (None for "#" and "On iPod as", which don't sort).</summary>
    public static Wheelhouse.Core.Library.TrackSortColumn SortOf(string id) => id switch
    {
        Name => Core.Library.TrackSortColumn.Title,
        Time => Core.Library.TrackSortColumn.Time,
        Artist => Core.Library.TrackSortColumn.Artist,
        Album => Core.Library.TrackSortColumn.Album,
        Genre => Core.Library.TrackSortColumn.Genre,
        Year => Core.Library.TrackSortColumn.Year,
        Rating => Core.Library.TrackSortColumn.Rating,
        Plays => Core.Library.TrackSortColumn.Plays,
        SourceFile => Core.Library.TrackSortColumn.Format,
        DateAdded => Core.Library.TrackSortColumn.DateAdded,
        LastPlayed => Core.Library.TrackSortColumn.LastPlayed,
        Skips => Core.Library.TrackSortColumn.Skips,
        AlbumArtist => Core.Library.TrackSortColumn.AlbumArtist,
        Composer => Core.Library.TrackSortColumn.Composer,
        Disc => Core.Library.TrackSortColumn.Disc,
        BitRate => Core.Library.TrackSortColumn.BitRate,
        SampleRate => Core.Library.TrackSortColumn.SampleRate,
        Size => Core.Library.TrackSortColumn.Size,
        _ => Core.Library.TrackSortColumn.None,
    };

    /// <summary>The list is sorted by a column the layout hides (an old or hand-edited settings file): the sort should
    /// be cleared, since nothing on screen would show it.</summary>
    public static bool SortIsHidden(IEnumerable<SongColumnSetting>? layout, Core.Library.TrackSortColumn sort) =>
        sort != Core.Library.TrackSortColumn.None
        && Normalize(layout).Any(c => !c.Visible && SortOf(c.Id) == sort);
}
