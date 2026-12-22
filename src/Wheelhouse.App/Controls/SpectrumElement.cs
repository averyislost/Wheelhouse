using System.Windows;
using System.Windows.Media;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>What the bar visualizer and the porthole share: the music's levels, asked for only while the control can be seen.</summary>
public abstract class SpectrumElement : FrameworkElement
{
    public static readonly DependencyProperty PlayerProperty = DependencyProperty.Register(
        nameof(Player), typeof(IAudioPlayer), typeof(SpectrumElement), new PropertyMetadata(null));

    public static readonly DependencyProperty BarCountProperty = DependencyProperty.Register(
        nameof(BarCount), typeof(int), typeof(SpectrumElement), new FrameworkPropertyMetadata(14, FrameworkPropertyMetadataOptions.AffectsRender));

    private float[] _bands = new float[14];
    private BarMotion _motion = new(14);
    private TimeSpan _lastFrame;
    private bool _subscribed;
    private Window? _window;

    protected SpectrumElement()
    {
        Loaded += (_, _) =>
        {
            if (_window is not null) _window.StateChanged -= OnWindowStateChanged;
            _window = Window.GetWindow(this);
            if (_window is not null) _window.StateChanged += OnWindowStateChanged;
            Follow();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null) _window.StateChanged -= OnWindowStateChanged;
            _window = null;
            Unsubscribe();
        };
        IsVisibleChanged += (_, _) => Follow();
    }

    public IAudioPlayer? Player
    {
        get => (IAudioPlayer?)GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    public int BarCount
    {
        get => (int)GetValue(BarCountProperty);
        set => SetValue(BarCountProperty, value);
    }

    /// <summary>The bars now, each 0 to 1.</summary>
    protected float[] Levels => _motion.Levels;

    /// <summary>About this many frames a second.</summary>
    protected virtual double FramesPerSecond => 40;

    /// <summary>False = no movement: nothing is asked of the player.</summary>
    protected virtual bool Moves => true;

    protected abstract void LevelsChanged();

    /// <summary>Every frame while it can be seen; <paramref name="changed"/> = the bars moved.</summary>
    protected virtual void Frame(double seconds, bool changed)
    {
        if (changed) LevelsChanged();
    }

    /// <summary>A refresh of the screen that is left out, because the last frame was too short ago.</summary>
    protected virtual void Skipped() { }

    private void OnWindowStateChanged(object? sender, EventArgs e) => Follow();

    /// <summary>Starts or stops following the music.</summary>
    protected void Follow()
    {
        if (!IsLoaded || !IsVisible || _window?.WindowState == WindowState.Minimized || !Moves)
        {
            Unsubscribe();
            return;
        }
        if (_subscribed) return;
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
        var seconds = (now - _lastFrame).TotalSeconds;
        if (seconds < 1 / FramesPerSecond)
        {
            Skipped();
            return;
        }
        _lastFrame = now;

        var n = Math.Max(1, BarCount);
        if (_bands.Length != n)
        {
            _bands = new float[n];
            _motion = new BarMotion(n);
        }
        Player?.GetSpectrum(_bands);
        Frame(seconds, _motion.Step(_bands, seconds));
    }
}
