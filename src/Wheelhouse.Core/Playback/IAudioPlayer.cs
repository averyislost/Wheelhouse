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

/// <summary>An audio output device Windows can play to.</summary>
public sealed record AudioDevice(string Id, string Name);

/// <summary>
/// How playback starts, stops and moves between songs. All times are in milliseconds; 0 turns a feature off.
/// </summary>
/// <param name="SmoothTransportMs">Short volume ramp on pause, resume, seek and stop, so they never click.</param>
/// <param name="FadeInMs">Fade in at the start of each song.</param>
/// <param name="FadeOutMs">Fade out at the end of each song.</param>
/// <param name="GapMs">Positive: silence between songs. Negative: songs overlap (crossfade) by this much.</param>
public sealed record PlaybackOptions(int SmoothTransportMs = 150, int FadeInMs = 0, int FadeOutMs = 0, int GapMs = 0);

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

    /// <summary>Fades, gap/overlap and smooth transport. Can be changed while playing.</summary>
    PlaybackOptions Options { get; set; }

    /// <summary>Output device id from <see cref="GetOutputDevices"/>; null or empty = the Windows default device.</summary>
    string? OutputDeviceId { get; set; }

    IReadOnlyList<AudioDevice> GetOutputDevices();

    /// <summary>
    /// Opens the following track ahead of time so it starts with no gap. Null clears it.
    /// <paramref name="continuous"/> = it directly follows the current track on the same album, so it is
    /// joined seamlessly with no fades, gap or overlap.
    /// </summary>
    void SetNext(string? path, long trackId, bool continuous = false);

    void Pause();
    void Resume();
    void Stop();
    void Seek(TimeSpan position);

    /// <summary>Fills <paramref name="bands"/> with levels from 0 to 1 for the visualizer.</summary>
    void GetSpectrum(float[] bands);
}
