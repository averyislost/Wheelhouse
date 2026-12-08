// Port of Pillow's Lanczos resize for 8-bit RGB images (libImaging/Resample.c, HPND license, which is
// GPL-compatible), so covers shrink exactly like iOpenPod's encode_ithmb (Image.resize(size, LANCZOS)).
namespace Wheelhouse.IPod.ArtworkDb;

public static class PillowResample
{
    private const int PrecisionBits = 32 - 8 - 2;
    private const double Support = 3.0;   // Lanczos

    private static double Sinc(double x)
    {
        if (x == 0.0) return 1.0;
        x *= Math.PI;
        return Math.Sin(x) / x;
    }

    private static double Lanczos(double x) => x is >= -3.0 and < 3.0 ? Sinc(x) * Sinc(x / 3) : 0.0;

    /// <summary>Pillow's Image.resize((width, height), Resampling.LANCZOS) on an RGB image (whole-image box).</summary>
    public static RgbImage Lanczos(RgbImage source, int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("The new size must be positive.");
        if (width == source.Width && height == source.Height) return source with { Pixels = (byte[])source.Pixels.Clone() };

        var needHorizontal = width != source.Width;
        var needVertical = height != source.Height;
        var (kh, boundsH, ksizeH) = Coefficients(source.Width, 0f, source.Width, width);
        var (kv, boundsV, ksizeV) = Coefficients(source.Height, 0f, source.Height, height);

        var image = source;
        if (needHorizontal)
        {
            // Only the source rows the vertical pass will read are resized horizontally.
            var first = boundsV[0];
            var last = boundsV[height * 2 - 2] + boundsV[height * 2 - 1];
            for (var i = 0; i < height; i++) boundsV[i * 2] -= first;
            image = Horizontal(image, width, first, last - first, kh, boundsH, ksizeH);
        }
        if (needVertical) image = Vertical(image, height, kv, boundsV, ksizeV);
        return image;
    }

    /// <summary>precompute_coeffs + normalize_coeffs_8bpc.</summary>
    private static (int[] K, int[] Bounds, int KSize) Coefficients(int inSize, float in0, float in1, int outSize)
    {
        double scale = (double)(in1 - in0) / outSize;
        var filterScale = scale < 1.0 ? 1.0 : scale;
        var support = Support * filterScale;
        var ksize = (int)Math.Ceiling(support) * 2 + 1;
        var prekk = new double[outSize * ksize];
        var bounds = new int[outSize * 2];
        for (var xx = 0; xx < outSize; xx++)
        {
            var center = in0 + (xx + 0.5) * scale;
            var ww = 0.0;
            var ss = 1.0 / filterScale;
            var xmin = (int)(center - support + 0.5);
            if (xmin < 0) xmin = 0;
            var xmax = (int)(center + support + 0.5);
            if (xmax > inSize) xmax = inSize;
            xmax -= xmin;
            var k = xx * ksize;
            for (var x = 0; x < xmax; x++)
            {
                var w = Lanczos((x + xmin - center + 0.5) * ss);
                prekk[k + x] = w;
                ww += w;
            }
            for (var x = 0; x < xmax; x++)
                if (ww != 0.0) prekk[k + x] /= ww;
            bounds[xx * 2] = xmin;
            bounds[xx * 2 + 1] = xmax;
        }
        var kk = new int[prekk.Length];
        for (var i = 0; i < prekk.Length; i++)
            kk[i] = prekk[i] < 0
                ? (int)(-0.5 + prekk[i] * (1 << PrecisionBits))
                : (int)(0.5 + prekk[i] * (1 << PrecisionBits));
        return (kk, bounds, ksize);
    }

    private static byte Clip8(int v)
    {
        if (v >= 1 << PrecisionBits << 8) return 255;
        if (v <= 0) return 0;
        return (byte)(v >> PrecisionBits);
    }

    private static RgbImage Horizontal(RgbImage src, int outWidth, int rowOffset, int outHeight, int[] kk, int[] bounds, int ksize)
    {
        var dst = new byte[outWidth * outHeight * 3];
        var s = src.Pixels;
        for (var yy = 0; yy < outHeight; yy++)
        {
            var row = (yy + rowOffset) * src.Width * 3;
            for (var xx = 0; xx < outWidth; xx++)
            {
                var xmin = bounds[xx * 2];
                var xmax = bounds[xx * 2 + 1];
                var k = xx * ksize;
                int s0 = 1 << (PrecisionBits - 1), s1 = s0, s2 = s0;
                for (var x = 0; x < xmax; x++)
                {
                    var p = row + (x + xmin) * 3;
                    var c = kk[k + x];
                    s0 += s[p] * c;
                    s1 += s[p + 1] * c;
                    s2 += s[p + 2] * c;
                }
                var o = (yy * outWidth + xx) * 3;
                dst[o] = Clip8(s0);
                dst[o + 1] = Clip8(s1);
                dst[o + 2] = Clip8(s2);
            }
        }
        return new RgbImage(outWidth, outHeight, dst);
    }

    private static RgbImage Vertical(RgbImage src, int outHeight, int[] kk, int[] bounds, int ksize)
    {
        var width = src.Width;
        var dst = new byte[width * outHeight * 3];
        var s = src.Pixels;
        for (var yy = 0; yy < outHeight; yy++)
        {
            var k = yy * ksize;
            var ymin = bounds[yy * 2];
            var ymax = bounds[yy * 2 + 1];
            for (var xx = 0; xx < width; xx++)
            {
                int s0 = 1 << (PrecisionBits - 1), s1 = s0, s2 = s0;
                for (var y = 0; y < ymax; y++)
                {
                    var p = ((y + ymin) * width + xx) * 3;
                    var c = kk[k + y];
                    s0 += s[p] * c;
                    s1 += s[p + 1] * c;
                    s2 += s[p + 2] * c;
                }
                var o = (yy * width + xx) * 3;
                dst[o] = Clip8(s0);
                dst[o + 1] = Clip8(s1);
                dst[o + 2] = Clip8(s2);
            }
        }
        return new RgbImage(width, outHeight, dst);
    }
}
