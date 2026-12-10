namespace Wheelhouse.Presentation.Services;

/// <summary>The areas around the song list that can be resized by dragging their divider.</summary>
public enum Pane
{
    /// <summary>The source list on the left (LIBRARY, DEVICES, PLAYLISTS). Width.</summary>
    Sidebar,
    /// <summary>The Up Next panel on the right. Width.</summary>
    UpNext,
    /// <summary>Cover Flow above the song list. Height.</summary>
    CoverFlow,
    /// <summary>The Genres / Artists / Albums browser above the song list. Height.</summary>
    Browser,
}

/// <summary>Usual size and the smallest / largest size of one area, in WPF pixels.</summary>
public readonly record struct PaneLimits(double Default, double Min, double Max);

/// <summary>
/// Sizes of the resizable areas (<see cref="Pane"/>): their limits, what the settings remember, how much room each may
/// take so the song list keeps a usable size, and dragging / double-click reset. No WPF here: MainWindow tells it the
/// window's size and puts the numbers it gives back on the screen.
/// <para>The settings keep the size the person chose (null = the usual size). On screen an area may be smaller than that
/// when the window is too small for it; it grows back when the window does.</para>
/// </summary>
public sealed class PaneLayout
{
    /// <summary>The song list always keeps at least this width beside the sidebar and Up Next…</summary>
    public const double MinListWidth = 380;

    /// <summary>…and at least this height under Cover Flow or the browser.</summary>
    public const double MinListHeight = 150;

    private readonly AppSettings _settings;
    private double _dragStart;

    public PaneLayout(AppSettings settings) => _settings = settings;

    public static PaneLimits Limits(Pane pane) => pane switch
    {
        Pane.Sidebar => new(232, 170, 420),
        Pane.UpNext => new(284, 220, 480),
        Pane.CoverFlow => new(340, 220, 640),
        Pane.Browser => new(176, 100, 480),
        _ => throw new ArgumentOutOfRangeException(nameof(pane)),
    };

    /// <summary>True for the areas whose width changes (sidebar, Up Next); false for those whose height changes.</summary>
    public static bool IsWidth(Pane pane) => pane is Pane.Sidebar or Pane.UpNext;

    /// <summary>+1 when dragging right / down makes the area bigger; -1 for Up Next, whose divider is on its left.</summary>
    public static int GrowDirection(Pane pane) => pane == Pane.UpNext ? -1 : 1;

    /// <summary>A size within the area's limits: the usual size when nothing (or nonsense: NaN, infinity, zero or less) is given.</summary>
    public static double Clamp(Pane pane, double? value)
    {
        var limits = Limits(pane);
        if (value is not { } v || !double.IsFinite(v) || v <= 0) return limits.Default;
        return Math.Clamp(v, limits.Min, limits.Max);
    }

    /// <summary>Puts every remembered size within its limits (an old or hand-edited settings file). Missing sizes stay
    /// missing; nonsense (NaN, infinity, zero or less) is forgotten, so the usual size is used.</summary>
    public static void Normalize(AppSettings settings)
    {
        foreach (var pane in Enum.GetValues<Pane>())
        {
            if (Saved(settings, pane) is { } v) Store(settings, pane, double.IsFinite(v) && v > 0 ? Clamp(pane, v) : null);
        }
    }

    /// <summary>The size remembered in the settings, or null for the usual size.</summary>
    public static double? Saved(AppSettings settings, Pane pane) => pane switch
    {
        Pane.Sidebar => settings.SidebarWidth,
        Pane.UpNext => settings.UpNextWidth,
        Pane.CoverFlow => settings.CoverFlowHeight,
        Pane.Browser => settings.BrowserHeight,
        _ => throw new ArgumentOutOfRangeException(nameof(pane)),
    };

    private static void Store(AppSettings settings, Pane pane, double? value)
    {
        switch (pane)
        {
            case Pane.Sidebar: settings.SidebarWidth = value; break;
            case Pane.UpNext: settings.UpNextWidth = value; break;
            case Pane.CoverFlow: settings.CoverFlowHeight = value; break;
            case Pane.Browser: settings.BrowserHeight = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(pane));
        }
    }

    // ---------- What the window tells us ----------

    /// <summary>Width of the area holding the sidebar, the song list and Up Next (0 = not known yet).</summary>
    public double BodyWidth { get; set; }

    /// <summary>Height of the area holding Cover Flow or the browser and the song list (0 = not known yet).</summary>
    public double ContentHeight { get; set; }

    /// <summary>Whether Up Next is showing (it takes room from the song list only then).</summary>
    public bool UpNextShown { get; set; }

    // ---------- Sizes to show ----------

    /// <summary>The size the person chose (or the usual size), within the area's limits; not yet fitted to the window.</summary>
    public double Wanted(Pane pane) => Clamp(pane, Saved(_settings, pane));

    public double SidebarWidth => FitWidths().Sidebar;
    public double UpNextWidth => FitWidths().UpNext;
    public double CoverFlowHeight => FitHeight(Pane.CoverFlow);
    public double BrowserHeight => FitHeight(Pane.Browser);

    /// <summary>The size to show now: what was chosen, made smaller if the window is too small for it (never below the minimum).</summary>
    public double Size(Pane pane) => pane switch
    {
        Pane.Sidebar => SidebarWidth,
        Pane.UpNext => UpNextWidth,
        _ => FitHeight(pane),
    };

    /// <summary>
    /// The most this area may take right now without squeezing the song list below its minimum. For the sidebar and
    /// Up Next this counts the other one at its minimum: while one is dragged, the other gives way (see
    /// <see cref="SidebarGivesWayFirst"/>).
    /// </summary>
    public double Room(Pane pane) => pane switch
    {
        Pane.Sidebar => Known(BodyWidth) ? BodyWidth - MinListWidth - (UpNextShown ? Limits(Pane.UpNext).Min : 0) : double.PositiveInfinity,
        Pane.UpNext => Known(BodyWidth) ? BodyWidth - MinListWidth - Limits(Pane.Sidebar).Min : double.PositiveInfinity,
        _ => Known(ContentHeight) ? ContentHeight - MinListHeight : double.PositiveInfinity,
    };

    /// <summary>
    /// When the window is too narrow for both: false (the usual) = Up Next gives way first; true = the sidebar does.
    /// The divider dragged last keeps its size and the other one gives way. Not saved: a new run starts with false.
    /// </summary>
    public bool SidebarGivesWayFirst { get; private set; }

    /// <summary>
    /// Sidebar and Up Next widths that leave the song list at least <see cref="MinListWidth"/>: when the window is too
    /// narrow, one gives way first (Up Next, unless <paramref name="sidebarGivesWayFirst"/>), then the other, each down
    /// to its minimum (a very small window can still squeeze the list; the window's own minimum size keeps that usable).
    /// </summary>
    public static (double Sidebar, double UpNext) FitWidths(double sidebar, double upNext, bool upNextShown, double bodyWidth,
                                                            bool sidebarGivesWayFirst = false)
    {
        var s = Clamp(Pane.Sidebar, sidebar);
        var u = Clamp(Pane.UpNext, upNext);
        if (!Known(bodyWidth)) return (s, u);
        var missing = MinListWidth + s + (upNextShown ? u : 0) - bodyWidth;

        void GiveSidebar()
        {
            if (missing <= 0) return;
            var give = Math.Min(missing, s - Limits(Pane.Sidebar).Min);
            s -= give;
            missing -= give;
        }

        void GiveUpNext()
        {
            if (missing <= 0 || !upNextShown) return;
            var give = Math.Min(missing, u - Limits(Pane.UpNext).Min);
            u -= give;
            missing -= give;
        }

        if (sidebarGivesWayFirst) { GiveSidebar(); GiveUpNext(); }
        else { GiveUpNext(); GiveSidebar(); }
        return (s, u);
    }

    /// <summary>The size within the limits and no more than <paramref name="room"/> (but never below the minimum).
    /// A size dragged below zero becomes the minimum; NaN or infinity becomes the usual size.</summary>
    public static double Fit(Pane pane, double wanted, double room)
    {
        var limits = Limits(pane);
        var size = double.IsFinite(wanted) ? Math.Clamp(wanted, limits.Min, limits.Max) : limits.Default;
        if (!double.IsNaN(room)) size = Math.Min(size, room);
        return Math.Max(limits.Min, size);
    }

    private (double Sidebar, double UpNext) FitWidths() =>
        FitWidths(Wanted(Pane.Sidebar), Wanted(Pane.UpNext), UpNextShown, BodyWidth, SidebarGivesWayFirst);

    private double FitHeight(Pane pane) =>
        Fit(pane, Wanted(pane), Known(ContentHeight) ? ContentHeight - MinListHeight : double.PositiveInfinity);

    private static bool Known(double size) => double.IsFinite(size) && size > 0;

    // ---------- Dragging and double-click ----------

    /// <summary>A drag only counts once the mouse has moved this many pixels, so a click or a double-click on a divider
    /// never saves anything (in a small window that would remember the squeezed size as the chosen one).</summary>
    public const double DragThreshold = 3;

    private bool _dragMoved;

    /// <summary>A drag on the area's divider starts: later moves are measured from the size shown now.</summary>
    public void BeginDrag(Pane pane)
    {
        _dragStart = Size(pane);
        _dragMoved = false;
    }

    /// <summary>
    /// The mouse has moved <paramref name="moved"/> pixels (right / down positive) since the drag started. Once it has
    /// moved at least <see cref="DragThreshold"/>, remembers the new size (within the limits and the room the song list
    /// leaves) and, for the sidebar or Up Next, lets the other one give way. Returns the size to show.
    /// </summary>
    public double DragTo(Pane pane, double moved)
    {
        if (!double.IsFinite(moved)) moved = 0;
        if (!_dragMoved && Math.Abs(moved) < DragThreshold) return Size(pane);
        _dragMoved = true;
        if (pane == Pane.Sidebar) SidebarGivesWayFirst = false;
        else if (pane == Pane.UpNext) SidebarGivesWayFirst = true;
        var size = Fit(pane, _dragStart + GrowDirection(pane) * moved, Room(pane));
        Store(_settings, pane, size);
        return size;
    }

    /// <summary>A drag is under way and has really moved (at least <see cref="DragThreshold"/>).</summary>
    public bool DragHasMoved => _dragMoved;

    /// <summary>Double-click on a divider: back to the usual size (forgets the chosen one).</summary>
    public void Reset(Pane pane) => Store(_settings, pane, null);
}
