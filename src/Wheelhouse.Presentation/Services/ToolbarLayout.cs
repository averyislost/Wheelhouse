namespace Wheelhouse.Presentation.Services;

/// <summary>How the top bar's adjustable parts are sized for the window's width (see <see cref="ToolbarLayout"/>).</summary>
/// <param name="SearchWidth">Width of the search box.</param>
/// <param name="VolumeWidth">Width of the volume slider.</param>
/// <param name="NowPlayingWidth">Room left for the Now Playing display (it never shows wider than <see cref="ToolbarLayout.NowPlayingMax"/>).</param>
public readonly record struct ToolbarFit(double SearchWidth, double VolumeWidth, double NowPlayingWidth)
{
    /// <summary>The grey hint in the empty search box: shorter when the box is narrow, so it isn't cut off.</summary>
    public string SearchHint => SearchWidth >= 200 ? "Search library (Ctrl+F)" : "Search (Ctrl+F)";
}

/// <summary>
/// Fits the top bar into a narrow window without anything overlapping. The Now Playing display keeps a comfortable
/// width as long as it can; the other parts give way first, in this order:
/// <list type="number">
/// <item>the search box shrinks from 210 to 150,</item>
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

    /// <summary>Space between Now Playing and the controls on each side of it.</summary>
    public const double NowPlayingGap = 20;

    /// <summary>
    /// The gaps left and right of Now Playing. The side with the narrower controls gets a wider gap, so the display is in
    /// the middle of the window; it gives up width for that, but never goes below <see cref="NowPlayingComfortable"/>.
    /// </summary>
    public static (double Left, double Right) NowPlayingGaps(double leftControls, double rightControls, double nowPlaying)
    {
        double extra = Math.Min(Math.Abs(leftControls - rightControls), Math.Max(0, nowPlaying - NowPlayingComfortable));
        return leftControls > rightControls ? (NowPlayingGap, NowPlayingGap + extra) : (NowPlayingGap + extra, NowPlayingGap);
    }

    /// <param name="room">
    /// Width for Now Playing, the search box and the volume slider together: the bar's inner width minus everything
    /// that never changes size (the playback buttons, the view buttons, gaps and margins).
    /// </param>
    public static ToolbarFit Fit(double room)
    {
        if (!double.IsFinite(room)) room = double.MaxValue / 4;

        double search = SearchWide, volume = VolumeWide;
        // How much is missing for Now Playing to keep its comfortable width.
        double over = SearchWide + VolumeWide + NowPlayingComfortable - room;

        if (over > 0)
        {
            double give = Math.Min(over, SearchWide - SearchNarrow);
            search -= give; over -= give;
        }
        if (over > 0)
        {
            double give = Math.Min(over, VolumeWide - VolumeNarrow);
            volume -= give; over -= give;
        }

        double nowPlaying = room - search - volume;
        return new ToolbarFit(search, volume, Math.Min(NowPlayingMax, nowPlaying));
    }

    /// <summary>The smallest <c>room</c> (see <see cref="Fit"/>) at which nothing is squeezed below its minimum.</summary>
    public const double MinRoom = SearchNarrow + VolumeNarrow + NowPlayingMin;
}
