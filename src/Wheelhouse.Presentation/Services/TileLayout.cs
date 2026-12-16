namespace Wheelhouse.Presentation.Services;

/// <summary>How many tiles fit next to each other, and how wide each is.</summary>
public readonly record struct TileLayout(int Columns, double TileWidth, double Gap, double Side)
{
    /// <summary>A page's own tiles.</summary>
    public static TileLayout Page(double width) => For(width, 148, 216, 20, 24);

    /// <summary>The album covers inside an artist's panel.</summary>
    public static TileLayout Panel(double width) => For(width, 116, 156, 16, 44);

    private static TileLayout For(double width, double smallest, double largest, double gap, double side)
    {
        var room = Math.Max(smallest, width - 2 * side);
        var columns = Math.Max(1, (int)((room + gap) / (smallest + gap)));
        var tile = Math.Min(largest, Math.Floor((room - (columns - 1) * gap) / columns));
        return new TileLayout(columns, tile, gap, side);
    }

    public double LeftOf(int column) => Side + column * (TileWidth + Gap);
}
