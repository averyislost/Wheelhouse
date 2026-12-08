using NAudio.Wave;
using NAudio.Wave.SampleProviders;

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
    }

    public long TrackId { get; }
    public string Path { get; }
    public WaveStream Reader { get; }
    public ISampleProvider Samples { get; private set; }

    public static TrackSource Open(string path, long trackId, int outputSampleRate, Func<string, WaveStream> openReader) =>
        FromReader(openReader(path), path, trackId, outputSampleRate);

    /// <summary>Wraps an already-open reader. Pass 0 as the rate to keep the file's own sample rate.</summary>
    public static TrackSource FromReader(WaveStream reader, string path, long trackId, int outputSampleRate)
    {
        if (outputSampleRate <= 0) outputSampleRate = reader.WaveFormat.SampleRate;
        try
        {
            return new TrackSource(trackId, path, reader, Convert(reader, outputSampleRate));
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
/// Plays tracks back to back with no gap: when the current file runs out mid-buffer, the rest of that
/// buffer is filled from the next file, which was opened ahead of time. Outputs silence when empty so the
/// audio device keeps running smoothly.
/// </summary>
internal sealed class GaplessSampleProvider : ISampleProvider, IDisposable
{
    private readonly object _lock = new();
    private TrackSource? _current;
    private TrackSource? _next;

    public GaplessSampleProvider(int sampleRate)
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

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

    public void SetCurrent(TrackSource source)
    {
        TrackSource? old;
        lock (_lock)
        {
            old = _current;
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
            var total = _current.Reader.TotalTime;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (total > TimeSpan.Zero && position > total) position = total - TimeSpan.FromMilliseconds(50);
            _current.Reader.CurrentTime = position;
            _current.ResetChain(WaveFormat.SampleRate);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var total = 0;
        lock (_lock)
        {
            var guard = 0;
            while (total < count && _current is not null && guard++ < 4)
            {
                int n;
                try
                {
                    n = _current.Samples.Read(buffer, offset + total, count - total);
                }
                catch (Exception ex)
                {
                    Failed?.Invoke(_current, ex);
                    n = 0;
                }

                if (n > 0)
                {
                    total += n;
                    guard = 0;
                    continue;
                }

                // Current track is done: switch to the pre-opened next track in the same buffer.
                var finished = _current;
                _current = _next;
                _next = null;
                if (_current is not null) Transitioned?.Invoke(finished, _current);
                else Ended?.Invoke(finished);
                DisposeLater(finished);
            }
        }

        if (total < count) Array.Clear(buffer, offset + total, count - total);
        return count;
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
            _current = null;
            _next = null;
        }
    }
}
