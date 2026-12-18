using NAudio.Wave;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Playback;

/// <summary>
/// Above −1 dBFS, rounds peaks off smoothly so they never pass full scale; below it, does nothing.
/// </summary>
public static class SoftLimiter
{
    public const float Threshold = 0.891f;   // −1 dBFS

    /// <summary>The loudest it ever gives; just under 1 because in float maths tanh of a big value is exactly 1.</summary>
    public const float Ceiling = 0.999f;

    public static float Apply(float x)
    {
        var a = Math.Abs(x);
        if (a <= Threshold) return x;
        const float room = Ceiling - Threshold;
        var y = Threshold + room * MathF.Tanh((a - Threshold) / room);
        return x < 0 ? -y : y;
    }
}

/// <summary>
/// The equalizer stage: 10 peaking filters per channel, then the preamp, then <see cref="SoftLimiter"/>. Sits after the
/// gapless provider and asks it which song is current (the <c>currentTrack</c> callback), so a song with its own preset
/// switches where it starts in the sound (within one 64-frame block). In a crossfade the gapless provider's current song
/// changes at the start of the overlap, so the whole overlap uses the new song's setting. Changes glide (50 ms for a new
/// setting, 20 ms at a song change; coefficients recomputed every 64 frames). With no equalizer, or every value 0 dB,
/// samples pass through untouched.
/// <see cref="Plan"/> can be set from any thread; <see cref="Read"/> runs on the audio thread.
/// </summary>
public sealed class EqualizerSampleProvider : ISampleProvider
{
    public const int BlockFrames = 64;
    public const int SettingGlideMs = 50;
    public const int SongGlideMs = 20;
    private const int Values = EqualizerSettings.BandCount + 1;   // [0] preamp, [1..10] bands
    private const double DenormalFloor = 1e-25;

    private readonly ISampleProvider _source;
    private readonly Func<long> _currentTrack;
    private readonly int _channels;
    private readonly double _rate;
    private EqualizerPlan _plan = EqualizerPlan.Off;

    // Audio thread only:
    private EqualizerPlan? _appliedPlan;
    private long _appliedTrack;
    private readonly double[] _current = new double[Values];
    private readonly double[] _start = new double[Values];
    private readonly double[] _target = new double[Values];
    private readonly double[] _next = new double[Values];
    private int _glideBlocks;
    private int _glideDone;
    private readonly Biquad[] _filters = new Biquad[EqualizerSettings.BandCount];
    private readonly double[] _z1;
    private readonly double[] _z2;
    private double _preamp = 1;

    public EqualizerSampleProvider(ISampleProvider source, Func<long> currentTrack)
    {
        _source = source;
        _currentTrack = currentTrack;
        _channels = source.WaveFormat.Channels;
        _rate = source.WaveFormat.SampleRate;
        _z1 = new double[EqualizerSettings.BandCount * _channels];
        _z2 = new double[EqualizerSettings.BandCount * _channels];
        Array.Fill(_filters, Biquad.Identity);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public EqualizerPlan Plan
    {
        get => Volatile.Read(ref _plan);
        set => Volatile.Write(ref _plan, value ?? EqualizerPlan.Off);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        // Pulled from the source a block at a time, asking which song is current after each, so a song's own setting
        // starts within one block (about 1.5 ms) of where the song starts in the sound.
        var block = BlockFrames * _channels;
        var total = 0;
        while (total < count)
        {
            var want = Math.Min(block, count - total);
            var pos = offset + total;
            var read = _source.Read(buffer, pos, want);
            if (read <= 0) break;
            total += read;
            UpdateTarget();
            if (!IsBypassed)
            {
                StepGlide();
                Process(buffer, pos, read / _channels);
                if (IsBypassed)
                {
                    // The glide back to flat finished: from here samples pass untouched, and the next change starts
                    // from silence.
                    Array.Clear(_z1);
                    Array.Clear(_z2);
                }
            }
            if (read < want) break;
        }
        return total;
    }

    private bool IsBypassed => _glideDone >= _glideBlocks && CurrentIsZero;

    private bool CurrentIsZero
    {
        get
        {
            foreach (var v in _current) if (v != 0) return false;
            return true;
        }
    }

    private void UpdateTarget()
    {
        var plan = Plan;
        var track = _currentTrack();
        if (ReferenceEquals(plan, _appliedPlan) && track == _appliedTrack) return;
        var first = _appliedPlan is null;
        var songChange = ReferenceEquals(plan, _appliedPlan);
        _appliedPlan = plan;
        _appliedTrack = track;

        var settings = plan.For(track);
        Array.Clear(_next);
        if (settings is not null && !settings.IsFlat)
        {
            _next[0] = settings.Preamp;
            for (var b = 0; b < EqualizerSettings.BandCount; b++) _next[b + 1] = settings.Bands[b];
        }
        if (_next.AsSpan().SequenceEqual(_target)) return;
        _next.CopyTo(_target, 0);

        if (first)
        {
            // Nothing has played through this stage yet: start at the setting, no glide.
            _target.CopyTo(_current, 0);
            _glideBlocks = _glideDone = 0;
            Recompute();
            return;
        }
        _current.CopyTo(_start, 0);
        var ms = songChange ? SongGlideMs : SettingGlideMs;
        _glideBlocks = Math.Max(1, (int)Math.Ceiling(ms * _rate / 1000 / BlockFrames));
        _glideDone = 0;
    }

    private void StepGlide()
    {
        if (_glideDone >= _glideBlocks) return;
        _glideDone++;
        var t = (double)_glideDone / _glideBlocks;
        for (var k = 0; k < Values; k++) _current[k] = _glideDone == _glideBlocks ? _target[k] : _start[k] + (_target[k] - _start[k]) * t;
        Recompute();
    }

    private void Recompute()
    {
        for (var b = 0; b < EqualizerSettings.BandCount; b++)
            _filters[b] = Biquad.Peak(EqualizerSettings.Frequencies[b], _current[b + 1], EqualizerSettings.Q, _rate);
        _preamp = Math.Pow(10, _current[0] / 20);
    }

    private void Process(float[] buffer, int offset, int frames)
    {
        // The last step of a glide back to flat: the filters are already identity and the preamp 1, only the old
        // filters' tail is still coming out. No boost any more, so no limiter: the sound is the song's own again.
        var limit = !CurrentIsZero;
        for (var f = 0; f < frames; f++)
        {
            for (var ch = 0; ch < _channels; ch++)
            {
                var i = offset + f * _channels + ch;
                double x = buffer[i];
                if (!double.IsFinite(x)) x = 0;   // one bad sample must not poison the filters for good
                for (var b = 0; b < EqualizerSettings.BandCount; b++)
                {
                    ref readonly var c = ref _filters[b];
                    var s = b * _channels + ch;
                    var y = c.B0 * x + _z1[s];
                    _z1[s] = c.B1 * x - c.A1 * y + _z2[s];
                    _z2[s] = c.B2 * x - c.A2 * y;
                    x = y;
                }
                var v = (float)(x * _preamp);
                buffer[i] = limit ? SoftLimiter.Apply(v) : v;
            }
        }
        CleanState();
    }

    /// <summary>After each block: state that went bad (not a number, infinite) is cleared, and values too small to hear
    /// are set to 0, so long silences don't leave the filters working on denormal numbers (which are very slow).</summary>
    private void CleanState()
    {
        for (var s = 0; s < _z1.Length; s++)
        {
            if (!double.IsFinite(_z1[s]) || !double.IsFinite(_z2[s]))
            {
                Array.Clear(_z1);
                Array.Clear(_z2);
                return;
            }
        }
        for (var s = 0; s < _z1.Length; s++)
        {
            if (Math.Abs(_z1[s]) < DenormalFloor) _z1[s] = 0;
            if (Math.Abs(_z2[s]) < DenormalFloor) _z2[s] = 0;
        }
    }
}
