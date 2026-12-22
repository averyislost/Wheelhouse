namespace Wheelhouse.Presentation.Services;

/// <summary>Where everything in the big porthole goes, in WPF pixels.</summary>
/// <param name="Unit">Pixels in one unit of the drawing: the glass has a radius of 518 units at any size.</param>
/// <param name="Tall">Pixels in one unit up and down for the sky and sea, which fit the height that can be seen.</param>
/// <param name="SongX">The left of the cover (or of the text, without one).</param>
/// <param name="SongBottom">The bottom of the cover and of the text beside it.</param>
public sealed record PortholeSceneFit(double Width, double Height, double Unit, double Tall, double CenterX, double CenterY,
    double GlassRadius, double LipRadius, double RingRadius, double BoltRadius, IReadOnlyList<(double X, double Y)> Bolts,
    double SongX, double SongBottom, double SongWidth, double CoverSize)
{
    public bool ShowsCover => CoverSize > 0;
}

/// <summary>The big porthole's sizes: a porthole seen from close by, larger than the page, so the page's edges cut it off. A wide page
/// loses its top and bottom, a tall one its sides.</summary>
public static class PortholeSceneLayout
{
    /// <summary>The drawing's own measures, for a page of 1150 by 650.</summary>
    public const double Longer = 1150, Glass = 518, Lip = 540, Ring = 622, Bolt = 13, BoltsAt = 566;
    public const int BoltCount = 24;
    /// <summary>How many bands of the music move the sea.</summary>
    public const int Bars = 56;
    /// <summary>A narrower page leaves out the cover, so the title has room.</summary>
    public const double CoverFrom = 700;
    private const double HalfHeight = 325;

    public static PortholeSceneFit? Fit(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || Math.Min(width, height) < 40) return null;
        var unit = Math.Max(width, height) / Longer;
        var (cx, cy, glass) = (width / 2, height / 2, Glass * unit);
        var bolts = new List<(double, double)>(BoltCount);
        for (var i = 0; i < BoltCount; i++)
        {
            var angle = (i + 0.5) / BoltCount * Math.Tau;
            bolts.Add((cx + Math.Cos(angle) * BoltsAt * unit, cy + Math.Sin(angle) * BoltsAt * unit));
        }

        // The song: low on the glass, but where the glass is still wide enough, and never past its edge or the page's.
        var bottom = Math.Min(height - 36 * unit, cy + glass * 0.8);
        var half = Math.Min(Math.Sqrt(glass * glass - (bottom - cy) * (bottom - cy)), width / 2) - 24 * unit;
        var x = cx - Math.Min(half, 285 * unit);
        var cover = width >= CoverFrom ? Math.Clamp(74 * unit, 56, 128) : 0;
        return new PortholeSceneFit(width, height, unit, Math.Min(height / 2, glass) / HalfHeight, cx, cy, glass, Lip * unit, Ring * unit,
            Bolt * unit, bolts, x, bottom, cx + half - x, cover);
    }
}
