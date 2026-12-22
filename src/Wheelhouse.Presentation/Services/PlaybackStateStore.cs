using System.Text.Json;
using System.Text.Json.Serialization;
using Wheelhouse.Core.Library;

namespace Wheelhouse.Presentation.Services;

/// <summary>
/// Where playback was when Wheelhouse closed: the song, how far into it, Up Next, the list it was playing from and the
/// shuffle order. Song ids only, never paths. Saved as playback-state.json beside settings.json.
/// </summary>
public sealed class PlaybackQueueState
{
    /// <summary>The song that was playing (or paused).</summary>
    public long CurrentId { get; set; }

    /// <summary>How far into that song, in milliseconds.</summary>
    public long PositionMs { get; set; }

    /// <summary>The name of the list playback started from (shown as "Next from …").</summary>
    public string ContextName { get; set; } = "";

    /// <summary>That list, in its own order.</summary>
    public List<long> Context { get; set; } = new();

    /// <summary>The play order of that list (shuffled or not).</summary>
    public List<long> Order { get; set; } = new();

    /// <summary>Where the current song is in <see cref="Order"/>; -1 when it isn't in it (e.g. it came from Up Next).</summary>
    public int OrderPosition { get; set; } = -1;

    /// <summary>Songs queued with Play Next / Add to Up Next, in order.</summary>
    public List<long> UpNext { get; set; } = new();

    public bool Shuffle { get; set; }

    /// <summary><see cref="PlaybackQueue.InOrder"/>: a book or a show's episodes.</summary>
    public bool InOrder { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(PlaybackQueueState))]
internal partial class PlaybackStateJsonContext : JsonSerializerContext
{
}

/// <summary>Reads and writes playback-state.json. Never throws: a missing or damaged file just means "start empty".</summary>
public sealed class PlaybackStateStore
{
    public const string FileName = "playback-state.json";

    public PlaybackStateStore(string folder) => FilePath = Path.Combine(folder, FileName);

    public string FilePath { get; }

    /// <summary>The saved state, or null when there is none or it can't be read.</summary>
    public PlaybackQueueState? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var state = JsonSerializer.Deserialize(File.ReadAllText(FilePath), PlaybackStateJsonContext.Default.PlaybackQueueState);
            return state is { CurrentId: > 0 } ? state : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Saves the state (temp file, then swapped in). Null = nothing was playing: the old file is removed.</summary>
    public void Save(PlaybackQueueState? state)
    {
        try
        {
            if (state is null)
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            AtomicFile.WriteTemp(temp, stream => JsonSerializer.Serialize(stream, state, PlaybackStateJsonContext.Default.PlaybackQueueState));
            AtomicFile.Swap(temp, FilePath);
        }
        catch (Exception)
        {
            // Not critical, and this runs while Wheelhouse closes, so nothing may escape: next time starts empty.
        }
    }
}
