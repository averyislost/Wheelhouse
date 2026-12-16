using System.Windows;
using System.Windows.Media;
using Wheelhouse.App.Services;

namespace Wheelhouse.App.Controls;

/// <summary>A tile's picture: the first of some songs' covers that exists, or four of them two by two. Read in the background.</summary>
public sealed class CoverMosaic : FrameworkElement
{
    /// <summary>One size for every tile, so the pages share the saved copies.</summary>
    private const int CoverSize = 256;

    public static readonly DependencyProperty CoversProperty = DependencyProperty.Register(nameof(Covers), typeof(IReadOnlyList<string>),
        typeof(CoverMosaic), new PropertyMetadata(null, (d, _) => ((CoverMosaic)d).Reload()));
    public static readonly DependencyProperty WantedProperty = DependencyProperty.Register(nameof(Wanted), typeof(int),
        typeof(CoverMosaic), new PropertyMetadata(1, (d, _) => ((CoverMosaic)d).Reload()));
    public static readonly DependencyProperty RoundProperty = DependencyProperty.Register(nameof(Round), typeof(bool),
        typeof(CoverMosaic), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>An artist's photo file; when it can be read it is drawn instead of the covers.</summary>
    public static readonly DependencyProperty PhotoProperty = DependencyProperty.Register(nameof(Photo), typeof(string),
        typeof(CoverMosaic), new PropertyMetadata(null, (d, _) => ((CoverMosaic)d).ReloadPhoto()));
    private static readonly DependencyProperty PhotoOpacityProperty = DependencyProperty.Register("PhotoOpacity", typeof(double),
        typeof(CoverMosaic), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyPropertyKey HasPictureKey = DependencyProperty.RegisterReadOnly(nameof(HasPicture), typeof(bool),
        typeof(CoverMosaic), new PropertyMetadata(false));
    public static readonly DependencyProperty HasPictureProperty = HasPictureKey.DependencyProperty;

    private IReadOnlyList<ImageSource> _pictures = [];
    private ImageSource? _photo;
    private int _photoVersion;
    private ArtworkCache.Request? _request;
    private bool _again;

    public CoverMosaic()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && _request is not null) (_request, _again) = (DropRequest(), true);
            else if (IsVisible && _again) Reload();
        };
    }

    public IReadOnlyList<string>? Covers { get => (IReadOnlyList<string>?)GetValue(CoversProperty); set => SetValue(CoversProperty, value); }
    /// <summary>A circle (an artist) instead of a rounded square.</summary>
    public bool Round { get => (bool)GetValue(RoundProperty); set => SetValue(RoundProperty, value); }
    public int Wanted { get => (int)GetValue(WantedProperty); set => SetValue(WantedProperty, value); }
    public string? Photo { get => (string?)GetValue(PhotoProperty); set => SetValue(PhotoProperty, value); }
    /// <summary>False while loading or when there is no cover: the tile shows its initials.</summary>
    public bool HasPicture => (bool)GetValue(HasPictureProperty);

    private ArtworkCache.Request? DropRequest()
    {
        _request?.Drop();
        return null;
    }

    private async void Reload()
    {
        DropRequest();
        _again = false;
        Show([]);
        if (Covers is not { Count: > 0 } covers) return;
        var request = _request = new ArtworkCache.Request();
        var found = new List<ImageSource>();
        foreach (var path in covers)
        {
            var picture = ArtworkCache.TryGetCached(path, CoverSize, out var ready) ? ready : await ArtworkCache.GetAsync(path, CoverSize, request);
            if (request.IsDropped) return;
            if (picture is not null) found.Add(picture);
            if (found.Count == Wanted) break;
        }
        if (ReferenceEquals(request, _request)) _request = null;
        Show(found.Count == Wanted ? found : found.Take(1).ToList());
    }

    private void Show(IReadOnlyList<ImageSource> pictures)
    {
        _pictures = pictures;
        SetValue(HasPictureKey, pictures.Count > 0 || _photo is not null);
        InvalidateVisual();
    }

    /// <summary>The photo file is read and decoded off the UI thread. It fades in over a cover that is showing; unreadable = covers.</summary>
    private async void ReloadPhoto()
    {
        var version = ++_photoVersion;
        BeginAnimation(PhotoOpacityProperty, null);
        SetValue(PhotoOpacityProperty, 1.0);
        if (_photo is not null)
        {
            _photo = null;
            SetValue(HasPictureKey, _pictures.Count > 0);
            InvalidateVisual();
        }
        if (Photo is not { Length: > 0 } path) return;
        var picture = await ArtworkCache.DecodePhotoAsync(path);
        if (version != _photoVersion || picture is null) return;   // another photo was asked for meanwhile, or it can't be read
        var fade = _pictures.Count > 0 && SystemParameters.ClientAreaAnimation;
        _photo = picture;
        SetValue(HasPictureKey, true);
        if (fade) BeginAnimation(PhotoOpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_pictures.Count == 0 && _photo is null) return;
        var (w, h) = (ActualWidth, ActualHeight);
        var opacity = (double)GetValue(PhotoOpacityProperty);
        dc.PushClip(Round ? new EllipseGeometry(new Rect(0, 0, w, h)) : new RectangleGeometry(new Rect(0, 0, w, h), 6, 6));
        if (_photo is null || opacity < 1)   // the covers stay under the photo while it fades in
        {
            if (_pictures.Count is > 0 and < 4) Draw(dc, _pictures[0], new Rect(0, 0, w, h));
            else if (_pictures.Count >= 4) for (var i = 0; i < 4; i++) Draw(dc, _pictures[i], new Rect(i % 2 * w / 2, i / 2 * h / 2, w / 2, h / 2));
        }
        if (_photo is not null)
        {
            dc.PushOpacity(opacity);
            Draw(dc, _photo, new Rect(0, 0, w, h));
            dc.Pop();
        }
        dc.Pop();
    }

    /// <summary>Fills the place and cuts off what is over, from the middle.</summary>
    private static void Draw(DrawingContext dc, ImageSource picture, Rect place)
    {
        if (place.Width <= 0 || picture.Width <= 0 || picture.Height <= 0) return;
        var scale = Math.Max(place.Width / picture.Width, place.Height / picture.Height);
        var size = new Size(picture.Width * scale, picture.Height * scale);
        dc.PushClip(new RectangleGeometry(place));
        dc.DrawImage(picture, new Rect(new Point(place.X + (place.Width - size.Width) / 2, place.Y + (place.Height - size.Height) / 2), size));
        dc.Pop();
    }
}
