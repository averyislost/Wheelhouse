// Follows iOpenPod's sync cover capture (src/iOpenPod/app/media/sync_artwork.py _cover_pixels and
// sync_execution.py target_px), GPL-3.0-or-later, with Pillow's Image.thumbnail size rule.
namespace Wheelhouse.IPod.ArtworkDb;

public static class CoverArt
{
    /// <summary>The iPod classic's cover formats, in iOpenPod's order (device catalog: 1055, 1060, 1061, 1068).</summary>
    public static readonly IReadOnlyList<IthmbFormat> ClassicFormats =
        [IthmbFormats.F1055, IthmbFormats.F1060, IthmbFormats.F1061, IthmbFormats.F1068];

    /// <summary>
    /// Open a cover image file and shrink it to fit <paramref name="targetPx"/> (the largest cover format's side), as
    /// iOpenPod does before writing: Pillow's thumbnail size rule, Lanczos. (iOpenPod's Pillow can also use a JPEG
    /// decoding shortcut for very large covers; Windows has no equivalent, so those pixels may differ very slightly.)
    /// </summary>
    public static RgbImage Prepare(byte[] imageFile, int targetPx = 320)
    {
        var image = CoverDecoder.Decode(imageFile);
        var size = ThumbnailSize(image.Width, image.Height, targetPx, targetPx);
        return size is { } s ? PillowResample.Lanczos(image, s.Width, s.Height) : image;
    }

    /// <summary>Pillow's Image.thumbnail preserve_aspect_ratio: null when the image already fits.</summary>
    public static (int Width, int Height)? ThumbnailSize(int width, int height, int maxWidth, int maxHeight)
    {
        if (maxWidth >= width && maxHeight >= height) return null;
        var aspect = (double)width / height;
        int x = maxWidth, y = maxHeight;
        if ((double)x / y >= aspect) x = RoundAspect(y * aspect, n => Math.Abs(aspect - (double)n / y));
        else y = RoundAspect(x / aspect, n => n == 0 ? 0 : Math.Abs(aspect - (double)x / n));
        return (width, height) == (x, y) ? null : (x, y);
    }

    private static int RoundAspect(double number, Func<int, double> key)
    {
        int floor = (int)Math.Floor(number), ceil = (int)Math.Ceiling(number);
        var best = key(floor) <= key(ceil) ? floor : ceil;   // Python min(): the first of equal keys wins
        return Math.Max(best, 1);
    }
}
