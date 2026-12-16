using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.App.Controls;

/// <summary>
/// Shows a page's rows inside a ScrollViewer (CanContentScroll). Only the rows on screen have controls, which are reused
/// per kind of row. Positions come from <see cref="RowOffsets"/>; this class only places, scrolls and slides.
/// </summary>
public sealed class RowsPanel : Panel, IScrollInfo
{
    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(200);
    private const double WheelStep = 96;

    private readonly Dictionary<string, ContentPresenter> _live = [];
    private readonly Dictionary<Type, Stack<ContentPresenter>> _spare = [];
    private IReadOnlyList<PageRow> _rows = [];
    private RowOffsets _offsets = new([]);
    private List<PlacedRow> _placed = [];
    private Size _view;
    private double _offset;
    private Slide? _slide;

    /// <summary>A panel opening or closing. <paramref name="Then"/>: the rows to show once it has closed.</summary>
    private sealed record Slide(int First, int Count, double From, double To, double OffsetFrom, double OffsetTo, TimeSpan Start, IReadOnlyList<PageRow>? Then)
    {
        public double Done { get; set; }
    }

    public RowsPanel()
    {
        ClipToBounds = true;
        Unloaded += (_, _) => FinishSlide();
    }

    /// <summary>The page was scrolled, resized or given new rows: tell who keeps the position and who wants the tiles shown.</summary>
    public event EventHandler? ViewChanged;

    public IEnumerable<PageRow> RowsOnScreen => _placed.Select(p => _rows[p.Index]);

    // ---------- New rows ----------

    /// <summary>Another page: its rows at its own scroll position.</summary>
    public void Reset(IReadOnlyList<PageRow> rows, double offset)
    {
        StopSlide();
        SetRows(rows);
        ScrollTo(offset);
    }

    public void Apply(RowsUpdate update)
    {
        FinishSlide();
        var oldTop = update.Anchor is { } a && TileRows.RowOf(_rows, a) is >= 0 and var was ? _offsets.TopOf(was) : (double?)null;
        var animate = SystemParameters.ClientAreaAnimation && IsVisible && update.Slide != RowSlideKind.None;

        if (update.Slide == RowSlideKind.Close && animate)
        {
            // The old rows stay until the panel has closed. Only what is on screen moves, so a long panel closes as fast.
            var height = Math.Min(_offsets.HeightOf(update.SlideFirst, update.SlideCount), Math.Max(0, _offset + _view.Height - _offsets.TopOf(update.SlideFirst)));
            // Esc can close a panel whose tile is above the window: then go back to the tile.
            StartSlide(new Slide(update.SlideFirst, update.SlideCount, height, 0, _offset, Math.Min(_offset, oldTop ?? _offset), TimeSpan.MinValue, update.Rows));
            return;
        }

        SetRows(update.Rows);
        var offset = update.ScrollTo ?? _offset;
        var row = update.Anchor is null ? -1 : TileRows.RowOf(_rows, update.Anchor);
        if (update.ScrollTo is null && row >= 0 && oldTop is { } top)
            offset = update.Slide == RowSlideKind.Close ? Math.Min(_offset, top) : RowOffsets.KeepInPlace(top, _offset, _offsets.TopOf(row));
        if (update.Slide != RowSlideKind.Open)
        {
            ScrollTo(offset);
            return;
        }
        var panelTop = _offsets.TopOf(update.SlideFirst);
        var panel = _offsets.HeightOf(update.SlideFirst, update.SlideCount);
        var shown = RowOffsets.ShowPanel(offset, _view.Height, row >= 0 ? _offsets.TopOf(row) : panelTop, panelTop, panel);
        if (!animate)
        {
            ScrollTo(shown);
            return;
        }
        StartSlide(new Slide(update.SlideFirst, update.SlideCount, 0, Math.Min(panel, _view.Height), offset, shown, TimeSpan.MinValue, null));
    }

    private void SetRows(IReadOnlyList<PageRow> rows)
    {
        _rows = rows;
        _offsets = new RowOffsets(rows);
        InvalidateMeasure();
    }

    // ---------- The slide ----------

    private void StartSlide(Slide slide)
    {
        _slide = slide;
        _offset = slide.OffsetFrom;
        CompositionTarget.Rendering += OnFrame;
        InvalidateMeasure();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_slide is not { } slide) return;
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (slide.Start == TimeSpan.MinValue) _slide = slide = slide with { Start = now };
        var part = Math.Clamp((now - slide.Start) / SlideTime, 0, 1);
        slide.Done = 1 - Math.Pow(1 - part, 3);   // quick, then gentle
        _offset = slide.OffsetFrom + (slide.OffsetTo - slide.OffsetFrom) * slide.Done;
        if (part >= 1) FinishSlide();
        InvalidateMeasure();
    }

    /// <summary>Jumps to the end of a running slide (it is over, or something else happened).</summary>
    private void FinishSlide()
    {
        if (_slide is not { } slide) return;
        StopSlide();
        if (slide.Then is { } rows) SetRows(rows);
        ScrollTo(slide.OffsetTo);
    }

    private void StopSlide()
    {
        _slide = null;
        CompositionTarget.Rendering -= OnFrame;
    }

    private RowSlide? SlideNow => _slide is { } s ? new RowSlide(s.First, s.Count, s.From + (s.To - s.From) * s.Done) : null;

    // ---------- Placing the rows on screen ----------

    protected override Size MeasureOverride(Size available)
    {
        var view = new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);
        if (view != _view)
        {
            _view = view;
            ScrollOwner?.InvalidateScrollInfo();
        }
        if (_slide is null) _offset = Math.Clamp(_offset, 0, Math.Max(0, ExtentHeight - _view.Height));
        _placed = _offsets.OnScreen(_offset, _view.Height, SlideNow).ToList();

        var keep = _placed.Select(p => _rows[p.Index].Key).ToHashSet();
        foreach (var (key, control) in _live.Where(l => !keep.Contains(l.Key)).ToList())
        {
            _live.Remove(key);
            control.Visibility = Visibility.Collapsed;   // hidden covers stop waiting to be read (ArtworkImage, CoverMosaic)
            if (!_spare.TryGetValue(control.Content.GetType(), out var spare)) _spare[control.Content.GetType()] = spare = new();
            spare.Push(control);
        }
        foreach (var p in _placed)
        {
            var control = ControlFor(_rows[p.Index]);
            control.Measure(new Size(_view.Width, _rows[p.Index].Height));
        }
        ScrollOwner?.InvalidateScrollInfo();
        Dispatcher.BeginInvoke(() => ViewChanged?.Invoke(this, EventArgs.Empty), System.Windows.Threading.DispatcherPriority.Background);
        return _view;
    }

    private ContentPresenter ControlFor(PageRow row)
    {
        if (!_live.TryGetValue(row.Key, out var control))
        {
            if (_spare.TryGetValue(row.GetType(), out var spare) && spare.TryPop(out control)) control.Visibility = Visibility.Visible;
            else InternalChildren.Add(control = new ContentPresenter());
            _live[row.Key] = control;
        }
        // The template comes from the row's type. A line of the same tiles stays as it is, so its covers don't load again.
        if (!ReferenceEquals(control.Content, row) && !SameTiles(control.Content, row)) control.Content = row;
        return control;
    }

    private static bool SameTiles(object? shown, PageRow row) =>
        shown is TileRow a && row is TileRow b && a.Layout == b.Layout && a.Level == b.Level && a.Tiles.SequenceEqual(b.Tiles);

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var p in _placed)
        {
            var height = _rows[p.Index].Height;
            var control = _live[_rows[p.Index].Key];
            control.Arrange(new Rect(0, p.Top, final.Width, height));
            control.Clip = p.Visible < height ? new RectangleGeometry(new Rect(0, 0, final.Width, p.Visible)) : null;
        }
        return final;
    }

    // ---------- Scrolling ----------

    public void ShowRow(int row)
    {
        FinishSlide();
        if (row >= 0 && row < _rows.Count) ScrollTo(RowOffsets.ShowRow(_offset, _view.Height, _offsets.TopOf(row), _rows[row].Height));
    }

    private void ScrollTo(double offset)
    {
        _offset = Math.Clamp(offset, 0, _view.Height > 0 ? Math.Max(0, ExtentHeight - _view.Height) : double.MaxValue);
        InvalidateMeasure();
    }

    public void SetVerticalOffset(double offset)
    {
        FinishSlide();
        ScrollTo(offset);
    }

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentHeight => _offsets.Total(SlideNow);
    public double ExtentWidth => _view.Width;
    public double ViewportHeight => _view.Height;
    public double ViewportWidth => _view.Width;
    public double VerticalOffset => _offset;
    public double HorizontalOffset => 0;
    public void LineUp() => SetVerticalOffset(_offset - TileRows.Song);
    public void LineDown() => SetVerticalOffset(_offset + TileRows.Song);
    public void MouseWheelUp() => SetVerticalOffset(_offset - WheelStep);
    public void MouseWheelDown() => SetVerticalOffset(_offset + WheelStep);
    public void PageUp() => SetVerticalOffset(_offset - _view.Height * 0.9);
    public void PageDown() => SetVerticalOffset(_offset + _view.Height * 0.9);
    public void LineLeft() { }
    public void LineRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void SetHorizontalOffset(double offset) { }
    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;   // rows are shown with ShowRow
}
