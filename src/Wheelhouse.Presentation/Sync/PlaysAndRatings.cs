namespace Wheelhouse.Presentation.Sync;

/// <summary>Rating (0-100), play count and last played (Unix seconds, 0 = never) of one song on one side.</summary>
/// <param name="ResumeMs">Where an audiobook or episode carries on (always 0 for music).</param>
public sealed record SideValues(int Rating, int PlayCount, long LastPlayedUnix, long ResumeMs = 0);

/// <summary>What both sides should hold after the sync. <see cref="RatingFromIpod"/>: the library's rating must change to the iPod's.</summary>
public sealed record PlaysOutcome(SideValues Library, SideValues Ipod, bool RatingFromIpod);

/// <summary>The rules for plays, last played and ratings (spec "Plays, ratings, last played").</summary>
public static class PlaysAndRatings
{
    /// <summary>
    /// iPod plays since the last sync are added to the library count and the result goes to both sides; last played is
    /// the later of the two. A rating changed on one side wins; changed on both, the iPod wins. <paramref name="lastSync"/>
    /// null means this song has not been synced before.
    /// </summary>
    public static PlaysOutcome Resolve(SideValues library, SideValues ipod, SideValues? lastSync)
    {
        // An iPod count below the last sync (another app reset it) adds nothing.
        // With no baseline (never synced, or starting fresh) there is no way to tell which plays are new: take the higher
        // count rather than adding the two, which would count shared history twice.
        var plays = lastSync is null
            ? Math.Max(library.PlayCount, ipod.PlayCount)
            : library.PlayCount + Math.Max(0, ipod.PlayCount - lastSync.PlayCount);
        var lastPlayed = Math.Max(library.LastPlayedUnix, ipod.LastPlayedUnix);
        var rating = ChooseRating(library.Rating, ipod.Rating, lastSync?.Rating);
        var fromIpod = rating == ipod.Rating && rating != library.Rating;
        var both = new SideValues(rating, plays, lastPlayed, ChooseResume(library, ipod, lastSync));
        return new PlaysOutcome(both, both, fromIpod);
    }

    /// <summary>
    /// The place in an audiobook or episode: moved on one side since the last sync, that side's; on both, the one played last.
    /// Without a last sync a place beats none.
    /// </summary>
    private static long ChooseResume(SideValues library, SideValues ipod, SideValues? last)
    {
        if (library.ResumeMs == ipod.ResumeMs) return library.ResumeMs;
        if (last is null && (library.ResumeMs == 0 || ipod.ResumeMs == 0)) return Math.Max(library.ResumeMs, ipod.ResumeMs);
        if (last is not null && ipod.ResumeMs == last.ResumeMs) return library.ResumeMs;
        if (last is not null && library.ResumeMs == last.ResumeMs) return ipod.ResumeMs;
        return library.LastPlayedUnix > ipod.LastPlayedUnix ? library.ResumeMs : ipod.ResumeMs;
    }

    /// <summary>The same outcome with the plays, last played and rating of an extra copy of the song, which is being removed.</summary>
    /// <param name="libraryRating">The library's rating now.</param>
    public static PlaysOutcome WithExtraCopy(PlaysOutcome outcome, int libraryRating, SideValues copy)
    {
        var now = outcome.Library;
        var both = new SideValues(now.Rating > 0 ? now.Rating : copy.Rating, Math.Max(now.PlayCount, copy.PlayCount),
            Math.Max(now.LastPlayedUnix, copy.LastPlayedUnix), now.ResumeMs);
        return new PlaysOutcome(both, both, outcome.RatingFromIpod || (now.Rating == 0 && both.Rating != libraryRating));
    }

    private static int ChooseRating(int library, int ipod, int? last)
    {
        if (library == ipod) return library;
        if (last is not { } before)
            return library > 0 && ipod == 0 ? library : ipod;   // first sync: a rated side beats an unrated one, else the iPod
        if (library == before) return ipod;     // only the iPod changed
        if (ipod == before) return library;     // only the library changed
        return ipod;                            // both changed
    }
}
