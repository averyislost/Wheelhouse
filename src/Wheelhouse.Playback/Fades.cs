using NAudio.Wave;

namespace Wheelhouse.Playback;

/// <summary>Gain curves for fades. Equal-power (sine) shape, so a crossfade keeps a steady loudness.</summary>
public static class FadeCurve
{
    /// <summary>0 → 1 as <paramref name="t"/> goes 0 → 1.</summary>
    public static float In(double t) => t <= 0 ? 0f : t >= 1 ? 1f : (float)Math.Sin(t * Math.PI / 2);

    /// <summary>Gain for a frame of a song with the given fade-in and fade-out lengths (in frames, 0 = none).</summary>
    public static float Envelope(long frame, long totalFrames, long fadeInFrames, long fadeOutFrames)
    {
        var g = 1f;
        if (fadeInFrames > 0 && frame < fadeInFrames) g = In((double)frame / fadeInFrames);
        if (fadeOutFrames > 0 && totalFrames > 0)
        {
            var remaining = totalFrames - frame;
            if (remaining < fadeOutFrames) g *= In(Math.Max(0, remaining) / (double)fadeOutFrames);
        }
        return g;
    }
}

/// <summary>
/// Short volume ramps for pause, resume, seek and stop, so they never click. When the gain reaches zero it can
/// run an action (e.g. the seek itself) on the audio thread before fading back up.
/// </summary>
internal sealed class TransportFader : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _lock = new();
    private float _gain = 1f;
    private float _target = 1f;
    private float _step = 1f;
    private Action? _atSilence;

    public TransportFader(ISampleProvider source) => _source = source;

    public WaveFormat WaveFormat => _source.WaveFormat;

    private bool IsSilent
    {
        get { lock (_lock) return _gain <= 0f && _target <= 0f; }
    }

    /// <summary>Ramps toward <paramref name="target"/> (0 or 1) over <paramref name="ms"/>; 0 ms jumps at once.</summary>
    public void FadeTo(float target, int ms, Action? atSilence = null)
    {
        lock (_lock)
        {
            _target = target;
            var frames = (long)ms * WaveFormat.SampleRate / 1000;
            if (frames <= 0) _gain = target;
            else _step = 1f / frames;
            _atSilence = atSilence;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        // Fully faded out (paused, or about to seek/stop): output silence without reading the song, so its
        // position stays exactly where the fade ended instead of running on silently.
        Action? atSilence = null;
        lock (_lock)
        {
            if (_gain <= 0f && _target <= 0f)
            {
                atSilence = _atSilence;
                _atSilence = null;
            }
        }
        if (atSilence is not null || IsSilent)
        {
            atSilence?.Invoke();
            if (IsSilent)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }
        }

        var n = _source.Read(buffer, offset, count);
        Action? run = null;
        lock (_lock)
        {
            if (_gain != _target || _gain < 1f)
            {
                for (var i = 0; i + 1 < n; i += 2)
                {
                    if (_gain < _target) _gain = Math.Min(_target, _gain + _step);
                    else if (_gain > _target) _gain = Math.Max(_target, _gain - _step);
                    // Smoothstep shape: no sudden change in slope at either end of the ramp.
                    var g = _gain * _gain * (3f - 2f * _gain);
                    buffer[offset + i] *= g;
                    buffer[offset + i + 1] *= g;
                }
            }
            if (_gain <= 0f && _target <= 0f && _atSilence is not null)
            {
                run = _atSilence;
                _atSilence = null;
            }
        }
        run?.Invoke();
        return n;
    }
}
