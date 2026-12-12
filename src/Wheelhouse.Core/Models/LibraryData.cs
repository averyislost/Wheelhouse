using System.Text.Json.Serialization;

namespace Wheelhouse.Core.Models;

/// <summary>Everything saved in library.json.</summary>
public sealed class LibraryData
{
    /// <summary>1 = first format; 2 = songs carry Sound Check and a lyrics fingerprint; 3 = every artist, composer
    /// and genre in a file is kept, not just the first; 4 = tags made only of invisible characters read as blank
    /// (older libraries are reread once); 5 = songs carry the ReplayGain album gain and peaks for volume levelling.</summary>
    public const int CurrentVersion = 5;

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
