using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>
/// One line of text for the Now Playing display. Centred when it fits. When it doesn't, it slowly scrolls sideways
/// (rest, scroll until the end shows, rest, scroll back) as long as Windows animations are on
/// (<see cref="SystemParameters.ClientAreaAnimation"/>, "Animation effects" in Windows settings); with them off it is
/// cut off with "…" as before. When and how it scrolls is <see cref="NowPlayingDisplay"/>'s rule.
/// </summary>
public sealed class MarqueeText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MarqueeText), new FrameworkPropertyMetadata("", (d, e) => ((MarqueeText)d)._text.Text = (string?)e.NewValue ?? ""));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(MarqueeText));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(MarqueeText));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(MarqueeText));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TranslateTransform _shift = new();
    private bool _scrolling;
    private (double Text, double Room) _animatedFor = (-1, -1);

    public MarqueeText()
    {
        ClipToBounds = true;
        _text.RenderTransform = _shift;
        AddVisualChild(_text);
        AddLogicalChild(_text);
        // Hidden or collapsed (itself or a parent): stop now. A collapsed element isn't arranged again, so waiting for
        // ArrangeOverride would leave the animation running. Shown again: arranging starts it if it's still needed.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) InvalidateArrange();
            else StopScrolling();
        };
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) =>
        {
            Detach();
            StopScrolling();
        };
    }

    private bool _attached;
    private Window? _window;

    // Loaded can come more than once without Unloaded in between (e.g. a template re-applied): subscribe only once,
    // since SystemParameters.StaticPropertyChanged is static and would keep this control alive.
    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        SystemParameters.StaticPropertyChanged += OnSystemSettingChanged;
        _window = Window.GetWindow(this);
        if (_window is not null) _window.StateChanged += OnWindowStateChanged;
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        SystemParameters.StaticPropertyChanged -= OnSystemSettingChanged;
        if (_window is not null) _window.StateChanged -= OnWindowStateChanged;
        _window = null;
    }

    private bool IsMinimized => _window?.WindowState == WindowState.Minimized;

    /// <summary>Minimised: nothing to see, so stop; restored: start again from the beginning.</summary>
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (IsMinimized) StopScrolling();
        else InvalidateArrange();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _text;
    protected override System.Collections.IEnumerator LogicalChildren => new[] { _text }.GetEnumerator();

    /// <summary>The text's natural width (one line, nothing cut off).</summary>
    private double _textWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        _text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _textWidth = _text.DesiredSize.Width;
        var width = double.IsFinite(availableSize.Width) ? Math.Min(_textWidth, availableSize.Width) : _textWidth;
        return new Size(width, _text.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var room = finalSize.Width;
        var scroll = NowPlayingDisplay.ShouldScroll(_textWidth, room, IsVisible && !IsMinimized && SystemParameters.ClientAreaAnimation);
        if (scroll)
        {
            // Full width from the left edge; the animation moves it.
            _text.Arrange(new Rect(0, 0, _textWidth, finalSize.Height));
            StartScrolling(_textWidth, room);
        }
        else
        {
            StopScrolling();
            var width = Math.Min(_textWidth, room);   // too long: cut off with "…"
            _text.Arrange(new Rect((room - width) / 2, 0, width, finalSize.Height));
        }
        return finalSize;
    }

    private void StartScrolling(double textWidth, double room)
    {
        if (_scrolling && Math.Abs(_animatedFor.Text - textWidth) < 0.5 && Math.Abs(_animatedFor.Room - room) < 0.5) return;
        _scrolling = true;
        _animatedFor = (textWidth, room);
        var steps = NowPlayingDisplay.MarqueeSteps(textWidth, room);
        var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (at, offset) in steps)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(offset, KeyTime.FromTimeSpan(at), new SineEase { EasingMode = EasingMode.EaseInOut }));
        Timeline.SetDesiredFrameRate(animation, 30);   // slow text: 30 frames a second is smooth and costs half as much
        _shift.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void StopScrolling()
    {
        if (!_scrolling) return;
        _scrolling = false;
        _animatedFor = (-1, -1);
        _shift.BeginAnimation(TranslateTransform.XProperty, null);
        _shift.X = 0;
    }

    /// <summary>Text changes restart the scroll from the start (a new song's title begins at its first letter).</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TextProperty)
        {
            StopScrolling();
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    private void OnSystemSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Dispatcher.BeginInvoke(() => InvalidateArrange());
    }
}
