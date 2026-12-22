namespace Wheelhouse.Presentation.Services;

/// <summary>How the visualizers' bars move: they jump up with the music and fall back smoothly, the same at any number of frames a second.</summary>
public sealed class BarMotion(int count)
{
    /// <summary>What is left of the way up after one frame at 40 frames a second.</summary>
    private const double AttackLeft = 0.4;
    private const double AttackFrame = 1.0 / 40;
    /// <summary>Of the full height, per second.</summary>
    public const double FallPerSecond = 1.6;
    /// <summary>A pause longer than this (a hidden window) counts as this much.</summary>
    public const double LongestStep = 0.1;
    private const float Visible = 0.002f;

    /// <summary>0 (at rest) to 1.</summary>
    public float[] Levels { get; } = new float[Math.Max(1, count)];

    /// <summary>Moves the bars towards <paramref name="targets"/>. False when nothing changed that can be seen.</summary>
    public bool Step(ReadOnlySpan<float> targets, double seconds)
    {
        seconds = Math.Clamp(seconds, 0, LongestStep);
        var up = (float)(1 - Math.Pow(AttackLeft, seconds / AttackFrame));
        var down = (float)(seconds * FallPerSecond);
        var changed = false;
        for (var i = 0; i < Levels.Length; i++)
        {
            var target = i < targets.Length && float.IsFinite(targets[i]) ? Math.Clamp(targets[i], 0, 1) : 0;
            var level = Levels[i];
            var next = target > level ? level + (target - level) * up : Math.Max(target, level - down);
            if (next < Visible) next = 0;       // comes to rest
            // Also a slow bar's last bit, or it would never get to rest.
            if (Math.Abs(next - level) > Visible || (next == 0 && level != 0)) changed = true;
            Levels[i] = next;
        }
        return changed;
    }

    /// <summary>The shape of the bars in Wheelhouse's icon, for when Windows' animation effects are off.</summary>
    public static float[] Still(int count)
    {
        double[] icon = [0.18, 0.35, 0.59, 0.82, 0.47, 1, 0.53, 0.74, 0.41, 0.24, 0.12];
        var bars = new float[Math.Max(1, count)];
        for (var i = 0; i < bars.Length; i++)
        {
            var at = bars.Length == 1 ? 5 : i * (icon.Length - 1.0) / (bars.Length - 1);
            var left = Math.Min((int)at, icon.Length - 2);
            bars[i] = (float)((icon[left] + (icon[left + 1] - icon[left]) * (at - left)) * 0.8);
        }
        return bars;
    }
}
