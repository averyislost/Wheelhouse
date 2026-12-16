using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wheelhouse.App.Services;

namespace Wheelhouse.App.Controls;

/// <summary>An Image that shows a track's album cover, loading it in the background.</summary>
public sealed class ArtworkImage : Image
{
    public static readonly DependencyProperty TrackPathProperty = DependencyProperty.Register(
        nameof(TrackPath), typeof(string), typeof(ArtworkImage), new PropertyMetadata(null, (d, _) => ((ArtworkImage)d).Reload()));

    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(byte[]), typeof(ArtworkImage), new PropertyMetadata(null, (d, _) => ((ArtworkImage)d).Reload()));

    public static readonly DependencyProperty DecodeSizeProperty = DependencyProperty.Register(
        nameof(DecodeSize), typeof(int), typeof(ArtworkImage), new PropertyMetadata(200, (d, _) => ((ArtworkImage)d).Reload()));

    private static readonly DependencyPropertyKey HasArtworkKey = DependencyProperty.RegisterReadOnly(
        nameof(HasArtwork), typeof(bool), typeof(ArtworkImage), new PropertyMetadata(false));

    public static readonly DependencyProperty HasArtworkProperty = HasArtworkKey.DependencyProperty;

    private ArtworkCache.Request? _request;
    private bool _again;
    private int _seen = ArtworkCache.ForgottenCount;

    public ArtworkImage()
    {
        Stretch = Stretch.UniformToFill;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && _request is { IsDropped: false } waiting)
            {
                waiting.Drop();
                _again = true;
            }
            else if (IsVisible && _again) Reload();
        };
        // Only while it is on screen, so the cache never keeps a closed window's pictures alive.
        Loaded += (_, _) =>
        {
            ArtworkCache.Forgotten -= OnForgotten;   // Loaded can come twice
            ArtworkCache.Forgotten += OnForgotten;
            if (_seen != ArtworkCache.ForgottenCount) Reload();
        };
        Unloaded += (_, _) => ArtworkCache.Forgotten -= OnForgotten;
    }

    public string? TrackPath
    {
        get => (string?)GetValue(TrackPathProperty);
        set => SetValue(TrackPathProperty, value);
    }

    /// <summary>A cover that isn't in a file (a CD's): shown in place of <see cref="TrackPath"/>'s.</summary>
    public byte[]? Picture
    {
        get => (byte[]?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public int DecodeSize
    {
        get => (int)GetValue(DecodeSizeProperty);
        set => SetValue(DecodeSizeProperty, value);
    }

    /// <summary>False while loading or when the album has no cover (so a placeholder can show).</summary>
    public bool HasArtwork => (bool)GetValue(HasArtworkProperty);

    private void OnForgotten(string path) => Dispatcher.BeginInvoke(() =>
    {
        if (string.Equals(path, TrackPath, StringComparison.OrdinalIgnoreCase)) Reload();
    });

    private async void Reload()
    {
        _seen = ArtworkCache.ForgottenCount;
        _request?.Drop();
        _request = null;
        _again = false;
        var path = TrackPath;
        var size = DecodeSize;
        if (Picture is { Length: > 0 } picture)
        {
            Apply(null);
            var own = await ArtworkCache.DecodeAsync(picture, size);
            if (ReferenceEquals(picture, Picture) && size == DecodeSize) Apply(own);
            return;
        }
        if (string.IsNullOrEmpty(path))
        {
            Apply(null);
            return;
        }

        if (ArtworkCache.TryGetCached(path, size, out var cached))
        {
            Apply(cached);
            return;
        }

        Apply(null);
        var request = _request = new ArtworkCache.Request();
        var image = await ArtworkCache.GetAsync(path, size, request);
        if (request.IsDropped) return;   // scrolled away, or another cover is wanted now
        if (ReferenceEquals(request, _request)) _request = null;
        if (path == TrackPath && size == DecodeSize && Picture is not { Length: > 0 }) Apply(image); // still wanted?
    }

    private void Apply(ImageSource? image)
    {
        Source = image;
        SetValue(HasArtworkKey, image is not null);
    }
}
