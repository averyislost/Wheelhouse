using System.Windows;
using System.Windows.Media;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.App.Controls;

/// <summary>The small bar visualizer in the Now Playing display. Bars jump up with the music and fall back smoothly.</summary>
public sealed class Visualizer : FrameworkElement
{
    public static readonly DependencyProperty PlayerProperty = DependencyProperty.Register(
        nameof(Player), typeof(IAudioPlayer), typeof(Visualizer), new PropertyMetadata(null));

    public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register(
        nameof(BarBrush), typeof(Brush), typeof(Visualizer), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BarCountProperty = DependencyProperty.Register(
        nameof(BarCount), typeof(int), typeof(Visualizer), new FrameworkPropertyMetadata(14, FrameworkPropertyMetadataOptions.AffectsRender));

    private float[] _bands = new float[14];
    private float[] _levels = new float[14];
    private TimeSpan _lastFrame;
    private bool _subscribed;

    public Visualizer()
    {
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
        IsVisibleChanged += (_, _) => { if (IsVisible) Subscribe(); else Unsubscribe(); };
    }

    public IAudioPlayer? Player
    {
        get => (IAudioPlayer?)GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    public Brush BarBrush
    {
        get => (Brush)GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    public int BarCount
    {
        get => (int)GetValue(BarCountProperty);
        set => SetValue(BarCountProperty, value);
    }

    private void Subscribe()
    {
        if (_subscribed || !IsVisible) return;
        _subscribed = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        var dt = (now - _lastFrame).TotalSeconds;
        if (dt < 1.0 / 40) return; // ~40 fps is plenty for 14 bars
        _lastFrame = now;
        dt = Math.Min(dt, 0.1);

        var n = Math.Max(1, BarCount);
        if (_bands.Length != n)
        {
            _bands = new float[n];
            _levels = new float[n];
        }

        Player?.GetSpectrum(_bands);
        var changed = false;
        for (var i = 0; i < n; i++)
        {
            var target = _bands[i];
            var level = _levels[i];
            // Fast attack, slow release.
            var next = target > level ? level + (target - level) * 0.6f : Math.Max(target, level - (float)(dt * 1.6));
            if (Math.Abs(next - level) > 0.002f) changed = true;
            _levels[i] = next;
        }
        if (changed) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var n = _levels.Length;
        if (n == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        const double gap = 2;
        var barWidth = Math.Max(1, (ActualWidth - gap * (n - 1)) / n);
        var brush = BarBrush;
        for (var i = 0; i < n; i++)
        {
            var h = Math.Max(2, _levels[i] * ActualHeight);
            var x = i * (barWidth + gap);
            dc.DrawRoundedRectangle(brush, null, new Rect(x, ActualHeight - h, barWidth, h), 1, 1);
        }
    }
}
