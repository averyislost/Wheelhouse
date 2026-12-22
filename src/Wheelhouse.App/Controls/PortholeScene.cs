using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// The big porthole: a close-up of a ship's porthole with a night sea behind the glass and sea spray on it. Sizes, waves and drops are
/// <see cref="PortholeSceneLayout"/>, <see cref="NightSea"/> and <see cref="GlassDrops"/>; this only draws them. From back to front: the sky
/// (OnRender), the sea, the water on the glass, and the metal with a hole in it, which hides what is outside the glass, so nothing that
/// moves has to be clipped. Only the sea and the water are drawn again as they move. Colours: the Porthole… theme keys.
/// </summary>
public sealed class PortholeScene : SpectrumElement
{
    private static readonly List<(DependencyProperty Property, string Key)> Keys = [];

    private static DependencyProperty Paint(string key)
    {
        var property = DependencyProperty.Register(key + "Paint", typeof(Brush), typeof(PortholeScene),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((PortholeScene)d)._faded.Clear()));
        Keys.Add((property, key));
        return property;
    }

    private static readonly DependencyProperty Wall = Paint("PortholeWall"), Rim = Paint("PortholeRim"), Lip = Paint("PortholeLip"), Edge = Paint("PortholeEdge"),
        Rivet = Paint("PortholeRivet"), RivetEdge = Paint("PortholeRivetEdge"), Shine = Paint("PortholeShine"), Shade = Paint("PortholeShade"),
        Sky = Paint("PortholeSky"), Moon = Paint("PortholeMoon"), Glow = Paint("PortholeGlow"), Crest = Paint("PortholeCrest"), Water = Paint("PortholeWater"), WaterEdge = Paint("PortholeWaterEdge");
    private static readonly DependencyProperty[] Waves = [.. Enumerable.Range(1, NightSea.Layers).Select(i => Paint("PortholeWave" + i))];

    /// <summary>Whether a song is playing: without one the sea comes to rest and the drops stay where they are.</summary>
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(PortholeScene), new PropertyMetadata(false, (d, _) => ((PortholeScene)d).DrawStill()));

    private readonly DrawingVisual _sea = new(), _water = new(), _pace = new(), _front = new();
    private readonly NightSea _night = new(PortholeSceneLayout.Bars);
    private readonly GlassDrops _drops = new(Environment.TickCount);
    private readonly Dictionary<(DependencyProperty, int), Brush> _faded = [];
    private PortholeSceneFit? _fit;
    private bool _moving;

    public PortholeScene()
    {
        BarCount = PortholeSceneLayout.Bars;
        ClipToBounds = true;
        foreach (var (property, key) in Keys) SetResourceReference(property, key);
        AddVisualChild(_sea);
        AddVisualChild(_water);
        AddVisualChild(_pace);
        AddVisualChild(_front);
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
    }

    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    protected override int VisualChildrenCount => 4;
    protected override Visual GetVisualChild(int index) => index switch { 0 => _sea, 1 => _water, 2 => _pace, _ => _front };

    protected override double FramesPerSecond => 75;

    /// <summary>WPF stops following the screen's refresh after one that changes nothing (the next comes some 17 ms later: 43 frames a
    /// second at 360 Hz), so a refresh that is left out moves a dot behind the metal by a thousandth of a pixel, as SmoothScrolling does. Not at rest.</summary>
    protected override void Skipped()
    {
        if (_moving) _pace.Offset = new Vector(_pace.Offset.X == 0 ? 0.001 : 0, 0);
    }
    protected override bool Moves => SystemParameters.ClientAreaAnimation;
    protected override void LevelsChanged() { }

    private Brush? Of(DependencyProperty paint) => (Brush?)GetValue(paint);

    /// <summary>A colour at an opacity in twentieths, made once: cheaper than an opacity layer per shape.</summary>
    private Brush? Faded(DependencyProperty paint, double opacity)
    {
        var step = (int)Math.Round(Math.Clamp(opacity, 0, 1) * 20);
        if (_faded.TryGetValue((paint, step), out var known)) return known;
        if (Of(paint) is not { } full) return null;
        var brush = full.Clone();
        brush.Opacity = step / 20.0;
        brush.Freeze();
        return _faded[(paint, step)] = brush;
    }

    private static Pen? Line(Brush? brush, double thickness, PenLineCap cap = PenLineCap.Round)
    {
        if (brush is null) return null;
        var pen = new Pen(brush, thickness) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private void OnSystemSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        Dispatcher.BeginInvoke(() =>
        {
            Follow();
            DrawStill();
        });
    }

    /// <summary>With Windows' animation effects off nothing moves: one picture, drawn when something about it changes.</summary>
    private void DrawStill()
    {
        if (Moves) return;
        _night.Still(IsPlaying);
        DrawSea();
        DrawWater();
    }

    protected override void Frame(double seconds, bool changed)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _moving = _night.Step(Levels, IsPlaying, seconds);
        if (_moving) DrawSea();
        if (IsPlaying)
        {
            _drops.Step(seconds, _night.Beat);
            DrawWater();
        }
        Measure(seconds, start);
    }

    protected override void OnRender(DrawingContext dc)
    {
        _fit = PortholeSceneLayout.Fit(ActualWidth, ActualHeight);
        if (_fit is { } fit)
        {
            _drops.Resize(fit.Width / 2 / fit.Unit, fit.Height / 2 / fit.Unit);
            dc.DrawRectangle(Of(Sky), null, new Rect(0, 0, fit.Width, fit.Height));
        }
        if (!Moves) _night.Still(IsPlaying);
        using (var dot = _pace.RenderOpen()) dot.DrawRectangle(Of(Wall), null, new Rect(0, 0, 1, 1));
        DrawFront();
        DrawSea();
        DrawWater();
    }

    private void DrawFront()
    {
        using var dc = _front.RenderOpen();
        if (_fit is not { } fit) return;
        var (u, center) = (fit.Unit, new Point(fit.CenterX, fit.CenterY));

        // Light on the glass, and the shade under the song.
        dc.PushTransform(new RotateTransform(-17, fit.CenterX - 195 * u, fit.CenterY - 205 * fit.Tall));
        dc.DrawEllipse(Of(Shine), null, new Point(fit.CenterX - 195 * u, fit.CenterY - 205 * fit.Tall), 280 * u, 85 * fit.Tall);
        dc.Pop();
        var shade = Math.Min(fit.Height, fit.SongBottom - 190 * u);
        dc.DrawRectangle(Of(Shade), null, new Rect(0, Math.Max(0, shade), fit.Width, fit.Height - Math.Max(0, shade)));

        var hole = new EllipseGeometry(center, fit.GlassRadius, fit.GlassRadius);
        Geometry Around(Geometry shape)
        {
            var ring = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { shape, hole } };
            ring.Freeze();
            return ring;
        }
        dc.DrawGeometry(Of(Wall), null, Around(new RectangleGeometry(Rect.Union(new Rect(0, 0, fit.Width, fit.Height), hole.Bounds))));
        dc.DrawGeometry(Of(Rim), null, Around(new EllipseGeometry(center, fit.RingRadius, fit.RingRadius)));
        dc.DrawGeometry(Of(Lip), null, Around(new EllipseGeometry(center, fit.LipRadius, fit.LipRadius)));
        dc.DrawEllipse(null, Line(Of(Edge), 4 * u), center, fit.LipRadius, fit.LipRadius);
        dc.DrawEllipse(null, Line(Of(Edge), 2 * u), center, fit.GlassRadius, fit.GlassRadius);
        var bolt = Line(Of(RivetEdge), 2.5 * u);
        foreach (var (x, y) in fit.Bolts) dc.DrawEllipse(Of(Rivet), bolt, new Point(x, y), fit.BoltRadius, fit.BoltRadius);
    }

    private void DrawSea()
    {
        using var dc = _sea.RenderOpen();
        if (_fit is not { } fit) return;
        var (u, v, cx, cy) = (fit.Unit, fit.Tall, fit.CenterX, fit.CenterY);

        for (var i = 0; i < NightSea.Stars; i++)
        {
            var at = new Point(cx + (i * 197 % 1036 - 518) * u, cy + (i * 89 % 315 - 325) * v);
            var size = (1 + i % 3 * 0.5) * u;
            dc.DrawEllipse(Faded(Moon, _night.Star(i)), null, at, size, size);
        }

        var moon = new Point(cx + 155 * u, cy - 140 * v);
        var size0 = 44 * Math.Min(u, v);
        var glow = (130 + _night.Bass * 130) * Math.Min(u, v);
        dc.DrawEllipse(Of(Glow), null, moon, glow, glow);
        dc.DrawEllipse(Of(Moon), null, moon, size0, size0);

        var (left, right) = (Math.Max(0, cx - fit.GlassRadius) - 4, Math.Min(fit.Width, cx + fit.GlassRadius) + 4);
        var steps = (int)Math.Ceiling((right - left) / (8 * u));
        for (var layer = 0; layer < NightSea.Layers; layer++)
        {
            var points = new Point[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                var x = left + (right - left) * i / steps;
                points[i] = new Point(x, cy + _night.Height(layer, (x - cx) / u) * v);
            }
            var wave = new StreamGeometry();
            using (var g = wave.Open())
            {
                // Only the crest has a line, not the sides and the bottom.
                g.BeginFigure(points[0], true, true);
                g.PolyLineTo(points.AsSpan(1).ToArray(), true, true);
                g.LineTo(new Point(right, fit.Height), false, false);
                g.LineTo(new Point(left, fit.Height), false, false);
                g.LineTo(points[0], false, false);
            }
            wave.Freeze();
            dc.DrawGeometry(Of(Waves[layer]), Line(Faded(Crest, 0.55 - layer * 0.09), 2 * u), wave);
        }

        for (var i = 0; i < 9; i++)
            dc.DrawRectangle(Faded(Moon, 0.45), null, new Rect(moon.X + (_night.Glint(i) - 30 - i * 3) * u, cy + (20 + i * 20) * v, (60 + i * 6) * u, 2 * u));
    }

    private void DrawWater()
    {
        using var dc = _water.RenderOpen();
        if (_fit is not { } fit) return;
        dc.PushTransform(new MatrixTransform(fit.Unit, 0, 0, fit.Unit, fit.CenterX, fit.CenterY));
        foreach (var drop in _drops.Runners)
        {
            // Fading towards its old end, a few points at a time.
            for (var i = 0; i < drop.Trail.Count - 1; i += 5)
            {
                var piece = new StreamGeometry();
                using (var g = piece.Open())
                {
                    g.BeginFigure(new Point(drop.Trail[i].X, drop.Trail[i].Y), false, false);
                    for (var j = i + 1; j <= Math.Min(i + 5, drop.Trail.Count - 1); j++) g.LineTo(new Point(drop.Trail[j].X, drop.Trail[j].Y), true, true);
                }
                piece.Freeze();
                dc.DrawGeometry(null, Line(Faded(Crest, 0.05 + 0.2 * i / drop.Trail.Count), drop.Radius * 1.1, PenLineCap.Flat), piece);
            }
        }
        foreach (var bead in _drops.Beads)
        {
            var at = new Point(bead.X, bead.Y);
            dc.DrawEllipse(Faded(Water, bead.Shown), bead.Radius > 2.4 ? Line(Faded(WaterEdge, bead.Shown * 0.5), bead.Radius * 0.1) : null, at, bead.Radius, bead.Radius * bead.Stretch);
            if (bead.Radius > 2.4) dc.DrawEllipse(Faded(Moon, bead.Shown * 0.9), null, new Point(bead.X - bead.Radius * 0.32, bead.Y - bead.Radius * 0.38), bead.Radius * 0.2, bead.Radius * 0.28);
        }
        foreach (var drop in _drops.Runners.Where(d => !d.Gone))
        {
            var (x, y, r, tail) = (drop.X, drop.Y, drop.Radius, drop.Radius * 1.25 * (1.4 + Math.Min(0.5, drop.Speed / 400)));
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                g.BeginFigure(new Point(x, y - tail), true, true);
                g.BezierTo(new Point(x + r * 0.45, y - r * 0.9), new Point(x + r, y - r * 0.4), new Point(x + r, y + r * 0.15), true, true);
                g.ArcTo(new Point(x - r, y + r * 0.15), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                g.BezierTo(new Point(x - r, y - r * 0.4), new Point(x - r * 0.45, y - r * 0.9), new Point(x, y - tail), true, true);
            }
            shape.Freeze();
            dc.DrawGeometry(Of(Water), Line(Faded(WaterEdge, 0.5), r * 0.1), shape);
            dc.DrawEllipse(Faded(Moon, 0.9), null, new Point(x - r * 0.32, y - r * 0.38), r * 0.2, r * 0.28);
        }
        dc.Pop();
    }

#if DEBUG
    private readonly List<double> _frames = [];
    private double _drawing;
    private TimeSpan _processor;

    /// <summary>Debug builds, full screen trial: every 5 seconds how smoothly it runs, in the log.</summary>
    private void Measure(double seconds, long start)
    {
        if (Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_OPEN") != "porthole-full") return;
        _drawing += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _frames.Add(seconds);
        var total = _frames.Sum();
        if (total < 5) return;
        var used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        var dpi = VisualTreeHelper.GetDpi(this);
        Services.Log.Info(FormattableString.Invariant($"porthole {ActualWidth * dpi.DpiScaleX:0}x{ActualHeight * dpi.DpiScaleY:0} tier {RenderCapability.Tier >> 16}: {_frames.Count / total:0.0} fps, slowest {_frames.Max() * 1000:0.0} ms, over 25 ms: {_frames.Count(f => f > 0.025)}, drawing {_drawing / _frames.Count:0.00} ms a frame, processor {(used - _processor).TotalSeconds / total * 100:0}% of one core"));
        _frames.Clear();
        (_drawing, _processor) = (0, used);
    }
#else
    private static void Measure(double seconds, long start) { }
#endif
}
