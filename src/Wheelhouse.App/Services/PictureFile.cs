using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Wheelhouse.App.Services;

/// <summary>A picture file made ready to keep as an artist's photo: any kind Windows can open, turned upright (phone photos are
/// often stored on their side) and made smaller, as a JPEG or PNG.</summary>
internal static class PictureFile
{
    /// <summary>The shorter side: sharp at the size the tiles have.</summary>
    private const int ShortSide = 600;

    /// <summary>Null = not a picture Windows can open. Slow for large files: not for the UI thread.</summary>
    public static byte[]? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var scale = Math.Min(1.0, (double)ShortSide / Math.Min(frame.PixelWidth, frame.PixelHeight));
            var transform = new TransformGroup { Children = { new ScaleTransform(scale, scale), new RotateTransform(Turn(frame)) } };
            BitmapEncoder encoder = decoder is JpegBitmapDecoder ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();   // PNG keeps see-through parts
            encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(frame, transform)));
            using var result = new MemoryStream();
            encoder.Save(result);
            return result.ToArray();
        }
        // As in ArtworkCache: a damaged picture can fail in many ways (some as COM errors). Not logged: the message can have the path.
        catch (Exception) { return null; }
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
