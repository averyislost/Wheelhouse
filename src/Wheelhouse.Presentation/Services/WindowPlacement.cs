namespace Wheelhouse.Presentation.Services;

/// <summary>A screen's work area (without the taskbar), in WPF units.</summary>
public readonly record struct ScreenArea(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>Where a window with a remembered spot opens (the Equalizer window).</summary>
public static class WindowPlacement
{
    /// <summary>
    /// The saved spot when the window's middle is on one of the screens, moved back inside that screen if part of it
    /// would be past an edge (a window bigger than the screen keeps its top-left corner on it). Null when nothing usable
    /// is saved or the spot is on no screen now (say an unplugged one): the window then opens where it usually does.
    /// </summary>
    public static (double Left, double Top)? Place(double? left, double? top, double width, double height, IReadOnlyList<ScreenArea> screens)
    {
        if (left is not double l || top is not double t || !double.IsFinite(l) || !double.IsFinite(t)) return null;
        width = double.IsFinite(width) ? Math.Max(0, width) : 0;
        height = double.IsFinite(height) ? Math.Max(0, height) : 0;
        foreach (var screen in screens)
        {
            if (!screen.Contains(l + width / 2, t + height / 2)) continue;
            return (Math.Max(screen.Left, Math.Min(l, screen.Right - width)),
                    Math.Max(screen.Top, Math.Min(t, screen.Bottom - height)));
        }
        return null;
    }
}
