using System.Globalization;
using System.Text;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Core.Library;

/// <summary>The checks, in the order they are listed. The names are saved with the ignored items: don't rename them.</summary>
public enum CheckupKind { MissingCovers, AlbumGaps, MissingDetails, MissingFiles, Duplicates, LowQuality }

/// <summary>One thing a check found: an album, a song, the copies of a song, or a folder that isn't connected.</summary>
/// <param name="Keys">What Ignore remembers: the album, or each of the songs (by path).</param>
/// <param name="Note">What is wrong: "Missing 4, 7 of 12", "No genre", "MP3 128".</param>
public sealed record CheckupFinding(CheckupKind Kind, IReadOnlyList<string> Keys, string Title, string Subtitle, string Note, IReadOnlyList<Track> Songs)
{
    /// <summary>A drive or music folder that isn't there right now, with all its songs in one line.</summary>
    public bool NotConnected { get; init; }
}

/// <summary>
/// The rules of File ▸ Library Checkup. Pure: they change nothing, and what is on the disk comes from <see cref="CheckupFolders"/>.
/// Give them music only (no audiobooks or podcasts), as albums from <see cref="LibraryQuery.Albums"/>.
/// </summary>
public static class LibraryCheckup
{
    /// <summary>Copies of a song may differ this much in length.</summary>
    public const int DuplicateToleranceMs = 2000;
    /// <summary>An album (or disc) with fewer numbered songs than this isn't looked at for gaps.</summary>
    public const int NumberedAtLeast = 3;
    /// <summary>An encoder set to 128 often makes 125 to 127: that still counts as 128.</summary>
    public const int BitrateLeeway = 4;

    private static string AlbumText(Track t) => string.IsNullOrWhiteSpace(t.Album) ? "No album" : t.Album.Trim();
    private static string ArtistText(Track t) => string.IsNullOrWhiteSpace(t.Artist) ? "No artist" : t.Artist.Trim();
    private static string SongKey(Track t) => t.Path.ToLowerInvariant();
    private static IEnumerable<LibraryQuery.AlbumGroup> Named(IEnumerable<LibraryQuery.AlbumGroup> albums) => albums.Where(a => !string.IsNullOrWhiteSpace(a.Tracks[0].Album));

    private static CheckupFinding OfSong(CheckupKind kind, Track t, string note) => new(kind, [SongKey(t)], t.DisplayTitle, $"{ArtistText(t)} · {AlbumText(t)}", note, [t]);

    // ---------- Covers ----------

    /// <summary>Albums without a picture in any of their files or folders. An album in a folder that can't be read isn't listed.</summary>
    public static List<CheckupFinding> MissingCovers(IReadOnlyList<LibraryQuery.AlbumGroup> albums, CheckupFolders folders, CancellationToken ct = default)
    {
        var found = new List<CheckupFinding>();
        foreach (var album in Named(albums))
        {
            ct.ThrowIfCancellationRequested();
            if (album.Tracks.Any(t => t.HasEmbeddedArtwork)) continue;
            var looks = album.Tracks.Select(CheckupFolders.FolderOf).Distinct(StringComparer.OrdinalIgnoreCase).Select(folders.Look).ToList();
            if (looks.Any(l => l.State != FolderState.Found || l.Files.Any(ArtworkExtractor.IsFolderImage))) continue;
            found.Add(new CheckupFinding(CheckupKind.MissingCovers, [album.Key], album.Title, album.Artist, TimeFormat.Count(album.Tracks.Count, "song", "songs"), album.Tracks));
        }
        return found;
    }

    // ---------- Gaps ----------

    /// <summary>Albums with track numbers missing, disc by disc.</summary>
    public static List<CheckupFinding> AlbumGaps(IReadOnlyList<LibraryQuery.AlbumGroup> albums, CancellationToken ct = default)
    {
        // Songs without an album artist are albums of their own when a guest is named ("X feat. Y"): one that is in the same
        // folder under the same album name isn't missing.
        var beside = new Dictionary<(string, string), HashSet<int>>();
        static (string, string) Place(Track t) => (CheckupFolders.FolderOf(t).ToLowerInvariant(), Fold(t.Album));
        foreach (var t in Named(albums).SelectMany(a => a.Tracks).Where(t => t.TrackNumber > 0))
        {
            if (!beside.TryGetValue(Place(t), out var numbers)) beside[Place(t)] = numbers = [];
            numbers.Add(t.TrackNumber);
        }

        var found = new List<CheckupFinding>();
        foreach (var album in Named(albums))
        {
            ct.ThrowIfCancellationRequested();
            var numbered = album.Tracks.Where(t => t.TrackNumber > 0).ToList();
            if (numbered.Count < NumberedAtLeast) continue;
            // "101, 102, 201": the disc is in the number.
            var discInNumber = numbered.All(t => t.TrackNumber is > 100 and < 2000 && t.TrackNumber % 100 != 0);
            var discs = numbered.GroupBy(t => discInNumber ? t.TrackNumber / 100 : Math.Max(1, t.DiscNumber)).OrderBy(g => g.Key)
                .Select(g => (Disc: g.Key, Numbers: g.Select(t => discInNumber ? t.TrackNumber % 100 : t.TrackNumber).ToHashSet(), Count: CountOf(g))).ToList();
            // Discs that carry on counting (1-12, then 13-24) are one row of numbers.
            if (discs.Count > 1 && !discInNumber && discs.Zip(discs.Skip(1)).All(d => d.Second.Numbers.Min() > d.First.Numbers.Max()))
                discs = [(1, discs.SelectMany(d => d.Numbers).ToHashSet(), discs.Max(d => d.Count))];

            var notes = new List<string>();
            foreach (var (disc, numbers, count) in discs)
            {
                if (numbers.Count < NumberedAtLeast) continue;
                var last = Math.Max(count, numbers.Max());
                var missing = Enumerable.Range(1, last).Where(n => !numbers.Contains(n)).ToList();
                if (missing.Count > 0 && !discInNumber)
                    missing.RemoveAll(n => album.Tracks.Any(t => beside.TryGetValue(Place(t), out var there) && there.Contains(n) && !IsOnOtherDisc(album, n, disc)));
                if (missing.Count == 0) continue;
                notes.Add($"{(discs.Count > 1 ? $"Disc {disc}: missing" : "Missing")} {Ranges(missing)} of {last}");
            }
            if (notes.Count > 0) found.Add(new CheckupFinding(CheckupKind.AlbumGaps, [album.Key], album.Title, album.Artist, string.Join("; ", notes), album.Tracks));
        }
        return found;
    }

    /// <summary>The album itself has this number, on another disc: that says nothing about <paramref name="disc"/>.</summary>
    private static bool IsOnOtherDisc(LibraryQuery.AlbumGroup album, int number, int disc) =>
        album.Tracks.Any(t => t.TrackNumber == number && Math.Max(1, t.DiscNumber) != disc);

    /// <summary>How many songs the tags say there are: what most of them say; 0 = nothing sensible.</summary>
    private static int CountOf(IEnumerable<Track> songs) => songs.Select(t => t.TrackCount).Where(n => n is > 0 and < 1000)
        .GroupBy(n => n).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();

    /// <summary>"4, 7-9, 12"; a very long list is cut short.</summary>
    public static string Ranges(IReadOnlyList<int> numbers)
    {
        var parts = new List<(string Text, int Count)>();
        for (var i = 0; i < numbers.Count;)
        {
            var end = i;
            while (end + 1 < numbers.Count && numbers[end + 1] == numbers[end] + 1) end++;
            if (end - i >= 2) parts.Add(($"{numbers[i]}-{numbers[end]}", end - i + 1));
            else for (var n = i; n <= end; n++) parts.Add((numbers[n].ToString(CultureInfo.CurrentCulture), 1));
            i = end + 1;
        }
        const int most = 8;
        return string.Join(", ", parts.Take(most).Select(p => p.Text)) + (parts.Count > most ? $" and {parts.Skip(most).Sum(p => p.Count)} more" : "");
    }

    // ---------- Details ----------

    public static List<CheckupFinding> MissingDetails(IReadOnlyList<LibraryQuery.AlbumGroup> albums, CancellationToken ct = default)
    {
        var found = new List<CheckupFinding>();
        foreach (var t in albums.SelectMany(a => a.Tracks))
        {
            ct.ThrowIfCancellationRequested();
            var missing = new List<string>(6);
            if (string.IsNullOrWhiteSpace(t.Title)) missing.Add("title");
            if (string.IsNullOrWhiteSpace(t.Artist)) missing.Add("artist");
            if (string.IsNullOrWhiteSpace(t.Album)) missing.Add("album");
            if (t.TrackNumber <= 0) missing.Add("track number");
            if (t.Year <= 0) missing.Add("year");
            if (string.IsNullOrWhiteSpace(t.Genre)) missing.Add("genre");
            if (missing.Count > 0)
                found.Add(OfSong(CheckupKind.MissingDetails, t, "No " + (missing.Count == 1 ? missing[0] : $"{string.Join(", ", missing.SkipLast(1))} or {missing[^1]}")));
        }
        return found;
    }

    // ---------- Files ----------

    /// <summary>Songs whose file isn't there. All songs of a drive or music folder that is away are one line.</summary>
    public static List<CheckupFinding> MissingFiles(IReadOnlyList<LibraryQuery.AlbumGroup> albums, IReadOnlyList<string> musicFolders, CheckupFolders folders, CancellationToken ct = default)
    {
        var away = new Dictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);
        var songs = new List<CheckupFinding>();
        // The outermost first, for music folders inside one another.
        var watched = musicFolders.Select(f => (Folder: f, Prefix: Path.TrimEndingDirectorySeparator(f) + (Path.EndsInDirectorySeparator(Path.TrimEndingDirectorySeparator(f)) ? "" : Path.DirectorySeparatorChar)))
            .OrderBy(f => f.Prefix.Length).ToList();
        foreach (var t in albums.SelectMany(a => a.Tracks))
        {
            ct.ThrowIfCancellationRequested();
            if (!folders.IsGone(t)) continue;
            var place = Path.GetPathRoot(t.Path) is { Length: > 0 } root && !folders.FolderExists(root) ? root
                : watched.FirstOrDefault(w => t.Path.StartsWith(w.Prefix, StringComparison.OrdinalIgnoreCase) && !folders.FolderExists(w.Folder)).Folder;
            if (place is null)
            {
                songs.Add(OfSong(CheckupKind.MissingFiles, t, "") with { Subtitle = t.Path });
                continue;
            }
            if (!away.TryGetValue(place, out var list)) away[place] = list = [];
            list.Add(t);
        }
        return
        [
            .. away.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase).Select(a => new CheckupFinding(CheckupKind.MissingFiles, ["folder:" + a.Key.ToLowerInvariant()], a.Key,
                "Not connected, moved or renamed. Its songs stay in your library.", TimeFormat.Count(a.Value.Count, "song", "songs"), a.Value) { NotConnected = true }),
            .. songs,
        ];
    }

    // ---------- Duplicates ----------

    /// <summary>Songs with the same artist and title and about the same length, as groups of two or more.</summary>
    public static List<CheckupFinding> Duplicates(IReadOnlyList<LibraryQuery.AlbumGroup> albums, CancellationToken ct = default)
    {
        var same = new Dictionary<(string, string), List<Track>>();
        foreach (var t in albums.SelectMany(a => a.Tracks))
        {
            ct.ThrowIfCancellationRequested();
            if (t.DurationMs <= 0 || string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Artist)) continue;
            var key = (Fold(t.Artist), Fold(t.Title));
            if (!same.TryGetValue(key, out var list)) same[key] = list = [];
            list.Add(t);
        }
        var found = new List<CheckupFinding>();
        foreach (var songs in same.Values.Where(l => l.Count > 1))
        {
            var byLength = songs.OrderBy(t => t.DurationMs).ToList();
            for (var i = 0; i < byLength.Count;)
            {
                // From the shortest on, so that a row of small steps doesn't join a short and a long version.
                var copies = byLength.Skip(i).TakeWhile(t => t.DurationMs - byLength[i].DurationMs <= DuplicateToleranceMs).ToList();
                i += copies.Count;
                if (copies.Count < 2) continue;
                // The best one first.
                copies = copies.OrderByDescending(t => FormatInfo.IsLossless(t.Format)).ThenByDescending(t => t.Bitrate).ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
                found.Add(new CheckupFinding(CheckupKind.Duplicates, copies.Select(SongKey).ToList(), copies[0].DisplayTitle, ArtistText(copies[0]), $"{copies.Count} copies", copies));
            }
        }
        return found;
    }

    // ---------- Quality ----------

    /// <summary>The bit rate below which a song counts as low quality; 0 = never (lossless, unknown).</summary>
    public static int LowBelow(AudioFormat format) => format switch
    {
        AudioFormat.Mp3 or AudioFormat.Wma => 192,
        AudioFormat.Aac or AudioFormat.Ogg => 128,
        AudioFormat.Opus => 96,
        _ => 0,
    };

    public static List<CheckupFinding> LowQuality(IReadOnlyList<LibraryQuery.AlbumGroup> albums, CancellationToken ct = default)
    {
        var found = new List<CheckupFinding>();
        foreach (var t in albums.SelectMany(a => a.Tracks))
        {
            ct.ThrowIfCancellationRequested();
            if (t.Bitrate > 0 && t.Bitrate + BitrateLeeway < LowBelow(t.Format)) found.Add(OfSong(CheckupKind.LowQuality, t, FormatInfo.Describe(t)));
        }
        return found;
    }

    /// <summary>Case, spacing and full-width letters don't matter.</summary>
    private static string Fold(string s)
    {
        s = s.Trim();
        if (!s.IsNormalized(NormalizationForm.FormKC)) s = s.Normalize(NormalizationForm.FormKC);
        return string.Join(' ', s.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
