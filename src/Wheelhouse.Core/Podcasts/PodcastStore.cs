using System.Text.Json;
using System.Text.Json.Serialization;
using Wheelhouse.Core.Library;

namespace Wheelhouse.Core.Podcasts;

public sealed class PodcastData
{
    public List<PodcastShow> Shows { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(PodcastData))]
internal partial class PodcastJsonContext : JsonSerializerContext
{
}

/// <summary>The subscriptions in podcasts.json, beside library.json, and the shows' covers in the folder Podcasts. A save
/// swaps a finished file in and keeps the one before it, which is read when the newer one is damaged.</summary>
public sealed class PodcastStore
{
    private readonly string _folder;
    private readonly object _lock = new();

    public PodcastStore(string folder) => _folder = folder;

    public string FilePath => Path.Combine(_folder, "podcasts.json");
    private string PreviousPath => Path.Combine(_folder, "podcasts.prev.json");

    /// <summary>False when there is a file but neither it nor the one before could be read: it must not be written over.</summary>
    public bool CanSave { get; private set; } = true;

    public PodcastData Load()
    {
        lock (_lock)
        {
            var found = false;
            foreach (var path in new[] { FilePath, PreviousPath })
            {
                if (!File.Exists(path)) continue;
                found = true;
                try
                {
                    using var stream = File.OpenRead(path);
                    if (JsonSerializer.Deserialize(stream, PodcastJsonContext.Default.PodcastData) is not { } data) continue;
                    data.Shows ??= new();
                    data.Shows.RemoveAll(s => s is null || string.IsNullOrEmpty(s.Feed));
                    foreach (var show in data.Shows) (show.Episodes ??= new()).RemoveAll(e => e is null || string.IsNullOrEmpty(e.Guid));
                    return data;
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            }
            CanSave = !found;
            return new PodcastData();
        }
    }

    public void Save(PodcastData data)
    {
        lock (_lock)
        {
            if (!CanSave) throw new IOException("the saved list of podcasts couldn't be read, so it is left as it is");
            Directory.CreateDirectory(_folder);
            var temp = FilePath + ".tmp";
            AtomicFile.WriteTemp(temp, stream => JsonSerializer.Serialize(stream, data, PodcastJsonContext.Default.PodcastData));
            AtomicFile.Swap(temp, FilePath, PreviousPath);
        }
    }

    /// <summary>Where a show's cover is kept (whether or not there is one).</summary>
    public string CoverPath(string feed)
    {
        var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(feed)))[..24].ToLowerInvariant();
        return Path.Combine(_folder, "Podcasts", name + ".jpg");
    }
}
