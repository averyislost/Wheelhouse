using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Controls;

/// <summary>Raised (bubbling) when a star is clicked: <see cref="Stars"/> is the star clicked, 1 to 5. What that does
/// (rate, or clear when it is the song's rating already) is the view model's rule.</summary>
public sealed class StarClickedEventArgs(RoutedEvent routedEvent, object source, int stars) : RoutedEventArgs(routedEvent, source)
{
    public int Stars { get; } = stars;
}

/// <summary>
/// The song list's Rating cell: the song's stars, plus faint dots for the empty places when <see cref="ShowDots"/>
/// (the row is hovered or selected). Hovering shows the rating a click would give; a click raises
/// <see cref="StarClickedEvent"/> and is kept from reaching the row, so it doesn't select the row or start playback.
/// Draws itself (no child elements per star), so it stays light in a long, virtualised list.
/// </summary>
public sealed class StarRating : FrameworkElement
{
    /// <summary>Width of one star's place, in pixels.</summary>
    public const double StarWidth = 14;

    public static readonly RoutedEvent StarClickedEvent = EventManager.RegisterRoutedEvent(
        "StarClicked", RoutingStrategy.Bubble, typeof(EventHandler<StarClickedEventArgs>), typeof(StarRating));

    public event EventHandler<StarClickedEventArgs> StarClicked
    {
        add => AddHandler(StarClickedEvent, value);
        remove => RemoveHandler(StarClickedEvent, value);
    }

    public static readonly DependencyProperty StarsProperty = DependencyProperty.Register(
        nameof(Stars), typeof(int), typeof(StarRating), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowDotsProperty = DependencyProperty.Register(
        nameof(ShowDots), typeof(bool), typeof(StarRating), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StarBrushProperty = DependencyProperty.Register(
        nameof(StarBrush), typeof(Brush), typeof(StarRating), new FrameworkPropertyMetadata(Brushes.Goldenrod, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DotBrushProperty = DependencyProperty.Register(
        nameof(DotBrush), typeof(Brush), typeof(StarRating), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
        typeof(StarRating), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public int Stars { get => (int)GetValue(StarsProperty); set => SetValue(StarsProperty, value); }
    public bool ShowDots { get => (bool)GetValue(ShowDotsProperty); set => SetValue(ShowDotsProperty, value); }
    public Brush StarBrush { get => (Brush)GetValue(StarBrushProperty); set => SetValue(StarBrushProperty, value); }
    public Brush DotBrush { get => (Brush)GetValue(DotBrushProperty); set => SetValue(DotBrushProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    /// <summary>The star under the mouse (1–5), 0 when the mouse isn't over the stars.</summary>
    private int _hover;

    public StarRating()
    {
        Cursor = Cursors.Hand;
        ToolTip = "Click a star to rate; click the rating again to clear it";
    }

    protected override Size MeasureOverride(Size availableSize) => new(StarWidth * 5, 16);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(StarRatingClick.StarAt(e.GetPosition(this).X, StarWidth));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(0);
    }

    // Preview: handled here, the row never sees a plain press (no selection change, no double-click play, no drag).
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        e.Handled = true;
        if (e.ClickCount > 1) return;   // the second press of a quick double click: one rating per click is enough
        var star = StarRatingClick.StarAt(e.GetPosition(this).X, StarWidth);
        if (star > 0) RaiseEvent(new StarClickedEventArgs(StarClickedEvent, this, star));
    }

    private void SetHover(int star)
    {
        if (_hover == star) return;
        _hover = star;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Transparent background: the whole strip takes clicks, not only the glyphs.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        // Hovering shows what a click would give: hovering the song's own rating shows it cleared (dots only).
        var filled = _hover > 0 ? StarRatingClick.NewStars(Stars, _hover) : Math.Clamp(Stars, 0, 5);
        var dots = ShowDots || _hover > 0;
        if (filled == 0 && !dots) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var star = Glyph("★", face, 12, StarBrush, dpi);
        var dot = Glyph("•", face, 11, DotBrush, dpi);
        for (var i = 0; i < 5; i++)
        {
            var text = i < filled ? star : dots ? dot : null;
            if (text is null) continue;
            var x = i * StarWidth + (StarWidth - text.Width) / 2;
            var y = (ActualHeight - text.Height) / 2;
            dc.DrawText(text, new Point(x, y));
        }
    }

    private static FormattedText Glyph(string text, Typeface face, double size, Brush brush, double dpi) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, dpi);
}
