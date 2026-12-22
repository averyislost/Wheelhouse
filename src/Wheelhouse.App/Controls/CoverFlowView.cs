using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Controls;

/// <summary>
/// Cover Flow: album covers on a dark stage, the selected one facing you and the others tilted away on
/// either side, with soft reflections. Only the covers near the center exist at any moment, so it stays
/// smooth with thousands of albums. Scroll with the mouse wheel, arrow keys, or by clicking a cover.
/// </summary>
public sealed class CoverFlowView : FrameworkElement
{
    private const int VisibleEachSide = 7;
    private const double CoverRatio = 0.62;   // cover size relative to the control height
    private const double SideGapRatio = 0.62; // distance from the center to the first side cover, in cover widths
    private const double SpacingRatio = 0.26; // distance between side covers, in cover widths

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IList), typeof(CoverFlowView), new PropertyMetadata(null, (d, _) => ((CoverFlowView)d).OnItemsChanged()));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(CoverFlowView),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((CoverFlowView)d).OnSelectedIndexChanged((int)e.NewValue)));

    public static readonly DependencyProperty PlayCommandProperty = DependencyProperty.Register(
        nameof(PlayCommand), typeof(ICommand), typeof(CoverFlowView), new PropertyMetadata(null));

    private readonly Canvas _stage = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Dictionary<int, CoverVisual> _realized = new();
    private double _position;   // animated, fractional
    private double _target;
    private Size _size;          // what we were last arranged to: ActualWidth/Height still hold the old size during ArrangeOverride
    private bool _animating;
    private TimeSpan _lastFrame;

    public CoverFlowView()
    {
        AddVisualChild(_stage);
        AddLogicalChild(_stage);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Unloaded += (_, _) => StopAnimation();
    }

    public IList? ItemsSource
    {
        get => (IList?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public ICommand? PlayCommand
    {
        get => (ICommand?)GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }

    private int Count => ItemsSource?.Count ?? 0;

    // ---------- Visual tree plumbing ----------

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _stage;

    protected override Size MeasureOverride(Size availableSize)
    {
        _stage.Measure(availableSize);
        return new Size(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width,
                        double.IsInfinity(availableSize.Height) ? 260 : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _stage.Arrange(new Rect(finalSize));
        _size = finalSize;
        Layout();
        return finalSize;
    }

    // ---------- Data ----------

    private void OnItemsChanged()
    {
        foreach (var v in _realized.Values) _stage.Children.Remove(v);
        _realized.Clear();
        _position = _target = Math.Clamp(SelectedIndex, 0, Math.Max(0, Count - 1));
        Layout();
    }

    private void OnSelectedIndexChanged(int index)
    {
        if (Count == 0) return;
        index = Math.Clamp(index, 0, Count - 1);
        if (Math.Abs(index - _target) < 0.001) return;
        if (!IsVisible)   // about to be shown: it opens on that album instead of sliding there
        {
            StopAnimation();
            _position = _target = index;
            Layout();
            return;
        }
        // Big jumps (e.g. dragging the scrubber across hundreds of albums) skip most of the travel.
        if (Math.Abs(index - _position) > 12) _position = index - Math.Sign(index - _position) * 6;
        _target = index;
        StartAnimation();
    }

    private void MoveTo(int index)
    {
        if (Count == 0) return;
        index = Math.Clamp(index, 0, Count - 1);
        SelectedIndex = index; // pushes to the view model through the two-way binding
        _target = index;
        StartAnimation();
    }

    // ---------- Input ----------

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var steps = e.Delta > 0 ? -1 : 1;
        MoveTo((int)Math.Round(_target) + steps);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left:
                MoveTo((int)Math.Round(_target) - 1);
                e.Handled = true;
                break;
            case Key.Right:
                MoveTo((int)Math.Round(_target) + 1);
                e.Handled = true;
                break;
            case Key.Home:
                MoveTo(0);
                e.Handled = true;
                break;
            case Key.End:
                MoveTo(Count - 1);
                e.Handled = true;
                break;
            case Key.Enter:
                PlayCenter();
                e.Handled = true;
                break;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (e.OriginalSource is DependencyObject source && FindCover(source) is { } cover)
        {
            if (cover.Index == (int)Math.Round(_target))
            {
                if (e.ClickCount == 2) PlayCenter();
            }
            else
            {
                MoveTo(cover.Index);
            }
            e.Handled = true;
        }
    }

    private void PlayCenter()
    {
        var items = ItemsSource;
        var i = (int)Math.Round(_target);
        if (items is null || i < 0 || i >= items.Count) return;
        var album = items[i];
        if (PlayCommand?.CanExecute(album) == true) PlayCommand.Execute(album);
    }

    /// <summary>
    /// The album a right-click was on (<paramref name="originalSource"/> from the event), or the center album when it
    /// wasn't on a cover (e.g. the menu key). Null when there are no albums.
    /// </summary>
    public object? ItemAt(object? originalSource)
    {
        var items = ItemsSource;
        if (items is null || items.Count == 0) return null;
        var i = originalSource is Visual v && FindCover(v) is { } cover ? cover.Index : (int)Math.Round(_target);
        return i >= 0 && i < items.Count ? items[i] : null;
    }

    /// <summary>The album whose cover <paramref name="originalSource"/> is on, or null when it isn't on a cover (drags).</summary>
    public object? CoverAt(object? originalSource)
    {
        var items = ItemsSource;
        if (items is null || originalSource is not Visual v || FindCover(v) is not { } cover) return null;
        return cover.Index >= 0 && cover.Index < items.Count ? items[cover.Index] : null;
    }

    private static CoverVisual? FindCover(DependencyObject d)
    {
        while (d is not null)
        {
            if (d is CoverVisual c) return c;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    // ---------- Animation ----------

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        var dt = _lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.05);
        _lastFrame = now;

        // Ease toward the target: quick at first, settling gently.
        var diff = _target - _position;
        _position += diff * Math.Min(1, dt * 11);
        if (Math.Abs(_target - _position) < 0.002)
        {
            _position = _target;
            StopAnimation();
        }
        Layout();
    }

    // ---------- Layout ----------

    private void Layout()
    {
        var items = ItemsSource;
        var width = _size.Width;
        var height = _size.Height;
        if (items is null || items.Count == 0 || width <= 0 || height <= 0)
        {
            foreach (var v in _realized.Values) _stage.Children.Remove(v);
            _realized.Clear();
            return;
        }

        var size = Math.Max(60, height * CoverRatio);
        var centerX = width / 2;
        var top = height * 0.07;
        var first = Math.Max(0, (int)Math.Floor(_position) - VisibleEachSide);
        var last = Math.Min(items.Count - 1, (int)Math.Ceiling(_position) + VisibleEachSide);

        // Remove covers that scrolled out of range.
        foreach (var gone in _realized.Keys.Where(i => i < first || i > last).ToList())
        {
            _stage.Children.Remove(_realized[gone]);
            _realized.Remove(gone);
        }

        for (var i = first; i <= last; i++)
        {
            if (!_realized.TryGetValue(i, out var cover))
            {
                cover = new CoverVisual(i, items[i] as AlbumViewModel, size);
                _realized[i] = cover;
                _stage.Children.Add(cover);
            }
            cover.SetSize(size);

            var offset = i - _position;           // 0 = center, negative = left
            var dist = Math.Abs(offset);
            var side = Math.Sign(offset);
            var t = Math.Min(1, dist);            // 0..1 blend from "facing you" to "tilted"

            var x = dist < 1
                ? offset * size * SideGapRatio
                : side * (size * SideGapRatio + (dist - 1) * size * SpacingRatio);
            var tilt = t;
            var scaleX = 1 - 0.55 * tilt;         // narrower when turned away
            var scale = 1 - 0.14 * tilt;          // a little further back
            var skew = side * 10 * tilt;          // edges slant, suggesting perspective

            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(scaleX * scale, scale, size / 2, size / 2));
            tg.Children.Add(new SkewTransform(0, skew, size / 2, size / 2));
            tg.Children.Add(new TranslateTransform(centerX - size / 2 + x, top + size * 0.07 * tilt));
            cover.RenderTransform = tg;
            cover.Opacity = dist > VisibleEachSide - 1 ? Math.Max(0, VisibleEachSide - dist) : 1;
            cover.Shade = 0.45 * tilt;
            Panel.SetZIndex(cover, 1000 - (int)Math.Round(dist * 10));
        }
    }

    /// <summary>One cover: artwork (or initials), a dimming layer for tilted covers, and a reflection.</summary>
    private sealed class CoverVisual : Grid
    {
        private readonly Border _frame;
        private readonly Border _shade;
        private readonly Border _reflection;

        public CoverVisual(int index, AlbumViewModel? album, double size)
        {
            Index = index;
            Width = size;
            Height = size * 1.45;
            Cursor = Cursors.Hand;
            ToolTip = album is null ? null : $"{album.Title}\n{album.Artist}";

            var placeholder = new Border
            {
                Background = PlaceholderBrush(album?.Title ?? ""),
                Child = new TextBlock
                {
                    Text = album?.Initials ?? "♪",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                    FontSize = size * 0.22,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(size * 0.08),
                    VerticalAlignment = VerticalAlignment.Bottom,
                },
            };
            var art = new ArtworkImage { DecodeSize = 300, TrackPath = album?.ArtworkPath };
            var content = new Grid();
            content.Children.Add(placeholder);
            content.Children.Add(art);

            _shade = new Border { Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
            content.Children.Add(_shade);

            _frame = new Border
            {
                Width = size,
                Height = size,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(3),
                ClipToBounds = true,
                Child = content,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 6, Direction = 270, Opacity = 0.55, Color = Colors.Black },
            };

            // Reflection: the same cover flipped, fading out quickly.
            _reflection = new Border
            {
                Width = size,
                Height = size * 0.42,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, size + 4, 0, 0),
                IsHitTestVisible = false,
                Background = new VisualBrush(content)
                {
                    Stretch = Stretch.None,
                    AlignmentY = AlignmentY.Bottom,
                    Transform = new ScaleTransform(1, -1, 0, size * 0.21),
                },
                OpacityMask = new LinearGradientBrush(Color.FromArgb(0x55, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90),
            };

            Children.Add(_reflection);
            Children.Add(_frame);
        }

        public int Index { get; }

        public double Shade
        {
            set => _shade.Opacity = value;
        }

        public void SetSize(double size)
        {
            if (Math.Abs(Width - size) < 0.5) return;
            Width = size;
            Height = size * 1.45;
            _frame.Width = size;
            _frame.Height = size;
            _reflection.Width = size;
            _reflection.Height = size * 0.42;
            _reflection.Margin = new Thickness(0, size + 4, 0, 0);
            if (_reflection.Background is VisualBrush vb) vb.Transform = new ScaleTransform(1, -1, 0, size * 0.21);
        }

        private static Brush PlaceholderBrush(string title)
        {
            // A calm color per album so missing artwork still looks deliberate.
            Color[] palette =
            {
                Color.FromRgb(0x3C, 0x3A, 0x33), Color.FromRgb(0x2F, 0x5D, 0x73), Color.FromRgb(0x8A, 0x5A, 0x2B),
                Color.FromRgb(0x4B, 0x3F, 0x6B), Color.FromRgb(0x2E, 0x5E, 0x4E), Color.FromRgb(0x6B, 0x2F, 0x34),
                Color.FromRgb(0x44, 0x4F, 0x5E), Color.FromRgb(0x7A, 0x62, 0x2E),
            };
            var hash = 0;
            foreach (var ch in title) hash = hash * 31 + ch;
            var brush = new SolidColorBrush(palette[Math.Abs(hash % palette.Length)]);
            brush.Freeze();
            return brush;
        }
    }
}
