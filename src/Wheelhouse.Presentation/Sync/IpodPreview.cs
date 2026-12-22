using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

public enum IpodPreviewKind { Add, Update, Reconvert, Remove, Kept, Skipped, Review, KeptOnIpod, Plays, Playlists }

/// <summary>The album (or podcast, or audiobook) a line belongs under in the overview, and which of these it is.</summary>
public sealed record IpodPreviewAlbum(string Artist, string Title, MediaKind Media = MediaKind.Music);

/// <summary>One song (or playlist) in a section. Key is the plan item key (null for lines that can't be unticked).</summary>
/// <param name="Group">A heading above the albums ("Kept as they are" has one per reason), or null.</param>
public sealed record IpodPreviewLine(string? Key, string Label, string? Detail, long Bytes, bool Ticked,
    IpodPreviewAlbum? Album = null, string? Group = null);

/// <param name="Reason">A short "why", or null.</param>
/// <param name="SizeText">"48 MB", "frees about 63 GB", or "".</param>
public sealed record IpodPreviewSection(IpodPreviewKind Kind, string Title, int Count, bool CanUntick,
    IReadOnlyList<IpodPreviewLine> Lines, string? Reason = null, string SizeText = "");

/// <summary>Turns a plan into the Sync Overview's lines and the page's one-line summary. Pure; called off the UI thread.</summary>
public static class IpodPreview
{
    /// <summary>Sections in the order of <see cref="IpodPreviewKind"/>; empty ones left out.</summary>
    /// <param name="kept">The songs kept as they are, with the reason (<see cref="IpodKeptSongs.Find"/>).</param>
    public static IReadOnlyList<IpodPreviewSection> Sections(IpodSyncPlan plan, IReadOnlyList<(Track Song, string Reason)>? kept = null)
    {
        var sections = new List<IpodPreviewSection?>
        {
            AddSection(plan), UpdateSection(plan), ReconvertSection(plan), RemoveSection(plan), KeptSection(kept ?? []),
            SkippedSection(plan), ReviewSection(plan), KeptOnIpodSection(plan),
            PlaysSection(plan), PlaylistsSection(plan),
        };
        return sections.OfType<IpodPreviewSection>().ToList();
    }

    /// <summary>True when the plan changes nothing and has nothing to review (songs kept earlier need no look).</summary>
    public static bool IsEmpty(IpodSyncPlan plan) => Sections(plan).All(s => s.Kind == IpodPreviewKind.KeptOnIpod);

    /// <summary>
    /// "Next sync: add 120, convert 96 again, remove 8" (ticked songs only), "Everything is up to date.", or what else there
    /// is when no song or playlist changes.
    /// </summary>
    public static string Summary(IpodSyncPlan plan)
    {
        static string N(int n) => n.ToString("N0", CultureInfo.CurrentCulture);
        var parts = new List<string>();
        var add = plan.Add.Count(a => !a.Item.Unticked);
        var update = plan.Update.Count(u => !u.Item.Unticked) + plan.ReplaceAudio.Count(r => !r.Item.Unticked);
        var again = plan.Reconvert.Count(r => !r.Item.Unticked);
        var remove = plan.Remove.Count(r => !r.Item.Unticked);
        if (add > 0) parts.Add($"add {N(add)}");
        if (update > 0) parts.Add($"update {N(update)}");
        if (again > 0) parts.Add($"convert {N(again)} again");
        if (remove > 0) parts.Add($"remove {N(remove)}");
        if (plan.Playlists.Count > 0) parts.Add($"change {TimeFormat.Count(plan.Playlists.Count, "playlist", "playlists")}");
        if (parts.Count == 0 && plan.PlaysAndRatings.Count > 0) parts.Add("only plays and ratings");
        if (parts.Count > 0) return $"Next sync: {string.Join(", ", parts)}";
        return IsEmpty(plan) ? IpodPageText.UpToDate : IpodPageText.NothingToSync;
    }

    private static IpodPreviewAlbum AlbumOf(Track t) => new(t.EffectiveAlbumArtist.Trim(), t.Album.Trim(), t.Kind);

    private static IpodPreviewAlbum AlbumOf(IpodTrack p) =>
        new((string.IsNullOrWhiteSpace(p.AlbumArtist) ? p.Artist ?? "" : p.AlbumArtist).Trim(), (p.Album ?? "").Trim(), KindOf(p));

    private static MediaKind KindOf(IpodTrack p) => p.Kind switch
    {
        IpodMediaKind.Podcast => MediaKind.Podcast,
        IpodMediaKind.Audiobook => MediaKind.Audiobook,
        _ => MediaKind.Music,
    };

    private static string Songs(int n) => TimeFormat.Count(n, "song", "songs");

    /// <summary>
    /// What the lines are: "12 songs" when all are ticked, "10 of 12 songs" when some aren't, "12 songs and 1 podcast episode" when
    /// there are several kinds. <paramref name="before"/> goes before each name ("iPod ").
    /// </summary>
    internal static string Items(IReadOnlyList<IpodPreviewLine> lines, string before = "")
    {
        var parts = lines.GroupBy(l => l.Album?.Media ?? MediaKind.Music).OrderBy(g => g.Key).Select(g =>
        {
            var (ticked, total) = (g.Count(l => l.Ticked), g.Count());
            var count = Count(g.Key, total, before);
            return ticked == total ? count : $"{ticked.ToString("N0", CultureInfo.CurrentCulture)} of {count}";
        }).ToList();
        return Join(parts);
    }

    /// <summary>The same for what is on an iPod or in a backup: "12 songs and 1 podcast episode".</summary>
    internal static string Items(IEnumerable<IpodTrack> tracks) => Join(Counts(tracks));

    /// <summary>"12 songs", "1 podcast episode": one for each kind there is.</summary>
    internal static IReadOnlyList<string> Counts(IEnumerable<IpodTrack> tracks) =>
        tracks.GroupBy(KindOf).OrderBy(g => g.Key).Select(g => Count(g.Key, g.Count())).ToList();

    internal static string Count(MediaKind kind, int n, string before = "")
    {
        var (one, many) = kind switch
        {
            MediaKind.Audiobook => ("audiobook file", "audiobook files"),
            MediaKind.Podcast => ("podcast episode", "podcast episodes"),
            _ => ("song", "songs"),
        };
        return TimeFormat.Count(n, before + one, before + many);
    }

    /// <summary>"a", "a and b", "a, b and c"</summary>
    internal static string Join(IReadOnlyList<string> parts) =>
        parts.Count < 3 ? string.Join(" and ", parts) : $"{string.Join(", ", parts.SkipLast(1))} and {parts[^1]}";

    /// <summary>The song's plan when it needs converting, else null.</summary>
    private static IpodPlan? Conversion(IpodSyncPlan plan, Track song) =>
        plan.Formats.TryGetValue(song.Id, out var p) && FormatInfo.NeedsConversion(p) ? p : null;

    /// <summary>What a conversion turns into, for the Add title: "ALAC", "AAC 256", "MP3 192".</summary>
    private static string TargetName(IpodPlan p) =>
        p.TargetBitrate > 0 && p.TargetFormat is AudioFormat.Aac or AudioFormat.Mp3 && p.Action != IpodAction.Rewrap
            ? $"{FormatInfo.ShortName(p.TargetFormat)} {p.TargetBitrate}"
            : FormatInfo.ShortName(p.TargetFormat);

    /// <summary>"Add 12 songs", "Not on the iPod yet. 3 are converted to ALAC." ("to other formats" when they differ).</summary>
    private static IpodPreviewSection? AddSection(IpodSyncPlan plan)
    {
        if (plan.Add.Count == 0) return null;
        var lines = plan.Add.Select(a => new IpodPreviewLine(a.Item.Key, a.Item.Label,
            Conversion(plan, a.Song) is { } c ? "→ " + c.Label : null, a.Item.Bytes, !a.Item.Unticked, AlbumOf(a.Song))).ToList();
        var ticked = lines.Where(l => l.Ticked).ToList();
        var title = $"Add {Items(lines)}";
        var reason = "Not on the iPod yet.";
        var converted = plan.Add.Where(a => !a.Item.Unticked).Select(a => Conversion(plan, a.Song)).OfType<IpodPlan>().ToList();
        if (converted.Count > 0)
        {
            var targets = converted.Select(TargetName).Distinct().ToList();
            reason += $" {converted.Count.ToString("N0", CultureInfo.CurrentCulture)} {(converted.Count == 1 ? "is" : "are")} converted to {(targets.Count == 1 ? targets[0] : "other formats")}.";
        }
        return new IpodPreviewSection(IpodPreviewKind.Add, title, lines.Count, true, lines, reason,
            TimeFormat.Size(ticked.Sum(l => l.Bytes)));
    }

    private static IpodPreviewSection? UpdateSection(IpodSyncPlan plan)
    {
        // A song listed here that was also rated says so; songs that were only rated are under "Plays and ratings".
        var rated = plan.PlaysAndRatings.Where(p => !p.Outcome.RatingFromIpod && p.Outcome.Ipod.Rating != p.IpodBefore.Rating).Select(p => p.Song.Id).ToHashSet();
        var lines = plan.Update.Select(u => new IpodPreviewLine(u.Item.Key, u.Item.Label,
                UpdateDetail(plan, u.Song, u.OnIpod) + (rated.Contains(u.Song.Id) ? ", rating" : ""), 0, !u.Item.Unticked, AlbumOf(u.Song)))
            .Concat(plan.ReplaceAudio.Select(r => new IpodPreviewLine(r.Item.Key, r.Item.Label,
                Conversion(plan, r.Song) is { } c ? "new audio file → " + c.Label : "new audio file", r.Item.Bytes, !r.Item.Unticked, AlbumOf(r.Song))))
            .ToList();
        if (lines.Count == 0) return null;
        return new IpodPreviewSection(IpodPreviewKind.Update, $"Update {Items(lines)}", lines.Count, true, lines,
            "Their tags, cover or file changed in your library.");
    }

    /// <summary>
    /// "Convert 3,069 songs again" to AAC 256, "frees about 63 GB" or "about 2 GB more": the ticked songs' sizes on
    /// the iPod now against their estimates. Tickable like Add.
    /// </summary>
    private static IpodPreviewSection? ReconvertSection(IpodSyncPlan plan)
    {
        if (plan.Reconvert.Count == 0) return null;
        // A song going back to its own file (ALAC chosen again for an ALAC song) is sent as it is, not converted.
        static bool AsItIs(IpodPlan p) => !FormatInfo.NeedsConversion(p);
        var lines = plan.Reconvert.Select(r => new IpodPreviewLine(r.Item.Key, r.Item.Label,
            plan.Formats.TryGetValue(r.Song.Id, out var p) ? (AsItIs(p) ? "→ original file" : "→ " + p.Label) : null,
            r.Item.Bytes, !r.Item.Unticked, AlbumOf(r.Song))).ToList();
        var plans = plan.Reconvert.Select(r => plan.Formats.TryGetValue(r.Song.Id, out var p) ? p : (IpodPlan?)null).ToList();
        var targets = plans.Select(p => p is { } known ? TargetName(known) : "").Distinct().ToList();
        var ticked = plan.Reconvert.Where(r => !r.Item.Unticked).ToList();
        var change = ticked.Sum(r => (long)r.OnIpod.Size - r.Item.Bytes);
        var originals = plans.All(p => p is { } known && AsItIs(known));
        var title = originals ? $"Send {Items(lines)} again" : $"Convert {Items(lines)} again";
        var reason = originals ? "As the original files: the target format changed."
            : $"To {(targets.Count == 1 ? targets[0] : "other formats")}: the target format changed.";
        var size = change > 0 ? $"frees about {TimeFormat.Size(change)}" : change < 0 ? $"about {TimeFormat.Size(-change)} more" : "";
        return new IpodPreviewSection(IpodPreviewKind.Reconvert, title, lines.Count, true, lines, reason, size);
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
        var lines = plan.Remove.Select(r => new IpodPreviewLine(r.Item.Key, r.Item.Label,
            plan.ExtraCopies.ContainsKey(r.OnIpod.DbTrackId) ? "extra copy" : null, r.OnIpod.Size, !r.Item.Unticked, AlbumOf(r.OnIpod))).ToList();
        const string gone = "Not chosen any more, or no longer in your library.";
        var reason = plan.ExtraCopies.Count == 0 ? gone
            : plan.ExtraCopies.Count >= lines.Count ? IpodPageText.ExtraCopies : "Not chosen any more, no longer in your library, or extra copies.";
        var ticked = lines.Where(l => l.Ticked).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Remove,
            $"Remove {Items(lines)}", lines.Count, true, lines, reason,
            TimeFormat.Size(ticked.Sum(l => l.Bytes)));
    }

    /// <summary>"Keep 552 songs as they are", under their reasons, then by album.</summary>
    private static IpodPreviewSection? KeptSection(IReadOnlyList<(Track Song, string Reason)> kept)
    {
        if (kept.Count == 0) return null;
        var lines = kept.OrderBy(k => Array.IndexOf(KeptOrder, k.Reason)).Select(k => new IpodPreviewLine(null, IpodSyncPlanner.Label(k.Song),
            FormatInfo.Describe(k.Song), k.Song.FileSize, true, AlbumOf(k.Song), k.Reason)).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Kept, $"Keep {Items(lines)} as they are", lines.Count, false, lines,
            "Converting them wouldn't make them better. Open to see why.");
    }

    private static readonly string[] KeptOrder = [IpodKeptSongs.Lower, IpodKeptSongs.SameQuality, IpodKeptSongs.NotRecorded];

    private static IpodPreviewSection? ReviewSection(IpodSyncPlan plan)
    {
        // Songs with Remove chosen are in the Remove section.
        var going = plan.Remove.Where(r => !r.Item.Unticked).Select(r => r.OnIpod.DbTrackId).ToHashSet();
        var open = plan.Review.Where(r => !going.Contains(r.OnIpod.DbTrackId)).ToList();
        if (open.Count == 0) return null;
        var lines = open.Select(r => new IpodPreviewLine(null, IpodSyncPlanner.Label(r.OnIpod),
            r.Candidates.Count == 0 ? "not in your library" : TimeFormat.Count(r.Candidates.Count, "possible match", "possible matches"), 0, true, AlbumOf(r.OnIpod))).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Review,
            $"{Items(lines, "iPod ")} not in your library", lines.Count, false, lines,
            "Kept unless you choose otherwise in Review.");
    }

    /// <summary>"35 iPod songs you chose to keep": Review can still change them.</summary>
    private static IpodPreviewSection? KeptOnIpodSection(IpodSyncPlan plan)
    {
        if (plan.Kept.Count == 0) return null;
        var lines = plan.Kept.Select(r => new IpodPreviewLine(null, IpodSyncPlanner.Label(r.OnIpod), null, r.OnIpod.Size, true, AlbumOf(r.OnIpod))).ToList();
        return new IpodPreviewSection(IpodPreviewKind.KeptOnIpod, $"{Items(lines, "iPod ")} you chose to keep",
            lines.Count, false, lines, "They stay on the iPod but aren't matched with your library. Review changes that.", TimeFormat.Size(lines.Sum(l => l.Bytes)));
    }

    private static IpodPreviewSection? SkippedSection(IpodSyncPlan plan)
    {
        if (plan.Skipped.Count == 0) return null;
        var lines = plan.Skipped.Select(s => new IpodPreviewLine(null, IpodSyncPlanner.Label(s.Song), s.Reason, 0, true, AlbumOf(s.Song))).ToList();
        var reasons = plan.Skipped.Select(s => s.Reason).Distinct().ToList();
        return new IpodPreviewSection(IpodPreviewKind.Skipped, $"Skip {Items(lines)}",
            lines.Count, false, lines, reasons is [{ Length: > 0 } only] ? char.ToUpper(only[0]) + only[1..] : "Left out of this sync. Open to see why.");
    }

    private static IpodPreviewSection? PlaysSection(IpodSyncPlan plan)
    {
        if (plan.PlaysAndRatings.Count == 0) return null;
        var lines = plan.PlaysAndRatings.Select(p => new IpodPreviewLine(null, IpodSyncPlanner.Label(p.Song), PlaysDetail(p), 0, true, AlbumOf(p.Song))).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Plays, $"Plays and ratings of {Items(lines)}", lines.Count, false, lines,
            "Brought together between the iPod and your library.");
    }

    /// <summary>What is brought over and which side it comes from: what the iPod gains was played, rated or listened to in Wheelhouse, and the other way round.</summary>
    private static string PlaysDetail(IpodPlaysChange p)
    {
        var parts = new List<string>();
        static string Plays(int n) => $"+{n.ToString("N0", CultureInfo.CurrentCulture)} {(n == 1 ? "play" : "plays")}";
        var fromIpod = p.Outcome.Library.PlayCount - (p.LibraryBefore?.PlayCount ?? 0);
        var fromHere = p.Outcome.Ipod.PlayCount - p.IpodBefore.PlayCount;
        if (fromIpod > 0) parts.Add(Plays(fromIpod) + " from iPod");
        if (fromHere > 0) parts.Add(Plays(fromHere) + " from Wheelhouse");
        if (p.Outcome.RatingFromIpod) parts.Add("rating from iPod");
        else if (p.Outcome.Ipod.Rating != p.IpodBefore.Rating) parts.Add("rating from Wheelhouse");
        if (p.LibraryBefore is { } library && p.Outcome.Library.ResumeMs != library.ResumeMs) parts.Add(Place(p.Outcome.Library.ResumeMs, "on iPod"));
        else if (p.Outcome.Ipod.ResumeMs != p.IpodBefore.ResumeMs) parts.Add(Place(p.Outcome.Ipod.ResumeMs, "in Wheelhouse"));
        if (parts.Count == 0) parts.Add("last played");
        return string.Join(", ", parts);

        // Where a book or episode carries on; 0 = it was finished or started over.
        static string Place(long ms, string where) => ms > 0 ? $"stopped at {TimeFormat.Clock(TimeSpan.FromMilliseconds(ms))} {where}" : $"back to the start {where}";
    }

    private static IpodPreviewSection? PlaylistsSection(IpodSyncPlan plan)
    {
        if (plan.Playlists.Count == 0) return null;
        var counts = new[] { (IpodPlaylistAction.Create, "to add"), (IpodPlaylistAction.Update, "to update"), (IpodPlaylistAction.Delete, "to remove") }
            .Select(x => (n: plan.Playlists.Count(p => p.Action == x.Item1), x.Item2)).Where(x => x.n > 0)
            .Select(x => $"{x.n.ToString("N0", CultureInfo.CurrentCulture)} {x.Item2}");
        var lines = plan.Playlists.Select(p => new IpodPreviewLine(null, PlaylistLine(p), null, 0, true)).ToList();
        return new IpodPreviewSection(IpodPreviewKind.Playlists,
            $"Playlists: {string.Join(", ", counts)}", lines.Count, false, lines,
            "Other playlists on the iPod are left alone.");
    }

    private static string PlaylistLine(IpodPlaylistPlan p) => p.Action switch
    {
        IpodPlaylistAction.Create => $"Add “{p.Name}” ({Songs(p.MemberTrackIds.Count)})",
        IpodPlaylistAction.Update => $"Update “{p.Name}” ({Songs(p.MemberTrackIds.Count)})",
        _ => $"Remove “{p.Name}”",
    };
}
