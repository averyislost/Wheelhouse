using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>An album or playlist with its own format that has songs below that format ("7 of 12 songs").</summary>
public sealed record IpodBelowFormat(string Name, IpodFormatChoice Choice, int Below, int Total)
{
    /// <summary>
    /// How many of <paramref name="songs"/> are MP3 or AAC below <paramref name="choice"/>; null when none is. Such songs
    /// are never converted up: the iPod gets the originals.
    /// </summary>
    public static IpodBelowFormat? Of(string name, IpodFormatChoice choice, IReadOnlyCollection<Track> songs)
    {
        var below = songs.Count(t => FormatInfo.KeptAs(t, choice) == IpodKept.Lower);
        return below == 0 ? null : new IpodBelowFormat(name, choice, below, songs.Count);
    }
}

/// <summary>
/// Which chosen songs reach the iPod (or stay on it) without being converted, and why: the overview's "Kept as they are"
/// (spec "Target format"). Pure; called off the UI thread.
/// </summary>
public static class IpodKeptSongs
{
    public const string Lower = "Converting up makes a file bigger, not better.";
    public const string SameQuality = "Converting one format to another at the same quality could make it sound worse.";
    public const string NotRecorded = "Wheelhouse didn't record how these were sent, so it doesn't convert them again.";

    /// <summary>
    /// The songs in <paramref name="input"/>'s choice that are kept as they are, each with its reason. Left out: songs this
    /// sync skips or sends again in another format, and adds the person unticked.
    /// </summary>
    public static IReadOnlyList<(Track Song, string Reason)> Find(IpodSyncInput input, IpodSyncPlan plan, IpodFormatRules rules)
    {
        var leftOut = plan.Skipped.Select(s => s.Song.Id)
            .Concat(plan.Reconvert.Select(r => r.Song.Id))
            .Concat(plan.Add.Where(a => a.Item.Unticked).Select(a => a.Song.Id))
            .ToHashSet();
        var replaced = plan.ReplaceAudio.Select(r => r.Song.Id).ToHashSet();
        // Links without SentAs: songs that were on the iPod already, or were sent before Wheelhouse recorded formats.
        var unknown = plan.LinksAfter.Where(l => l.SentAs is null).Select(l => l.LibraryTrackId).ToHashSet();
        var kept = new List<(Track, string)>();
        foreach (var t in input.Library)
        {
            if (!input.Chosen.Contains(t.Id) || leftOut.Contains(t.Id)) continue;
            switch (FormatInfo.KeptAs(t, rules.ChoiceFor(t)))
            {
                case IpodKept.Lower: kept.Add((t, Lower)); continue;
                case IpodKept.SameQuality: kept.Add((t, SameQuality)); continue;
            }
            if (unknown.Contains(t.Id) && !replaced.Contains(t.Id) && plan.OnIpod.TryGetValue(t.Id, out var onIpod)
                && DiffersFrom(onIpod, input.FormatFor(t)))
                kept.Add((t, NotRecorded));
        }
        return kept;
    }

    /// <summary>The song on the iPod is plainly not what <paramref name="wanted"/> would send now (only for conversions).</summary>
    internal static bool DiffersFrom(IpodTrack onIpod, IpodPlan wanted)
    {
        if (!FormatInfo.NeedsConversion(wanted) || onIpod.FileTypeName is not { Length: > 0 } type) return false;
        var lossless = type.Contains("lossless", StringComparison.OrdinalIgnoreCase);
        if (lossless || wanted.TargetFormat == AudioFormat.Alac) return lossless != (wanted.TargetFormat == AudioFormat.Alac);
        if (type.Contains("MPEG", StringComparison.OrdinalIgnoreCase) != (wanted.TargetFormat == AudioFormat.Mp3)) return true;
        return onIpod.Bitrate > 0 && Math.Abs(onIpod.Bitrate - (long)wanted.TargetBitrate) > FormatInfo.SameBitrateKbps;
    }

    /// <summary>How many chosen MP3 and AAC songs the main target format leaves as they are (the line under the drop-down).</summary>
    public static int StayingUnderMain(IpodSyncInput input, IpodFormatRules rules) => input.Library.Count(t =>
        t.Format is AudioFormat.Mp3 or AudioFormat.Aac && input.Chosen.Contains(t.Id) && rules.ChoiceFor(t) == rules.Main
        && FormatInfo.PlanForIpod(t, rules.Main).Action is IpodAction.Copy or IpodAction.Rewrap);

    /// <summary>The albums and playlists with their own format that have chosen songs below it, in the settings' order.</summary>
    public static IReadOnlyList<IpodBelowFormat> BelowOwnFormat(IpodSyncInput input, IpodFormatRules rules)
    {
        if (input.FormatSettings is not { Overrides.Count: > 0 } settings) return [];
        var chosen = input.Library.Where(t => input.Chosen.Contains(t.Id)).ToList();
        return BelowOwnFormat(settings.Overrides, chosen, id => rules.PlaylistMembers.TryGetValue(id, out var m) ? m : []);
    }

    /// <summary><paramref name="overrides"/> with songs below their format, counted over <paramref name="songs"/>.</summary>
    public static IReadOnlyList<IpodBelowFormat> BelowOwnFormat(IReadOnlyList<IpodFormatOverride> overrides,
        IReadOnlyList<Track> songs, Func<long, IReadOnlyList<long>> playlistMembers)
    {
        var albums = overrides.Select(o => o.AlbumKey).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var byAlbum = albums.Count == 0 ? null : songs.Where(t => albums.Contains(t.AlbumKey)).ToLookup(t => t.AlbumKey, StringComparer.Ordinal);
        Dictionary<long, Track>? byId = null;
        var found = new List<IpodBelowFormat>();
        foreach (var o in overrides)
        {
            List<Track> its;
            if (o.PlaylistId is { } id)
            {
                byId ??= songs.ToDictionary(t => t.Id);
                its = playlistMembers(id).Distinct().Select(i => byId.GetValueOrDefault(i)).OfType<Track>().ToList();
            }
            else its = o.AlbumKey is { } key ? byAlbum![key].ToList() : [];
            if (IpodBelowFormat.Of(o.Name ?? "", IpodFormatChoices.Parse(o.ConvertTo), its) is { } below) found.Add(below);
        }
        return found;
    }
}
