// Ported from iOpenPod (https://github.com/TheRealSavi/iOpenPod), GPL-3.0-or-later:
// src/iPodDB/ArtworkDB/ithmb.py (packed RGB565 decode) and device_registry/data/catalog.py (cover formats).
using System.Buffers.Binary;

namespace Wheelhouse.IPod.ArtworkDb;

/// <summary>How a picture's pixels are stored (iOpenPod's ArtworkPixelFormat). The writer only uses <see cref="Rgb565Le"/> so far.</summary>
public enum IthmbPixelFormat { Rgb565Le, Rgb565Be, Rgb565Be90, Uyvy, I420Le }

/// <summary>A cover picture format: visible size, bytes per stored row and pixel layout (iOpenPod's catalog).</summary>
public sealed record IthmbFormat(uint FormatId, int Width, int Height, int RowBytes, IthmbPixelFormat PixelFormat = IthmbPixelFormat.Rgb565Le)
{
    public int Size => RowBytes * Height;
}

/// <summary>The iPod classic's cover formats. All are RGB565 little-endian.</summary>
public static class IthmbFormats
{
    public static readonly IthmbFormat F1055 = new(1055, 128, 128, 256);   // Cover Flow / lists
    public static readonly IthmbFormat F1060 = new(1060, 320, 320, 640);   // Now Playing
    /// <summary>55 pixels plus two padding bytes per row. MediaMonkey writes the older 56-pixel-wide variant.</summary>
    public static readonly IthmbFormat F1061 = new(1061, 55, 55, 112);
    public static readonly IthmbFormat F1068 = new(1068, 128, 128, 256);

    public static IthmbFormat? Known(uint formatId) => formatId switch
    {
        1055 => F1055, 1060 => F1060, 1061 => F1061, 1068 => F1068, _ => null,
    };
}

/// <summary>An owned, tightly packed RGB888 image.</summary>
public sealed record RgbImage(int Width, int Height, byte[] Pixels);

public static class Ithmb
{
    /// <summary>
    /// Decode one packed RGB565 little-endian picture (Pillow "BGR;16": each channel scaled as v × 255 / max,
    /// rounded down). Rows are <paramref name="rowBytes"/> apart; extra bytes at a row's end are padding.
    /// </summary>
    public static RgbImage DecodeRgb565(ReadOnlySpan<byte> data, int width, int height, int rowBytes)
    {
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192) throw new ArgumentException("Bad picture size.");
        if (rowBytes < width * 2 || rowBytes % 2 != 0) throw new ArgumentException($"A row of {rowBytes} bytes can't hold {width} pixels.");
        if ((long)rowBytes * (height - 1) + width * 2 > data.Length) throw new ArgumentException("The picture is shorter than its size says.");
        var rgb = new byte[width * height * 3];
        var o = 0;
        for (var y = 0; y < height; y++)
        {
            var row = data.Slice(y * rowBytes, width * 2);
            for (var x = 0; x < width; x++)
            {
                int v = BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(x * 2));
                rgb[o++] = (byte)((v >> 11) * 255 / 31);
                rgb[o++] = (byte)(((v >> 5) & 63) * 255 / 63);
                rgb[o++] = (byte)((v & 31) * 255 / 31);
            }
        }
        return new RgbImage(width, height, rgb);
    }

    /// <summary>
    /// iOpenPod's encode_ithmb for an RGB565 little-endian format: shrink to fit without cropping (Pillow Lanczos),
    /// centre on black, then pack each pixel as RRRRRGGG GGGBBBBB (low byte first), rows <c>RowBytes</c> apart.
    /// </summary>
    public static byte[] EncodeRgb565(RgbImage source, IthmbFormat format)
    {
        if (source.Width > 8192 || source.Height > 8192 || (long)source.Width * source.Height > 32 * 1024 * 1024)
            throw new ArgumentException("The cover image is too large.");
        var scale = Math.Min((double)format.Width / source.Width, (double)format.Height / source.Height);
        var width = Math.Max(1, (int)Math.Round(source.Width * scale, MidpointRounding.ToEven));    // Python round()
        var height = Math.Max(1, (int)Math.Round(source.Height * scale, MidpointRounding.ToEven));
        var fitted = PillowResample.Lanczos(source, width, height);
        var left = (format.Width - width) / 2;
        var top = (format.Height - height) / 2;
        var output = new byte[format.RowBytes * format.Height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 3;
                int r = fitted.Pixels[i], g = fitted.Pixels[i + 1], b = fitted.Pixels[i + 2];
                var value = (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
                BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan((top + y) * format.RowBytes + (left + x) * 2), value);
            }
        }
        return output;
    }

    /// <summary>
    /// The visible size and row length of a stored thumbnail. Uses the database's width/height when present;
    /// MediaMonkey often writes 0×0, so then the format's own size is used (with the row length the stored byte
    /// size implies, e.g. MediaMonkey's 56-pixel F1061 rows).
    /// </summary>
    public static (int Width, int Height, int RowBytes) LayoutOf(ArtworkThumbnail t)
    {
        var known = IthmbFormats.Known(t.FormatId);
        var height = t.Height > 0 ? t.Height : known?.Height ?? 0;
        var width = t.Width > 0 ? t.Width : known?.Width ?? 0;
        if (height <= 0 || width <= 0) throw new ArgumentException($"Unknown size for cover format {t.FormatId}.");
        var rowBytes = known is not null && t.Size == (uint)(known.RowBytes * (height + t.VerticalPadding))
            ? known.RowBytes
            : (int)(t.Size / (uint)(height + Math.Max((short)0, t.VerticalPadding)));
        return (Math.Min(width, rowBytes / 2), height, rowBytes);
    }

    /// <summary>The .ithmb path on the iPod for a stored name like ":F1060_1.ithmb".</summary>
    public static string PathFor(string artworkDir, string fileName) =>
        Path.Combine(artworkDir, fileName.TrimStart(':').Replace(':', Path.DirectorySeparatorChar));

    /// <summary>Read and decode one thumbnail from the iPod's Artwork folder.</summary>
    public static RgbImage Read(string artworkDir, ArtworkThumbnail t)
    {
        if (t.FileName is null) throw new ArgumentException("This thumbnail has no file name.");
        var (width, height, rowBytes) = LayoutOf(t);
        using var f = File.OpenRead(PathFor(artworkDir, t.FileName));
        if (t.Offset + (long)t.Size > f.Length) throw new InvalidDataException($"{t.FileName} is shorter than the database says.");
        var buffer = new byte[t.Size];
        f.Position = t.Offset;
        f.ReadExactly(buffer);
        return DecodeRgb565(buffer, width, height, rowBytes);
    }
}
