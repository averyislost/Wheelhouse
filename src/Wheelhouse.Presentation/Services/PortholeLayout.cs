namespace Wheelhouse.Presentation.Services;

/// <param name="Middle">The line across the middle of the glass: the bar grows from it up and down alike, as in the icon.</param>
/// <param name="Reach">The furthest it can go each way, still behind the glass.</param>
public readonly record struct PortholeBar(double X, double Width, double Middle, double Reach);

/// <summary>Where everything in a porthole goes, in WPF pixels.</summary>
/// <param name="Radius">The metal ring's outer edge.</param>
public sealed record PortholeFit(double CenterX, double CenterY, double Radius, double GlassRadius, double RivetRadius,
    IReadOnlyList<(double X, double Y)> Rivets, IReadOnlyList<PortholeBar> Bars);

/// <summary>The porthole visualizer's sizes, after Wheelhouse's icon (the big one is PortholeSceneLayout). It has a narrower ring than the icon, for more
/// glass, and its rivets are a little larger so they can still be seen. The bars are
/// centred on the middle of the glass, and none can reach the ring.</summary>
public static class PortholeLayout
{
    public const int SmallBars = 7;
    private const double SideRoom = 0.80, EndRoom = 0.90;

    public static PortholeFit? Fit(double width, double height, int bars)
    {
        var size = Math.Min(width, height);
        if (!double.IsFinite(size) || size < 12 || bars < 1) return null;
        var (cx, cy, r) = (width / 2, height / 2, size / 2 - 1);
        var glass = r * 0.77;
        var (rivetAt, rivet) = ((r + glass) / 2, r * 0.08);
        var rivets = new List<(double, double)>();
        for (var i = 0; i < 8; i++)
        {
            var angle = Math.PI / 8 + i * Math.PI / 4;
            rivets.Add((cx + Math.Cos(angle) * rivetAt, cy + Math.Sin(angle) * rivetAt));
        }

        var list = new List<PortholeBar>(bars);
        var room = glass * SideRoom * 2;
        var pitch = room / bars;
        var barWidth = pitch * 0.68;
        for (var i = 0; i < bars; i++)
        {
            var x = cx - room / 2 + i * pitch + (pitch - barWidth) / 2;
            var far = Math.Max(Math.Abs(x - cx), Math.Abs(x + barWidth - cx));
            list.Add(new PortholeBar(x, barWidth, cy, Math.Sqrt(Math.Max(0, glass * glass - far * far)) * EndRoom));
        }
        return new PortholeFit(cx, cy, r, glass, rivet, rivets, list);
    }

    /// <summary>How far a bar goes above and below the middle at a level of 0 to 1; at rest it is a dot.</summary>
    public static double HalfOf(PortholeBar bar, float level) => Math.Max(bar.Width / 2, bar.Reach * Math.Clamp(level, 0, 1));
}

/// <summary>The glass and the bars, made from the accent colour, never from the display colour (averyislost); the same in both themes, because the
/// glass is always dark. Sky, waves (the furthest first), crest, moon and water are the big porthole's.</summary>
public sealed record PortholeColors(string GlassTop, string GlassBottom, string BarTop, string BarBottom,
    string SkyTop, string SkyMiddle, string SkyBottom, string Wave1, string Wave2, string Wave3, string Wave4, string Wave5,
    string Crest, string Moon, string WaterDark, string WaterMiddle, string WaterLight)
{
    /// <summary>The waves' colours, the furthest first.</summary>
    public IReadOnlyList<string> Waves => [Wave1, Wave2, Wave3, Wave4, Wave5];

    public static PortholeColors For(string? accent)
    {
        var deep = AccentPalette.Get(accent, dark: false).Accent;
        var bright = AccentPalette.Get(accent, dark: true).AccentInk;
        return new(AccentPalette.Mix(deep, "#000000", 0.42), AccentPalette.Mix(deep, "#05080C", 0.82), AccentPalette.Mix(bright, "#FFFFFF", 0.6), bright,
            Night(0.38), Night(0.66), Night(0.86), AccentPalette.Mix(deep, bright, 0.22), Night(0.20), Night(0.42), Night(0.62), Night(0.78),
            AccentPalette.Mix(bright, "#FFFFFF", 0.55), AccentPalette.Mix(bright, "#FFFFFF", 0.85),
            Night(0.88), Night(0.15), AccentPalette.Mix(bright, "#FFFFFF", 0.7));

        string Night(double share) => AccentPalette.Mix(deep, "#05080C", share);
    }
}
