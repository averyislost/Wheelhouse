using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Presentation.Sync;

/// <summary>One line of the "Convert lossless songs to" drop-down: a choice, the size of the iPod's music with it, and whether it fits.</summary>
public sealed record IpodFormatOption(IpodFormatChoice Choice, string Label, long Bytes, bool Fits, bool Recommended)
{
    /// <summary>"ALAC – lossless · about 88 GB · fits" / "AAC 256 kbps · about 25 GB · won't fit".</summary>
    public string Text => Sized ? $"{Label} · about {TimeFormat.Size(Bytes)} · {(Fits ? "fits" : "won't fit")}" : Label;

    /// <summary>False before the sizes are known (only the label is shown).</summary>
    public bool Sized { get; init; } = true;

    /// <summary><see cref="Text"/> with " (Recommended)" on the recommended option (what the drop-down shows).</summary>
    public string DisplayText => Recommended ? Text + " (Recommended)" : Text;

    /// <summary>Bytes over the most the iPod should hold (negative = room to spare).</summary>
    public long Overflow { get; init; }
}

/// <summary>
/// A song the iPod holds after the sync, for sizing. <paramref name="OnIpodBytes"/> is null for a song being added
/// (always estimated). A song already on the iPod keeps its iPod size unless it is sent again: new audio (ticked), or
/// it was sent in a known format (<paramref name="SentAs"/>) other than the one this choice gives and its re-convert
/// isn't unticked. Songs sent before formats were remembered (no SentAs) are never re-sent for a format change.
/// </summary>
public sealed record IpodFormatSong(Track Song, long? OnIpodBytes = null, string? SentAs = null, bool NewAudio = false,
    bool ReconvertUnticked = false)
{
    public bool SentAgain(IpodPlan plan) =>
        OnIpodBytes is null || NewAudio
        || (SentAs is { } sent && sent != FormatInfo.SentAsKey(plan) && !ReconvertUnticked);
}

/// <summary>Sizes for each format choice and which one to recommend (spec "The format setting"). Pure.</summary>
public static class IpodFormatAdvisor
{
    /// <summary>A choice fits when the music plus everything else on the iPod leaves this share of it free.</summary>
    public const double FreeShare = 0.10;

    /// <summary>
    /// One option per choice in <see cref="IpodFormatChoices.Offered"/> order. Bytes = Σ EstimateIpodBytes over
    /// <paramref name="songs"/> (the songs this iPod will hold after the sync) using <c>rules.WithMain(choice)</c>.
    /// Fits = bytes + <paramref name="otherBytes"/> ≤ 90% of <paramref name="capacity"/>. Recommended = the first
    /// choice in <see cref="IpodFormatChoices.ByQuality"/> that fits, skipping MP3 choices; if none fits, AAC 128.
    /// </summary>
    public static IReadOnlyList<IpodFormatOption> Options(IReadOnlyList<Track> songs, IpodFormatRules rules, long capacity, long otherBytes) =>
        Options(songs.Select(t => new IpodFormatSong(t)).ToList(), rules, capacity, otherBytes);

    /// <summary>
    /// As above, but a song already on the iPod counts at its iPod size unless that choice would send it again
    /// (<see cref="IpodFormatSong.SentAgain"/>).
    /// </summary>
    public static IReadOnlyList<IpodFormatOption> Options(IReadOnlyList<IpodFormatSong> songs, IpodFormatRules rules, long capacity, long otherBytes)
    {
        var room = Room(capacity);
        var fresh = songs.Select(s => s with { Song = IpodTrackMapper.WithFileAlacFacts(s.Song) }).ToList();
        var sized = IpodFormatChoices.Offered.Select(choice =>
        {
            var r = rules.WithMain(choice);
            long bytes = 0;
            foreach (var s in fresh)
            {
                var plan = r.PlanFor(s.Song);
                bytes += s.SentAgain(plan) ? FormatInfo.EstimateIpodBytes(s.Song, plan) : s.OnIpodBytes!.Value;
            }
            return (choice, bytes, fits: bytes + otherBytes <= room);
        }).ToList();
        var recommended = IpodFormatChoices.ByQuality.Where(c => !IpodFormatChoices.IsMp3(c))
            .FirstOrDefault(c => sized.Single(s => s.choice == c).fits, IpodFormatChoice.Aac128);
        return sized.Select(s => new IpodFormatOption(s.choice, IpodFormatChoices.Label(s.choice), s.bytes, s.fits, s.choice == recommended)
            { Overflow = s.bytes + otherBytes - room }).ToList();
    }

    /// <summary>
    /// "Leaves too little room: about 12 GB over the 10% your iPod should keep free. AAC 256 kbps would fit.", or null
    /// when the chosen option fits.
    /// </summary>
    public static string? WontFitText(IReadOnlyList<IpodFormatOption> options, IpodFormatChoice chosen)
    {
        if (options.FirstOrDefault(o => o.Choice == chosen) is not { Fits: false } option) return null;
        var text = $"Leaves too little room: about {TimeFormat.Size(Math.Max(0, option.Overflow))} over the 10% your iPod should keep free.";
        return options.FirstOrDefault(o => o.Recommended) is { Fits: true } better
            ? $"{text} {better.Label} would fit."
            : $"{text} No format leaves enough room, so choose fewer songs.";
    }

    public const string SameSizeNote =
        "Songs already on your iPod keep their current format. This setting applies to songs Wheelhouse adds.";

    /// <summary>
    /// <see cref="SameSizeNote"/> when every sized option comes to the same size (the songs already on the iPod stay
    /// as they are and nothing added depends on the format), else null, so equal sizes don't look like a mistake.
    /// </summary>
    public static string? SameSizeText(IReadOnlyList<IpodFormatOption> options) =>
        options.Count > 1 && options.All(o => o.Sized) && options.All(o => o.Bytes == options[0].Bytes) ? SameSizeNote : null;

    /// <summary>The drop-down before any sizes are known: just the labels, nothing recommended.</summary>
    public static IReadOnlyList<IpodFormatOption> Unsized() =>
        IpodFormatChoices.Offered.Select(c => new IpodFormatOption(c, IpodFormatChoices.Label(c), 0, true, false) { Sized = false }).ToList();

    /// <summary>
    /// What <see cref="Options"/> needs from a plan: the library songs the iPod holds after the sync (linked songs
    /// whose removal isn't ticked, with their iPod size and the format they were sent in, plus ticked adds) and
    /// everything else on it (the iPod's non-music use, plus the iPod songs that stay without a library song: kept, in
    /// Review, removals unticked). <paramref name="record"/> gives each link's SentAs; <paramref name="unticked"/> the
    /// preview's unticked keys (an unticked re-convert keeps its iPod size).
    /// </summary>
    public static (IReadOnlyList<IpodFormatSong> Songs, long OtherBytes) AfterSync(IpodSyncPlan plan, IReadOnlyList<Track> library,
        Wheelhouse.IPod.Device.IpodSnapshot ipod, IpodDeviceRecord? record, IReadOnlySet<string> unticked)
    {
        var removed = plan.Remove.Where(r => !r.Item.Unticked).Select(r => r.OnIpod.DbTrackId).ToHashSet();
        var onIpod = plan.OnIpod.Where(l => !removed.Contains(l.Value.DbTrackId)).ToDictionary(l => l.Key, l => (long)l.Value.Size);
        var adds = plan.Add.Where(a => !a.Item.Unticked).Select(a => a.Song.Id).ToHashSet();
        var newAudio = plan.ReplaceAudio.Where(r => !r.Item.Unticked).Select(r => r.Song.Id).ToHashSet();
        var sentAs = new Dictionary<long, string>();
        foreach (var link in record?.Songs ?? [])
            if (link.SentAs is { } key && link.LibraryTrackId is { } id) sentAs[id] = key;
        var songs = library.GroupBy(t => t.Id).Select(g => g.First())
            .Where(t => adds.Contains(t.Id) || onIpod.ContainsKey(t.Id))
            .Select(t => onIpod.TryGetValue(t.Id, out var size) && !adds.Contains(t.Id)
                ? new IpodFormatSong(t, size, sentAs.GetValueOrDefault(t.Id), newAudio.Contains(t.Id),
                    unticked.Contains(IpodSyncPlanner.ReconvertKey(t.Id)))
                : new IpodFormatSong(t))
            .ToList();

        var linked = plan.OnIpod.Values.Select(p => p.DbTrackId).ToHashSet();
        var ipodSongs = ipod.Database.Tracks.GroupBy(p => p.DbTrackId).Select(g => g.First()).ToList();
        var music = ipodSongs.Sum(p => (long)p.Size);
        var staying = ipodSongs.Where(p => !linked.Contains(p.DbTrackId) && !removed.Contains(p.DbTrackId)).Sum(p => (long)p.Size);
        return (songs, Math.Max(0, ipod.CapacityBytes - ipod.FreeBytes - music) + staying);
    }

    /// <summary>90% of the capacity.</summary>
    private static long Room(long capacity) => (long)Math.Floor(capacity * (1 - FreeShare));
}
