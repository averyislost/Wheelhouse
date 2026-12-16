namespace Wheelhouse.Presentation.Services;

/// <summary>A panel opening or closing: of its rows (<paramref name="First"/>, <paramref name="Count"/>) only the top
/// <paramref name="Shown"/> pixels take up room now.</summary>
public readonly record struct RowSlide(int First, int Count, double Shown);

/// <summary>A row on screen: where its top is in the window, and how much of its height shows.</summary>
public readonly record struct PlacedRow(int Index, double Top, double Visible);

/// <summary>Where every row is. Heights are known, so this is exact however long the page is.</summary>
public sealed class RowOffsets
{
    /// <summary>How much of a panel must show after it opens: its title and two or three songs.</summary>
    public const double PanelStart = 160;

    private readonly double[] _top;

    public RowOffsets(IReadOnlyList<PageRow> rows)
    {
        _top = new double[rows.Count + 1];
        for (var i = 0; i < rows.Count; i++) _top[i + 1] = _top[i] + rows[i].Height;
    }

    public int Count => _top.Length - 1;
    public double TopOf(int row) => _top[row];
    public double HeightOf(int first, int count) => _top[first + count] - _top[first];

    /// <summary>What a running slide hides.</summary>
    private double Hidden(RowSlide? slide) => slide is { } s ? Math.Max(0, HeightOf(s.First, s.Count) - s.Shown) : 0;

    public double Total(RowSlide? slide) => _top[^1] - Hidden(slide);

    /// <summary>The rows in the window, from the top.</summary>
    public IEnumerable<PlacedRow> OnScreen(double offset, double view, RowSlide? slide)
    {
        var bottom = offset + view;
        if (slide is not { } s)
        {
            for (var i = FirstBelow(offset); i < Count && _top[i] < bottom; i++) yield return new(i, _top[i] - offset, _top[i + 1] - _top[i]);
            yield break;
        }
        var edge = _top[s.First] + s.Shown;   // the panel is cut off here; the rows after it start here
        var after = s.First + s.Count;
        for (var i = FirstBelow(offset); i < after && _top[i] < bottom; i++)
        {
            var visible = _top[i + 1] - _top[i];
            if (i >= s.First) visible = Math.Min(visible, edge - _top[i]);
            if (visible <= 0) break;
            if (_top[i] + visible > offset) yield return new(i, _top[i] - offset, visible);
        }
        var hidden = Hidden(slide);
        for (var i = Math.Max(after, FirstBelow(offset + hidden)); i < Count && _top[i] - hidden < bottom; i++)
            yield return new(i, _top[i] - hidden - offset, _top[i + 1] - _top[i]);
    }

    /// <summary>The first row whose bottom is below <paramref name="y"/> (the count when none is).</summary>
    private int FirstBelow(double y)
    {
        int low = 0, high = Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (_top[mid + 1] > y) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    // ---------- Scrolling ----------

    /// <summary>The offset that leaves a row where it was on screen after rows above it came or went.</summary>
    public static double KeepInPlace(double oldTop, double oldOffset, double newTop) => Math.Max(0, newTop - (oldTop - oldOffset));

    /// <summary>The offset that shows the start of a panel that just opened, without scrolling its tile away.</summary>
    public static double ShowPanel(double offset, double view, double tileTop, double panelTop, double panelHeight)
    {
        var wanted = panelTop + Math.Min(panelHeight, PanelStart) - view;
        return wanted <= offset ? offset : Math.Max(offset, Math.Min(wanted, tileTop));
    }

    /// <summary>The smallest scroll that shows a whole row.</summary>
    public static double ShowRow(double offset, double view, double top, double height) =>
        top < offset ? top : top + height > offset + view ? top + height - view : offset;
}
