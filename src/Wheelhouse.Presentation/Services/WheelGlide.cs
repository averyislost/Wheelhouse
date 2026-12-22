namespace Wheelhouse.Presentation.Services;

/// <summary>
/// One area's smooth wheel scrolling, without UI: each wheel turn moves the place to go to, and each frame moves
/// part of the way there (quick, then gentle). The App's <c>SmoothScrolling</c> feeds it and scrolls.
/// </summary>
public sealed class WheelGlide
{
    /// <summary>One notch of an ordinary wheel, in Windows' units. Touchpads and fine wheels send less at a time.</summary>
    private const double Notch = 120;
    /// <summary>One line of Windows' "lines to scroll at a time" (usually 3 lines a notch).</summary>
    private const double Line = 32;
    /// <summary>After this long about two thirds of the way is done.</summary>
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(70);
    /// <summary>Never slower than this (pixels a second) until it arrives: under a pixel a frame looks like stuttering.</summary>
    private const double SlowestSpeed = 90;
    /// <summary>A list can shift by a few pixels itself as it measures its rows; more than this is somebody else scrolling.</summary>
    private const double OwnShift = 40;
    /// <summary>Areas round the place they are given to a whole pixel. That is no shift, and must not steer the glide.</summary>
    private const double Rounding = 1.01;

    private double _sent;   // where the area was last told to go: Position on a whole pixel

    /// <summary>Where the glide is, with fractions.</summary>
    public double Position { get; private set; }
    public double Target { get; private set; }
    public bool IsMoving { get; private set; }

    /// <summary>How far a wheel turn goes, in pixels (down is positive). <paramref name="lines"/>: Windows' setting, -1 = a page.</summary>
    public static double StepFor(int delta, int lines, double viewport)
    {
        var page = Math.Max(Line, viewport * 0.9);
        return -delta / Notch * (lines < 0 ? page : Math.Min(page, lines * Line));
    }

    /// <summary>The wheel was turned. Turns the same way add up; turning back starts from where the area is now.</summary>
    public void Turn(double step, double position, double max)
    {
        var goingOn = IsMoving && Math.Sign(Target - position) == Math.Sign(step);
        if (!goingOn)
        {
            Position = position;
            _sent = position;
        }
        Target = Math.Clamp((goingOn ? Target : position) + step, 0, Math.Max(0, max));
        IsMoving = Math.Abs(Target - Position) >= 0.5;
    }

    /// <summary>The next place to scroll to, or null when the glide is over: it arrived, or the area was scrolled some other
    /// way. <paramref name="actual"/>: where the area is now; <paramref name="pixel"/>: the size of a screen pixel (0.8 at 125 %).</summary>
    public double? Next(TimeSpan elapsed, double actual, double max, double pixel = 1)
    {
        if (!IsMoving) return null;
        var shift = actual - _sent;
        if (Math.Abs(shift) > OwnShift)
        {
            Stop();
            return null;
        }
        if (Math.Abs(shift) <= Rounding) shift = 0;
        Position += shift;
        Target = Math.Clamp(Target + shift, 0, Math.Max(0, max));

        var left = Target - Position;
        var move = Math.Max(Math.Abs(left) * (1 - Math.Exp(-elapsed / Pace)), SlowestSpeed * elapsed.TotalSeconds);
        // Whole steps when they are a pixel or more: at 60 Hz it then slows as 3, 2, 2, 1, 1 and not 1, 2, 1, 2.
        if (move >= pixel) move = Math.Round(move / pixel) * pixel;
        if (move >= Math.Abs(left) - 0.01)
        {
            Position = _sent = Target;
            IsMoving = false;
            return _sent;
        }
        Position += Math.Sign(left) * move;
        _sent = Math.Round(Position / pixel) * pixel;   // whole pixels, so text stays sharp and moves evenly
        return _sent;
    }

    public void Stop() => IsMoving = false;
}
