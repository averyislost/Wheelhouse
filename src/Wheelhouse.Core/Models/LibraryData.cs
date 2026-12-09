using System.Text.Json.Serialization;

namespace Wheelhouse.Core.Models;

/// <summary>Everything saved in library.json.</summary>
public sealed class LibraryData
{
    /// <summary>1 = first format; 2 = songs carry Sound Check and a lyrics fingerprint (version-1 libraries are reread once).</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;
    public long NextId { get; set; } = 1;
    public List<Track> Tracks { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
    public List<string> WatchFolders { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, UseStringEnumConverter = true)]
[JsonSerializable(typeof(LibraryData))]
internal partial class LibraryJsonContext : JsonSerializerContext
{
}
