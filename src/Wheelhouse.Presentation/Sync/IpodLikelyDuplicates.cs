using System.Text.RegularExpressions;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What a Review song looks like, for the note on its row. The order is the order of the Review list.</summary>
public enum IpodLikeness
{
    /// <summary>An extra copy of a library song that is on the iPod already, as another song.</summary>
    ExtraCopy,
    /// <summary>On the iPod twice, and neither copy is matched with the library.</summary>
    Twice,
    /// <summary>A library song that isn't on the iPod yet, tagged differently.</summary>
    InLibrary,
    None,
}

/// <param name="Song">The library song it looks like (null: none found).</param>
/// <param name="Group">The same number for copies of each other (<see cref="IpodLikeness.Twice"/>); else 0.</param>
public sealed record IpodLikelyDuplicate(IpodLikeness Kind, Track? Song, int Group = 0);

/// <summary>
/// Looks for what <see cref="IpodMatcher"/> is too strict to link: the same song with other tags (no album, "feat." spelled
/// another way). Only a hint for the Review dialog; nothing is paired or removed because of it. Pure.
/// Two songs look the same when one of these holds (names compared loosely):
/// title and artist agree, and the lengths are within <see cref="IpodMatcher.LengthToleranceMs"/> (5 s when the album agrees too);
/// the files are equally big, the lengths agree, and so does the title or the artist;
/// artist and album agree, and the files are almost the same (length within 50 ms, size within 0.5%): a misspelled or missing title.
/// Words such as "live" and "remix" are never ignored when titles are compared. An instrumental, a cappella or clean version
/// (as long as the song itself, and as big in some formats) is never alike the one without that word.
/// </summary>
public static class IpodLikelyDuplicates
{
    private static readonly Regex Guest = new(@"\s*[\(\[]\s*(feat|ft|featuring|with|w/|prod)\b[^\)\]]*[\)\]]|\s+(feat|ft|featuring)\b\.?\s.*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <param name="onIpod">Library id → the iPod song it is linked to (<see cref="IpodSyncPlan.OnIpod"/>).</param>
    public static IReadOnlyDictionary<ulong, IpodLikelyDuplicate> Find(IReadOnlyList<IpodReviewItem> items, IReadOnlyList<Track> library,
        IReadOnlyDictionary<long, IpodTrack> onIpod)
    {
        var byTitle = new Dictionary<string, List<Track>>();
        var bySize = new Dictionary<long, List<Track>>();
        var byLength = new Dictionary<long, List<Track>>();   // in steps of NearMs
        static void Put<TKey>(Dictionary<TKey, List<Track>> map, TKey key, Track t) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            if (!list.Contains(t)) list.Add(t);
        }
        // Only titles and sizes that a Review song has are worth keeping.
        var titles = items.Select(i => Title(i.OnIpod.Title, i.OnIpod.Artist)).Where(x => x.Length > 0).ToHashSet();
        var sizes = items.Select(i => (long)i.OnIpod.Size).Where(s => s > 0).ToHashSet();
        var lengths = items.SelectMany(i => NearSteps(i.OnIpod.LengthMs)).ToHashSet();
        foreach (var t in library)
        {
            if (lengths.Contains(t.DurationMs / NearMs)) Put(byLength, (long)t.DurationMs / NearMs, t);
            var title = Title(t.DisplayTitle, t.Artist);
            if (titles.Contains(title)) Put(byTitle, title, t);
            if (sizes.Contains(t.FileSize)) Put(bySize, t.FileSize, t);
            if (onIpod.TryGetValue(t.Id, out var linked) && sizes.Contains(linked.Size)) Put(bySize, linked.Size, t);
        }

        var found = new Dictionary<ulong, IpodLikelyDuplicate>();
        foreach (var item in items)
        {
            var song = item.OnIpod;
            var title = Title(song.Title, song.Artist);
            var options = byTitle.GetValueOrDefault(title, []).Concat(bySize.GetValueOrDefault(song.Size, []))
                .Concat(NearSteps(song.LengthMs).SelectMany(s => byLength.GetValueOrDefault(s, []))).Concat(item.Candidates).Distinct()
                .Select(t => (Track: t, Score: Score(song, title, t, onIpod.GetValueOrDefault(t.Id))))
                .Where(x => x.Score > 0)
                // On the iPod already first (that makes it an extra copy), then the most alike, then the lowest id.
                .OrderByDescending(x => onIpod.ContainsKey(x.Track.Id)).ThenByDescending(x => x.Score).ThenBy(x => x.Track.Id).ToList();
            var best = options.Count > 0 ? options[0].Track : null;
            found[song.DbTrackId] = new IpodLikelyDuplicate(
                best is null ? IpodLikeness.None : onIpod.ContainsKey(best.Id) ? IpodLikeness.ExtraCopy : IpodLikeness.InLibrary, best);
        }

        // Review songs that are copies of each other.
        var number = 0;
        foreach (var group in items.Select(i => i.OnIpod).Where(p => found[p.DbTrackId].Kind != IpodLikeness.ExtraCopy)
                     .GroupBy(p => Title(p.Title, p.Artist)).Where(g => g.Key.Length > 0))
        {
            var songs = group.ToList();
            number++;
            foreach (var p in songs)
                if (songs.Any(q => !ReferenceEquals(p, q) && AreCopies(p, q)))
                    found[p.DbTrackId] = found[p.DbTrackId] with { Kind = IpodLikeness.Twice, Group = number };
        }
        return found;
    }

    /// <summary>The titles agree, guests and punctuation aside.</summary>
    internal static bool SameTitle(IpodTrack song, Track t) => Title(song.Title, song.Artist) is { Length: > 0 } title && title == Title(t.DisplayTitle, t.Artist);

    /// <summary>Two songs of one <see cref="IpodLikelyDuplicate.Group"/> (so the same title) are copies of each other.</summary>
    internal static bool AreCopies(IpodTrack a, IpodTrack b) => Close(a.LengthMs, b.LengthMs) && SameArtist(a.Artist, b.Artist);

    /// <summary>0 = not alike; higher = more alike.</summary>
    private static int Score(IpodTrack song, string title, Track t, IpodTrack? linked)
    {
        var apart = Math.Min(Math.Abs((long)song.LengthMs - t.DurationMs), linked is null ? long.MaxValue : Math.Abs((long)song.LengthMs - linked.LengthMs));
        if (apart > SameNamesMs || Versions(song.Title) != Versions(t.DisplayTitle)) return 0;
        var sameTitle = title.Length > 0 && title == Title(t.DisplayTitle, t.Artist);
        var sameArtist = SameArtist(song.Artist, t.Artist) || SameArtist(song.Artist, t.AlbumArtist);
        var sameSize = song.Size > 0 && (song.Size == t.FileSize || song.Size == linked?.Size);
        var album = Plain(song.Album);
        var sameAlbum = album.Length > 0 && album == Plain(t.Album);
        var close = apart <= IpodMatcher.LengthToleranceMs;
        var alike = (sameTitle && sameArtist && (close || sameAlbum))
            || (sameSize && close && (sameTitle || sameArtist))
            || (sameArtist && sameAlbum && apart <= NearMs && (NearSize(song.Size, t.FileSize) || (linked is not null && NearSize(song.Size, linked.Size))));
        return alike ? 1 + (sameSize ? 8 : 0) + (sameTitle ? 4 : 0) + (sameAlbum ? 2 : 0) : 0;
    }

    private static readonly Regex Version = new(@"\b(instrumental|karaoke|clean|a ?cappella|acapella)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static string Versions(string? title) => string.Join(' ', Version.Matches(title ?? "").Select(m => m.Value.ToLowerInvariant().Replace(" ", "")).Order());

    private const int NearMs = 50, SameNamesMs = 5000;
    private static IEnumerable<long> NearSteps(uint lengthMs) => lengthMs == 0 ? [] : [lengthMs / NearMs - 1, lengthMs / NearMs, lengthMs / NearMs + 1];
    private static bool NearSize(long a, long b) => a > 0 && b > 0 && Math.Abs(a - b) * 200 <= a;

    private static bool Close(long a, long b) => Math.Abs(a - b) <= IpodMatcher.LengthToleranceMs;

    /// <summary>The title without guests, a leading "Artist - " and punctuation.</summary>
    private static string Title(string? title, string? artist)
    {
        var plain = Plain(Guest.Replace(title ?? "", ""));
        var name = MainArtist(artist);
        return name.Length > 0 && (title ?? "").Contains('-') && plain.StartsWith(name + " ", StringComparison.Ordinal) ? plain[(name.Length + 1)..] : plain;
    }

    /// <summary>The same main artist (guests and second names ignored); no artist matches nothing.</summary>
    private static bool SameArtist(string? a, string? b)
    {
        string x = MainArtist(a), y = MainArtist(b);
        return x.Length > 0 && x == y;
    }

    private static string MainArtist(string? artist) => Plain(Guest.Replace(artist ?? "", "").Split([',', ';', '&', '/'], 2)[0]);

    /// <summary>Letters and digits only, lower case, single spaces ("Go:od AM" = "Go:Od Am"). Text with none of them stays as it is.</summary>
    private static string Plain(string? s)
    {
        var folded = IpodSongFacts.Fold(s);
        var plain = string.Join(' ', new string(folded.Where(c => c is not ('\'' or '’' or '.' or ':')).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return plain.Length > 0 ? plain : folded;
    }
}
