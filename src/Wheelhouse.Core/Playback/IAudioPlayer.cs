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
    public PlaybackErrorEventArgs(long trackId, string message, bool deviceFailed = false, TimeSpan? position = null)
    {
        TrackId = trackId;
        Message = message;
        DeviceFailed = deviceFailed;
        Position = position;
    }

    /// <summary>Where the song was when the device dropped out (null when not known, e.g. it never started).</summary>
    public TimeSpan? Position { get; }

    public long TrackId { get; }
    public string Message { get; }

    /// <summary>The audio device failed, not the song: another song wouldn't play either, so don't move on.</summary>
    public bool DeviceFailed { get; }
}

/// <summary>What happened when a song was opened paused (<see cref="IAudioPlayer.Load"/>).</summary>
public enum LoadResult
{
    /// <summary>Opened and ready; Resume plays it.</summary>
    Ok,

    /// <summary>The song's file couldn't be opened or read (another song may work).</summary>
    FileFailed,

    /// <summary>The audio device couldn't be opened (no other song would work either).</summary>
    DeviceFailed,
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

    /// <summary>Plays a song from the start. <paramref name="gain"/> is its volume-levelling multiplier (1 = as it
    /// is), applied for the whole song.</summary>
    void Play(string path, long trackId, float gain = 1f);

    /// <summary>
    /// Opens a song paused at <paramref name="position"/> without making a sound, so <see cref="Resume"/> carries on
    /// from there (used to pick up where the last session left off). No <see cref="TrackStarted"/> is raised and no
    /// error is shown; the result says whether the file or the audio device was the problem.
    /// </summary>
    LoadResult Load(string path, long trackId, TimeSpan position, float gain = 1f);

    /// <summary>Fades, gap/overlap and smooth transport. Can be changed while playing.</summary>
    PlaybackOptions Options { get; set; }

    /// <summary>Output device id from <see cref="GetOutputDevices"/>; null or empty = the Windows default device.</summary>
    string? OutputDeviceId { get; set; }

    IReadOnlyList<AudioDevice> GetOutputDevices();

    /// <summary>
    /// Opens the following track ahead of time so it starts with no gap. Null clears it.
    /// <paramref name="continuous"/> = it directly follows the current track on the same album, so it is
    /// joined seamlessly with no fades, gap or overlap. <paramref name="gain"/> is its volume-levelling multiplier.
    /// </summary>
    void SetNext(string? path, long trackId, bool continuous = false, float gain = 1f);

    void Pause();

    /// <summary>Pauses with a fade of the given length (the sleep timer's slow fade-out).</summary>
    void Pause(int fadeMs);

    void Resume();
    void Stop();
    void Seek(TimeSpan position);

    /// <summary>Fills <paramref name="bands"/> with levels from 0 to 1 for the visualizer.</summary>
    void GetSpectrum(float[] bands);

    /// <summary>The equalizer: the main setting (null = Off) and the playing/next songs' own settings. Takes effect
    /// within about 50 ms, also while playing; kept for the next songs and new chains.</summary>
    void SetEqualizer(EqualizerPlan plan);
}
