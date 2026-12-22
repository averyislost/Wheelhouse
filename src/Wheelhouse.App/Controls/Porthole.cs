using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// The porthole visualizer, after Wheelhouse's icon: a metal ring with sound bars behind the glass, small enough for Now
/// Playing (the big one is <see cref="PortholeScene"/>). The metal is drawn once (OnRender); only the bars are drawn again as they move. Sizes: PortholeLayout.
/// Colours: the Porthole… theme keys (the glass and bars follow the accent).
/// </summary>
public sealed class Porthole : SpectrumElement
{
    private static DependencyProperty Paint(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(Porthole),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RimProperty = Paint(nameof(Rim));
    public static readonly DependencyProperty EdgeProperty = Paint(nameof(Edge));
    public static readonly DependencyProperty RivetProperty = Paint(nameof(Rivet));
    public static readonly DependencyProperty RivetEdgeProperty = Paint(nameof(RivetEdge));
    public static readonly DependencyProperty GlassProperty = Paint(nameof(Glass));
    public static readonly DependencyProperty BarsProperty = Paint(nameof(Bars));

    /// <summary>Only for the still bars: they rest while nothing plays.</summary>
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(Porthole), new PropertyMetadata(false, (d, _) => ((Porthole)d).DrawBars()));

    private readonly DrawingVisual _bars = new();
    private PortholeFit? _fit;

    public Porthole()
    {
        AddVisualChild(_bars);
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
    }

    public Brush? Rim { get => (Brush?)GetValue(RimProperty); set => SetValue(RimProperty, value); }
    public Brush? Edge { get => (Brush?)GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public Brush? Rivet { get => (Brush?)GetValue(RivetProperty); set => SetValue(RivetProperty, value); }
    public Brush? RivetEdge { get => (Brush?)GetValue(RivetEdgeProperty); set => SetValue(RivetEdgeProperty, value); }
    public Brush? Glass { get => (Brush?)GetValue(GlassProperty); set => SetValue(GlassProperty, value); }
    public Brush? Bars { get => (Brush?)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _bars;

    /// <summary>With Windows' animation effects off the bars stand still.</summary>
    protected override bool Moves => SystemParameters.ClientAreaAnimation;
    protected override void LevelsChanged() => DrawBars();

    private void OnSystemSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        Dispatcher.BeginInvoke(() =>
        {
            Follow();
            DrawBars();
        });
    }

    private Pen? Line(Brush? brush, double thickness)
    {
        if (brush is null) return null;
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        _fit = PortholeLayout.Fit(ActualWidth, ActualHeight, Math.Max(1, BarCount));
        if (_fit is { } fit)
        {
            var center = new Point(fit.CenterX, fit.CenterY);
            var thin = Math.Max(0.75, fit.Radius * 2 / 118);
            dc.DrawEllipse(Rim, Line(Edge, 1), center, fit.Radius, fit.Radius);
            dc.DrawEllipse(Glass, Line(Edge, 0.75), center, fit.GlassRadius, fit.GlassRadius);
            var rivetLine = Line(RivetEdge, thin * 0.75);
            foreach (var (x, y) in fit.Rivets) dc.DrawEllipse(Rivet, rivetLine, new Point(x, y), fit.RivetRadius, fit.RivetRadius);
        }
        DrawBars();
    }

    private void DrawBars()
    {
        using var dc = _bars.RenderOpen();
        if (_fit is not { } fit) return;
        var levels = Moves ? Levels : IsPlaying ? BarMotion.Still(fit.Bars.Count) : [];
        for (var i = 0; i < fit.Bars.Count; i++)
        {
            var bar = fit.Bars[i];
            var half = PortholeLayout.HalfOf(bar, i < levels.Length ? levels[i] : 0);
            dc.DrawRoundedRectangle(Bars, null, new Rect(bar.X, bar.Middle - half, bar.Width, half * 2), bar.Width / 2, bar.Width / 2);
        }
    }
}
