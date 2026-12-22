using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Library;

public enum TrackSortColumn
{
    None,
    Title,
    Time,
    Artist,
    Album,
    Genre,
    Year,
    Rating,
    Plays,
    Format,
    DateAdded,
    LastPlayed,
    // Columns the column chooser can add (UI polish, Dec 2026). Added at the end: settings.json stores the name.
    Skips,
    AlbumArtist,
    Composer,
    Disc,
    BitRate,
    SampleRate,
    Size,
}

/// <summary>Searching, sorting and grouping. Pure functions over a snapshot, safe to run on a background thread.</summary>
public static partial class LibraryQuery
{
    /// <summary>Every word must appear somewhere in title, artist, album artist, album, genre or composer.</summary>
    public static List<Track> Search(IEnumerable<Track> tracks, string? text)
    {
        var words = (text ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return tracks.ToList();
        return tracks.Where(t =>
        {
            var hay = t.SearchText;
            foreach (var w in words)
                if (!hay.Contains(w, StringComparison.Ordinal)) return false;
            return true;
        }).ToList();
    }

    /// <summary>Sort key that files "The Beatles" under B unless the song has its own sort field.</summary>
    /// Invisible control characters (some rippers leave e.g. "" in sort tags) are ignored, and a sort field
    /// that is empty once cleaned falls back to the real name.
    public static string SortKey(string sortField, string value)
    {
        var s = Clean(sortField);
        if (s.Length == 0) s = Clean(value);
        foreach (var article in new[] { "the ", "a ", "an " })
            if (s.Length > article.Length && s.StartsWith(article, StringComparison.OrdinalIgnoreCase))
                return s[article.Length..];
        return s;
    }

    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        foreach (var ch in s)
            if (char.IsControl(ch)) return new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Trim();
    }

    private sealed class SortKeys
    {
        public required string Title;
        public required string Artist;
        public required string AlbumArtist;
        public required string Album;
    }

    // Sort keys are computed once per track and cached on it (cleared when its tags change),
    // so sorting 50,000+ tracks doesn't allocate strings on every comparison.
    private static SortKeys Keys(Track t)
    {
        if (t.SortCache is SortKeys k) return k;
        k = new SortKeys
        {
            Title = SortKey(t.SortTitle, t.DisplayTitle),
            Artist = SortKey(t.SortArtist, t.Artist),
            AlbumArtist = SortKey(Clean(t.SortAlbumArtist).Length > 0 ? t.SortAlbumArtist : (string.IsNullOrWhiteSpace(t.AlbumArtist) && !t.Compilation ? t.SortArtist : ""), t.EffectiveAlbumArtist),
            Album = SortKey(t.SortAlbum, t.Album),
        };
        t.SortCache = k;
        return k;
    }

    public static string ArtistSortKey(Track t) => Keys(t).Artist;

    public static string AlbumArtistSortKey(Track t) => Keys(t).AlbumArtist;

    public static string AlbumSortKey(Track t) => Keys(t).Album;

    public static string TitleSortKey(Track t) => Keys(t).Title;

    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions TextOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols;

    public static int CompareText(string a, string b)
    {
        // Empty values sort last, like iTunes.
        var ae = string.IsNullOrEmpty(a);
        var be = string.IsNullOrEmpty(b);
        if (ae || be) return ae == be ? 0 : (ae ? 1 : -1);
        return Compare.Compare(a, b, TextOptions);
    }

    /// <summary>True when <paramref name="value"/> starts with <paramref name="prefix"/>, compared the same way as
    /// <see cref="CompareText"/> (case, accents and symbols ignored). An empty prefix matches nothing.</summary>
    public static bool StartsWithText(string? value, string? prefix)
    {
        if (string.IsNullOrEmpty(value) || string.IsNullOrWhiteSpace(prefix)) return false;
        if (Compare.Compare(prefix, "", TextOptions) == 0) return false;   // only symbols: they're ignored, so nothing to match
        // IsPrefix doesn't skip ignored characters at the very start ("(Live)" vs "live"), though sorting does: skip them
        // first, so a match is exactly a row that sorts with the typed text.
        return Compare.IsPrefix(SkipIgnored(value), SkipIgnored(prefix), TextOptions);
    }

    private static string SkipIgnored(string s)
    {
        var i = 0;
        while (i < s.Length && Compare.Compare(s, i, 1, "", 0, 0, TextOptions) == 0) i++;
        return i == 0 ? s : s[i..];
    }

    /// <summary>Album order: album artist, then album, then disc, then track number.</summary>
    public static int CompareAlbumOrder(Track a, Track b)
    {
        var c = CompareText(AlbumArtistSortKey(a), AlbumArtistSortKey(b));
        if (c != 0) return c;
        c = CompareText(AlbumSortKey(a), AlbumSortKey(b));
        if (c != 0) return c;
        c = Math.Max(1, a.DiscNumber).CompareTo(Math.Max(1, b.DiscNumber));
        if (c != 0) return c;
        c = a.TrackNumber.CompareTo(b.TrackNumber);
        return c != 0 ? c : CompareText(TitleSortKey(a), TitleSortKey(b));
    }

    public static List<Track> Sort(IEnumerable<Track> tracks, TrackSortColumn column, bool ascending)
    {
        var list = tracks.ToList();
        Comparison<Track> primary = column switch
        {
            TrackSortColumn.Title => (a, b) => CompareText(TitleSortKey(a), TitleSortKey(b)),
            TrackSortColumn.Time => (a, b) => a.DurationMs.CompareTo(b.DurationMs),
            TrackSortColumn.Artist => (a, b) => CompareText(ArtistSortKey(a), ArtistSortKey(b)),
            TrackSortColumn.Album => (a, b) => CompareText(AlbumSortKey(a), AlbumSortKey(b)),
            TrackSortColumn.Genre => (a, b) => CompareText(a.Genre, b.Genre),
            TrackSortColumn.Year => (a, b) => a.Year.CompareTo(b.Year),
            TrackSortColumn.Rating => (a, b) => a.Rating.CompareTo(b.Rating),
            TrackSortColumn.Plays => (a, b) => a.PlayCount.CompareTo(b.PlayCount),
            TrackSortColumn.Format => (a, b) => string.CompareOrdinal(FormatInfo.Describe(a), FormatInfo.Describe(b)),
            TrackSortColumn.DateAdded => (a, b) => a.DateAddedUtc.CompareTo(b.DateAddedUtc),
            TrackSortColumn.LastPlayed => (a, b) => Nullable.Compare(a.LastPlayedUtc, b.LastPlayedUtc),
            TrackSortColumn.Skips => (a, b) => a.SkipCount.CompareTo(b.SkipCount),
            TrackSortColumn.AlbumArtist => (a, b) => CompareText(AlbumArtistSortKey(a), AlbumArtistSortKey(b)),
            TrackSortColumn.Composer => (a, b) => CompareText(a.Composer, b.Composer),
            TrackSortColumn.Disc => (a, b) => a.DiscNumber.CompareTo(b.DiscNumber),
            TrackSortColumn.BitRate => (a, b) => a.Bitrate.CompareTo(b.Bitrate),
            TrackSortColumn.SampleRate => (a, b) => a.SampleRate.CompareTo(b.SampleRate),
            TrackSortColumn.Size => (a, b) => a.FileSize.CompareTo(b.FileSize),
            _ => (_, _) => 0,
        };

        list.Sort((a, b) =>
        {
            var c = primary(a, b);
            if (!ascending) c = -c;
            return c != 0 ? c : CompareAlbumOrder(a, b);
        });
        return list;
    }

    // ---------- Column browser ----------

    public sealed record BrowserColumns(IReadOnlyList<string> Genres, IReadOnlyList<string> Artists, IReadOnlyList<string> Albums, IReadOnlyList<Track> Tracks);

    /// <summary>
    /// Genre → Album Artist → Album filtering, like the classic column browser. A null selection means "All".
    /// Each column only lists values present after the columns to its left are applied.
    /// </summary>
    public static BrowserColumns Browse(IReadOnlyList<Track> tracks, string? genre, string? artist, string? album)
    {
        var genres = Distinct(tracks.Select(t => t.Genre));
        var byGenre = genre is null ? tracks : tracks.Where(t => Eq(t.Genre, genre)).ToList();
        var artists = DistinctSorted(byGenre, t => t.EffectiveAlbumArtist, AlbumArtistSortKey);
        var byArtist = artist is null ? byGenre : byGenre.Where(t => Eq(t.EffectiveAlbumArtist, artist)).ToList();
        var albums = DistinctSorted(byArtist, t => t.Album, AlbumSortKey);
        var byAlbum = album is null ? byArtist : byArtist.Where(t => Eq(t.Album, album)).ToList();
        return new BrowserColumns(genres, artists, albums, byAlbum);
    }

    private static bool Eq(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static List<string> Distinct(IEnumerable<string> values)
    {
        var list = values.Select(v => v.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        list.Sort(CompareText);
        return list;
    }

    private static List<string> DistinctSorted(IEnumerable<Track> tracks, Func<Track, string> value, Func<Track, string> sortKey)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // display → sort key
        foreach (var t in tracks)
        {
            var v = value(t).Trim();
            if (v.Length == 0 || seen.ContainsKey(v)) continue;
            seen[v] = sortKey(t);
        }
        var list = seen.Keys.ToList();
        list.Sort((a, b) => CompareText(seen[a], seen[b]));
        return list;
    }

    // ---------- Albums (Cover Flow) ----------

    public sealed record AlbumGroup(string Key, string Title, string Artist, int Year, int TrackCount, long DurationMs, Track FirstTrack, IReadOnlyList<Track> Tracks);

    public static List<AlbumGroup> Albums(IEnumerable<Track> tracks)
    {
        var groups = new Dictionary<string, List<Track>>();
        foreach (var t in tracks)
        {
            var key = t.AlbumKey;
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<Track>();
            list.Add(t);
        }

        var result = new List<AlbumGroup>(groups.Count);
        foreach (var (key, list) in groups)
        {
            list.Sort(CompareAlbumOrder);
            var first = list[0];
            var title = string.IsNullOrWhiteSpace(first.AlbumOrBook) ? "Unknown Album" : first.AlbumOrBook;
            var artist = string.IsNullOrWhiteSpace(first.EffectiveAlbumArtist) ? "Unknown Artist" : first.EffectiveAlbumArtist;
            var year = list.Select(t => t.Year).Where(y => y > 0).DefaultIfEmpty(0).Min();
            // Prefer a track that actually has artwork as the cover source.
            var coverSource = list.FirstOrDefault(t => t.HasEmbeddedArtwork) ?? first;
            result.Add(new AlbumGroup(key, title, artist, year, list.Count, list.Sum(t => t.DurationMs), coverSource, list));
        }

        result.Sort((a, b) =>
        {
            var c = CompareText(AlbumArtistSortKey(a.Tracks[0]), AlbumArtistSortKey(b.Tracks[0]));
            if (c != 0) return c;
            c = a.Year.CompareTo(b.Year);
            return c != 0 ? c : CompareText(AlbumSortKey(a.Tracks[0]), AlbumSortKey(b.Tracks[0]));
        });
        return result;
    }
}
