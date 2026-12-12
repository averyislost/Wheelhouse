using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Presentation.Services;

/// <summary>What the time on the right of the Now Playing bar shows (click it to change; remembered).</summary>
public enum NowPlayingTimeMode
{
    /// <summary>Time played so far ("1:23"); the left-hand time is left empty so it isn't shown twice.</summary>
    Elapsed,
    /// <summary>Time still to play ("-2:10"), with the time played on the left. The usual look.</summary>
    Remaining,
    /// <summary>The song's whole length ("3:33"), with the time played on the left.</summary>
    Total,
}

/// <summary>What the second line of Now Playing shows (click it to change; remembered).</summary>
public enum NowPlayingLineMode
{
    /// <summary>"Artist — Album" (the usual look).</summary>
    ArtistAlbum,
    /// <summary>"Album".</summary>
    Album,
    /// <summary>"Year · Genre".</summary>
    YearGenre,
}

/// <summary>
/// The Now Playing display's texts and small rules: the click-to-change time and second line, the scrolling
/// ("marquee") timing for text that doesn't fit, and the time shown while hovering the seek bar. No WPF here.
/// </summary>
public static class NowPlayingDisplay
{
    /// <summary>Clicking the time: elapsed → remaining → total → elapsed.</summary>
    public static NowPlayingTimeMode Next(NowPlayingTimeMode mode) => mode switch
    {
        NowPlayingTimeMode.Elapsed => NowPlayingTimeMode.Remaining,
        NowPlayingTimeMode.Remaining => NowPlayingTimeMode.Total,
        _ => NowPlayingTimeMode.Elapsed,
    };

    /// <summary>Clicking the second line: "Artist — Album" → "Album" → "Year · Genre" → back.</summary>
    public static NowPlayingLineMode Next(NowPlayingLineMode mode) => mode switch
    {
        NowPlayingLineMode.ArtistAlbum => NowPlayingLineMode.Album,
        NowPlayingLineMode.Album => NowPlayingLineMode.YearGenre,
        _ => NowPlayingLineMode.ArtistAlbum,
    };

    /// <summary>The time left of the seek bar: the time played, except in <see cref="NowPlayingTimeMode.Elapsed"/>
    /// (where the right-hand time shows it).</summary>
    public static string LeftTime(NowPlayingTimeMode mode, double positionSeconds) =>
        mode == NowPlayingTimeMode.Elapsed ? "" : Clock(positionSeconds);

    /// <summary>The clickable time right of the seek bar.</summary>
    public static string RightTime(NowPlayingTimeMode mode, double positionSeconds, double durationSeconds) => mode switch
    {
        NowPlayingTimeMode.Elapsed => Clock(positionSeconds),
        NowPlayingTimeMode.Total => Clock(durationSeconds),
        _ => "-" + Clock(Math.Max(0, durationSeconds - Math.Max(0, positionSeconds))),
    };

    /// <summary>
    /// The second line for a song. A choice with nothing to show (no album, no year or genre) falls back to
    /// "Artist — Album", so the line is never blank because of the choice.
    /// </summary>
    public static string Line(Track track, NowPlayingLineMode mode)
    {
        var artistAlbum = Join(" — ", track.Artist, track.Album);
        var chosen = mode switch
        {
            NowPlayingLineMode.Album => Join("", track.Album),
            NowPlayingLineMode.YearGenre => Join(" · ", track.Year > 0 ? track.Year.ToString() : "", track.Genre),
            _ => artistAlbum,
        };
        return chosen.Length > 0 ? chosen : artistAlbum;
    }

    // ---------- Scrolling text ----------

    /// <summary>Scrolling speed, in pixels a second: slow enough to read.</summary>
    public const double MarqueeSpeed = 30;
    /// <summary>How long the text rests at each end before moving.</summary>
    public static readonly TimeSpan MarqueePause = TimeSpan.FromSeconds(2.5);
    /// <summary>Text this little too long (in pixels) is cut with "…" rather than scrolled for a few pixels.</summary>
    public const double MarqueeMinOverflow = 2;

    /// <summary>Text scrolls only when it doesn't fit and Windows animations are on.</summary>
    public static bool ShouldScroll(double textWidth, double availableWidth, bool animationsOn) =>
        animationsOn && double.IsFinite(textWidth) && double.IsFinite(availableWidth) && availableWidth > 0
        && textWidth - availableWidth > MarqueeMinOverflow;

    /// <summary>
    /// One round of the scrolling text, as (time, offset) points: rest at the start, scroll left until the end shows,
    /// rest, scroll back, and repeat from the start. Offsets are 0 or negative (pixels).
    /// </summary>
    public static IReadOnlyList<(TimeSpan At, double Offset)> MarqueeSteps(double textWidth, double availableWidth)
    {
        var distance = Math.Max(0, textWidth - availableWidth);
        var travel = TimeSpan.FromSeconds(distance / MarqueeSpeed);
        var t1 = MarqueePause;
        var t2 = t1 + travel;
        var t3 = t2 + MarqueePause;
        var t4 = t3 + travel;
        return [(TimeSpan.Zero, 0), (t1, 0), (t2, -distance), (t3, -distance), (t4, 0)];
    }

    // ---------- Seek bar hover ----------

    /// <summary>The time under the mouse on the seek bar, from where it is along the bar (0 = start, 1 = end).</summary>
    public static double SecondsAt(double fraction, double durationSeconds)
    {
        if (!double.IsFinite(fraction) || !double.IsFinite(durationSeconds) || durationSeconds <= 0) return 0;
        return Math.Clamp(fraction, 0, 1) * durationSeconds;
    }

    /// <summary>The hover label: the time you'd jump to. Empty when there's no song length to jump within.</summary>
    public static string SeekPreview(double seconds, double durationSeconds) =>
        durationSeconds > 0 && double.IsFinite(seconds) ? Clock(Math.Clamp(seconds, 0, durationSeconds)) : "";

    private static string Clock(double seconds) =>
        TimeFormat.Clock(TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Max(0, seconds) : 0));

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Select(p => p?.Trim() ?? "").Where(p => p.Length > 0));
}

/// <summary>Click-to-rate in the song list: clicking the rating the song already has clears it.</summary>
public static class StarRatingClick
{
    public static int NewStars(int currentStars, int clickedStars)
    {
        clickedStars = Math.Clamp(clickedStars, 0, 5);
        return clickedStars == Math.Clamp(currentStars, 0, 5) ? 0 : clickedStars;
    }

    /// <summary>Which star (1 to 5) a click at <paramref name="x"/> lands on, for stars <paramref name="starWidth"/>
    /// wide from the left edge; 0 when outside them.</summary>
    public static int StarAt(double x, double starWidth)
    {
        if (!double.IsFinite(x) || starWidth <= 0 || x < 0) return 0;
        var star = (int)(x / starWidth) + 1;
        return star > 5 ? 0 : star;
    }
}

/// <summary>
/// Collects the letters typed in a list for "type to jump": letters typed within <see cref="Window"/> of the last one
/// add to the text, a longer pause starts a new text. A fake clock is passed in, so tests don't wait.
/// </summary>
public sealed class TypeAhead
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    private string _text = "";
    private DateTime _last = DateTime.MinValue;

    public string Text => _text;

    /// <summary>Adds typed text; returns the whole text to look for, or null when it's nothing to look for
    /// (control characters, or only spaces at the start).</summary>
    public string? Add(string typed, DateTime now)
    {
        if (string.IsNullOrEmpty(typed) || typed.Any(char.IsControl)) return null;
        if (now - _last > Window || now < _last) _text = "";
        if (_text.Length == 0 && string.IsNullOrWhiteSpace(typed)) return null;
        _last = now;
        _text += typed;
        return _text;
    }

    public void Reset()
    {
        _text = "";
        _last = DateTime.MinValue;
    }
}
