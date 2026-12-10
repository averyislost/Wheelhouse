using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>One check per rule for plays, last played and ratings.</summary>
public static class PlaysAndRatingsTests
{
    private static SideValues V(int rating, int plays, long last) => new(rating, plays, last);

    public static void Run(Check t)
    {
        Console.WriteLine("Plays, last played, ratings:");
        Plays(t);
        Ratings(t);
        FirstSync(t);
    }

    private static void Plays(Check t)
    {
        var o = PlaysAndRatings.Resolve(V(40, 10, 100), V(40, 7, 200), V(40, 5, 50));
        t.Equal("iPod plays since last sync are added to the library", 12, o.Library.PlayCount);
        t.Equal("the new count is written to the iPod too", 12, o.Ipod.PlayCount);
        t.True("last played is the later one on both sides", o.Library.LastPlayedUnix == 200 && o.Ipod.LastPlayedUnix == 200);
        var o2 = PlaysAndRatings.Resolve(V(0, 10, 300), V(0, 5, 200), V(0, 5, 50));
        t.True("library played later: later one wins, no plays added", o2.Library.LastPlayedUnix == 300 && o2.Ipod.LastPlayedUnix == 300 && o2.Library.PlayCount == 10);
        var o3 = PlaysAndRatings.Resolve(V(0, 10, 0), V(0, 2, 0), V(0, 5, 0));
        t.True("iPod count lower than last sync: nothing added, iPod set to library", o3.Library.PlayCount == 10 && o3.Ipod.PlayCount == 10);
        t.Equal("never played stays 0", 0L, PlaysAndRatings.Resolve(V(0, 0, 0), V(0, 0, 0), V(0, 0, 0)).Ipod.LastPlayedUnix);
    }

    private static void Ratings(Check t)
    {
        var lib = PlaysAndRatings.Resolve(V(80, 0, 0), V(40, 0, 0), V(40, 0, 0));
        t.True("only the library changed: library's rating", lib.Ipod.Rating == 80 && lib.Library.Rating == 80 && !lib.RatingFromIpod);
        var ipod = PlaysAndRatings.Resolve(V(40, 0, 0), V(100, 0, 0), V(40, 0, 0));
        t.True("only the iPod changed: iPod's rating", ipod.Library.Rating == 100 && ipod.Ipod.Rating == 100 && ipod.RatingFromIpod);
        var both = PlaysAndRatings.Resolve(V(80, 0, 0), V(20, 0, 0), V(40, 0, 0));
        t.True("both changed: iPod's rating", both.Library.Rating == 20 && both.Ipod.Rating == 20 && both.RatingFromIpod);
        var none = PlaysAndRatings.Resolve(V(40, 0, 0), V(40, 0, 0), V(40, 0, 0));
        t.True("neither changed: unchanged", none.Library.Rating == 40 && none.Ipod.Rating == 40 && !none.RatingFromIpod);
        var cleared = PlaysAndRatings.Resolve(V(40, 0, 0), V(0, 0, 0), V(40, 0, 0));
        t.True("rating cleared on the iPod is honoured", cleared.Library.Rating == 0 && cleared.RatingFromIpod);
    }

    private static void FirstSync(Check t)
    {
        var o = PlaysAndRatings.Resolve(V(0, 3, 100), V(0, 4, 50), null);
        t.True("no baseline: the higher count wins, plays are not added together", o.Library.PlayCount == 4 && o.Ipod.PlayCount == 4 && o.Library.LastPlayedUnix == 100);
        t.Equal("no baseline: library count higher", 9, PlaysAndRatings.Resolve(V(0, 9, 0), V(0, 4, 0), null).Library.PlayCount);
        var libRated = PlaysAndRatings.Resolve(V(60, 0, 0), V(0, 0, 0), null);
        t.True("first sync: rated library beats unrated iPod", libRated.Ipod.Rating == 60 && !libRated.RatingFromIpod);
        var ipodRated = PlaysAndRatings.Resolve(V(0, 0, 0), V(80, 0, 0), null);
        t.True("first sync: rated iPod beats unrated library", ipodRated.Library.Rating == 80 && ipodRated.RatingFromIpod);
        var different = PlaysAndRatings.Resolve(V(60, 0, 0), V(80, 0, 0), null);
        t.True("first sync: both rated and different: iPod", different.Library.Rating == 80 && different.RatingFromIpod);
        var same = PlaysAndRatings.Resolve(V(60, 0, 0), V(60, 0, 0), null);
        t.True("first sync: both the same: unchanged", same.Library.Rating == 60 && !same.RatingFromIpod);
    }
}
