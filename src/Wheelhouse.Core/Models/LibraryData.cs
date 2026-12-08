using System.Text.Json.Serialization;

namespace Wheelhouse.Core.Models;

/// <summary>Everything saved in library.json.</summary>
public sealed class LibraryData
{
    public const int CurrentVersion = 1;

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
