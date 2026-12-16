using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.App.Services;

/// <summary>
/// Loads album covers off the UI thread, resized to what's displayed, and keeps them:
/// in memory (most recent few hundred) and on disk (so the next launch doesn't re-read every file).
/// </summary>
public static class ArtworkCache
{
    private const int MemoryLimit = 400;
    private static readonly object Lock = new();
    private static readonly Dictionary<string, LinkedListNode<(string key, ImageSource? image)>> Memory = new();
    private static readonly LinkedList<(string key, ImageSource? image)> Recent = new();
    private static readonly Dictionary<string, (Task<ImageSource?> Task, List<Request> Waiting)> InFlight = new();
    private static readonly SemaphoreSlim Throttle = new(3);
    private static string _diskFolder = Path.Combine(Path.GetTempPath(), "WheelhouseArtwork");

    /// <summary>Someone waiting for a cover. <see cref="Drop"/> when it has scrolled away: a cover nobody waits for is not read.</summary>
    public sealed class Request
    {
        private volatile bool _dropped;
        public bool IsDropped => _dropped;
        public void Drop() => _dropped = true;
    }

    public static void Initialize(string diskFolder)
    {
        _diskFolder = diskFolder;
        try { Directory.CreateDirectory(diskFolder); } catch { /* memory cache still works */ }
    }

    /// <summary>Returns a cached image immediately if there is one (null result = known to have no art).</summary>
    public static bool TryGetCached(string trackPath, int size, out ImageSource? image)
    {
        var key = Key(trackPath, size);
        lock (Lock)
        {
            if (Memory.TryGetValue(key, out var node))
            {
                Recent.Remove(node);
                Recent.AddFirst(node);
                image = node.Value.image;
                return true;
            }
        }
        image = null;
        return false;
    }

    /// <summary>The file was replaced by another one, or has another cover inside: it is read again when it is next shown. (On disk the covers
    /// are kept by the file's time, so the old one isn't found there.)</summary>
    public static void Forget(string trackPath)
    {
        lock (Lock)
            foreach (var key in Memory.Keys.Where(k => k.EndsWith("|" + trackPath, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Recent.Remove(Memory[key]);
                Memory.Remove(key);
            }
        Interlocked.Increment(ref _forgotten);
        Forgotten?.Invoke(trackPath);
    }

    private static int _forgotten;
    /// <summary>How many covers were forgotten so far: what was shown before another number may be old.</summary>
    public static int ForgottenCount => Volatile.Read(ref _forgotten);
    /// <summary>A file's cover is to be read again (its path). On any thread.</summary>
    public static event Action<string>? Forgotten;

    public static Task<ImageSource?> GetAsync(string trackPath, int size, Request? request = null)
    {
        if (TryGetCached(trackPath, size, out var cached)) return Task.FromResult(cached);
        var key = Key(trackPath, size);
        lock (Lock)
        {
            request ??= new Request();
            if (InFlight.TryGetValue(key, out var running))
            {
                running.Waiting.Add(request);
                return running.Task;
            }
            var task = Task.Run(() => LoadAsync(trackPath, size, key));
            InFlight[key] = (task, [request]);
            return task;
        }
    }

    private static async Task<ImageSource?> LoadAsync(string trackPath, int size, string key)
    {
        await Throttle.WaitAsync().ConfigureAwait(false);
        lock (Lock)
            if (InFlight.TryGetValue(key, out var load) && load.Waiting.TrueForAll(r => r.IsDropped))
            {
                InFlight.Remove(key);   // in the same lock as the check: a newcomer starts a new load
                Throttle.Release();
                return null;            // not remembered as "no cover"
            }
        ImageSource? image = null;
        try
        {
            var diskPath = Path.Combine(_diskFolder, Hash(key, trackPath) + ".jpg");
            if (File.Exists(diskPath))
            {
                image = Decode(await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false), size);
            }
            else
            {
                var bytes = ArtworkExtractor.TryGetImageBytes(trackPath);
                if (bytes is not null)
                {
                    var decoded = Decode(bytes, size);
                    if (decoded is BitmapSource bmp)
                    {
                        image = bmp;
                        TrySaveJpeg(bmp, diskPath);
                    }
                }
            }
        }
        catch
        {
            image = null; // unreadable image data: show the placeholder
        }
        finally
        {
            Throttle.Release();
        }

        lock (Lock)
        {
            InFlight.Remove(key);
            if (!Memory.ContainsKey(key))
            {
                var node = Recent.AddFirst((key, image));
                Memory[key] = node;
                while (Recent.Count > MemoryLimit)
                {
                    var last = Recent.Last!;
                    Recent.RemoveLast();
                    Memory.Remove(last.Value.key);
                }
            }
        }
        return image;
    }

    /// <summary>A cover that isn't in a file (a CD's), read in the background and not kept; null if it can't be read.</summary>
    public static Task<ImageSource?> DecodeAsync(byte[] picture, int size) => Task.Run(() =>
    {
        try { return Decode(picture, size); }
        catch { return null; }   // unreadable image data: show the placeholder
    });

    /// <summary>An artist's photo file, read and decoded in the background at its own size (the store already keeps it small);
    /// null if it can't be read.</summary>
    public static Task<ImageSource?> DecodePhotoAsync(string path) => Task.Run(() =>
    {
        try { return Decode(File.ReadAllBytes(path), 0); }
        catch { return null; }   // missing or unreadable: show the album art
    });

    private static ImageSource? Decode(byte[] bytes, int size)
    {
        using var stream = new MemoryStream(bytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (size > 0) bmp.DecodePixelWidth = size;
        bmp.StreamSource = stream;
        bmp.EndInit();
        bmp.Freeze(); // lets the UI thread use an image made on a background thread
        return bmp;
    }

    private static void TrySaveJpeg(BitmapSource bmp, string path)
    {
        try
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            var temp = path + ".tmp";
            using (var fs = File.Create(temp)) encoder.Save(fs);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // Disk cache is optional.
        }
    }

    private static string Key(string trackPath, int size) => size + "|" + trackPath;

    /// <summary>Includes the file's modified time so re-tagged artwork is picked up.</summary>
    private static string Hash(string key, string trackPath)
    {
        long stamp = 0;
        try { stamp = File.GetLastWriteTimeUtc(trackPath).Ticks; } catch { }
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant() + "|" + stamp));
        return Convert.ToHexString(bytes);
    }
}
