namespace Wheelhouse.Core.Playback;

public enum PlayerState
{
    Stopped,
    Playing,
    Paused,
}

public sealed class TrackStartedEventArgs : EventArgs
{
    public TrackStartedEventArgs(long trackId, long previousTrackId, bool previousFinished)
    {
        TrackId = trackId;
        PreviousTrackId = previousTrackId;
        PreviousFinished = previousFinished;
    }

    /// <summary>The track now playing.</summary>
    public long TrackId { get; }

    /// <summary>The track that was playing before, or 0.</summary>
    public long PreviousTrackId { get; }

    /// <summary>True when the previous track played to its end (counts as a play).</summary>
    public bool PreviousFinished { get; }
}

public sealed class PlaybackErrorEventArgs : EventArgs
{
    public PlaybackErrorEventArgs(long trackId, string message)
    {
        TrackId = trackId;
        Message = message;
    }

    public long TrackId { get; }
    public string Message { get; }
}

/// <summary>
/// Audio output. Events may be raised on any thread; listeners marshal to the UI themselves.
/// </summary>
public interface IAudioPlayer : IDisposable
{
    /// <summary>A new track began, either because Play was called or because the queued next track took over (gapless).</summary>
    event EventHandler<TrackStartedEventArgs>? TrackStarted;

    /// <summary>The last track ended and nothing was queued after it.</summary>
    event EventHandler<long>? QueueEnded;

    event EventHandler<PlaybackErrorEventArgs>? Error;

    PlayerState State { get; }
    long CurrentTrackId { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }

    /// <summary>0.0 – 1.0.</summary>
    float Volume { get; set; }

    void Play(string path, long trackId);

    /// <summary>Opens the following track ahead of time so it starts with no gap. Null clears it.</summary>
    void SetNext(string? path, long trackId);

    void Pause();
    void Resume();
    void Stop();
    void Seek(TimeSpan position);

    /// <summary>Fills <paramref name="bands"/> with levels from 0 to 1 for the visualizer.</summary>
    void GetSpectrum(float[] bands);
}
