using System.Windows;
using System.Windows.Media;

namespace Wheelhouse.App.Controls;

/// <summary>The small bar visualizer in the Now Playing display. Bars jump up with the music and fall back smoothly.</summary>
public sealed class Visualizer : SpectrumElement
{
    public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register(
        nameof(BarBrush), typeof(Brush), typeof(Visualizer), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush BarBrush
    {
        get => (Brush)GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    protected override void LevelsChanged() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        var n = Levels.Length;
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        const double gap = 2;
        var barWidth = Math.Max(1, (ActualWidth - gap * (n - 1)) / n);
        var brush = BarBrush;
        for (var i = 0; i < n; i++)
        {
            var h = Math.Max(2, Levels[i] * ActualHeight);
            var x = i * (barWidth + gap);
            dc.DrawRoundedRectangle(brush, null, new Rect(x, ActualHeight - h, barWidth, h), 1, 1);
        }
    }
}
