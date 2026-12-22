using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// The porthole visualizer, after Wheelhouse's icon: a metal ring with sound bars behind the glass. <see cref="IsBig"/> adds the
/// lip and the reflection. The metal is drawn once (OnRender); only the bars are drawn again as they move. Sizes: PortholeLayout.
/// Colours: the Porthole… theme keys (the glass and bars follow the accent).
/// </summary>
public sealed class Porthole : SpectrumElement
{
    private static DependencyProperty Paint(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(Porthole),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RimProperty = Paint(nameof(Rim));
    public static readonly DependencyProperty LipProperty = Paint(nameof(Lip));
    public static readonly DependencyProperty EdgeProperty = Paint(nameof(Edge));
    public static readonly DependencyProperty RivetProperty = Paint(nameof(Rivet));
    public static readonly DependencyProperty RivetEdgeProperty = Paint(nameof(RivetEdge));
    public static readonly DependencyProperty GlassProperty = Paint(nameof(Glass));
    public static readonly DependencyProperty BarsProperty = Paint(nameof(Bars));
    public static readonly DependencyProperty ShineProperty = Paint(nameof(Shine));

    public static readonly DependencyProperty IsBigProperty = DependencyProperty.Register(
        nameof(IsBig), typeof(bool), typeof(Porthole), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Only for the still bars: they rest while nothing plays.</summary>
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(Porthole), new PropertyMetadata(false, (d, _) => ((Porthole)d).DrawBars()));

    private readonly DrawingVisual _bars = new();
    private readonly DrawingVisual _shine = new();
    private PortholeFit? _fit;

    public Porthole()
    {
        AddVisualChild(_bars);
        AddVisualChild(_shine);
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
    }

    public Brush? Rim { get => (Brush?)GetValue(RimProperty); set => SetValue(RimProperty, value); }
    public Brush? Lip { get => (Brush?)GetValue(LipProperty); set => SetValue(LipProperty, value); }
    public Brush? Edge { get => (Brush?)GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public Brush? Rivet { get => (Brush?)GetValue(RivetProperty); set => SetValue(RivetProperty, value); }
    public Brush? RivetEdge { get => (Brush?)GetValue(RivetEdgeProperty); set => SetValue(RivetEdgeProperty, value); }
    public Brush? Glass { get => (Brush?)GetValue(GlassProperty); set => SetValue(GlassProperty, value); }
    public Brush? Bars { get => (Brush?)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    public Brush? Shine { get => (Brush?)GetValue(ShineProperty); set => SetValue(ShineProperty, value); }
    public bool IsBig { get => (bool)GetValue(IsBigProperty); set => SetValue(IsBigProperty, value); }
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _bars : _shine;

    protected override double FramesPerSecond => IsBig ? 65 : 40;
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
        _fit = PortholeLayout.Fit(ActualWidth, ActualHeight, Math.Max(1, BarCount), IsBig);
        if (_fit is { } fit)
        {
            var center = new Point(fit.CenterX, fit.CenterY);
            var thin = Math.Max(0.75, fit.Radius * 2 / 118);
            dc.DrawEllipse(Rim, Line(Edge, IsBig ? thin : 1), center, fit.Radius, fit.Radius);
            if (IsBig) dc.DrawEllipse(Lip, Line(Edge, thin * 0.75), center, fit.InnerRadius, fit.InnerRadius);
            dc.DrawEllipse(Glass, IsBig ? null : Line(Edge, 0.75), center, fit.GlassRadius, fit.GlassRadius);
            var rivetLine = Line(RivetEdge, thin * 0.75);
            foreach (var (x, y) in fit.Rivets) dc.DrawEllipse(Rivet, rivetLine, new Point(x, y), fit.RivetRadius, fit.RivetRadius);
        }
        DrawShine();
        DrawBars();
    }

    /// <summary>The soft light on the glass, over the bars.</summary>
    private void DrawShine()
    {
        using var dc = _shine.RenderOpen();
        if (!IsBig || _fit is not { } fit) return;
        var one = fit.Radius / 118;   // the icon's own measure
        var center = new Point(fit.CenterX - 24 * one, fit.CenterY - 46 * one);
        dc.PushTransform(new RotateTransform(-24, center.X, center.Y));
        dc.DrawEllipse(Shine, null, center, 52 * one, 23 * one);
        dc.Pop();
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
