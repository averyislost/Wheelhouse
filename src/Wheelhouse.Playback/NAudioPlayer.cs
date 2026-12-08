using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Playback;

/// <summary>
/// Plays audio through Windows (WASAPI shared mode, falling back to the older waveOut API).
/// Files are decoded by Media Foundation, which on Windows 10/11 handles MP3, AAC, ALAC, FLAC, WAV and WMA.
/// </summary>
public sealed class NAudioPlayer : IAudioPlayer
{
    private readonly SynchronizationContext? _context;
    private readonly Func<string, WaveStream> _openReader;
    private IWavePlayer? _output;
    private GaplessSampleProvider? _gapless;
    private SpectrumAnalyzer? _spectrum;
    private VolumeSampleProvider? _volumeStage;
    private float _volume = 0.8f;
    private int _nextRequest;
    private bool _disposed;

    public NAudioPlayer(Func<string, WaveStream>? openReader = null)
    {
        _context = SynchronizationContext.Current;
        _openReader = openReader ?? (path => new MediaFoundationReader(path));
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

    public void Play(string path, long trackId)
    {
        var previous = CurrentTrackId;
        TrackSource source;
        try
        {
            // Open first so a bad file doesn't interrupt what's currently playing.
            // The output runs at this file's own sample rate, so it is never resampled.
            source = TrackSource.FromReader(_openReader(path), path, trackId, 0);
        }
        catch (Exception ex)
        {
            RaiseError(trackId, $"Couldn't play this file: {ex.Message}");
            return;
        }

        TearDownOutput();

        var rateOut = source.Samples.WaveFormat.SampleRate;
        _gapless = new GaplessSampleProvider(rateOut);
        _gapless.Transitioned += OnTransitioned;
        _gapless.Ended += OnEnded;
        _gapless.Failed += (src, ex) => Post(() => RaiseError(src.TrackId, $"Playback stopped: {ex.Message}"));
        _gapless.SetCurrent(source);
        _spectrum = new SpectrumAnalyzer(_gapless);
        _volumeStage = new VolumeSampleProvider(_spectrum) { Volume = _volume * _volume };

        try
        {
            _output = CreateOutput(_volumeStage);
            _output.Play();
            State = PlayerState.Playing;
            _spectrum.Silent = false;
        }
        catch (Exception ex)
        {
            TearDownOutput();
            RaiseError(trackId, $"Couldn't open the audio device: {ex.Message}");
            return;
        }

        Raise(TrackStarted, new TrackStartedEventArgs(trackId, previous, false));
    }

    public void SetNext(string? path, long trackId)
    {
        var request = Interlocked.Increment(ref _nextRequest);
        var gapless = _gapless;
        if (gapless is null) return;
        if (path is null)
        {
            gapless.SetNext(null);
            return;
        }
        if (gapless.NextTrackId == trackId) return;

        // Open in the background; drop the result if another request came in meanwhile.
        Task.Run(() =>
        {
            try
            {
                var next = TrackSource.Open(path, trackId, gapless.WaveFormat.SampleRate, _openReader);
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

    public void Pause()
    {
        if (State != PlayerState.Playing || _output is null) return;
        _output.Pause();
        State = PlayerState.Paused;
        if (_spectrum is not null) _spectrum.Silent = true;
    }

    public void Resume()
    {
        if (State != PlayerState.Paused || _output is null) return;
        _output.Play();
        State = PlayerState.Playing;
        if (_spectrum is not null) _spectrum.Silent = false;
    }

    public void Stop()
    {
        TearDownOutput();
        State = PlayerState.Stopped;
    }

    public void Seek(TimeSpan position) => _gapless?.Seek(position);

    public void GetSpectrum(float[] bands)
    {
        if (_spectrum is null || State != PlayerState.Playing) Array.Clear(bands);
        else _spectrum.GetBands(bands);
    }

    private IWavePlayer CreateOutput(ISampleProvider source)
    {
        try
        {
            var wasapi = new WasapiOut(AudioClientShareMode.Shared, true, 120);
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

    private void OnOutputStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null && ReferenceEquals(sender, _output))
            Post(() => RaiseError(CurrentTrackId, $"The audio device stopped: {e.Exception.Message}"));
    }

    private void OnTransitioned(TrackSource finished, TrackSource started) =>
        Post(() => Raise(TrackStarted, new TrackStartedEventArgs(started.TrackId, finished.TrackId, true)));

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

    private void TearDownOutput()
    {
        var output = _output;
        _output = null;
        if (output is not null)
        {
            output.PlaybackStopped -= OnOutputStopped;
            try { output.Stop(); } catch { /* device gone */ }
            output.Dispose();
        }
        _gapless?.Dispose();
        _gapless = null;
        _spectrum = null;
        _volumeStage = null;
    }

    private void RaiseError(long trackId, string message) => Raise(Error, new PlaybackErrorEventArgs(trackId, message));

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
        TearDownOutput();
    }
}
