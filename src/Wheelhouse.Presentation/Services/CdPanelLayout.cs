namespace Wheelhouse.Presentation.Services;

/// <summary>How a CD's player page is laid out at one size (see <see cref="CdPanelLayout"/>), in WPF pixels.</summary>
/// <param name="PanelWidth">The panel on the left, its 1 px line included.</param>
/// <param name="Margin">The room around everything in the panel.</param>
/// <param name="CoverSize">The cover's width and height.</param>
/// <param name="Scrolls">The page is too short even for the smallest cover: the panel scrolls.</param>
/// <param name="NarrowButtons">Import CD… and Eject each get their own row, and Play and Shuffle lose their icons.</param>
/// <param name="ListWidth">What is left for the songs.</param>
/// <param name="ArtistWidth">Width of the Artist column (0 = not shown); likewise the next two.</param>
/// <param name="NameWidth">Name gets the room the other columns leave.</param>
public readonly record struct CdPanelFit(double PanelWidth, double Margin, double CoverSize, bool Scrolls, bool NarrowButtons,
    double ListWidth, double ArtistWidth, double GenreWidth, double YearWidth, double NameWidth);

/// <summary>
/// Sizes of a CD's player page: the panel with the cover shrinks and grows with the page, roughly in proportion, so the song
/// list is never squeezed and the cover stays the most prominent thing beside it. No WPF here: the page tells its size and
/// applies the answer.
/// </summary>
public static class CdPanelLayout
{
    public const double PanelMin = 180, PanelMax = 400;
    /// <summary>The panel never takes more of the page than this.</summary>
    public const double PanelShare = 0.42;
    public const double CoverMin = 120;
    public const double MarginMin = 16, MarginMax = 20;
    /// <summary>Under this the buttons are stacked.</summary>
    public const double NarrowPanel = 200;

    /// <summary>Between the cover and the text, and between the text and the buttons.</summary>
    public const double Gap = 12;
    /// <summary>Room kept for the text: the album (two lines), the artist, year and genre, and the songs, time and drive.</summary>
    public const double TextHeight = 112;
    public const double ButtonHeight = 32, ButtonGap = 8;

    /// <summary>Columns that always have these widths: the now-playing mark, the number and the time; and the scroll bar.</summary>
    public const double MarkWidth = 28, NumberWidth = 40, TimeWidth = 58, ScrollBarRoom = 14;

    public static CdPanelFit Fit(double width, double height)
    {
        if (!double.IsFinite(width) || width < 0) width = 0;
        if (!double.IsFinite(height) || height < 0) height = 0;

        var widest = Math.Min(Math.Clamp(120 + 0.14 * width, PanelMin, PanelMax), PanelShare * width);
        var panel = widest;
        var scrolls = false;
        if (Needed(panel) > height)
        {
            // The widest panel that fits. The buttons under NarrowPanel need a row more, so both cases are tried.
            var fits = height - Inside(narrow: false) + 1;
            if (fits < NarrowPanel || widest < NarrowPanel) fits = Math.Min(height - Inside(narrow: true) + 1, NarrowPanel - 0.5);
            var smallest = CoverMin + 1 + 2 * MarginMin;
            scrolls = fits < smallest;
            panel = Math.Min(widest, Math.Max(fits, smallest));
        }

        var margin = MarginOf(panel);
        var list = width - panel;
        var artist = list < 380 ? 0 : Math.Clamp(0.22 * list, 110, 280);
        var genre = list < 500 ? 0 : Math.Clamp(0.15 * list, 80, 180);
        var year = list < 600 ? 0 : 58;
        var name = Math.Max(0, list - MarkWidth - NumberWidth - TimeWidth - ScrollBarRoom - artist - genre - year);
        return new(panel, margin, Math.Max(0, CoverOf(panel)), scrolls, panel < NarrowPanel, list, artist, genre, year, name);
    }

    /// <summary>The height everything in a panel this wide takes: the square cover with both margins is as high as the panel
    /// is wide (less its line).</summary>
    public static double Needed(double panel) => panel - 1 + Inside(panel < NarrowPanel);

    /// <summary>Text, buttons and the gaps between.</summary>
    private static double Inside(bool narrow) => Gap + TextHeight + Gap + (narrow ? 3 * ButtonHeight + 2 * ButtonGap : 2 * ButtonHeight + ButtonGap);

    private static double MarginOf(double panel) => Math.Clamp(0.07 * panel, MarginMin, MarginMax);
    private static double CoverOf(double panel) => panel - 1 - 2 * MarginOf(panel);
}
