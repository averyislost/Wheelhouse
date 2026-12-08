using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Playback;

/// <summary>An open audio file, converted to the output's sample format.</summary>
internal sealed class TrackSource : IDisposable
{
    private TrackSource(long trackId, string path, WaveStream reader, ISampleProvider samples)
    {
        TrackId = trackId;
        Path = path;
        Reader = reader;
        Samples = samples;
        TotalFrames = (long)(reader.TotalTime.TotalSeconds * samples.WaveFormat.SampleRate);
    }

    /// <summary>Directly follows the previous track on the same album: joined seamlessly, no fades or gap.</summary>
    public bool Continuous { get; init; }

    /// <summary>Frames (at the output rate) handed out so far; drives the fade envelope.</summary>
    public long FramesPlayed { get; set; }
    public long TotalFrames { get; }
    public long FadeInFrames { get; set; }
    public long FadeOutFrames { get; set; }

    /// <summary>Reads samples and applies the fade-in / fade-out envelope.</summary>
    public int ReadEnveloped(float[] buffer, int offset, int count, bool allowFadeOut)
    {
        var n = Samples.Read(buffer, offset, count);
        var frames = n / 2;
        var fadeOut = allowFadeOut ? FadeOutFrames : 0;
        var start = FramesPlayed;
        if ((FadeInFrames > 0 && start < FadeInFrames) || (fadeOut > 0 && TotalFrames - (start + frames) < fadeOut))
        {
            for (var f = 0; f < frames; f++)
            {
                var g = FadeCurve.Envelope(start + f, TotalFrames, FadeInFrames, fadeOut);
                if (g >= 1f) continue;
                buffer[offset + f * 2] *= g;
                buffer[offset + f * 2 + 1] *= g;
            }
        }
        FramesPlayed += frames;
        return n;
    }

    public long TrackId { get; }
    public string Path { get; }
    public WaveStream Reader { get; }
    public ISampleProvider Samples { get; private set; }

    public static TrackSource Open(string path, long trackId, int outputSampleRate, Func<string, WaveStream> openReader, bool continuous = false) =>
        FromReader(openReader(path), path, trackId, outputSampleRate, continuous);

    /// <summary>Wraps an already-open reader. Pass 0 as the rate to keep the file's own sample rate.</summary>
    public static TrackSource FromReader(WaveStream reader, string path, long trackId, int outputSampleRate, bool continuous = false)
    {
        if (outputSampleRate <= 0) outputSampleRate = reader.WaveFormat.SampleRate;
        try
        {
            return new TrackSource(trackId, path, reader, Convert(reader, outputSampleRate)) { Continuous = continuous };
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>Rebuilds the conversion chain (after a seek, so the resampler starts clean).</summary>
    public void ResetChain(int outputSampleRate) => Samples = Convert(Reader, outputSampleRate);

    private static ISampleProvider Convert(WaveStream reader, int outputSampleRate)
    {
        IWaveProvider source = reader;
        if (reader.WaveFormat.Encoding == WaveFormatEncoding.Extensible) source = new PlainFormatWaveProvider(reader, reader.WaveFormat);
        ISampleProvider s = source.ToSampleProvider();
        if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
        else if (s.WaveFormat.Channels > 2) s = new StereoDownmixSampleProvider(s);
        if (s.WaveFormat.SampleRate != outputSampleRate) s = new WdlResamplingSampleProvider(s, outputSampleRate);
        return s;
    }

    public void Dispose() => Reader.Dispose();
}

/// <summary>
/// Presents a WAVE_FORMAT_EXTENSIBLE stream (common for multichannel and 24-bit WAV files) as plain PCM
/// or float. The sample data is laid out identically; only the format header differs.
/// </summary>
internal sealed class PlainFormatWaveProvider : IWaveProvider
{
    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");
    private readonly IWaveProvider _source;

    public PlainFormatWaveProvider(IWaveProvider source, WaveFormat format)
    {
        _source = source;
        WaveFormat = format is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype
            ? WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels)
            : new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(byte[] buffer, int offset, int count) => _source.Read(buffer, offset, count);
}

/// <summary>Folds surround files down to stereo (ITU-style for 5.1, a simple left/right average otherwise).</summary>
internal sealed class StereoDownmixSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private float[] _buffer = Array.Empty<float>();

    public StereoDownmixSampleProvider(ISampleProvider source)
    {
        _source = source;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        var channels = _source.WaveFormat.Channels;
        var frames = count / 2;
        var needed = frames * channels;
        if (_buffer.Length < needed) _buffer = new float[needed];
        var read = _source.Read(_buffer, 0, needed);
        var framesRead = read / channels;
        const float c = 0.7071f;
        for (var f = 0; f < framesRead; f++)
        {
            var i = f * channels;
            float l, r;
            if (channels == 6)
            {
                // FL FR FC LFE BL BR
                l = (_buffer[i] + c * _buffer[i + 2] + c * _buffer[i + 4]) / (1 + 2 * c);
                r = (_buffer[i + 1] + c * _buffer[i + 2] + c * _buffer[i + 5]) / (1 + 2 * c);
            }
            else
            {
                l = 0; r = 0;
                for (var ch = 0; ch < channels; ch++)
                {
                    if (ch % 2 == 0) l += _buffer[i + ch];
                    else r += _buffer[i + ch];
                }
                l /= (channels + 1) / 2;
                r /= channels / 2;
            }
            buffer[offset + f * 2] = l;
            buffer[offset + f * 2 + 1] = r;
        }
        return framesRead * 2;
    }
}

/// <summary>
/// Plays tracks back to back. By default the next file (opened ahead of time) takes over mid-buffer with no gap.
/// <see cref="Options"/> can add a fade in/out on each song, silence between songs, or an overlap (crossfade);
/// tracks marked <see cref="TrackSource.Continuous"/> (next track of the same album) always join seamlessly.
/// Outputs silence when empty so the audio device keeps running smoothly.
/// </summary>
internal sealed class GaplessSampleProvider : ISampleProvider, IDisposable
{
    private readonly object _lock = new();
    private TrackSource? _current;
    private TrackSource? _next;
    private TrackSource? _outgoing;   // previous song still fading out during an overlap
    private TrackSource? _gapNext;    // song waiting for the silence gap to finish
    private long _gapLeft;            // frames of silence still to play
    private float[] _mix = Array.Empty<float>();

    public GaplessSampleProvider(int sampleRate)
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public PlaybackOptions Options { get; set; } = new();

    /// <summary>Raised on the audio thread: (finished track, new track).</summary>
    public event Action<TrackSource, TrackSource>? Transitioned;

    /// <summary>Raised on the audio thread when the last track finished and nothing was queued.</summary>
    public event Action<TrackSource>? Ended;

    /// <summary>Raised on the audio thread when a file fails while decoding.</summary>
    public event Action<TrackSource, Exception>? Failed;

    public TrackSource? Current
    {
        get { lock (_lock) return _current; }
    }

    /// <summary>Sets the first track. It fades in if the options ask for it.</summary>
    public void SetCurrent(TrackSource source)
    {
        TrackSource? old;
        lock (_lock)
        {
            old = _current;
            source.FadeInFrames = Frames(Options.FadeInMs);
            _current = source;
        }
        DisposeLater(old);
    }

    public void SetNext(TrackSource? source)
    {
        TrackSource? old;
        lock (_lock)
        {
            old = _next;
            _next = source;
        }
        DisposeLater(old);
    }

    public long NextTrackId
    {
        get { lock (_lock) return _next?.TrackId ?? 0; }
    }

    public bool NextContinuous
    {
        get { lock (_lock) return _next?.Continuous ?? false; }
    }

    public TimeSpan Position
    {
        get { lock (_lock) return _current?.Reader.CurrentTime ?? TimeSpan.Zero; }
    }

    public TimeSpan Duration
    {
        get { lock (_lock) return _current?.Reader.TotalTime ?? TimeSpan.Zero; }
    }

    public void Seek(TimeSpan position)
    {
        lock (_lock)
        {
            if (_current is null) return;
            // Seeking cancels a crossfade or gap in progress.
            DisposeLater(_outgoing);
            _outgoing = null;
            if (_gapLeft > 0 || _gapNext is not null)
            {
                _gapLeft = 0;
                if (_next is null) _next = _gapNext;
                else DisposeLater(_gapNext);
                _gapNext = null;
            }
            var total = _current.Reader.TotalTime;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (total > TimeSpan.Zero && position > total) position = total - TimeSpan.FromMilliseconds(50);
            _current.Reader.CurrentTime = position;
            _current.ResetChain(WaveFormat.SampleRate);
            _current.FramesPlayed = (long)(position.TotalSeconds * WaveFormat.SampleRate);
        }
    }

    private long Frames(int ms) => ms <= 0 ? 0 : (long)ms * WaveFormat.SampleRate / 1000;

    public int Read(float[] buffer, int offset, int count)
    {
        var total = 0;
        lock (_lock)
        {
            var o = Options;
            var guard = 0;
            while (total < count && guard++ < 8)
            {
                // Silence between songs.
                if (_gapLeft > 0)
                {
                    var n = (int)Math.Min(_gapLeft * 2, count - total);
                    Array.Clear(buffer, offset + total, n);
                    total += n;
                    _gapLeft -= n / 2;
                    guard = 0;
                    if (_gapLeft <= 0 && _gapNext is not null && _current is not null)
                    {
                        var finished = _current;
                        var next = _gapNext;
                        _gapNext = null;
                        _gapLeft = 0;
                        Start(next, finished, o, 0);
                        DisposeLater(finished);
                    }
                    continue;
                }

                if (_current is null) break;
                var upcoming = _next;
                var joined = upcoming?.Continuous ?? false;
                var want = count - total;

                // Overlap: start the next song early, while this one fades out underneath it.
                if (upcoming is not null && !joined && o.GapMs < 0)
                {
                    var overlap = Math.Min(Frames(-o.GapMs), _current.TotalFrames / 2);
                    var until = _current.TotalFrames - overlap - _current.FramesPlayed;
                    if (overlap > 0 && until <= 0)
                    {
                        BeginOverlap(overlap, o);
                        continue;
                    }
                    if (overlap > 0) want = (int)Math.Min(want, until * 2);
                }

                _current.FadeOutFrames = Frames(o.FadeOutMs);
                int read;
                try
                {
                    read = _current.ReadEnveloped(buffer, offset + total, want, allowFadeOut: !joined);
                }
                catch (Exception ex)
                {
                    Failed?.Invoke(_current, ex);
                    read = 0;
                }

                if (read > 0)
                {
                    total += read;
                    guard = 0;
                    continue;
                }

                // Current track is done.
                var done = _current;
                if (upcoming is null)
                {
                    _current = null;
                    Ended?.Invoke(done);
                    DisposeLater(done);
                    continue;
                }
                _next = null;
                var gap = !upcoming.Continuous && o.GapMs > 0 ? Frames(o.GapMs) : 0;
                if (gap > 0)
                {
                    // Keep the finished song as current (its end position shows) until the gap is over.
                    _gapNext = upcoming;
                    _gapLeft = gap;
                    continue;
                }
                Start(upcoming, done, o, 0);
                DisposeLater(done);
            }

            if (total < count) Array.Clear(buffer, offset + total, count - total);
            if (_outgoing is not null) MixOutgoing(buffer, offset, count);
        }
        return count;
    }

    private void Start(TrackSource next, TrackSource finished, PlaybackOptions o, long overlap)
    {
        next.FadeInFrames = next.Continuous ? 0 : o.FadeInMs > 0 ? Frames(o.FadeInMs) : overlap;
        _current = next;
        Transitioned?.Invoke(finished, next);
    }

    private void BeginOverlap(long overlap, PlaybackOptions o)
    {
        DisposeLater(_outgoing);
        _outgoing = _current!;
        _outgoing.FadeOutFrames = o.FadeOutMs > 0 ? Frames(o.FadeOutMs) : overlap;
        var next = _next!;
        _next = null;
        Start(next, _outgoing, o, overlap);
    }

    private void MixOutgoing(float[] buffer, int offset, int count)
    {
        if (_mix.Length < count) _mix = new float[count];
        int read;
        try
        {
            read = _outgoing!.ReadEnveloped(_mix, 0, count, allowFadeOut: true);
        }
        catch
        {
            read = 0;
        }
        for (var i = 0; i < read; i++) buffer[offset + i] += _mix[i];
        if (read < count)
        {
            DisposeLater(_outgoing);
            _outgoing = null;
        }
    }

    private static void DisposeLater(TrackSource? source)
    {
        if (source is null) return;
        // Media Foundation readers can take a moment to close; never do that on the audio thread.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { source.Dispose(); }
            catch { /* already closed */ }
        });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            DisposeLater(_current);
            DisposeLater(_next);
            DisposeLater(_outgoing);
            DisposeLater(_gapNext);
            _current = null;
            _next = null;
            _outgoing = null;
            _gapNext = null;
            _gapLeft = 0;
        }
    }
}
