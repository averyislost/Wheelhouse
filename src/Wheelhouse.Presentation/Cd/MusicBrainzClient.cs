using System.Globalization;
using System.Text.Json;
using Wheelhouse.Cd;
using Wheelhouse.Presentation.ArtistPhotos;

namespace Wheelhouse.Presentation.Cd;

/// <summary>An edition of an album that has a front cover.</summary>
internal sealed record CoverEdition(string ReleaseId, string Label);

/// <summary>
/// Finds a CD's names on MusicBrainz from its TOC alone: first by disc id
/// (<c>/ws/2/discid/{id}?inc=artist-credits+recordings+release-groups+genres&amp;fmt=json</c>), then, when MusicBrainz
/// doesn't know that id, by the fuzzy TOC look-up (<c>/ws/2/discid/-?toc=…</c>). Only the disc id and the TOC are
/// sent for that; the artist and album only for "Look Up Cover…" (<see cref="CoverSearch"/>). Requests are at least a
/// second apart (keep one client for the app), with a 15 s timeout; offline, a timeout or a server error give an empty result marked <see cref="ReleaseLookupResult.Offline"/>, never an exception.
/// </summary>
public sealed class MusicBrainzClient(HttpMessageHandler handler, LookupOptions? options = null) : IReleaseLookup, IDisposable
{
    public const string Root = "https://musicbrainz.org/ws/2/discid/";
    private const string AlbumRoot = "https://musicbrainz.org/ws/2/release-group", ReleaseRoot = "https://musicbrainz.org/ws/2/release";
    private const string Inc = "inc=artist-credits+recordings+release-groups+genres&fmt=json";
    /// <summary>MusicBrainz's own id for "Various Artists".</summary>
    public const string VariousArtistsId = "89ad4ac3-39f7-470e-963a-56509c546377";

    private readonly LookupHttp _http = new(handler, options);

    public async Task<ReleaseLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
    {
        Interlocked.Increment(ref _forCds);
        try
        {
            var discId = DiscIds.MusicBrainz(toc);
            var audioCount = toc.AudioTracks.Count;
            var byId = await _http.GetAsync($"{Root}{Uri.EscapeDataString(discId)}?{Inc}", "application/json", ct).ConfigureAwait(false);
            if (byId.Ok && Parse(byId.Body!, discId, audioCount) is { Count: > 0 } known) return new ReleaseLookupResult(known, false);
            if (!byId.Ok && !byId.NotFound) return ReleaseLookupResult.Unavailable;
            // Not known, or an answer without releases: MusicBrainz sends its "CD stub" (names someone typed in, not a release) when that is all it has.

            var tocText = DiscIds.MusicBrainzToc(toc).Replace(' ', '+');
            var fuzzy = await _http.GetAsync($"{Root}-?toc={tocText}&{Inc}", "application/json", ct).ConfigureAwait(false);
            if (fuzzy.Ok) return new ReleaseLookupResult(Parse(fuzzy.Body!, discId, audioCount), false);
            return fuzzy.NotFound ? ReleaseLookupResult.NotFound : ReleaseLookupResult.Unavailable;
        }
        finally { Interlocked.Decrement(ref _forCds); }
    }

    // ---------- For "Look Up Cover…": by name, only when the person asks ----------

    /// <summary>The albums (release groups) with this name, best match first; null = no answer. An empty
    /// <paramref name="artist"/> is left out of the question.</summary>
    internal async Task<IReadOnlyList<string>?> FindAlbumsAsync(string artist, string album, CancellationToken ct)
    {
        Interlocked.Increment(ref _forCds);
        try
        {
            var query = $"releasegroup:{Phrase(album)}" + (string.IsNullOrWhiteSpace(artist) ? "" : $" AND artist:{Phrase(artist)}");
            var answer = await _http.GetAsync($"{AlbumRoot}?query={Uri.EscapeDataString(query)}&fmt=json&limit=10", "application/json", ct).ConfigureAwait(false);
            return answer.Ok ? Items(answer.Body!, "release-groups", g => NullIfEmpty(Text(g, "id"))) : null;
        }
        finally { Interlocked.Decrement(ref _forCds); }
    }

    /// <summary>The editions of an album that have a front cover in the Cover Art Archive; null = no answer.</summary>
    internal async Task<IReadOnlyList<CoverEdition>?> EditionsWithCoverAsync(string releaseGroupId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(releaseGroupId, "D", out var id)) return [];
        Interlocked.Increment(ref _forCds);
        try
        {
            var answer = await _http.GetAsync($"{ReleaseRoot}?release-group={id:D}&fmt=json&limit=100", "application/json", ct).ConfigureAwait(false);
            return answer.Ok ? Items(answer.Body!, "releases", Edition) : null;
        }
        finally { Interlocked.Decrement(ref _forCds); }
    }

    private static CoverEdition? Edition(JsonElement release)
    {
        if (NullIfEmpty(Text(release, "id")) is not { } id
            || !release.TryGetProperty("cover-art-archive", out var art) || art.ValueKind != JsonValueKind.Object
            || !art.TryGetProperty("front", out var front) || front.ValueKind != JsonValueKind.True) return null;
        return new CoverEdition(id, ReleaseChoice.Describe(Text(release, "title"), Year(Text(release, "date")), Text(release, "country"), Text(release, "disambiguation")));
    }

    // ---------- For artist photos ----------

    private int _forCds;
    /// <summary>A CD's look-up is running or waiting: photo look-ups let it go first.</summary>
    public bool IsBusyWithCd => Volatile.Read(ref _forCds) > 0;

    /// <summary>The MusicBrainz id of the artist who made one of these albums; Found = false when there is none or more than
    /// one, null = no answer.</summary>
    internal async Task<(bool Found, string Id)?> FindArtistAsync(string artist, IReadOnlyList<string> albums, CancellationToken ct)
    {
        var query = $"artist:{Phrase(artist)} AND ({string.Join(" OR ", albums.Select(a => "releasegroup:" + Phrase(a)))})";
        var answer = await _http.GetAsync($"{AlbumRoot}?query={Uri.EscapeDataString(query)}&fmt=json&limit=25", "application/json", ct).ConfigureAwait(false);
        if (!answer.Ok) return null;
        return MatchArtist(answer.Body!, artist, albums) is { } id ? (true, id) : (false, "");
    }

    /// <summary>The one artist credited alone, with this name, on an album with one of these titles.</summary>
    internal static string? MatchArtist(byte[] json, string artist, IReadOnlyList<string> albums)
    {
        var ids = Items(json, "release-groups", group =>
        {
            if (!albums.Any(a => ArtistNames.SameTitle(a, Text(group, "title") ?? ""))) return null;
            if (!group.TryGetProperty("artist-credit", out var credit) || credit.ValueKind != JsonValueKind.Array || credit.GetArrayLength() != 1) return null;
            var one = credit[0];
            if (one.ValueKind != JsonValueKind.Object || !one.TryGetProperty("artist", out var by) || by.ValueKind != JsonValueKind.Object) return null;
            var wanted = ArtistNames.Plain(artist);
            return ArtistNames.Plain(Text(one, "name") ?? "") == wanted || ArtistNames.Plain(Text(by, "name") ?? "") == wanted ? NullIfEmpty(Text(by, "id")) : null;
        }).Distinct().ToList();
        return ids.Count == 1 ? ids[0] : null;
    }

    /// <summary>The artist's Wikidata entry ("Q…"); "" when MusicBrainz has no link to one, null = no answer.</summary>
    internal async Task<string?> WikidataIdAsync(string artistId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(artistId, "D", out var id)) return "";
        var answer = await _http.GetAsync($"https://musicbrainz.org/ws/2/artist/{id:D}?inc=url-rels&fmt=json", "application/json", ct).ConfigureAwait(false);
        if (!answer.Ok) return answer.NotFound ? "" : null;
        return Items(answer.Body!, "relations", r => Text(r, "type") == "wikidata" && r.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.Object
            ? Text(url, "resource")?.Split('/')[^1] : null).FirstOrDefault(q => q is ['Q', .. var digits] && digits.All(char.IsAsciiDigit)) ?? "";
    }

    /// <summary>A text as a quoted phrase of MusicBrainz's search language.</summary>
    private static string Phrase(string text) => $"\"{text.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    /// <summary>What <paramref name="read"/> makes of each object in a list of the answer; a damaged answer gives none.</summary>
    private static IReadOnlyList<T> Items<T>(byte[] json, string list, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(list, out var items)
                || items.ValueKind != JsonValueKind.Array)
                return [];
            return items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(read).OfType<T>().ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)   // as in Parse
        {
            return [];
        }
    }

    /// <summary>The releases in a discid answer (by id: <c>{ "releases": [...] }</c> inside the disc; by TOC: a release
    /// list). A damaged answer gives none.</summary>
    internal static IReadOnlyList<ReleaseChoice> Parse(byte[] json, string discId, int audioCount)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("releases", out var releases)
                || releases.ValueKind != JsonValueKind.Array)
                return [];
            var list = new List<ReleaseChoice>();
            foreach (var release in releases.EnumerateArray())
                if (ParseRelease(release, discId, audioCount) is { } choice) list.Add(choice);
            return list;
        }
        // InvalidOperationException: a text in it isn't valid Unicode, which only shows when it is taken out.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    private static ReleaseChoice? ParseRelease(JsonElement release, string discId, int audioCount)
    {
        if (release.ValueKind != JsonValueKind.Object) return null;
        var id = Text(release, "id");
        if (string.IsNullOrEmpty(id)) return null;
        var (albumArtist, albumArtistId, compilation) = Credit(release);
        var group = release.TryGetProperty("release-group", out var g) && g.ValueKind == JsonValueKind.Object ? g : default;

        var year = Year(Text(release, "date"));
        if (year == 0 && group.ValueKind == JsonValueKind.Object) year = Year(Text(group, "first-release-date"));
        var genre = TopGenre(release);
        if (genre.Length == 0 && group.ValueKind == JsonValueKind.Object) genre = TopGenre(group);

        var media = release.TryGetProperty("media", out var m) && m.ValueKind == JsonValueKind.Array
            ? m.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList() : [];
        var medium = ChooseMedium(media, discId, audioCount);
        var tracks = new List<ReleaseTrack>();
        if (medium is { } med && med.TryGetProperty("tracks", out var ts) && ts.ValueKind == JsonValueKind.Array)
            foreach (var track in ts.EnumerateArray())
            {
                if (track.ValueKind != JsonValueKind.Object) continue;
                var number = Int(track, "position");
                if (number <= 0) continue;
                var recording = track.TryGetProperty("recording", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
                var title = Text(track, "title");
                if (string.IsNullOrEmpty(title) && recording.ValueKind == JsonValueKind.Object) title = Text(recording, "title");
                var (artist, artistId, _) = Credit(track);
                if (artist.Length == 0 && recording.ValueKind == JsonValueKind.Object) (artist, artistId, _) = Credit(recording);
                if (artist.Length == 0) (artist, artistId) = (albumArtist, albumArtistId);
                tracks.Add(new ReleaseTrack(number, title, artist, artistId,
                    recording.ValueKind == JsonValueKind.Object ? Text(recording, "id") : null, Text(track, "id")));
            }

        var discNumber = medium is { } chosen ? Math.Max(1, Int(chosen, "position")) : 1;
        var matchesDisc = medium is { } md && HasDisc(md, discId);
        return new ReleaseChoice(id, Text(release, "title"), albumArtist, year, genre, discNumber, Math.Max(1, media.Count), tracks,
            compilation, group.ValueKind == JsonValueKind.Object ? Text(group, "id") : null, albumArtistId, matchesDisc ? discId : null,
            NullIfEmpty(Text(release, "country")), NullIfEmpty(Text(release, "disambiguation")));
    }

    /// <summary>The medium this CD is: the one listing this disc id, else the first CD with as many tracks, else the
    /// first with as many tracks, else the first.</summary>
    private static JsonElement? ChooseMedium(List<JsonElement> media, string discId, int audioCount)
    {
        if (media.Count == 0) return null;
        foreach (var m in media) if (HasDisc(m, discId)) return m;
        var sameCount = media.Where(m => Int(m, "track-count") == audioCount).ToList();
        var cd = sameCount.FirstOrDefault(m => Text(m, "format").Contains("CD", StringComparison.OrdinalIgnoreCase));
        if (cd.ValueKind == JsonValueKind.Object) return cd;
        return sameCount.Count > 0 ? sameCount[0] : media[0];
    }

    private static bool HasDisc(JsonElement medium, string discId) =>
        medium.TryGetProperty("discs", out var discs) && discs.ValueKind == JsonValueKind.Array
        && discs.EnumerateArray().Any(d => d.ValueKind == JsonValueKind.Object && Text(d, "id") == discId);

    /// <summary>An artist credit written out ("Ann feat. Bob"), the first artist's id, and whether it is Various Artists.</summary>
    private static (string Name, string? Id, bool Various) Credit(JsonElement owner)
    {
        if (!owner.TryGetProperty("artist-credit", out var credits) || credits.ValueKind != JsonValueKind.Array) return ("", null, false);
        var name = new System.Text.StringBuilder();
        string? firstId = null;
        var various = false;
        foreach (var c in credits.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var artist = c.TryGetProperty("artist", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            var shown = Text(c, "name");
            if (shown.Length == 0 && artist.ValueKind == JsonValueKind.Object) shown = Text(artist, "name");
            name.Append(shown).Append(Text(c, "joinphrase"));
            var id = artist.ValueKind == JsonValueKind.Object ? Text(artist, "id") : "";
            firstId ??= NullIfEmpty(id);
            if (id == VariousArtistsId || shown.Equals("Various Artists", StringComparison.OrdinalIgnoreCase)) various = true;
        }
        return (name.ToString().Trim(), firstId, various);
    }

    /// <summary>The most-voted genre, in title case ("indie rock" → "Indie Rock"); "" when there is none.</summary>
    private static string TopGenre(JsonElement owner)
    {
        if (!owner.TryGetProperty("genres", out var genres) || genres.ValueKind != JsonValueKind.Array) return "";
        var best = "";
        var bestCount = int.MinValue;
        foreach (var g in genres.EnumerateArray())
        {
            if (g.ValueKind != JsonValueKind.Object) continue;
            var name = Text(g, "name");
            var count = Int(g, "count");
            if (name.Length > 0 && count > bestCount) (best, bestCount) = (name, count);
        }
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(best);
    }

    private static int Year(string date) =>
        date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y > 0 ? y : 0;

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    public void Dispose() => _http.Dispose();
}
