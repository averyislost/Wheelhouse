using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Wheelhouse.App.Services;

/// <summary>A picture file made ready to keep as an artist's photo or an album's cover: any kind Windows can open, turned upright (phone photos are
/// often stored on their side) and made smaller, as a JPEG or PNG.</summary>
internal static class PictureFile
{
    /// <summary>Null = not a picture Windows can open. Slow for large files: not for the UI thread.</summary>
    /// <param name="shortSide">The most pixels the shorter side keeps.</param>
    public static byte[]? Read(string path, int shortSide)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert(file, shortSide, alwaysJpeg: false);
        }
        // As in ArtworkCache: a damaged picture can fail in many ways (some as COM errors). Not logged: the message can have the path.
        catch (Exception) { return null; }
    }

    /// <summary>A picture from the internet as a JPEG of a sensible size (episodes carry it); null = not a picture.</summary>
    public static byte[]? Shrink(byte[] picture, int shortSide)
    {
        try { return Convert(new MemoryStream(picture), shortSide, alwaysJpeg: true); }
        catch (Exception) { return null; }   // as above
    }

    private static byte[] Convert(Stream file, int shortSide, bool alwaysJpeg)
    {
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var scale = Math.Min(1.0, (double)shortSide / Math.Min(frame.PixelWidth, frame.PixelHeight));
        var transform = new TransformGroup { Children = { new ScaleTransform(scale, scale), new RotateTransform(Turn(frame)) } };
        BitmapEncoder encoder = alwaysJpeg || decoder is JpegBitmapDecoder ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();   // PNG keeps see-through parts
        encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(frame, transform)));
        using var result = new MemoryStream();
        encoder.Save(result);
        return result.ToArray();
    }

    private static double Turn(BitmapFrame frame)
    {
        try
        {
            return frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0;
        }
        catch (Exception) { return 0; }   // a kind of file that has no such note
    }
}
