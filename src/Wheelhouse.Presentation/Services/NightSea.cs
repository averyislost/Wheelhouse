namespace Wheelhouse.Presentation.Services;

/// <summary>The sea behind the big porthole's glass: five layers of waves lifted by the music (bass in the middle, treble at the sides),
/// the moon's glow and the stars. Measured in the drawing's units (<see cref="PortholeSceneLayout"/>) from the middle of the glass, down is
/// positive. The same at any number of frames a second. In silence it sinks to a low swell and comes to rest.</summary>
public sealed class NightSea(int bars)
{
    public const int Layers = 5, Stars = 60;
    private const double RisePerSecond = 9, FallPerSecond = 3.5;
    /// <summary>The bass must jump this far above its own average to be a beat, and beats are at least this far apart.</summary>
    private const double BeatJump = 0.10, BeatGap = 0.25;

    private readonly double[] _music = new double[Math.Max(4, bars)];
    private readonly double[] _smooth = new double[Math.Max(4, bars)];
    private double _time, _pace, _average, _sinceBeat = 1;

    /// <summary>How strong the bass is, 0 to 1: the moon's glow.</summary>
    public double Bass { get; private set; }

    /// <summary>The bass jumped in this step.</summary>
    public bool Beat { get; private set; }

    /// <summary>Moves on. False once everything has come to rest: there is nothing new to draw.</summary>
    public bool Step(ReadOnlySpan<float> levels, bool playing, double seconds)
    {
        seconds = Math.Clamp(seconds, 0, BarMotion.LongestStep);
        var (up, down) = (1 - Math.Exp(-RisePerSecond * seconds), 1 - Math.Exp(-FallPerSecond * seconds));
        var most = 0.0;
        for (var i = 0; i < _music.Length; i++)
        {
            var target = playing && i < levels.Length && float.IsFinite(levels[i]) ? Math.Clamp(levels[i], 0, 1) : 0;
            _music[i] += (target - _music[i]) * (target > _music[i] ? up : down);
            if (_music[i] < 0.001 && target == 0) _music[i] = 0;
            most = Math.Max(most, _music[i]);
        }
        Smooth();

        // The waves roll on at full pace while there is music, and slow down to a stop without it.
        _pace += ((playing ? 1 : 0) - _pace) * (1 - Math.Exp(-2 * seconds));
        if (!playing && _pace < 0.01) _pace = 0;
        _time += seconds * _pace;

        var bass = 0.0;
        for (var i = 0; i < 4 && i < levels.Length; i++) bass += playing && float.IsFinite(levels[i]) ? Math.Clamp(levels[i], 0, 1) / 4 : 0;
        _sinceBeat += seconds;
        Beat = playing && bass - _average > BeatJump && _sinceBeat >= BeatGap;
        if (Beat) _sinceBeat = 0;
        _average += (bass - _average) * (1 - Math.Exp(-4 * seconds));
        Bass = (_music[0] + _music[1] + _music[2] + _music[3]) / 4;
        return _pace > 0 || most > 0;
    }

    /// <summary>For when Windows' animation effects are off: gentle waves with a song, a low swell without.</summary>
    public void Still(bool playing)
    {
        var shape = BarMotion.Still(_music.Length);
        for (var i = 0; i < _music.Length; i++) _music[i] = playing ? shape[i] * 0.6 : 0;
        Smooth();
        (_time, _pace, Beat) = (2, 0, false);
        Bass = playing ? 0.4 : 0;
    }

    /// <summary>Neighbouring bars run into each other, so the waves are round.</summary>
    private void Smooth()
    {
        var n = _music.Length;
        for (var i = 0; i < n; i++)
        {
            double sum = 0, weight = 0;
            for (var d = -3; d <= 3; d++)
            {
                if (i + d < 0 || i + d >= n) continue;
                var w = 4 - Math.Abs(d);
                sum += _music[i + d] * w;
                weight += w;
            }
            _smooth[i] = sum / weight;
        }
    }

    private double Level(double share)
    {
        var at = Math.Clamp(share, 0, 1) * (_smooth.Length - 1);
        var i = Math.Min((int)at, _smooth.Length - 2);
        return _smooth[i] + (_smooth[i + 1] - _smooth[i]) * (at - i);
    }

    /// <summary>The top of a layer (0 = the furthest) at <paramref name="x"/>.</summary>
    public double Height(int layer, double x)
    {
        var level = Level(Math.Abs(x) / PortholeSceneLayout.Glass * 0.8 + layer * 0.04);
        var roll = 0.65 + 0.35 * Math.Sin(x * 0.018 + _time * (1.1 - layer * 0.12) + layer * 2);
        return 10 + layer * 58 - level * (120 - layer * 14) * roll + 7 * Math.Sin(x * 0.012 - _time * 0.9 + layer);
    }

    /// <summary>How far a strip of moonlight on the water is off to the side.</summary>
    public double Glint(int strip) => 12 * Math.Sin(_time * 2 + strip);

    /// <summary>How bright a star is, 0 to 1.</summary>
    public double Star(int star) => 0.2 + 0.6 * Level(star * 7 % _smooth.Length / (double)_smooth.Length);
}
