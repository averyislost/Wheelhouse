namespace Wheelhouse.Presentation.Services;

public enum ListenOutcome
{
    None,
    Play,
    Skip,
}

/// <summary>
/// Decides whether stopping a song early counts as a play or a skip:
/// finished, or listened to at least half (or 4 minutes) → play;
/// moved on after 2–20 seconds → skip; otherwise nothing (e.g. quickly flicking past).
/// </summary>
public static class ListenCounter
{
    public static ListenOutcome Classify(TimeSpan elapsed, TimeSpan duration, bool finished)
    {
        if (finished) return ListenOutcome.Play;
        if (duration > TimeSpan.Zero && (elapsed.TotalSeconds >= duration.TotalSeconds * 0.5 || elapsed >= TimeSpan.FromMinutes(4)))
            return ListenOutcome.Play;
        if (elapsed >= TimeSpan.FromSeconds(2) && elapsed <= TimeSpan.FromSeconds(20))
            return ListenOutcome.Skip;
        return ListenOutcome.None;
    }
}
