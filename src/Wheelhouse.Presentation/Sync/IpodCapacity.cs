using Wheelhouse.Core.Util;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>The capacity bar (spec "Capacity bar"): Music / Other / This sync / Free, and whether the plan fits.</summary>
public sealed record IpodCapacity(long Capacity, long Music, long Other, long Free, long ThisSync, long FreeAfter,
    bool Fits, long NeedsMore)
{
    /// <summary>Music = sizes of the iPod's songs (one per persistent id); Other = capacity − free − music (never
    /// negative); ThisSync = free − plan.FreeAfter (negative = frees space); FreeAfter = plan?.FreeAfter ?? free;
    /// Fits = plan?.Fits ?? true; NeedsMore = Fits ? 0 : IpodSyncPlan.SpaceReserve − FreeAfter.</summary>
    public static IpodCapacity From(long capacity, long free, long musicOnIpod, IpodSyncPlan? plan)
    {
        var freeAfter = plan?.FreeAfter ?? free;
        var fits = plan?.Fits ?? true;
        return new IpodCapacity(capacity, musicOnIpod, Math.Max(0, capacity - free - musicOnIpod), free,
            free - freeAfter, freeAfter, fits, fits ? 0 : IpodSyncPlan.SpaceReserve - freeAfter);
    }

    /// <summary>The size of the iPod's songs, counting each persistent id once.</summary>
    public static long MusicBytes(ITunesDatabase db) =>
        db.Tracks.GroupBy(t => t.DbTrackId).Sum(g => (long)g.First().Size);

    /// <summary>Bar shares 0..1 in order Music, Other, This sync (positive part, at most Free), Free after
    /// (positive part). When they add up to more than 1 the Free share shrinks first, then This sync.</summary>
    public (double Music, double Other, double ThisSync, double Free) Shares()
    {
        if (Capacity <= 0) return (0, 0, 0, 0);
        double Share(long bytes) => Math.Clamp((double)bytes / Capacity, 0, 1);
        var music = Share(Music);
        var other = Math.Min(Share(Other), 1 - music);
        var room = 1 - music - other;
        var thisSync = Math.Min(Math.Min(Share(ThisSync), Share(Free)), room);
        var free = Math.Min(Share(FreeAfter), room - thisSync);
        return (music, other, thisSync, Math.Max(0, free));
    }

    public string MusicLabel => "Music " + TimeFormat.Size(Music);
    public string OtherLabel => "Other " + TimeFormat.Size(Other);
    public string ThisSyncLabel => ThisSync > 0 ? "This sync " + TimeFormat.Size(ThisSync)
        : ThisSync < 0 ? "This sync frees " + TimeFormat.Size(-ThisSync)
        : "This sync: no change";
    /// <summary>Free after the sync.</summary>
    public string FreeLabel => "Free " + TimeFormat.Size(Math.Max(0, FreeAfter));
    public string? NeedsMoreLabel => Fits ? null : "Needs " + TimeFormat.Size(NeedsMore) + " more";

    /// <summary>Picker total check: does a selection of <paramref name="bytes"/> fit beside Other and the reserve?</summary>
    public bool SelectionFits(long bytes) => bytes + Other + IpodSyncPlan.SpaceReserve <= Capacity;
}
