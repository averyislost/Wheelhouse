namespace Wheelhouse.Presentation.Services;

/// <summary>How the top bar's adjustable parts are sized for the window's width (see <see cref="ToolbarLayout"/>).</summary>
/// <param name="SearchWidth">Width of the search box.</param>
/// <param name="IconOnlyButtons">True = Cover Flow / Browser / Up Next show only their icons (their names stay in the tooltips).</param>
/// <param name="VolumeWidth">Width of the volume slider.</param>
/// <param name="NowPlayingWidth">Room left for the Now Playing display (it never shows wider than <see cref="ToolbarLayout.NowPlayingMax"/>).</param>
public readonly record struct ToolbarFit(double SearchWidth, bool IconOnlyButtons, double VolumeWidth, double NowPlayingWidth)
{
    /// <summary>The grey hint in the empty search box: shorter when the box is narrow, so it isn't cut off.</summary>
    public string SearchHint => SearchWidth >= 200 ? "Search library (Ctrl+F)" : "Search (Ctrl+F)";
}

/// <summary>
/// Fits the top bar into a narrow window without anything overlapping. The Now Playing display keeps a comfortable
/// width as long as it can; the other parts give way first, in this order:
/// <list type="number">
/// <item>the search box shrinks from 210 to 150,</item>
/// <item>Cover Flow / Browser / Up Next drop their names and show only icons,</item>
/// <item>the volume slider shortens from 96 to 60,</item>
/// <item>only then does Now Playing go below its comfortable width, down to its minimum (300).</item>
/// </list>
/// In a wide window nothing gives way, and Now Playing grows into the free space up to <see cref="NowPlayingMax"/>. No WPF here: MainWindow measures the fixed parts and applies the result.
/// </summary>
public static class ToolbarLayout
{
    public const double SearchWide = 210, SearchNarrow = 150;
    public const double VolumeWide = 96, VolumeNarrow = 60;
    /// <summary>Now Playing: artwork + title line + time row still fit at this width.</summary>
    public const double NowPlayingMin = 300;
    /// <summary>Other parts give way before Now Playing gets narrower than this.</summary>
    public const double NowPlayingComfortable = 340;
    /// <summary>On a wide window Now Playing grows into the free space up to this width (was 580 before Dec 11 2026).</summary>
    public const double NowPlayingMax = 640;

    /// <param name="room">
    /// Width for Now Playing, the search box, the volume slider and the button names together: the bar's inner width
    /// minus everything that never changes size (the playback buttons, the icon-only view buttons, gaps and margins).
    /// </param>
    /// <param name="namesWidth">How much wider the three view buttons are with their names than icon-only.</param>
    public static ToolbarFit Fit(double room, double namesWidth)
    {
        if (!double.IsFinite(room)) room = double.MaxValue / 4;
        if (!double.IsFinite(namesWidth) || namesWidth < 0) namesWidth = 0;

        double search = SearchWide, volume = VolumeWide;
        bool iconOnly = false;
        // How much is missing for Now Playing to keep its comfortable width.
        double over = SearchWide + VolumeWide + namesWidth + NowPlayingComfortable - room;

        if (over > 0)
        {
            double give = Math.Min(over, SearchWide - SearchNarrow);
            search -= give; over -= give;
        }
        if (over > 0)
        {
            iconOnly = true; over -= namesWidth;
            // Dropping the names can free more than needed: give the search box some of it back.
            if (over < 0)
            {
                double back = Math.Min(-over, SearchWide - search);
                search += back; over += back;
            }
        }
        if (over > 0)
        {
            double give = Math.Min(over, VolumeWide - VolumeNarrow);
            volume -= give; over -= give;
        }

        double nowPlaying = room - search - volume - (iconOnly ? 0 : namesWidth);
        return new ToolbarFit(search, iconOnly, volume, Math.Min(NowPlayingMax, nowPlaying));
    }

    /// <summary>The smallest <c>room</c> (see <see cref="Fit"/>) at which nothing is squeezed below its minimum.</summary>
    public const double MinRoom = SearchNarrow + VolumeNarrow + NowPlayingMin;
}
