using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

public enum IpodPreviewKind { Add, Update, Reconvert, Remove, Review, Skipped, Plays, Playlists }

/// <summary>One line in an expanded preview section. Key is the plan item key (null for lines that can't be unticked).</summary>
public sealed record IpodPreviewLine(string? Key, string Label, string? Detail, long Bytes, bool Ticked);

public sealed record IpodPreviewSection(IpodPreviewKind Kind, string Title, int Count, bool CanUntick,
    IReadOnlyList<IpodPreviewLine> Lines);

/// <summary>Turns a plan into the "Next sync" preview. Pure; called off the UI thread.</summary>
public static class IpodPreview
{
    /// <summary>Sections in the order Add, Update, Reconvert, Remove, Review, Skipped, Plays, Playlists; empty ones left out.</summary>
    public static IReadOnlyList<IpodPreviewSection> Sections(IpodSyncPlan plan)
    {
        var sections = new List<IpodPreviewSection?>
        {
            AddSection(plan), UpdateSection(plan), ReconvertSection(plan), RemoveSection(plan), ReviewSection(plan), SkippedSection(plan),
            PlaysSection(plan), PlaylistsSection(plan),
        };
        return sections.OfType<IpodPreviewSection>().ToList();
    }

    /// <summary>True when the plan changes nothing and has nothing to review.</summary>
    public static bool IsEmpty(IpodSyncPlan plan) => Sections(plan).Count == 0;

    private static string Songs(int n) => TimeFormat.Count(n, "song", "songs");

    /// <summary>"12 songs" when all are ticked, "10 of 12 songs" when some aren't.</summary>
    private static string OfSongs(int ticked, int total) =>
        ticked == total ? Songs(total) : $"{ticked.ToString("N0", CultureInfo.CurrentCulture)} of {Songs(total)}";

    /// <summary>The song's plan when it needs converting, else null.</summary>
    private static IpodPlan? Conversion(IpodSyncPlan plan, Track song) =>
        plan.Formats.TryGetValue(song.Id, out var p) && FormatInfo.NeedsConversion(p) ? p : null;

    /// <summary>What a conversion turns into, for the Add title: "ALAC", "AAC 256", "MP3 192".</summary>
    private static string TargetName(IpodPlan p) =>
        p.TargetBitrate > 0 && p.TargetFormat is AudioFormat.Aac or AudioFormat.Mp3 && p.Action != IpodAction.Rewrap
            ? $"{FormatInfo.ShortName(p.TargetFormat)} {p.TargetBitrate}"
            : FormatInfo.ShortName(p.TargetFormat);

    /// <summary>"Add 12 songs (48 MB)", plus " — 3 converted to ALAC" (or "to other formats" when they differ).</summary>
    private static IpodPreviewSection? AddSection(IpodSyncPlan plan)
    {
        if (plan.Add.Count == 0) return null;
        var lines = plan.Add.Select(a => new IpodPreviewLine(a.Item.Key, a.Item.Label,
            Conversion(plan, a.Song) is { } c ? "→ " + c.Label : null, a.Item.Bytes, !a.Item.Unticked)).ToList();
        var ticked = lines.Where(l => l.Ticked).ToList();
        var title = $"Add {OfSongs(ticked.Count, lines.Count)} ({TimeFormat.Size(ticked.Sum(l => l.Bytes))})";
        var converted = plan.Add.Where(a => !a.Item.Unticked).Select(a => Conversion(plan, a.Song)).OfType<IpodPlan>().ToList();
        if (converted.Count > 0)
        {
            var targets = converted.Select(TargetName).Distinct().ToList();
            title += $" — {converted.Count.ToString("N0", CultureInfo.CurrentCulture)} converted to {(targets.Count == 1 ? targets[0] : "other formats")}";
        }
        return new IpodPreviewSection(IpodPreviewKind.Add, title, lines.Count, true, lines);
    }

    private static IpodPreviewSection? UpdateSection(IpodSyncPlan plan)
    {
        var lines = plan.Update.Select(u => new IpodPreviewLine(u.Item.Key, u.Item.Label, UpdateDetail(plan, u.Song, u.OnIpod), 0, !u.Item.Unticked))
            .Concat(plan.ReplaceAudio.Select(r => new IpodPreviewLine(r.Item.Key, r.Item.Label,
                Conversion(plan, r.Song) is { } c ? "new audio file → " + c.Label : "new audio file", r.Item.Bytes, !r.Item.Unticked)))
            .ToList();
        if (lines.Count == 0) return null;
        return new IpodPreviewSection(IpodPreviewKind.Update, $"Update {OfSongs(lines.Count(l => l.Ticked), lines.Count)}", lines.Count, true, lines);
    }

    /// <summary>
    /// "Re-convert 3,069 songs to AAC 256 (frees about 63 GB)", or "(uses about 2 GB more)": the ticked songs' sizes on
    /// the iPod now against their estimates. Tickable like Add.
    /// </summary>
    private static IpodPreviewSection? ReconvertSection(IpodSyncPlan plan)
    {
        if (plan.Reconvert.Count == 0) return null;
        // A song going back to its own file (ALAC chosen again for an ALAC song) is sent as it is, not converted.
        static bool AsItIs(IpodPlan p) => !FormatInfo.NeedsConversion(p);
        var lines = plan.Reconvert.Select(r => new IpodPreviewLine(r.Item.Key, r.Item.Label,
            plan.Formats.TryGetValue(r.Song.Id, out var p) ? (AsItIs(p) ? "→ original file" : "→ " + p.Label) : null,
            r.Item.Bytes, !r.Item.Unticked)).ToList();
        var plans = plan.Reconvert.Select(r => plan.Formats.TryGetValue(r.Song.Id, out var p) ? p : (IpodPlan?)null).ToList();
        var targets = plans.Select(p => p is { } known ? TargetName(known) : "").Distinct().ToList();
        var ticked = plan.Reconvert.Where(r => !r.Item.Unticked).ToList();
        var change = ticked.Sum(r => (long)r.OnIpod.Size - r.Item.Bytes);
        var title = plans.All(p => p is { } known && AsItIs(known))
            ? $"Send {OfSongs(ticked.Count, lines.Count)} again as the original files"
            : $"Re-convert {OfSongs(ticked.Count, lines.Count)} to {(targets.Count == 1 ? targets[0] : "other formats")}";
        if (change > 0) title += $" (frees about {TimeFormat.Size(change)})";
        else if (change < 0) title += $" (uses about {TimeFormat.Size(-change)} more)";
        return new IpodPreviewSection(IpodPreviewKind.Reconvert, title, lines.Count, true, lines);
    }

    private static string UpdateDetail(IpodSyncPlan plan, Track song, IpodTrack onIpod)
    {
        var fields = IpodSyncPlanner.DifferencesOnIpod(song, onIpod);
        if (fields.Count > 0) return string.Join(", ", fields.Select(f => f.Field));
        return plan.NewCoverHashes.ContainsKey(song.Id) ? "cover" : "tags";
    }

    private static IpodPreviewSection? RemoveSection(IpodSyncPlan plan)
    {
        if (plan.Remove.Count == 0) return null;
        var lines = plan.Remove.Select(r => new IpodPreviewLine(r.Item.Key, r.Item.Label, null, r.OnIpod.Size, !r.Item.Unticked)).ToList();
        var ticked = lines.Where(l => l.Ticked).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Remove,
            $"Remove {OfSongs(ticked.Count, lines.Count)} ({TimeFormat.Size(ticked.Sum(l => l.Bytes))})", lines.Count, true, lines);
    }

    private static IpodPreviewSection? ReviewSection(IpodSyncPlan plan)
    {
        if (plan.Review.Count == 0) return null;
        var lines = plan.Review.Select(r => new IpodPreviewLine(null, IpodSyncPlanner.Label(r.OnIpod),
            r.Candidates.Count == 0 ? "not in your library" : TimeFormat.Count(r.Candidates.Count, "possible match", "possible matches"), 0, true)).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Review,
            $"{TimeFormat.Count(lines.Count, "iPod song", "iPod songs")} not in your library — Review…", lines.Count, false, lines);
    }

    private static IpodPreviewSection? SkippedSection(IpodSyncPlan plan)
    {
        if (plan.Skipped.Count == 0) return null;
        var lines = plan.Skipped.Select(s => new IpodPreviewLine(null, IpodSyncPlanner.Label(s.Song), s.Reason, 0, true)).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Skipped, $"{lines.Count.ToString("N0", CultureInfo.CurrentCulture)} skipped",
            lines.Count, false, lines);
    }

    private static IpodPreviewSection? PlaysSection(IpodSyncPlan plan)
    {
        if (plan.PlaysAndRatings.Count == 0) return null;
        var lines = plan.PlaysAndRatings.Select(p => new IpodPreviewLine(null, IpodSyncPlanner.Label(p.Song), PlaysDetail(p), 0, true)).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Plays, $"Plays and ratings from {Songs(lines.Count)}", lines.Count, false, lines);
    }

    private static string PlaysDetail(IpodPlaysChange p)
    {
        var parts = new List<string>();
        var gained = p.Outcome.Library.PlayCount - (p.LibraryBefore?.PlayCount ?? 0);
        var sent = p.Outcome.Ipod.PlayCount - p.IpodBefore.PlayCount;
        if (gained > 0) parts.Add($"+{gained} {(gained == 1 ? "play" : "plays")}");
        else if (sent > 0) parts.Add($"+{sent} {(sent == 1 ? "play" : "plays")} on the iPod");
        if (p.Outcome.RatingFromIpod) parts.Add("rating from iPod");
        else if (p.Outcome.Ipod.Rating != p.IpodBefore.Rating) parts.Add("rating from library");
        if (parts.Count == 0) parts.Add("last played");
        return string.Join(", ", parts);
    }

    private static IpodPreviewSection? PlaylistsSection(IpodSyncPlan plan)
    {
        if (plan.Playlists.Count == 0) return null;
        var counts = new[] { (IpodPlaylistAction.Create, "to add"), (IpodPlaylistAction.Update, "to update"), (IpodPlaylistAction.Delete, "to remove") }
            .Select(x => (n: plan.Playlists.Count(p => p.Action == x.Item1), x.Item2)).Where(x => x.n > 0)
            .Select(x => $"{x.n.ToString("N0", CultureInfo.CurrentCulture)} {x.Item2}");
        var lines = plan.Playlists.Select(p => new IpodPreviewLine(null, PlaylistLine(p), null, 0, true)).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Playlists,
            $"Playlists: {string.Join(", ", counts)} (other playlists on the iPod are left alone)", lines.Count, false, lines);
    }

    private static string PlaylistLine(IpodPlaylistPlan p) => p.Action switch
    {
        IpodPlaylistAction.Create => $"Add “{p.Name}” ({Songs(p.MemberTrackIds.Count)})",
        IpodPlaylistAction.Update => $"Update “{p.Name}” ({Songs(p.MemberTrackIds.Count)})",
        _ => $"Remove “{p.Name}”",
    };
}
