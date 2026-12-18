using System.Numerics;

namespace Wheelhouse.Core.Playback;

/// <summary>
/// A peaking filter ("Audio EQ Cookbook", R. Bristow-Johnson), normalised so a0 = 1. Pure maths: the audio stage uses
/// the coefficients, the tests use <see cref="MagnitudeDb"/>.
/// </summary>
public readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2)
{
    public static Biquad Identity => new(1, 0, 0, 0, 0);

    public static Biquad Peak(double frequency, double gainDb, double q, double sampleRate)
    {
        // A band at or above half the sample rate can't be heard in this sound at all: no filter (moving it down would
        // stack it on the band below). One just under half is moved down a little, to stay well-behaved.
        if (gainDb == 0 || frequency >= sampleRate / 2) return Identity;
        var f = Math.Min(frequency, sampleRate * 0.45);
        var a = Math.Pow(10, gainDb / 40);
        var w0 = 2 * Math.PI * f / sampleRate;
        var cos = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha / a;
        return new Biquad(
            (1 + alpha * a) / a0,
            -2 * cos / a0,
            (1 - alpha * a) / a0,
            -2 * cos / a0,
            (1 - alpha / a) / a0);
    }

    /// <summary>The filter's gain at <paramref name="frequency"/>, in dB.</summary>
    public double MagnitudeDb(double frequency, double sampleRate)
    {
        var w = 2 * Math.PI * frequency / sampleRate;
        var z1 = Complex.FromPolarCoordinates(1, -w);
        var z2 = z1 * z1;
        var h = (B0 + B1 * z1 + B2 * z2) / (1 + A1 * z1 + A2 * z2);
        return 20 * Math.Log10(h.Magnitude);
    }
}
