using NAudio.Dsp;
using NAudio.Wave;

namespace Wheelhouse.Playback;

/// <summary>
/// Passes audio through unchanged while keeping the most recent samples, so the visualizer can ask
/// for a frequency breakdown at any moment without touching the audio thread.
/// </summary>
internal sealed class SpectrumAnalyzer : ISampleProvider
{
    private const int FftSizeLog2 = 11;
    private const int FftSize = 1 << FftSizeLog2; // 2048 samples ≈ 46 ms at 44.1 kHz

    private readonly ISampleProvider _source;
    private readonly float[] _ring = new float[FftSize];
    private int _writeIndex;
    private readonly Complex[] _fft = new Complex[FftSize];
    private readonly float[] _window = new float[FftSize];

    public SpectrumAnalyzer(ISampleProvider source)
    {
        _source = source;
        for (var i = 0; i < FftSize; i++)
            _window[i] = (float)(0.5 * (1 - Math.Cos(2 * Math.PI * i / (FftSize - 1)))); // Hann
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public bool Silent { get; set; }

    public int Read(float[] buffer, int offset, int count)
    {
        var n = _source.Read(buffer, offset, count);
        var channels = WaveFormat.Channels;
        var w = _writeIndex;
        for (var i = 0; i + channels - 1 < n; i += channels)
        {
            var mono = channels == 2 ? (buffer[offset + i] + buffer[offset + i + 1]) * 0.5f : buffer[offset + i];
            _ring[w] = mono;
            w = (w + 1) & (FftSize - 1);
        }
        Volatile.Write(ref _writeIndex, w);
        return n;
    }

    /// <summary>Log-spaced bands from ~40 Hz to ~16 kHz, each 0..1.</summary>
    public void GetBands(float[] bands)
    {
        if (bands.Length == 0) return;
        if (Silent)
        {
            Array.Clear(bands);
            return;
        }

        var start = Volatile.Read(ref _writeIndex);
        for (var i = 0; i < FftSize; i++)
        {
            _fft[i].X = _ring[(start + i) & (FftSize - 1)] * _window[i];
            _fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, FftSizeLog2, _fft);

        var sampleRate = WaveFormat.SampleRate;
        var binHz = (double)sampleRate / FftSize;
        const double lowHz = 40, highHz = 16000;
        for (var b = 0; b < bands.Length; b++)
        {
            var f0 = lowHz * Math.Pow(highHz / lowHz, (double)b / bands.Length);
            var f1 = lowHz * Math.Pow(highHz / lowHz, (double)(b + 1) / bands.Length);
            var i0 = Math.Clamp((int)(f0 / binHz), 1, FftSize / 2 - 1);
            var i1 = Math.Clamp((int)Math.Ceiling(f1 / binHz), i0 + 1, FftSize / 2);
            double peak = 0;
            for (var i = i0; i < i1; i++)
            {
                var mag = Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y);
                if (mag > peak) peak = mag;
            }
            var db = 20 * Math.Log10(peak + 1e-9);
            bands[b] = (float)Math.Clamp((db + 72) / 60, 0, 1); // -72 dB → 0, -12 dB → 1
        }
    }
}
