using System.Net;
using Wheelhouse.Cd;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.SelfTest;

/// <summary>
/// CD ripping, Task 5: the MusicBrainz, Cover Art Archive and AccurateRip clients, against a fake HTTP handler and a
/// fake clock (no network). The JSON below is written by hand in the shape of MusicBrainz's documented discid answer.
/// </summary>
internal static class CdLookupTests
{
    // The MusicBrainz documentation's example TOC (LBAs, i.e. its offsets − 150).
    private static readonly CdToc Example = new(
        new[] { 0, 15213, 32164, 46442, 63264, 80339 }.Select((lba, i) => new CdTrack(i + 1, lba, true)).ToList(), 95312);
    private const string ExampleId = "49HHV7Eb8UKF3aQiNmu1GR8vKTY-";
    private const string Inc = "inc=artist-credits+recordings+release-groups+genres&fmt=json";
    private const string VariousId = "89ad4ac3-39f7-470e-963a-56509c546377";

    public static void Run(Check t)
    {
        Console.WriteLine("CD look-ups (MusicBrainz, Cover Art Archive, AccurateRip; fake HTTP):");
        t.Equal("musicbrainz: the example's disc id (sanity)", ExampleId, DiscIds.MusicBrainz(Example));
        t.Equal("musicbrainz: the fuzzy toc text", "1 6 95462 150 15363 32314 46592 63414 80489", DiscIds.MusicBrainzToc(Example));
        MusicBrainzChecks(t);
        PacingAndFailureChecks(t);
        CoverChecks(t);
        CoverSearchChecks(t);
        AccurateRipChecks(t);
    }

    internal sealed class FakeClock
    {
        public DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        public readonly List<TimeSpan> Waits = new();
        public Task Delay(TimeSpan d, CancellationToken ct)
        {
            Waits.Add(d);
            Now += d;
            return Task.CompletedTask;
        }
        public void Pass(TimeSpan d) => Now += d;
    }

    internal sealed class FakeHttp : HttpMessageHandler
    {
        public readonly List<(string Url, string UserAgent, DateTimeOffset At, bool HasCookie)> Requests = new();
        public FakeClock? Clock;
        public Func<string, CancellationToken, Task<HttpResponseMessage>> Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var ua = request.Headers.TryGetValues("User-Agent", out var v) ? string.Join(" ", v) : "";
            Requests.Add((request.RequestUri!.AbsoluteUri, ua, Clock?.Now ?? default, request.Headers.Contains("Cookie")));
            return Respond(request.RequestUri!.AbsoluteUri, ct);
        }

        public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        public static HttpResponseMessage Bytes(byte[] b) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(b) };
    }

    private static LookupOptions Options(FakeClock clock, TimeSpan? timeout = null) =>
        new() { Now = () => clock.Now, Delay = clock.Delay, Timeout = timeout ?? TimeSpan.FromSeconds(15) };

    private static string Credit(string name, string id, string join = "") =>
        $$"""{ "name": "{{name}}", "joinphrase": "{{join}}", "artist": { "id": "{{id}}", "name": "{{name}}", "sort-name": "{{name}}" } }""";

    private static string Track(int n, string title, string? artistCredit = null) => $$"""
        { "id": "t{{n}}-0000", "number": "{{n}}", "position": {{n}}, "title": "{{title}}", "length": 200000,
          "artist-credit": [ {{artistCredit ?? Credit("The Band", "a1")}} ],
          "recording": { "id": "r{{n}}-0000", "title": "{{title}}", "length": 200000 } }
        """;

    private static string Medium(int position, int trackCount, string? discId, Func<int, string>? track = null) => $$"""
        { "position": {{position}}, "format": "CD", "track-count": {{trackCount}}, "track-offset": 0,
          "discs": [ {{(discId is null ? "" : $$"""{ "id": "{{discId}}", "sectors": 95462, "offset-count": 6, "offsets": [150] }""")}} ],
          "tracks": [ {{string.Join(",", Enumerable.Range(1, trackCount).Select(n => track?.Invoke(n) ?? Track(n, $"Song {n}")))}} ] }
        """;

    private static string Release(string id, string title, string credits, string date, string media, string genres = """[ { "name": "rock", "count": 4 }, { "name": "pop", "count": 1 } ]""") => $$"""
        { "id": "{{id}}", "title": "{{title}}", "status": "Official", "date": "{{date}}", "country": "GB", "disambiguation": "",
          "artist-credit": [ {{credits}} ],
          "release-group": { "id": "rg-{{id}}", "title": "{{title}}", "primary-type": "Album", "first-release-date": "1990", "genres": [ { "name": "indie rock", "count": 2 } ] },
          "genres": {{genres}},
          "media": [ {{media}} ] }
        """;

    private static string DiscAnswer(params string[] releases) => $$"""
        { "id": "{{ExampleId}}", "sectors": 95462, "offset-count": 6, "offsets": [150, 15363, 32314, 46592, 63414, 80489],
          "releases": [ {{string.Join(",", releases)}} ] }
        """;

    private static string TocAnswer(params string[] releases) => $$"""{ "release-count": {{releases.Length}}, "release-offset": 0, "releases": [ {{string.Join(",", releases)}} ] }""";

    private static readonly string Guid1 = "11111111-1111-1111-1111-111111111111";
    private static readonly string Guid2 = "22222222-2222-2222-2222-222222222222";

    private static void MusicBrainzChecks(Check t)
    {
        var clock = new FakeClock();
        var http = new FakeHttp { Clock = clock };
        var one = Release(Guid1, "The Album", Credit("The Band", "a1"), "1991-05-01", Medium(1, 6, ExampleId));
        http.Respond = (_, _) => Task.FromResult(FakeHttp.Json(DiscAnswer(one)));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.Equal("musicbrainz: the disc id request", $"https://musicbrainz.org/ws/2/discid/{ExampleId}?{Inc}", http.Requests.Single().Url);
            t.True("musicbrainz: one release → one choice", r.Releases.Count == 1 && !r.Offline);
            var c = r.Releases[0];
            t.Equal("musicbrainz: album", "The Album", c.Album);
            t.Equal("musicbrainz: album artist", "The Band", c.AlbumArtist);
            t.Equal("musicbrainz: year from the date", 1991, c.Year);
            t.Equal("musicbrainz: genre = the release's most-voted genre, capitalised", "Rock", c.Genre);
            t.True("musicbrainz: disc 1 of 1", c.DiscNumber == 1 && c.DiscCount == 1);
            t.Equal("musicbrainz: 6 tracks", 6, c.Tracks.Count);
            t.True("musicbrainz: track titles, numbers and artists", c.Tracks[2] is { Number: 3, Title: "Song 3", Artist: "The Band" });
            t.True("musicbrainz: not a compilation", !c.Compilation);
            t.True("musicbrainz: release, release-group, artist and recording ids",
                c.ReleaseId == Guid1 && c.ReleaseGroupId == "rg-" + Guid1 && c.AlbumArtistId == "a1" && c.Tracks[0].RecordingId == "r1-0000"
                && c.Tracks[0].ArtistId == "a1" && c.DiscId == ExampleId);
            t.True("musicbrainz: the user agent is Wheelhouse/<version> (personal music player)",
                System.Text.RegularExpressions.Regex.IsMatch(http.Requests[0].UserAgent, @"^Wheelhouse/\d+(\.\d+)* \(personal music player\)$"), http.Requests[0].UserAgent);
            t.True("musicbrainz: … with no email or other contact details", !http.Requests[0].UserAgent.Contains('@') && !http.Requests[0].UserAgent.Contains("mailto")
                && !http.Requests[0].HasCookie);
        }

        // Several releases, the release-group genre when the release has none, year from the release group.
        http.Requests.Clear();
        var two = Release(Guid2, "The Album (Deluxe)", Credit("The Band", "a1"), "", Medium(1, 6, ExampleId), genres: "[]");
        http.Respond = (_, _) => Task.FromResult(FakeHttp.Json(DiscAnswer(one, two)));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: several releases → several choices", r.Releases.Count == 2 && r.Releases[1].ReleaseId == Guid2);
            t.Equal("musicbrainz: no genre on the release → the release group's", "Indie Rock", r.Releases[1].Genre);
            t.Equal("musicbrainz: no date → the release group's first year", 1990, r.Releases[1].Year);
        }

        // Unknown disc id → the fuzzy ?toc= look-up.
        http.Requests.Clear();
        http.Respond = (url, _) => Task.FromResult(url.Contains("toc=") ? FakeHttp.Json(TocAnswer(one)) : new HttpResponseMessage(HttpStatusCode.NotFound));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.Equal("musicbrainz: an unknown disc id falls back to the fuzzy toc look-up", 2, http.Requests.Count);
            t.Equal("musicbrainz: … with the TOC only", $"https://musicbrainz.org/ws/2/discid/-?toc=1+6+95462+150+15363+32314+46592+63414+80489&{Inc}", http.Requests[1].Url);
            t.True("musicbrainz: … and its releases are offered", r.Releases.Count == 1 && r.Releases[0].Album == "The Album" && !r.Offline);
        }

        // MusicBrainz answers a disc id it only has a "CD stub" for with the stub: no releases in it, so that counts as
        // not knowing the disc.
        http.Requests.Clear();
        http.Respond = (url, _) => Task.FromResult(url.Contains("toc=") ? FakeHttp.Json(TocAnswer(one))
            : FakeHttp.Json($$"""{ "id": "{{ExampleId}}", "title": "A stub", "artist": "Someone", "track-count": 6, "tracks": [ { "title": "x" } ] }"""));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: an answer without releases (a CD stub) falls back to the toc look-up too",
                http.Requests.Count == 2 && r.Releases.Count == 1 && r.Releases[0].Album == "The Album", $"{http.Requests.Count} requests, {r.Releases.Count} releases");
        }

        // Neither knows it.
        http.Requests.Clear();
        http.Respond = (url, _) => Task.FromResult(url.Contains("toc=") ? FakeHttp.Json(TocAnswer()) : new HttpResponseMessage(HttpStatusCode.NotFound));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: an unknown disc → no choices, not offline", r.Releases.Count == 0 && !r.Offline);
        }

        // Various Artists → compilation, with each track's own artist.
        http.Requests.Clear();
        var va = Release(Guid1, "Hits", Credit("Various Artists", VariousId), "2001",
            Medium(1, 6, ExampleId, n => Track(n, $"Hit {n}", Credit($"Singer {n}", $"s{n}"))));
        http.Respond = (_, _) => Task.FromResult(FakeHttp.Json(DiscAnswer(va)));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var c = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Releases.Single();
            t.True("musicbrainz: Various Artists → compilation", c.Compilation && c.AlbumArtist == "Various Artists");
            t.True("musicbrainz: … each track keeps its own artist", c.Tracks[3].Artist == "Singer 4" && c.Tracks[3].ArtistId == "s4");
        }

        // A joined artist credit ("A feat. B").
        http.Requests.Clear();
        var joined = Release(Guid1, "Duets", Credit("Ann", "x1", " feat. ") + "," + Credit("Bob", "x2"), "2005", Medium(1, 6, ExampleId));
        http.Respond = (_, _) => Task.FromResult(FakeHttp.Json(DiscAnswer(joined)));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
            t.Equal("musicbrainz: a joined artist credit is written out in full", "Ann feat. Bob",
                mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Releases.Single().AlbumArtist);

        // Multi-disc: the medium carrying this disc id.
        http.Requests.Clear();
        var set = Release(Guid1, "Box", Credit("The Band", "a1"), "1999",
            Medium(1, 6, "other-disc-id", n => Track(n, $"One {n}")) + "," + Medium(2, 6, ExampleId, n => Track(n, $"Two {n}")) + "," + Medium(3, 9, null));
        http.Respond = (_, _) => Task.FromResult(FakeHttp.Json(DiscAnswer(set)));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var c = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Releases.Single();
            t.True("musicbrainz: multi-disc → the medium with this disc id", c.DiscNumber == 2 && c.DiscCount == 3 && c.Tracks[0].Title == "Two 1",
                $"disc {c.DiscNumber}/{c.DiscCount}, {c.Tracks[0].Title}");
        }

        // Multi-disc found by the fuzzy look-up (no disc id matches): the medium with the same number of tracks.
        http.Requests.Clear();
        var fuzzySet = Release(Guid1, "Box", Credit("The Band", "a1"), "1999",
            Medium(1, 9, null, n => Track(n, $"One {n}")) + "," + Medium(2, 6, null, n => Track(n, $"Two {n}")));
        http.Respond = (url, _) => Task.FromResult(url.Contains("toc=") ? FakeHttp.Json(TocAnswer(fuzzySet)) : new HttpResponseMessage(HttpStatusCode.NotFound));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var c = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Releases.Single();
            t.True("musicbrainz: multi-disc, no disc id match → the medium with this many tracks", c.DiscNumber == 2 && c.Tracks[0].Title == "Two 1");
        }

        // Bad JSON is no crash.
        http.Respond = (_, _) => Task.FromResult(FakeHttp.Json("{ not json"));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: a damaged answer → no choices, no exception", r.Releases.Count == 0);
        }

        // Well-formed JSON whose text isn't valid Unicode: the JSON reader only notices when the text is taken out.
        var good = System.Text.Encoding.UTF8.GetBytes(DiscAnswer(Release(Guid1, "Al#bum", Credit("The Band", "a1"), "1991", Medium(1, 6, ExampleId))));
        var badByte = good.ToArray();
        badByte[Array.IndexOf(badByte, (byte)'#')] = 0xFF;
        var surrogate = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(good).Replace("#", @"\ud800"));
        foreach (var (name, bytes) in new[] { ("a byte that isn't UTF-8", badByte), ("half a surrogate pair", surrogate) })
        {
            http.Respond = (_, _) => Task.FromResult(FakeHttp.Bytes(bytes));
            using var mb = new MusicBrainzClient(http, Options(clock));
            Exception? thrown = null;
            var count = -1;
            try { count = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Releases.Count; }
            catch (Exception e) { thrown = e; }
            t.True($"musicbrainz: {name} in a name → no choices, no exception", thrown is null && count == 0, thrown?.GetType().Name ?? count.ToString());
        }
    }

    private static void PacingAndFailureChecks(Check t)
    {
        var clock = new FakeClock();
        var http = new FakeHttp { Clock = clock };
        http.Respond = (url, _) => Task.FromResult(url.Contains("toc=") ? FakeHttp.Json(TocAnswer()) : new HttpResponseMessage(HttpStatusCode.NotFound));
        using (var mb = new MusicBrainzClient(http, Options(clock)))
        {
            mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            var gaps = http.Requests.Zip(http.Requests.Skip(1)).Select(p => p.Second.At - p.First.At).ToList();
            t.True("musicbrainz: requests are at least 1 s apart", gaps.Count == 3 && gaps.All(g => g >= TimeSpan.FromSeconds(1)), string.Join(", ", gaps));
            clock.Pass(TimeSpan.FromSeconds(5));
            var waits = clock.Waits.Count;
            mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.Equal("musicbrainz: … no waiting when the last request was long ago", waits + 1, clock.Waits.Count);   // only the toc request waits
            clock.Waits.Clear();
            clock.Pass(TimeSpan.FromHours(-3));   // the PC's clock is set back
            mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: … a clock set back doesn't make it wait longer than 1 s", clock.Waits.Count == 2 && clock.Waits.All(w => w <= TimeSpan.FromSeconds(1)), string.Join(", ", clock.Waits));
        }

        // Offline (the request fails) → an empty result, not an exception.
        var offline = new FakeHttp { Respond = (_, _) => throw new HttpRequestException("no network") };
        using (var mb = new MusicBrainzClient(offline, Options(new FakeClock())))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: offline → empty result marked offline", r.Releases.Count == 0 && r.Offline);
        }

        // Timeout (real time, a short limit) → an empty result, not an exception.
        var slow = new FakeHttp { Respond = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(HttpStatusCode.OK); } };
        using (var mb = new MusicBrainzClient(slow, new LookupOptions { Timeout = TimeSpan.FromMilliseconds(100) }))
        {
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("musicbrainz: a timeout → empty result marked offline", r.Releases.Count == 0 && r.Offline);
        }
        t.Equal("look-ups: the usual timeout is 15 s", TimeSpan.FromSeconds(15), new LookupOptions().Timeout);

        // A server error (e.g. 503 when busy) → "couldn't check", no exception.
        var busy = new FakeHttp { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)) };
        using (var mb = new MusicBrainzClient(busy, Options(new FakeClock())))
            t.True("musicbrainz: 503 → empty result marked offline", mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult() is { Releases.Count: 0, Offline: true });
        t.Equal("musicbrainz: … after asking 5 times", 5, busy.Requests.Count);

        // "Busy, ask again in a second", as MusicBrainz often says: asked again, never faster than it wants.
        foreach (var (status, after, gap) in new[] { (HttpStatusCode.ServiceUnavailable, (int?)1, 1), (HttpStatusCode.TooManyRequests, 2, 2), (HttpStatusCode.ServiceUnavailable, 600, 3), (HttpStatusCode.ServiceUnavailable, null, 1) })
        {
            var busyClock = new FakeClock();
            var left = 2;
            var twice = new FakeHttp { Clock = busyClock };
            twice.Respond = (_, _) =>
            {
                if (left-- <= 0) return Task.FromResult(FakeHttp.Json(DiscAnswer(Release(Guid1, "The Album", Credit("The Band", "a1"), "1991", Medium(1, 6, ExampleId)))));
                var no = new HttpResponseMessage(status);
                if (after is { } s) no.Headers.RetryAfter = new(TimeSpan.FromSeconds(s));
                return Task.FromResult(no);
            };
            using var mb = new MusicBrainzClient(twice, Options(busyClock));
            var r = mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            var gaps = twice.Requests.Take(3).Zip(twice.Requests.Skip(1).Take(2)).Select(p => (p.Second.At - p.First.At).TotalSeconds).ToList();
            t.True($"musicbrainz: busy twice ({(int)status}, wait {after?.ToString() ?? "not said"}) → asked again after {gap} s, and the names come", r.Releases.Count > 0 && !r.Offline && gaps.SequenceEqual([gap, gap]), string.Join(", ", gaps));
        }
        var failing = new FakeHttp { Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)) };
        using (var mb = new MusicBrainzClient(failing, Options(new FakeClock())))
            t.True("musicbrainz: another server error isn't asked again", mb.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Offline && failing.Requests.Count == 1);

        // The caller's own cancel (Stop) is not swallowed.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var stopped = false;
        using (var mb = new MusicBrainzClient(slow, Options(new FakeClock())))
        {
            try { mb.LookupAsync(Example, cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { stopped = true; }
        }
        t.True("musicbrainz: the caller's cancel still cancels", stopped);
    }

    /// <summary>The cover of another edition, and "Look Up Cover…" by name.</summary>
    private static void CoverSearchChecks(Check t)
    {
        const string g1 = "aaaaaaaa-0000-4000-8000-000000000001", g2 = "aaaaaaaa-0000-4000-8000-000000000002";
        const string e1 = "bbbbbbbb-0000-4000-8000-000000000001", e2 = "bbbbbbbb-0000-4000-8000-000000000002", e3 = "bbbbbbbb-0000-4000-8000-000000000003";
        static byte[] Jpeg(byte n) => [0xFF, 0xD8, 0xFF, n];
        static Task<HttpResponseMessage> Bytes(byte[] b) => Task.FromResult(FakeHttp.Bytes(b));
        static Task<HttpResponseMessage> Json(string s) => Task.FromResult(FakeHttp.Json(s));
        static Task<HttpResponseMessage> No(HttpStatusCode c = HttpStatusCode.NotFound) => Task.FromResult(new HttpResponseMessage(c));

        var http = new FakeHttp { Respond = (url, _) => url.Contains("/release-group/") ? Bytes(Jpeg(5)) : No() };
        using (var art = new CoverArtClient(http, Options(new FakeClock())))
        {
            var cover = art.FrontCoverAsync(e1, CancellationToken.None, g1).GetAwaiter().GetResult();
            t.True("cover: an edition without one → the album's", cover is [_, _, _, 5] && http.Requests.Select(r => r.Url).SequenceEqual(
                [$"https://coverartarchive.org/release/{e1}/front-500", $"https://coverartarchive.org/release-group/{g1}/front-500"]), string.Join(" ", http.Requests.Select(r => r.Url)));
            http.Respond = (_, _) => Bytes(Jpeg(1));
            t.True("cover: the edition's own comes first", art.FrontCoverAsync(e1, CancellationToken.None, g1).GetAwaiter().GetResult() is [_, _, _, 1] && http.Requests.Count == 3);
            http.Respond = (_, _) => throw new HttpRequestException("offline");
            t.True("cover: offline → the album isn't asked for", art.FrontCoverAsync(e1, CancellationToken.None, g1).GetAwaiter().GetResult() is null && http.Requests.Count == 4);
        }

        static string Edition(string id, string front, string about) =>
            $$"""{ "id": "{{id}}", "title": "Awful", "date": "2026-05-01", "country": "XW", "disambiguation": "{{about}}", "cover-art-archive": { "artwork": {{front}}, "front": {{front}} } }""";
        var editionsDown = false;
        http = new FakeHttp();
        http.Respond = (url, _) =>
            url.Contains("/release-group?") ? Json($$"""{ "release-groups": [ { "id": "{{g1}}" }, { "id": "{{g2}}" }, { "title": "no id" } ] }""")
            : url.Contains("/release?release-group=" + g1) ? Json($$"""{ "releases": [ {{Edition(e1, "false", "")}}, {{Edition(e2, "true", "clean")}}, {{Edition(e3, "true", "explicit")}} ] }""")
            : url.Contains("/release?release-group=" + g2) ? editionsDown ? No(HttpStatusCode.InternalServerError) : Json("{ \"releases\": 5 }")
            : url.Contains(e2) || url.Contains(e3) ? Bytes(Jpeg(url.Contains(e2) ? (byte)2 : (byte)3)) : No();
        using (var mb = new MusicBrainzClient(http, Options(new FakeClock())))
        using (var art = new CoverArtClient(http, Options(new FakeClock())))
        {
            var search = new CoverSearch(mb, art);
            (bool Complete, string Found) Ask(CoverQuestion q)
            {
                http.Requests.Clear();
                var found = new List<CoverFound>();
                var complete = search.SearchAsync(q, found.Add, CancellationToken.None).GetAwaiter().GetResult();
                return (complete, string.Join(" | ", found.Select(f => $"{f.Picture[3]} {f.Label}")));
            }
            const string both = "2 Awful (2026, XW, clean) | 3 Awful (2026, XW, explicit)";
            t.Equal("look up cover: every edition that has a cover, named", (true, both), Ask(new("The \"Band\"", "It's \\ Awful")));
            t.Equal("look up cover: the question is the artist and album, quoted", "https://musicbrainz.org/ws/2/release-group?query=releasegroup:\"It's \\\\ Awful\" AND artist:\"The \\\"Band\\\"\"&fmt=json&limit=10", Uri.UnescapeDataString(http.Requests[0].Url));
            t.True("look up cover: an edition without a cover isn't asked for", !http.Requests.Any(r => r.Url.Contains(e1)));
            t.True("look up cover: same user agent", http.Requests.All(r => r.UserAgent.EndsWith("(personal music player)", StringComparison.Ordinal)));
            t.Equal("look up cover: an album known already comes first, and only once", (true, both), Ask(new("", "Awful", g1)));
            t.True("look up cover: … without an artist only the album is asked for", http.Requests[0].Url.Contains("release-group=" + g1) && http.Requests.Count(r => r.Url.Contains("release-group=" + g1)) == 1 && !http.Requests.Any(r => r.Url.Contains("artist")));
            t.Equal("look up cover: no album's name → the known one only", (true, both), Ask(new("The Band", "", g1)));
            editionsDown = true;
            t.Equal("look up cover: an album that can't be asked for → the rest, marked incomplete", (false, both), Ask(new("", "Awful")));
            var usual = http.Respond;
            http.Respond = (url, ct) => url.Contains("coverartarchive") ? Bytes(Jpeg(7)) : usual(url, ct);
            t.Equal("look up cover: the same picture is shown once", "7 Awful (2026, XW, clean)", Ask(new("", "", g1)).Found);
            http.Respond = (url, ct) => url.Contains("coverartarchive") ? No() : usual(url, ct);
            t.Equal("look up cover: covers that can't be loaded → incomplete", (false, ""), Ask(new("", "", g1)));
            http.Respond = (_, _) => throw new HttpRequestException("offline");
            t.Equal("look up cover: offline → nothing, incomplete", (false, ""), Ask(new("The Band", "Awful")));
        }
    }

    private static void CoverChecks(Check t)
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        var clock = new FakeClock();
        var http = new FakeHttp { Clock = clock, Respond = (_, _) => Task.FromResult(FakeHttp.Bytes(jpeg)) };
        using (var art = new CoverArtClient(http, Options(clock)))
        {
            var cover = art.FrontCoverAsync(Guid1, CancellationToken.None).GetAwaiter().GetResult();
            t.Equal("cover: the front-500 request", $"https://coverartarchive.org/release/{Guid1}/front-500", http.Requests.Single().Url);
            t.True("cover: the picture's bytes", cover is not null && cover.SequenceEqual(jpeg));
            t.True("cover: same user agent", http.Requests[0].UserAgent.StartsWith("Wheelhouse/", StringComparison.Ordinal) && http.Requests[0].UserAgent.EndsWith("(personal music player)", StringComparison.Ordinal));
            t.True("cover: not a release id → nothing asked", art.FrontCoverAsync("../x?y", CancellationToken.None).GetAwaiter().GetResult() is null && http.Requests.Count == 1);
            http.Respond = (_, _) => Task.FromResult(FakeHttp.Bytes([(byte)'<', (byte)'h', (byte)'t']));
            t.True("cover: something that isn't a picture → no cover", art.FrontCoverAsync(Guid1, CancellationToken.None).GetAwaiter().GetResult() is null);
            t.True("cover: … requests 1 s apart", http.Requests[1].At - http.Requests[0].At >= TimeSpan.FromSeconds(1));
        }
        var none = new FakeHttp();   // 404
        using (var art = new CoverArtClient(none, Options(new FakeClock())))
            t.True("cover: 404 → no cover", art.FrontCoverAsync(Guid1, CancellationToken.None).GetAwaiter().GetResult() is null);
        var offline = new FakeHttp { Respond = (_, _) => throw new HttpRequestException("offline") };
        using (var art = new CoverArtClient(offline, Options(new FakeClock())))
            t.True("cover: offline → no cover, no exception", art.FrontCoverAsync(Guid1, CancellationToken.None).GetAwaiter().GetResult() is null);
    }

    private static void AccurateRipChecks(Check t)
    {
        var clock = new FakeClock();
        var http = new FakeHttp { Clock = clock };
        using (var ar = new AccurateRipClient(http, Options(clock)))
        {
            var r = ar.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.Equal("accuraterip: the request is the disc's dBAR file", DiscIds.AccurateRipUrl(Example), http.Requests.Single().Url);
            t.Equal("accuraterip: 404 → not in AccurateRip", ArLookupStatus.NotInDatabase, r.Status);
            t.True("accuraterip: same user agent", http.Requests[0].UserAgent.EndsWith("(personal music player)", StringComparison.Ordinal));

            var (id1, id2, n) = DiscIds.AccurateRip(Example);
            var bytes = new List<byte> { (byte)n };
            bytes.AddRange(BitConverter.GetBytes(id1));
            bytes.AddRange(BitConverter.GetBytes(id2));
            bytes.AddRange(BitConverter.GetBytes(DiscIds.Cddb(Example)));
            for (var k = 0; k < n; k++)
            {
                bytes.Add((byte)(10 + k));
                bytes.AddRange(BitConverter.GetBytes(0x1000u + (uint)k));
                bytes.AddRange(BitConverter.GetBytes(0u));
            }
            http.Respond = (_, _) => Task.FromResult(FakeHttp.Bytes(bytes.ToArray()));
            var found = ar.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult();
            t.True("accuraterip: bytes → parsed pressings", found.Status == ArLookupStatus.Found && found.Response!.Pressings.Count == 1
                && found.Response.Pressings[0].Tracks[2] is { Confidence: 12, Crc: 0x1002u });
            t.True("accuraterip: … requests 1 s apart", http.Requests[1].At - http.Requests[0].At >= TimeSpan.FromSeconds(1));

            http.Respond = (_, _) => Task.FromResult(FakeHttp.Bytes([1, 2, 3]));
            t.Equal("accuraterip: a damaged file → couldn't check", ArLookupStatus.Unavailable, ar.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Status);
        }
        var offline = new FakeHttp { Respond = (_, _) => throw new HttpRequestException("offline") };
        using (var ar = new AccurateRipClient(offline, Options(new FakeClock())))
            t.Equal("accuraterip: offline → couldn't check, no exception", ArLookupStatus.Unavailable, ar.LookupAsync(Example, CancellationToken.None).GetAwaiter().GetResult().Status);
    }
}
