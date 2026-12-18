using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Playback;

/// <summary>
/// Plays audio through Windows (WASAPI shared mode, falling back to the older waveOut API), on the default or a
/// chosen output device. Files are decoded by Media Foundation, which on Windows 10/11 handles MP3, AAC, ALAC,
/// FLAC, WAV and WMA.
/// </summary>
public sealed class NAudioPlayer : IAudioPlayer
{
    // Roughly how long audio sits in the output buffer after we produce it (WASAPI latency + a margin).
    private const int OutputLatencyMs = 160;

    private readonly SynchronizationContext? _context;
    private readonly Func<string, WaveStream> _openReader;
    private IWavePlayer? _output;
    private GaplessSampleProvider? _gapless;
    private SpectrumAnalyzer? _spectrum;
    private EqualizerSampleProvider? _equalizer;
    private EqualizerPlan _equalizerPlan = EqualizerPlan.Off;
    private TransportFader? _fader;
    private VolumeSampleProvider? _volumeStage;
    private float _volume = 1f;
    private PlaybackOptions _options = new();
    private string? _deviceId;
    private int _nextRequest;
    private int _pauseGeneration;
    private bool _disposed;

    /// <param name="openReader">Opens a file; null = Media Foundation.</param>
    /// <param name="openStream">Opens songs that aren't files (an audio CD's); null, or a null answer = the path is a file.</param>
    public NAudioPlayer(Func<string, WaveStream>? openReader = null, Func<string, IPcmStream?>? openStream = null)
    {
        _context = SynchronizationContext.Current;
        var openFile = openReader ?? (path => new MediaFoundationReader(path));
        _openReader = path => openStream?.Invoke(path) is { } stream ? new PcmWaveStream(stream) : openFile(path);
    }

    public event EventHandler<TrackStartedEventArgs>? TrackStarted;
    public event EventHandler<long>? QueueEnded;
    public event EventHandler<PlaybackErrorEventArgs>? Error;

    public PlayerState State { get; private set; } = PlayerState.Stopped;

    public long CurrentTrackId => _gapless?.Current?.TrackId ?? 0;

    public TimeSpan Position => _gapless?.Position ?? TimeSpan.Zero;

    public TimeSpan Duration => _gapless?.Duration ?? TimeSpan.Zero;

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            // Squared curve: a slider at 50% sounds about half as loud, like other players.
            if (_volumeStage is not null) _volumeStage.Volume = _volume * _volume;
        }
    }

    public PlaybackOptions Options
    {
        get => _options;
        set
        {
            _options = value ?? new PlaybackOptions();
            if (_gapless is not null) _gapless.Options = _options;
        }
    }

    private int SmoothMs => Math.Max(0, _options.SmoothTransportMs);

    public string? OutputDeviceId
    {
        get => _deviceId;
        set
        {
            value = string.IsNullOrWhiteSpace(value) ? null : value;
            if (_deviceId == value) return;
            _deviceId = value;
            SwitchOutputDevice();
        }
    }

    public IReadOnlyList<AudioDevice> GetOutputDevices()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                .Select(d => new AudioDevice(d.ID, d.FriendlyName))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch
        {
            return Array.Empty<AudioDevice>();
        }
    }

    public void Play(string path, long trackId, float gain = 1f)
    {
        var previous = CurrentTrackId;
        TrackSource source;
        try
        {
            // Open first so a bad file doesn't interrupt what's currently playing.
            // The output runs at this file's own sample rate, so it is never resampled.
            source = TrackSource.FromReader(_openReader(path), path, trackId, 0, gain: gain);
        }
        catch (Exception ex)
        {
            RaiseError(trackId, $"Couldn't play this file: {ex.Message}");
            return;
        }

        // The old song fades out on its own output while the new one starts.
        RetireOutput();
        _pauseGeneration++;
        BuildChain(source);

        try
        {
            _output = CreateOutput(_volumeStage!);
            _output.Play();
            State = PlayerState.Playing;
            _spectrum!.Silent = false;
        }
        catch (Exception ex)
        {
            TearDownNow();
            State = PlayerState.Stopped;
            RaiseError(trackId, $"Couldn't open the audio device: {ex.Message}", deviceFailed: true);
            return;
        }

        Raise(TrackStarted, new TrackStartedEventArgs(trackId, previous, false));
    }

    public LoadResult Load(string path, long trackId, TimeSpan position, float gain = 1f)
    {
        TrackSource source;
        try
        {
            source = TrackSource.FromReader(_openReader(path), path, trackId, 0, gain: gain);
        }
        catch
        {
            return LoadResult.FileFailed;
        }

        RetireOutput();
        _pauseGeneration++;
        BuildChain(source);
        try
        {
            if (position > TimeSpan.Zero) _gapless!.Seek(position);
        }
        catch
        {
            // The file opened but can't be positioned: treat it as a bad file.
            TearDownNow();
            State = PlayerState.Stopped;
            return LoadResult.FileFailed;
        }
        // Start fully faded down, so Resume fades up from silence.
        _fader!.FadeTo(0, 0);
        _spectrum!.Silent = true;
        try
        {
            // The device is opened now but not started; Resume starts it.
            _output = CreateOutput(_volumeStage!);
            State = PlayerState.Paused;
            return LoadResult.Ok;
        }
        catch
        {
            TearDownNow();
            State = PlayerState.Stopped;
            return LoadResult.DeviceFailed;
        }
    }

    /// <summary>Builds a fresh chain (gapless → equalizer → spectrum → transport fades → volume) around the first song.</summary>
    private void BuildChain(TrackSource source)
    {
        var rateOut = source.Samples.WaveFormat.SampleRate;
        _gapless = new GaplessSampleProvider(rateOut) { Options = _options };
        _gapless.Transitioned += OnTransitioned;
        _gapless.Ended += OnEnded;
        _gapless.Failed += OnFailed;
        _gapless.SetCurrent(source);
        var gapless = _gapless;
        _equalizer = new EqualizerSampleProvider(gapless, () => gapless.Current?.TrackId ?? 0) { Plan = _equalizerPlan };
        _spectrum = new SpectrumAnalyzer(_equalizer);
        _fader = new TransportFader(_spectrum);
        _volumeStage = new VolumeSampleProvider(_fader) { Volume = _volume * _volume };
    }

    public void SetNext(string? path, long trackId, bool continuous = false, float gain = 1f)
    {
        var request = Interlocked.Increment(ref _nextRequest);
        var gapless = _gapless;
        if (gapless is null) return;
        if (path is null)
        {
            gapless.SetNext(null);
            return;
        }
        // Already loaded with the same album setting and gain: nothing to do. (If only those changed, reopen it.)
        if (gapless.NextTrackId == trackId && gapless.NextContinuous == continuous && gapless.NextGain == gain) return;

        // Open in the background; drop the result if another request came in meanwhile.
        Task.Run(() =>
        {
            try
            {
                var next = TrackSource.Open(path, trackId, gapless.WaveFormat.SampleRate, _openReader, continuous, gain);
                if (request == Volatile.Read(ref _nextRequest) && ReferenceEquals(gapless, _gapless)) gapless.SetNext(next);
                else next.Dispose();
            }
            catch
            {
                // Unreadable next file: playback will stop at the end of this one and the error shows then.
                if (request == Volatile.Read(ref _nextRequest) && ReferenceEquals(gapless, _gapless)) gapless.SetNext(null);
            }
        });
    }

    public void Pause() => Pause(SmoothMs);

    public void Pause(int fadeMs)
    {
        if (State != PlayerState.Playing || _output is null) return;
        fadeMs = Math.Max(0, fadeMs);
        State = PlayerState.Paused;
        if (_spectrum is not null) _spectrum.Silent = true;
        var output = _output;
        var generation = ++_pauseGeneration;
        if (fadeMs == 0 || _fader is null)
        {
            output.Pause();
            return;
        }
        // Fade down, then pause the device once the faded audio has left the buffer.
        _fader.FadeTo(0, fadeMs);
        After(fadeMs + OutputLatencyMs, () =>
        {
            if (generation == _pauseGeneration && State == PlayerState.Paused && ReferenceEquals(output, _output))
                output.Pause();
        });
    }

    public void Resume()
    {
        if (State != PlayerState.Paused || _output is null) return;
        _pauseGeneration++;
        if (_output.PlaybackState != PlaybackState.Playing) _output.Play();
        _fader?.FadeTo(1, SmoothMs);
        State = PlayerState.Playing;
        if (_spectrum is not null) _spectrum.Silent = false;
    }

    public void Stop()
    {
        RetireOutput();
        State = PlayerState.Stopped;
    }

    public void Seek(TimeSpan position)
    {
        var gapless = _gapless;
        var fader = _fader;
        if (gapless is null) return;
        if (State != PlayerState.Playing || SmoothMs == 0 || fader is null)
        {
            gapless.Seek(position);
            return;
        }
        // Dip the volume, jump while silent (on the audio thread), then come back up.
        var ms = Math.Min(SmoothMs, 80);
        fader.FadeTo(0, ms, () =>
        {
            gapless.Seek(position);
            fader.FadeTo(1, ms);
        });
    }

    public void GetSpectrum(float[] bands)
    {
        if (_spectrum is null || State != PlayerState.Playing) Array.Clear(bands);
        else _spectrum.GetBands(bands);
    }

    public void SetEqualizer(EqualizerPlan plan)
    {
        _equalizerPlan = plan ?? EqualizerPlan.Off;
        var stage = _equalizer;
        if (stage is not null) stage.Plan = _equalizerPlan;
    }

    private IWavePlayer CreateOutput(ISampleProvider source)
    {
        try
        {
            var device = FindDevice(_deviceId);
            var wasapi = device is null
                ? new WasapiOut(AudioClientShareMode.Shared, true, 120)
                : new WasapiOut(device, AudioClientShareMode.Shared, true, 120);
            wasapi.PlaybackStopped += OnOutputStopped;
            wasapi.Init(source);
            return wasapi;
        }
        catch
        {
            var waveOut = new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 3 };
            waveOut.PlaybackStopped += OnOutputStopped;
            waveOut.Init(source);
            return waveOut;
        }
    }

    /// <summary>The chosen device if it is still plugged in; otherwise null (= Windows default).</summary>
    private static MMDevice? FindDevice(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDevice(id);
            return device.State == DeviceState.Active ? device : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Moves the running chain to the newly chosen device, keeping the song and position.</summary>
    private void SwitchOutputDevice()
    {
        if (_output is null || _volumeStage is null) return;
        var old = _output;
        old.PlaybackStopped -= OnOutputStopped;
        try { old.Stop(); } catch { /* device gone */ }
        old.Dispose();
        _output = null;
        try
        {
            _output = CreateOutput(_volumeStage);
            if (State == PlayerState.Playing) _output.Play();
        }
        catch (Exception ex)
        {
            DropDeadOutput($"Couldn't open the audio device: {ex.Message}");
        }
    }

    private void OnOutputStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null) return;
        var message = e.Exception.Message;
        Post(() =>
        {
            if (!ReferenceEquals(sender, _output)) return;   // an output already replaced or closed
            DropDeadOutput($"The audio device stopped: {message}");
        });
    }

    /// <summary>
    /// The output device failed under a loaded song: note the song and where it was, close everything (a dead output
    /// can't be resumed) and report a device failure with that spot, so the song can be opened again on a fresh output.
    /// </summary>
    private void DropDeadOutput(string message)
    {
        var id = CurrentTrackId;
        var position = Position;
        TearDownNow();
        State = PlayerState.Stopped;
        Raise(Error, new PlaybackErrorEventArgs(id, message, deviceFailed: true, position: position));
    }

    private void OnTransitioned(TrackSource finished, TrackSource started) =>
        Post(() => Raise(TrackStarted, new TrackStartedEventArgs(started.TrackId, finished.TrackId, true)));

    private void OnFailed(TrackSource source, Exception ex)
    {
        if (!source.IsStream)
        {
            Post(() => RaiseError(source.TrackId, $"Playback stopped: {ex.Message}"));
            return;
        }
        var gapless = _gapless;
        Post(() =>
        {
            // Ignore if a new track was started in the meantime.
            if (!ReferenceEquals(gapless, _gapless)) return;
            Stop();
            RaiseError(source.TrackId, ex.Message);   // written to be shown as it is ("The CD was taken out.")
        });
    }

    private void OnEnded(TrackSource finished)
    {
        var gapless = _gapless;
        Post(() =>
        {
            // Ignore if a new track was started in the meantime.
            if (!ReferenceEquals(gapless, _gapless)) return;
            Stop();
            Raise(QueueEnded, finished.TrackId);
        });
    }

    /// <summary>
    /// Detaches the current output. If it is audible it fades out first and is closed a moment later,
    /// so stopping or switching songs never clicks.
    /// </summary>
    private void RetireOutput()
    {
        var output = _output;
        var gapless = _gapless;
        var fader = _fader;
        var audible = State == PlayerState.Playing && output?.PlaybackState == PlaybackState.Playing;
        _output = null;
        _gapless = null;
        _spectrum = null;
        _equalizer = null;
        _fader = null;
        _volumeStage = null;
        if (gapless is not null)
        {
            gapless.Transitioned -= OnTransitioned;
            gapless.Ended -= OnEnded;
            gapless.Failed -= OnFailed;
        }
        if (output is not null) output.PlaybackStopped -= OnOutputStopped;

        if (audible && SmoothMs > 0 && fader is not null)
        {
            fader.FadeTo(0, SmoothMs);
            Task.Delay(SmoothMs + OutputLatencyMs).ContinueWith(_ => Close(output, gapless));
        }
        else Close(output, gapless);
    }

    private void TearDownNow()
    {
        var output = _output;
        var gapless = _gapless;
        _output = null;
        _gapless = null;
        _spectrum = null;
        _equalizer = null;
        _fader = null;
        _volumeStage = null;
        if (output is not null) output.PlaybackStopped -= OnOutputStopped;
        Close(output, gapless);
    }

    private static void Close(IWavePlayer? output, GaplessSampleProvider? gapless)
    {
        if (output is not null)
        {
            try { output.Stop(); } catch { /* device gone */ }
            try { output.Dispose(); } catch { /* device gone */ }
        }
        gapless?.Dispose();
    }

    /// <summary>Runs <paramref name="action"/> on the player's thread after a delay.</summary>
    private void After(int ms, Action action) => Task.Delay(ms).ContinueWith(_ => Post(action));

    private void RaiseError(long trackId, string message, bool deviceFailed = false) =>
        Raise(Error, new PlaybackErrorEventArgs(trackId, message, deviceFailed));

    private void Raise<T>(EventHandler<T>? handler, T args) => handler?.Invoke(this, args);

    private void Post(Action action)
    {
        if (_context is null) action();
        else _context.Post(_ => { if (!_disposed) action(); }, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TearDownNow();
    }
}
