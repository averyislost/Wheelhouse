using Wheelhouse.Presentation.Services;

namespace Wheelhouse.SelfTest;

/// <summary>The top bar in a narrow window (<see cref="ToolbarLayout"/>): what gives way first, and that nothing goes below its minimum.</summary>
public static class ToolbarLayoutTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("top bar in a narrow window:");

        var wide = ToolbarLayout.Fit(2000);
        t.Equal("wide: search box at its usual width", ToolbarLayout.SearchWide, wide.SearchWidth);
        t.Equal("wide: volume at its usual width", ToolbarLayout.VolumeWide, wide.VolumeWidth);
        t.Equal("wide: Now Playing at its largest", ToolbarLayout.NowPlayingMax, wide.NowPlayingWidth);
        t.Equal("wider Now Playing: grows up to 640 on a wide window", 640.0, ToolbarLayout.NowPlayingMax);
        double roomFor620 = ToolbarLayout.SearchWide + ToolbarLayout.VolumeWide + 620;
        t.Equal("wider Now Playing: free room between 580 and 640 is used (620)", 620.0, ToolbarLayout.Fit(roomFor620).NowPlayingWidth);
        bool grows = true;
        double previous = 0;
        for (double room = ToolbarLayout.MinRoom; room <= 2000; room += 5)
        {
            var w = ToolbarLayout.Fit(room).NowPlayingWidth;
            if (w > ToolbarLayout.NowPlayingMax + 0.001) grows = false;
            if (w < previous - 0.001) grows = false;
            previous = w;
        }
        t.True("wider Now Playing: never past 640, never smaller with more room", grows);

        double justEnough = ToolbarLayout.SearchWide + ToolbarLayout.VolumeWide + ToolbarLayout.NowPlayingComfortable;
        var edge = ToolbarLayout.Fit(justEnough);
        t.True("just enough room: nothing changes",
            edge.SearchWidth == ToolbarLayout.SearchWide && edge.VolumeWidth == ToolbarLayout.VolumeWide);

        var a = ToolbarLayout.Fit(justEnough - 40);
        t.Equal("a little short: the search box shrinks first", ToolbarLayout.SearchWide - 40, a.SearchWidth);
        t.True("a little short: volume stays", a.VolumeWidth == ToolbarLayout.VolumeWide);
        t.Equal("a little short: Now Playing keeps its comfortable width", ToolbarLayout.NowPlayingComfortable, a.NowPlayingWidth);

        double searchSmallest = ToolbarLayout.SearchNarrow + ToolbarLayout.VolumeWide + ToolbarLayout.NowPlayingComfortable;
        var c = ToolbarLayout.Fit(searchSmallest - 20);
        t.True("shorter still: volume shortens, search stays at 150",
            c.SearchWidth == ToolbarLayout.SearchNarrow && c.VolumeWidth == ToolbarLayout.VolumeWide - 20);
        t.Equal("shorter still: Now Playing still comfortable", ToolbarLayout.NowPlayingComfortable, c.NowPlayingWidth);

        var d = ToolbarLayout.Fit(ToolbarLayout.MinRoom);
        t.True("at the minimum: everything at its smallest",
            d.SearchWidth == ToolbarLayout.SearchNarrow && d.VolumeWidth == ToolbarLayout.VolumeNarrow);
        t.Equal("at the minimum: Now Playing at its minimum (300)", ToolbarLayout.NowPlayingMin, d.NowPlayingWidth);
        t.True("Now Playing minimum fits artwork, title and time", ToolbarLayout.NowPlayingMin >= 300);

        bool adds = true, neverBelow = true, comfortableFirst = true;
        for (double room = 1400; room >= ToolbarLayout.MinRoom; room -= 3)
        {
            var f = ToolbarLayout.Fit(room);
            double used = f.SearchWidth + f.VolumeWidth + f.NowPlayingWidth;
            if (used > room + 0.001) adds = false;
            if (f.SearchWidth < ToolbarLayout.SearchNarrow || f.VolumeWidth < ToolbarLayout.VolumeNarrow || f.NowPlayingWidth < ToolbarLayout.NowPlayingMin - 0.001)
                neverBelow = false;
            if (f.NowPlayingWidth < ToolbarLayout.NowPlayingComfortable - 0.001 && f.VolumeWidth > ToolbarLayout.VolumeNarrow) comfortableFirst = false;
        }
        t.True("every width: the parts never need more than the room (no overlap)", adds);
        t.True("every width from the minimum up: nothing below its minimum", neverBelow);
        t.True("Now Playing only goes below its comfortable width once the others are at their smallest", comfortableFirst);

        var middle = ToolbarLayout.NowPlayingGaps(340, 310, 640);
        t.Equal("Now Playing in the window's middle: both sides take the same room", 340 + middle.Left, 310 + middle.Right);
        var other = ToolbarLayout.NowPlayingGaps(300, 330, 500);
        t.Equal("Now Playing in the window's middle: also with the wider controls on the right", 300 + other.Left, 330 + other.Right);
        var tight = ToolbarLayout.NowPlayingGaps(340, 250, ToolbarLayout.NowPlayingComfortable);
        t.True("narrow: no width given up for being in the middle", tight.Left == ToolbarLayout.NowPlayingGap && tight.Right == ToolbarLayout.NowPlayingGap);

        t.Equal("wide: full search hint", "Search library (Ctrl+F)", wide.SearchHint);
        t.Equal("narrow: short search hint (not cut off)", "Search (Ctrl+F)", d.SearchHint);

        var odd =ToolbarLayout.Fit(double.NaN);
        t.True("not measured yet: usual sizes", odd.SearchWidth == ToolbarLayout.SearchWide);
    }
}
