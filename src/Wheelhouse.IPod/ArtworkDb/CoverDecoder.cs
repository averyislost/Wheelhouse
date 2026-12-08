using System.Runtime.InteropServices;

namespace Wheelhouse.IPod.ArtworkDb;

public sealed class CoverDecodeException(string message) : Exception(message);

/// <summary>
/// Opens a cover image (JPEG, PNG, BMP, GIF, TIFF…) into RGB pixels with the Windows Imaging Component that ships
/// with Windows, so there's no extra image library. Transparency is dropped (like Pillow's convert("RGB")); only the
/// first frame is used. Windows only.
/// </summary>
public static unsafe partial class CoverDecoder
{
    /// <summary>Largest cover accepted (iOpenPod's limits: 8192 per side, 32 megapixels).</summary>
    public const int MaxSide = 8192;
    public const long MaxPixels = 32L * 1024 * 1024;

    private static readonly Guid ClsidImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid IidImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid PixelFormat24bppRgb = new("6fddc324-4e03-4bfe-b185-3d77768dc90d");

    public static RgbImage Decode(byte[] imageFile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Cover images can only be opened on Windows.");
        if (imageFile.Length == 0) throw new CoverDecodeException("The cover image is empty.");

        var com = CoInitializeEx(null, 0 /* COINIT_MULTITHREADED */);   // S_FALSE or RPC_E_CHANGED_MODE are fine too
        nint factory = 0, stream = 0, decoder = 0, frame = 0, converter = 0;
        try
        {
            Check(CoCreateInstance(ClsidImagingFactory, 0, 1 /* CLSCTX_INPROC_SERVER */, IidImagingFactory, out factory), "start Windows Imaging");
            fixed (byte* data = imageFile)
            {
                stream = SHCreateMemStream(data, (uint)imageFile.Length);   // copies the bytes
            }
            if (stream == 0) throw new CoverDecodeException("Out of memory opening the cover image.");

            // IWICImagingFactory::CreateDecoderFromStream (vtable 4), WICDecodeMetadataCacheOnDemand = 0
            Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, int, nint*, int>)Vtbl(factory, 4))(factory, stream, null, 0, &decoder),
                "recognise the cover image's format");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Vtbl(decoder, 13))(decoder, 0, &frame), "read the cover image");   // GetFrame

            uint width, height;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)Vtbl(frame, 3))(frame, &width, &height), "read the cover size");   // GetSize
            if (width == 0 || height == 0 || width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
                throw new CoverDecodeException($"The cover image is {width}×{height}; covers must be at most {MaxSide} pixels a side.");

            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Vtbl(factory, 10))(factory, &converter), "convert the cover");   // CreateFormatConverter
            var rgb = PixelFormat24bppRgb;
            // IWICFormatConverter::Initialize(source, format, WICBitmapDitherTypeNone, palette, alpha threshold, WICBitmapPaletteTypeCustom)
            Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, int, nint, double, int, int>)Vtbl(converter, 8))(converter, frame, &rgb, 0, 0, 0.0, 0),
                "convert the cover to RGB");
            var pixels = new byte[checked((int)(width * height * 3))];
            fixed (byte* p = pixels)
            {
                // IWICBitmapSource::CopyPixels(rect = whole image, stride, size, buffer)
                Check(((delegate* unmanaged[Stdcall]<nint, void*, uint, uint, byte*, int>)Vtbl(converter, 7))(converter, null, width * 3, (uint)pixels.Length, p),
                    "read the cover's pixels");
            }
            return new RgbImage((int)width, (int)height, pixels);
        }
        finally
        {
            foreach (var o in new[] { converter, frame, decoder, stream, factory }) Release(o);
            if (com is 0 or 1) CoUninitialize();
        }
    }

    private static nint Vtbl(nint obj, int slot) => (*(nint**)obj)[slot];

    private static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(obj, 2))(obj);
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new CoverDecodeException($"Couldn't {what} (Windows error 0x{hr:X8}).");
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(void* reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("shlwapi.dll")]
    private static partial nint SHCreateMemStream(byte* data, uint size);
}
