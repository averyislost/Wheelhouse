using Wheelhouse.Presentation.Services;

namespace Wheelhouse.SelfTest;

/// <summary>The top bar in a narrow window (<see cref="ToolbarLayout"/>): what gives way first, and that nothing goes below its minimum.</summary>
public static class ToolbarLayoutTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("top bar in a narrow window:");
        const double names = 150; // roughly what "Cover Flow", "Browser" and "Up Next" add

        var wide = ToolbarLayout.Fit(2000, names);
        t.Equal("wide: search box at its usual width", ToolbarLayout.SearchWide, wide.SearchWidth);
        t.Equal("wide: volume at its usual width", ToolbarLayout.VolumeWide, wide.VolumeWidth);
        t.True("wide: buttons keep their names", !wide.IconOnlyButtons);
        t.Equal("wide: Now Playing at its largest", ToolbarLayout.NowPlayingMax, wide.NowPlayingWidth);
        t.Equal("wider Now Playing: grows up to 640 on a wide window", 640.0, ToolbarLayout.NowPlayingMax);
        double roomFor620 = ToolbarLayout.SearchWide + ToolbarLayout.VolumeWide + names + 620;
        t.Equal("wider Now Playing: free room between 580 and 640 is used (620)", 620.0, ToolbarLayout.Fit(roomFor620, names).NowPlayingWidth);
        bool grows = true;
        double previous = 0;
        for (double room = ToolbarLayout.MinRoom; room <= 2000; room += 5)
        {
            var w = ToolbarLayout.Fit(room, names).NowPlayingWidth;
            if (w > ToolbarLayout.NowPlayingMax + 0.001) grows = false;
            if (room > 1000 && w < previous - 0.001) grows = false;   // past the names step, more room never shrinks it
            previous = w;
        }
        t.True("wider Now Playing: never past 640, never smaller with more room", grows);

        double justEnough = ToolbarLayout.SearchWide + ToolbarLayout.VolumeWide + names + ToolbarLayout.NowPlayingComfortable;
        var edge = ToolbarLayout.Fit(justEnough, names);
        t.True("just enough room: nothing changes",
            edge.SearchWidth == ToolbarLayout.SearchWide && !edge.IconOnlyButtons && edge.VolumeWidth == ToolbarLayout.VolumeWide);

        var a = ToolbarLayout.Fit(justEnough - 40, names);
        t.Equal("a little short: the search box shrinks first", ToolbarLayout.SearchWide - 40, a.SearchWidth);
        t.True("a little short: names and volume stay", !a.IconOnlyButtons && a.VolumeWidth == ToolbarLayout.VolumeWide);
        t.Equal("a little short: Now Playing keeps its comfortable width", ToolbarLayout.NowPlayingComfortable, a.NowPlayingWidth);

        var b = ToolbarLayout.Fit(justEnough - 61, names);
        t.True("search at 150 and still short: buttons go icon-only", b.IconOnlyButtons);
        t.True("icon-only: the freed room goes back to the search box first", b.SearchWidth > ToolbarLayout.SearchNarrow);
        t.Equal("icon-only: volume stays", ToolbarLayout.VolumeWide, b.VolumeWidth);

        double noNames = ToolbarLayout.SearchNarrow + ToolbarLayout.VolumeWide + ToolbarLayout.NowPlayingComfortable;
        var c = ToolbarLayout.Fit(noNames - 20, names);
        t.True("shorter still: volume shortens, search stays at 150",
            c.IconOnlyButtons && c.SearchWidth == ToolbarLayout.SearchNarrow && c.VolumeWidth == ToolbarLayout.VolumeWide - 20);
        t.Equal("shorter still: Now Playing still comfortable", ToolbarLayout.NowPlayingComfortable, c.NowPlayingWidth);

        var d = ToolbarLayout.Fit(ToolbarLayout.MinRoom, names);
        t.True("at the minimum: everything at its smallest",
            d.SearchWidth == ToolbarLayout.SearchNarrow && d.VolumeWidth == ToolbarLayout.VolumeNarrow && d.IconOnlyButtons);
        t.Equal("at the minimum: Now Playing at its minimum (300)", ToolbarLayout.NowPlayingMin, d.NowPlayingWidth);
        t.True("Now Playing minimum fits artwork, title and time", ToolbarLayout.NowPlayingMin >= 300);

        // (Now Playing may get a bit wider at the moment the names drop: that frees ~150 at once.)
        bool adds = true, neverBelow = true, comfortableFirst = true;
        for (double room = 1400; room >= ToolbarLayout.MinRoom; room -= 3)
        {
            var f = ToolbarLayout.Fit(room, names);
            double used = f.SearchWidth + f.VolumeWidth + (f.IconOnlyButtons ? 0 : names) + f.NowPlayingWidth;
            if (used > room + 0.001) adds = false;
            if (f.SearchWidth < ToolbarLayout.SearchNarrow || f.VolumeWidth < ToolbarLayout.VolumeNarrow || f.NowPlayingWidth < ToolbarLayout.NowPlayingMin - 0.001)
                neverBelow = false;
            if (f.NowPlayingWidth < ToolbarLayout.NowPlayingComfortable - 0.001 && f.VolumeWidth > ToolbarLayout.VolumeNarrow) comfortableFirst = false;
        }
        t.True("every width: the parts never need more than the room (no overlap)", adds);
        t.True("every width from the minimum up: nothing below its minimum", neverBelow);
        t.True("Now Playing only goes below its comfortable width once the others are at their smallest", comfortableFirst);

        t.Equal("wide: full search hint", "Search library (Ctrl+F)", wide.SearchHint);
        t.Equal("narrow: short search hint (not cut off)", "Search (Ctrl+F)", d.SearchHint);

        var odd =ToolbarLayout.Fit(double.NaN, double.NaN);
        t.True("not measured yet: usual sizes", odd.SearchWidth == ToolbarLayout.SearchWide && !odd.IconOnlyButtons);
    }
}
