#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Not "Wheelhouse.App.Debug": that would hide System.Diagnostics.Debug in the rest of the App.
namespace Wheelhouse.App.Practice;

/// <summary>
/// Debug builds, practice mode only, with WHEELHOUSE_DEBUG_SHOTS=&lt;folder&gt;: a picture of this window's own content (or of
/// the dialog open over it; no screen) is saved there as &lt;name&gt;.png whenever a file called shot.txt appears holding the name
/// (then shot.txt is deleted). For checking layout where PrintWindow only returns white for a WPF window.
/// </summary>
public static class ShotHook
{
    public static void Start(Window window)
    {
        var folder = Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_SHOTS");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var request = Path.Combine(folder, "shot.txt");
            if (!File.Exists(request)) return;
            string name;
            try { name = File.ReadAllText(request).Trim(); File.Delete(request); }
            catch (IOException) { return; }
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
            // With a dialog open (the Sync Overview, a message…), the picture is of that.
            var target = window;
            // The main window hidden behind the mini player: the picture is of the mini player.
            if (!window.IsVisible && Application.Current?.Windows.OfType<Views.MiniPlayerWindow>().FirstOrDefault(w => w.IsVisible) is { } mini) target = mini;
            while (target.OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible) is { } dialog) target = dialog;
            var dpi = VisualTreeHelper.GetDpi(target);
            var width = (int)(target.ActualWidth * dpi.DpiScaleX);
            var height = (int)(target.ActualHeight * dpi.DpiScaleY);
            if (width <= 0 || height <= 0) return;
            var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render((Visual)target.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            encoder.Save(file);
        };
        timer.Start();
    }
}
#endif
