namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// How the iPod page fits a narrow window (pure; the App's converters call these with the page's width in pixels).
/// At the window's minimum size with Up Next open the page is about 400 px wide; maximised it is well over 800.
/// </summary>
public static class IpodPageLayout
{
    /// <summary>The narrowest a picker list gets before the lists move onto more rows.</summary>
    public const double PickerListMinWidth = 180;
    /// <summary>The space between picker lists.</summary>
    public const double PickerGap = 12;
    /// <summary>Below this the header's Eject/Sync buttons go under the name instead of beside it.</summary>
    public const double HeaderButtonsBelowWidth = 600;

    /// <summary>How many picker lists side by side: 4, 2 or 1 (never 3, which would leave one list alone on a row).</summary>
    public static int PickerColumns(double width)
    {
        if (double.IsNaN(width) || width <= 0) return 4;   // not laid out yet: the wide layout
        if (width >= Needed(4)) return 4;
        if (width >= Needed(2)) return 2;
        return 1;
    }

    private static double Needed(int columns) => columns * PickerListMinWidth + (columns - 1) * PickerGap;

    /// <summary>From this width the On This iPod tab has the playlists and the songs side by side.</summary>
    public const double ContentsSideBySideWidth = 700;

    /// <summary>Whether the On This iPod tab puts the songs under the playlists instead of beside them.</summary>
    public static bool ContentsStacked(double width) => !double.IsNaN(width) && width > 0 && width < ContentsSideBySideWidth;

    /// <summary>Whether the header's buttons go on their own row.</summary>
    public static bool HeaderButtonsBelow(double width) =>
        !double.IsNaN(width) && width > 0 && width < HeaderButtonsBelowWidth;
}
