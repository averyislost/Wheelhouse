namespace Wheelhouse.Presentation.Services;

/// <summary>A bead of water resting on the glass. <see cref="Shown"/> goes from 0 to 1 as it forms.</summary>
public sealed class GlassBead
{
    public double X, Y, Radius, Shown, Stretch = 1;
    /// <summary>Left behind by a running drop.</summary>
    public bool Trail;
}

/// <summary>A drop running down the glass, and the wet trail behind it (which dries after the drop has gone).</summary>
public sealed class RunningDrop
{
    public double X, Y, Radius, Speed, Goal, Hold, Sway, SinceBead, NextBead;
    public bool Gone;
    public readonly List<(double X, double Y)> Trail = [];
}

/// <summary>Sea spray on the big porthole: beads that form slowly, and now and then, on a beat, one that comes loose and runs down in fits
/// and starts, swallowing the beads it touches. In the drawing's units from the middle of the glass. Not stepped while the music is paused,
/// so everything stays where it is. Only a little water: the waves are what one should look at (averyislost).</summary>
public sealed class GlassDrops(int seed)
{
    public const int AtFirst = 18, MostResting = 20, MostTrail = 10, MostRunning = 2;
    /// <summary>At least this many seconds from one drop coming loose to the next.</summary>
    public const double BetweenRuns = 3;
    private const double SecondsPerBead = 1.5, ChancePerBeat = 0.45, TrailStep = 5, DryPerSecond = 40;
    private const int TrailPoints = 40;

    private readonly Random _random = new(seed);
    private readonly List<GlassBead> _beads = [];
    private readonly List<RunningDrop> _runners = [];
    private double _halfWidth, _halfHeight, _wait, _sinceRun;

    public IReadOnlyList<GlassBead> Beads => _beads;
    public IReadOnlyList<RunningDrop> Runners => _runners;

    private double Between(double a, double b) => a + _random.NextDouble() * (b - a);

    /// <summary>The part of the glass that can be seen has another shape: new beads for it.</summary>
    public void Resize(double halfWidth, double halfHeight)
    {
        if (Math.Abs(halfWidth - _halfWidth) < 0.5 && Math.Abs(halfHeight - _halfHeight) < 0.5) return;
        (_halfWidth, _halfHeight) = (halfWidth, halfHeight);
        _beads.Clear();
        _runners.Clear();
        for (var i = 0; i < AtFirst; i++) AddBead(1);
    }

    private bool OnGlass(double x, double y, double room) =>
        Math.Sqrt(x * x + y * y) + room <= PortholeSceneLayout.Glass && Math.Abs(x) <= _halfWidth && Math.Abs(y) <= _halfHeight;

    private void AddBead(double shown)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var radius = _random.NextDouble() < 0.75 ? Between(2.5, 6) : Between(6, 11);
            var (x, y) = (Between(-_halfWidth, _halfWidth), Between(-_halfHeight, _halfHeight));
            if (!OnGlass(x, y, radius)) continue;
            _beads.Add(new GlassBead { X = x, Y = y, Radius = radius, Shown = shown, Stretch = Between(0.88, 1.15) });
            return;
        }
    }

    public void Step(double seconds, bool beat)
    {
        seconds = Math.Clamp(seconds, 0, BarMotion.LongestStep);
        foreach (var bead in _beads) bead.Shown = Math.Min(1, bead.Shown + seconds * 3);

        _wait += seconds;
        for (; _wait >= SecondsPerBead; _wait -= SecondsPerBead)
            if (_beads.Count(b => !b.Trail) < MostResting) AddBead(0);

        _sinceRun += seconds;
        if (beat && _sinceRun >= BetweenRuns && _runners.Count(r => !r.Gone) < MostRunning && _random.NextDouble() < ChancePerBeat) LetOneLoose();
        foreach (var drop in _runners)
        {
            if (drop.Gone) Dry(drop, seconds);
            else Run(drop, seconds);
        }
        _runners.RemoveAll(r => r.Gone && r.Trail.Count == 0);
        // The oldest first: they are in the order they came.
        for (var extra = _beads.Count(b => b.Trail) - MostTrail; extra > 0; extra--) _beads.RemoveAt(_beads.FindIndex(b => b.Trail));
    }

    private void LetOneLoose()
    {
        var ready = _beads.Where(b => !b.Trail && b.Radius > 4 && b.Y < _halfHeight * 0.4).ToList();
        if (ready.Count == 0) return;
        var bead = ready[_random.Next(ready.Count)];
        _beads.Remove(bead);
        _sinceRun = 0;
        _runners.Add(new RunningDrop { X = bead.X, Y = bead.Y, Radius = Math.Max(6, bead.Radius), Speed = 20, Goal = Between(90, 190), Sway = Between(0, 6), NextBead = Between(45, 90) });
    }

    private void Run(RunningDrop drop, double seconds)
    {
        if (drop.Hold > 0) { drop.Hold -= seconds; return; }
        drop.Speed += (drop.Goal - drop.Speed) * (1 - Math.Exp(-3 * seconds));
        if (_random.NextDouble() < seconds * 0.8) (drop.Hold, drop.Speed, drop.Goal) = (Between(0.1, 0.5), 12, Between(90, 240));   // sticks

        var down = drop.Speed * seconds;
        var (x, y) = (drop.X + Math.Sin(drop.Y * 0.03 + drop.Sway) * down * 0.16, drop.Y + down);
        if (!OnGlass(x, y, 0)) { drop.Gone = true; return; }
        (drop.X, drop.Y) = (x, y);
        if (drop.Trail.Count == 0 || y - drop.Trail[^1].Y >= TrailStep) drop.Trail.Add((x, y));
        if (drop.Trail.Count > TrailPoints) drop.Trail.RemoveAt(0);

        for (var i = _beads.Count - 1; i >= 0; i--)
        {
            var bead = _beads[i];
            var (dx, dy, reach) = (bead.X - x, bead.Y - y, bead.Radius + drop.Radius);
            if (dy <= -2 || dx * dx + dy * dy >= reach * reach) continue;
            drop.Radius = Math.Min(13, Math.Sqrt(drop.Radius * drop.Radius + bead.Radius * bead.Radius * 0.35));
            _beads.RemoveAt(i);
        }

        drop.SinceBead += down;
        if (drop.SinceBead < drop.NextBead) return;
        (drop.SinceBead, drop.NextBead) = (0, Between(45, 90));
        var (bx, by) = (x + Between(-1.5, 1.5), y - drop.Radius * 1.8);
        if (OnGlass(bx, by, 3)) _beads.Add(new GlassBead { X = bx, Y = by, Radius = Between(1.3, 2.8), Shown = 1, Trail = true });
        drop.Radius = Math.Max(4.5, drop.Radius - 0.12);
    }

    private static void Dry(RunningDrop drop, double seconds)
    {
        drop.Hold += seconds * DryPerSecond;   // no longer waits: counts the points that have dried
        for (; drop.Hold >= 1 && drop.Trail.Count > 0; drop.Hold--) drop.Trail.RemoveAt(0);
    }
}
