using Wheelhouse.Presentation.Services;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The resizable areas around the song list (<see cref="PaneLayout"/>): limits, fitting to the window, dragging,
/// double-click reset, and the sizes remembered in settings.json (old files without them still load; nonsense is
/// clamped). Uses a temp folder only; never the real settings.
/// </summary>
public static class PaneLayoutTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("resizable areas (sidebar, Up Next, Cover Flow, browser):");
        Limits(t);
        Fitting(t);
        Dragging(t);
        Settings(t);
    }

    private static void Limits(Check t)
    {
        foreach (var pane in Enum.GetValues<Pane>())
        {
            var l = PaneLayout.Limits(pane);
            t.True($"{pane}: min <= usual <= max", l.Min <= l.Default && l.Default <= l.Max);
            t.Equal($"{pane}: nothing saved = usual size", l.Default, PaneLayout.Clamp(pane, null));
            t.Equal($"{pane}: NaN = usual size", l.Default, PaneLayout.Clamp(pane, double.NaN));
            t.Equal($"{pane}: infinity = usual size", l.Default, PaneLayout.Clamp(pane, double.PositiveInfinity));
            t.Equal($"{pane}: zero = usual size", l.Default, PaneLayout.Clamp(pane, 0));
            t.Equal($"{pane}: too small = min", l.Min, PaneLayout.Clamp(pane, l.Min - 50));
            t.Equal($"{pane}: too big = max", l.Max, PaneLayout.Clamp(pane, l.Max + 5000));
            t.Equal($"{pane}: in range kept", l.Min + 1, PaneLayout.Clamp(pane, l.Min + 1));
        }
        t.Equal("sidebar usual width is the old fixed 232", 232.0, PaneLayout.Limits(Pane.Sidebar).Default);
        t.Equal("Up Next usual width is the old fixed 284", 284.0, PaneLayout.Limits(Pane.UpNext).Default);
        t.Equal("Cover Flow usual height is the old fixed 340", 340.0, PaneLayout.Limits(Pane.CoverFlow).Default);
        t.Equal("browser usual height is the old fixed 176", 176.0, PaneLayout.Limits(Pane.Browser).Default);
        t.True("sidebar and Up Next change width", PaneLayout.IsWidth(Pane.Sidebar) && PaneLayout.IsWidth(Pane.UpNext));
        t.True("Cover Flow and browser change height", !PaneLayout.IsWidth(Pane.CoverFlow) && !PaneLayout.IsWidth(Pane.Browser));
        t.Equal("Up Next grows when dragged left", -1, PaneLayout.GrowDirection(Pane.UpNext));
        t.Equal("sidebar grows when dragged right", 1, PaneLayout.GrowDirection(Pane.Sidebar));
        t.Equal("Cover Flow grows when dragged down", 1, PaneLayout.GrowDirection(Pane.CoverFlow));
        // Even at the window's smallest width (980) the minimum sidebar + Up Next leave the list its minimum.
        t.True("minimums fit the smallest window",
            PaneLayout.Limits(Pane.Sidebar).Min + PaneLayout.Limits(Pane.UpNext).Min + PaneLayout.MinListWidth <= 980);
    }

    private static void Fitting(Check t)
    {
        // A wide window: what was chosen is shown as it is.
        var (s, u) = PaneLayout.FitWidths(400, 450, upNextShown: true, bodyWidth: 2000);
        t.True("wide window keeps chosen widths", s == 400 && u == 450, $"{s}, {u}");

        // Too narrow: Up Next gives way first, then the sidebar; the list keeps its minimum while it can.
        (s, u) = PaneLayout.FitWidths(400, 450, upNextShown: true, bodyWidth: 1100);
        t.True("narrow window: Up Next shrinks first", s == 400 && u == 1100 - PaneLayout.MinListWidth - 400, $"{s}, {u}");
        t.Equal("narrow window: list keeps its minimum", PaneLayout.MinListWidth, 1100 - s - u);
        (s, u) = PaneLayout.FitWidths(400, 450, upNextShown: true, bodyWidth: 900);
        t.Equal("narrower: Up Next at its minimum", PaneLayout.Limits(Pane.UpNext).Min, u);
        t.Equal("narrower: then the sidebar shrinks", 900 - PaneLayout.MinListWidth - PaneLayout.Limits(Pane.UpNext).Min, s);
        (s, u) = PaneLayout.FitWidths(400, 450, upNextShown: true, bodyWidth: 300);
        t.True("tiny window: never below the minimums",
            s == PaneLayout.Limits(Pane.Sidebar).Min && u == PaneLayout.Limits(Pane.UpNext).Min, $"{s}, {u}");

        // Up Next hidden: it takes no room, so the sidebar keeps its width.
        (s, _) = PaneLayout.FitWidths(400, 450, upNextShown: false, bodyWidth: 900);
        t.Equal("Up Next hidden: sidebar keeps its width", 400.0, s);
        (s, u) = PaneLayout.FitWidths(400, 450, upNextShown: true, bodyWidth: 0);
        t.True("window size not known yet: chosen widths", s == 400 && u == 450);
        (s, u) = PaneLayout.FitWidths(double.NaN, 9999, upNextShown: true, bodyWidth: double.NaN);
        t.True("nonsense widths: usual / max", s == 232 && u == PaneLayout.Limits(Pane.UpNext).Max, $"{s}, {u}");

        // Heights: Cover Flow and the browser leave the list its minimum height.
        var settings = new AppSettings { CoverFlowHeight = 600, BrowserHeight = 300 };
        var layout = new PaneLayout(settings) { ContentHeight = 1000 };
        t.Equal("tall window keeps the chosen Cover Flow height", 600.0, layout.CoverFlowHeight);
        layout.ContentHeight = 500;
        t.Equal("short window: Cover Flow leaves the list its minimum", 500 - PaneLayout.MinListHeight, layout.CoverFlowHeight);
        t.Equal("short window: browser kept (it fits)", 300.0, layout.BrowserHeight);
        layout.ContentHeight = 200;
        t.Equal("very short window: Cover Flow at its minimum", PaneLayout.Limits(Pane.CoverFlow).Min, layout.CoverFlowHeight);
        layout.ContentHeight = 1000;
        t.Equal("window taller again: chosen height comes back", 600.0, layout.CoverFlowHeight);
        t.Equal("fitting to the window doesn't change what is remembered", 600.0, settings.CoverFlowHeight);

        t.Equal("Fit: below zero = min", PaneLayout.Limits(Pane.Browser).Min, PaneLayout.Fit(Pane.Browser, -40, 1000));
        t.Equal("Fit: NaN = usual", PaneLayout.Limits(Pane.Browser).Default, PaneLayout.Fit(Pane.Browser, double.NaN, 1000));
        t.Equal("Fit: room limits", 150.0, PaneLayout.Fit(Pane.Browser, 400, 150));
        t.Equal("Fit: room below min = min", PaneLayout.Limits(Pane.Browser).Min, PaneLayout.Fit(Pane.Browser, 400, 20));
        t.Equal("Fit: no room limit (infinite)", 400.0, PaneLayout.Fit(Pane.Browser, 400, double.PositiveInfinity));
    }

    private static void Dragging(Check t)
    {
        var settings = new AppSettings();
        var layout = new PaneLayout(settings) { BodyWidth = 1400, ContentHeight = 700, UpNextShown = true };

        layout.BeginDrag(Pane.Sidebar);
        t.Equal("drag sidebar right 50", 282.0, layout.DragTo(Pane.Sidebar, 50));
        t.Equal("…remembered", 282.0, settings.SidebarWidth);
        t.Equal("drag measured from the start, not added up", 262.0, layout.DragTo(Pane.Sidebar, 30));
        t.Equal("drag far left: sidebar minimum", PaneLayout.Limits(Pane.Sidebar).Min, layout.DragTo(Pane.Sidebar, -5000));
        t.Equal("drag far right: sidebar maximum", PaneLayout.Limits(Pane.Sidebar).Max, layout.DragTo(Pane.Sidebar, 5000));
        t.Equal("NaN move ignored", 232.0, layout.DragTo(Pane.Sidebar, double.NaN));

        layout.BeginDrag(Pane.UpNext);
        t.Equal("drag Up Next's divider left 40: wider", 324.0, layout.DragTo(Pane.UpNext, -40));
        t.Equal("…remembered", 324.0, settings.UpNextWidth);
        t.Equal("drag right 64 (from the start): narrower, at the minimum", 220.0, layout.DragTo(Pane.UpNext, 64));

        // In a narrow window a drag can't squeeze the list below its minimum.
        layout.BodyWidth = 1000;
        layout.BeginDrag(Pane.Sidebar);
        var sidebar = layout.DragTo(Pane.Sidebar, 1000);
        t.Equal("narrow window: sidebar drag stops at the list's minimum", 1000 - PaneLayout.MinListWidth - layout.UpNextWidth, sidebar);
        t.Equal("…and the list really keeps it", PaneLayout.MinListWidth, 1000 - layout.SidebarWidth - layout.UpNextWidth);

        layout.ContentHeight = 600;
        layout.BeginDrag(Pane.CoverFlow);
        t.Equal("drag Cover Flow down 80", 420.0, layout.DragTo(Pane.CoverFlow, 80));
        t.Equal("Cover Flow drag stops at the list's minimum height", 600 - PaneLayout.MinListHeight, layout.DragTo(Pane.CoverFlow, 900));
        layout.BeginDrag(Pane.Browser);
        t.Equal("drag browser up 50", 126.0, layout.DragTo(Pane.Browser, -50));

        layout.Reset(Pane.Browser);
        t.Equal("double-click: browser forgets its size", null, settings.BrowserHeight);
        t.Equal("double-click: browser back to usual", 176.0, layout.BrowserHeight);
        t.Equal("reset leaves the others alone", 600 - PaneLayout.MinListHeight, settings.CoverFlowHeight);

        // A click or double-click (no real movement) saves nothing; the reset sticks.
        layout.BeginDrag(Pane.Browser);
        t.Equal("tiny move: size shown unchanged", 176.0, layout.DragTo(Pane.Browser, PaneLayout.DragThreshold - 1));
        t.Equal("tiny move: nothing saved", null, settings.BrowserHeight);
        t.True("tiny move: not counted as a drag", !layout.DragHasMoved);

        Squeezed(t);
    }

    /// <summary>A window too narrow for the chosen sidebar and Up Next widths.</summary>
    private static void Squeezed(Check t)
    {
        var settings = new AppSettings { SidebarWidth = 400, UpNextWidth = 450 };
        var layout = new PaneLayout(settings) { BodyWidth = 1000, UpNextShown = true };
        t.True("squeezed: Up Next gives way first", layout.SidebarWidth == 400 && layout.UpNextWidth == 220,
            $"{layout.SidebarWidth}, {layout.UpNextWidth}");

        layout.BeginDrag(Pane.UpNext);
        layout.DragTo(Pane.UpNext, -2);
        t.Equal("squeezed: touching Up Next's divider saves nothing", 450.0, settings.UpNextWidth);
        t.Equal("squeezed: …and changes nothing on screen", 220.0, layout.UpNextWidth);

        var wider = layout.DragTo(Pane.UpNext, -40);
        t.Equal("squeezed: Up Next can still be dragged wider", 260.0, wider);
        t.True("squeezed: now the sidebar gives way", layout.SidebarWidth == 360 && layout.UpNextWidth == 260,
            $"{layout.SidebarWidth}, {layout.UpNextWidth}");
        t.Equal("squeezed: the list keeps its minimum", PaneLayout.MinListWidth, 1000 - layout.SidebarWidth - layout.UpNextWidth);
        t.Equal("squeezed: the sidebar's chosen width is kept for a bigger window", 400.0, settings.SidebarWidth);
        t.Equal("squeezed: Up Next's room counts the sidebar at its minimum",
            1000 - PaneLayout.MinListWidth - PaneLayout.Limits(Pane.Sidebar).Min, layout.Room(Pane.UpNext));

        layout.BeginDrag(Pane.Sidebar);
        layout.DragTo(Pane.Sidebar, 10);
        t.True("squeezed: dragging the sidebar makes Up Next give way again", layout.SidebarWidth == 370 && layout.UpNextWidth == 250,
            $"{layout.SidebarWidth}, {layout.UpNextWidth}");

        layout.BodyWidth = 2000;
        t.True("wide again: both chosen widths come back", layout.SidebarWidth == 370 && layout.UpNextWidth == 260);

        (double s, double u) = PaneLayout.FitWidths(400, 450, upNextShown: true, bodyWidth: 900, sidebarGivesWayFirst: true);
        t.True("FitWidths: sidebar first, then Up Next", s == 170 && u == 900 - PaneLayout.MinListWidth - 170, $"{s}, {u}");
    }

    private static void Settings(Check t)
    {
        var folder = Path.Combine(Path.GetTempPath(), "wheelhouse-panes-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new SettingsStore(folder);
            var path = Path.Combine(folder, "settings.json");

            // An older settings file (before the areas could be resized) still loads, with the usual sizes.
            File.WriteAllText(path, """{ "Theme": "Dark", "Volume": 0.5, "ShowUpNext": false }""");
            var old = store.Load();
            t.True("old settings file still loads", old.Theme == AppTheme.Dark && old.Volume == 0.5 && !old.ShowUpNext);
            t.True("old settings file: no sizes remembered",
                old.SidebarWidth is null && old.UpNextWidth is null && old.CoverFlowHeight is null && old.BrowserHeight is null);
            t.Equal("old settings file: usual sidebar width", 232.0, new PaneLayout(old).SidebarWidth);

            // Sizes survive a save and load.
            var chosen = new AppSettings { SidebarWidth = 300, UpNextWidth = 250, CoverFlowHeight = 420, BrowserHeight = 200 };
            store.Save(chosen);
            var again = store.Load();
            t.True("sizes remembered between runs",
                again.SidebarWidth == 300 && again.UpNextWidth == 250 && again.CoverFlowHeight == 420 && again.BrowserHeight == 200);

            // Hand-edited or damaged values are put back within the limits when loading.
            File.WriteAllText(path, """{ "SidebarWidth": 5000, "UpNextWidth": 3, "CoverFlowHeight": "NaN", "BrowserHeight": -20 }""");
            var odd = store.Load();
            t.Equal("too-wide sidebar clamped on load", PaneLayout.Limits(Pane.Sidebar).Max, odd.SidebarWidth);
            t.Equal("too-narrow Up Next clamped on load", PaneLayout.Limits(Pane.UpNext).Min, odd.UpNextWidth);
            t.Equal("NaN height forgotten on load", null, odd.CoverFlowHeight);
            t.Equal("negative height forgotten on load", null, odd.BrowserHeight);
            t.Equal("forgotten height shows the usual size", 340.0, new PaneLayout(odd).CoverFlowHeight);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }
}
