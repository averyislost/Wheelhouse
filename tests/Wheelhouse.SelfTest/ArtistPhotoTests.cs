using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.ViewModels.Library;
using Wheelhouse.Presentation.ViewModels;
namespace Wheelhouse.SelfTest;
internal static class ArtistPhotoTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();
    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Artist photos:");
        var root = Path.Combine(Path.GetTempPath(), "wheelhouse-photos-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Names(t);
            Matching(t);
            await Finding(t);
            Store(t, Path.Combine(root, "a"));
            await Window(t);
            await InViewModel(t, Path.Combine(root, "b"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static string Group(string title, string artistId, string artist) =>
        $$"""{ "id": "g", "title": "{{title}}", "artist-credit": [ { "name": "{{artist}}", "artist": { "id": "{{artistId}}", "name": "{{artist}}" } } ] }""";
    private static string Groups(params string[] groups) => $$"""{ "release-groups": [ {{string.Join(",", groups)}} ] }""";

    private static void Names(Check t)
    {
        t.Equal("names: case, accents and punctuation don't count", ArtistNames.Plain("Beyoncé!"), ArtistNames.Plain("beyonce"));
        t.Equal("names: a bracketed ending of a title doesn't count", "Kid A", ArtistNames.WithoutEnding("Kid A (Deluxe Edition) [2009]"));
        t.Equal("names: … but a title that is all brackets stays", "(GI)", ArtistNames.WithoutEnding("(GI)"));
        t.True("names: only punctuation still compares", ArtistNames.Plain("!!!").Length > 0 && ArtistNames.Plain("!!!") != ArtistNames.Plain("???"));
        t.True("names: never looked up", !ArtistNames.CanLookUp("Various Artists", ["X"]) && !ArtistNames.CanLookUp("Unknown Artist", ["X"])
            && !ArtistNames.CanLookUp("", ["X"]) && !ArtistNames.CanLookUp("Amy", ["", "Unknown Album"]) && ArtistNames.CanLookUp("Amy", ["Solo"]));
    }

    private static void Matching(Check t)
    {
        string? Match(params string[] groups) => MusicBrainzClient.MatchArtist(System.Text.Encoding.UTF8.GetBytes(Groups(groups)), "Amy", ["Solo (Deluxe)", "Second"]);
        t.Equal("match: same artist and album", "a1", Match(Group("Solo", "a1", "AMY")));
        t.Equal("match: same album by someone else", null, Match(Group("Solo", "a2", "Amy Jones")));
        t.Equal("match: same name, other album", null, Match(Group("Elsewhere", "a3", "Amy")));
        t.Equal("match: two artists of that name with that album = neither", null, Match(Group("Solo", "a1", "Amy"), Group("Second", "a4", "Amy")));
        t.Equal("match: the same artist twice is one", "a1", Match(Group("Solo", "a1", "Amy"), Group("Second", "a1", "Amy")));
        var duo = """{ "title": "Solo", "artist-credit": [ { "name": "Amy", "artist": { "id": "a1", "name": "Amy" } }, { "name": "Bo", "artist": { "id": "b1", "name": "Bo" } } ] }""";
        t.Equal("match: an album by two artists doesn't count", null, Match(duo));
        t.Equal("match: a damaged answer", null, MusicBrainzClient.MatchArtist("<html>"u8.ToArray(), "Amy", ["Solo"]));
    }

    private const string Artist = "0c8d3a56-1111-4222-8333-444455556666";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly ArtistPhoto Photo = new(Jpeg, "Jo", "CC BY 4.0", "https://commons.wikimedia.org/wiki/File:A.jpg", "A");

    /// <summary>A file in Commons' answer.</summary>
    private static string CommonsAnswer(string name, int index = 0, int width = 3000, int height = 2000, string mime = "image/jpeg", string host = "thumb.wikimedia.org") => $$"""
        "{{name.GetHashCode()}}": { "title": "File:{{name}}.jpg", "index": {{index}}, "imageinfo": [ { "url": "https://upload.wikimedia.org/{{name}}.jpg", "thumburl": "https://{{host}}/{{name}}.jpg",
          "width": {{width}}, "height": {{height}}, "mime": "{{mime}}", "descriptionurl": "https://commons.wikimedia.org/wiki/File:{{name}}.jpg",
          "extmetadata": { "Artist": { "value": "<a href=\"//x\">Jo &amp; Co</a>" }, "LicenseShortName": { "value": "CC BY 4.0" } } } ] }
        """;
    private static string Files(params string[] files) => $$"""{ "query": { "pages": { {{string.Join(",", files)}} } } }""";
    private const string TooBusy = """{ "error": { "code": "cirrussearch-too-busy-error" } }""";

    /// <summary>The whole chain's answers; <paramref name="change"/> replaces one (null = leave it as it is).</summary>
    private static (ArtistPhotoFinder Finder, CdLookupTests.FakeHttp Http) Chain(Func<string, HttpResponseMessage?>? change = null)
    {
        var clock = new CdLookupTests.FakeClock();
        var http = new CdLookupTests.FakeHttp { Clock = clock };
        http.Respond = (url, _) => Task.FromResult(change?.Invoke(url) ?? url switch
        {
            _ when url.Contains("/release-group?") => CdLookupTests.FakeHttp.Json(Groups(Group("Solo", Artist, "Amy"))),
            _ when url.Contains("/artist/") => CdLookupTests.FakeHttp.Json("""{ "relations": [ { "type": "wikidata", "url": { "resource": "https://www.wikidata.org/wiki/Q42" } } ] }"""),
            _ when url.Contains("wbgetclaims") => CdLookupTests.FakeHttp.Json("""
                { "claims": { "P18": [ { "rank": "normal", "mainsnak": { "datavalue": { "value": "main.jpg" } } } ], "P373": [ { "rank": "normal", "mainsnak": { "datavalue": { "value": "Amy (singer)" } } } ] } }
                """),
            _ when url.Contains("categorymembers") => CdLookupTests.FakeHttp.Json(Files(CommonsAnswer("live"), CommonsAnswer("main"), CommonsAnswer("logo", mime: "image/svg+xml"), CommonsAnswer("tiny", width: 120, height: 90), CommonsAnswer("strip", width: 3000, height: 300), CommonsAnswer("park"))),
            _ when url.Contains("generator=search") => CdLookupTests.FakeHttp.Json(Files(CommonsAnswer("second", 2), CommonsAnswer("first", 1))),
            _ when url.Contains("titles=") => CdLookupTests.FakeHttp.Json(Files(CommonsAnswer("main"))),
            _ when url.StartsWith("https://upload.wikimedia.org/") || url.StartsWith("https://thumb.wikimedia.org/") => CdLookupTests.FakeHttp.Bytes(Jpeg),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound),
        });
        var options = new LookupOptions { Now = () => clock.Now, Delay = clock.Delay };
        return (new ArtistPhotoFinder(new MusicBrainzClient(http, options), new WikimediaClient(http, options)), http);
    }

    private static async Task<(bool Complete, List<ArtistPhoto> Photos)> Find(IArtistPhotoSearch finder, string artist = "Amy", params string[] albums)
    {
        var photos = new List<ArtistPhoto>();
        return (await finder.SearchAsync(new ArtistPhotoQuestion(artist, albums.Length > 0 ? albums : ["Solo"]), photos.Add, default), photos);
    }

    private static async Task Finding(Check t)
    {
        static string Names((bool, List<ArtistPhoto> Photos) result) => string.Join(",", result.Photos.Select(p => p.Title));
        static HttpResponseMessage Json(string json) => CdLookupTests.FakeHttp.Json(json);
        var (finder, http) = Chain();
        var found = await Find(finder);
        t.Equal("find: the main photo first, then the category's, each once, without logos, tiny ones and strips", "main,live,park", Names(found));
        t.True("find: … complete, with credits", found.Complete && found.Photos[0] is { Author: "Jo & Co", License: "CC BY 4.0", Credit: "Jo & Co · CC BY 4.0", Page: "https://commons.wikimedia.org/wiki/File:main.jpg" }
            && found.Photos[0].Bytes.AsSpan().SequenceEqual(Jpeg));
        t.True("find: the known category is asked for, so no search by name", http.Requests.Any(r => r.Url.Contains("Category%3AAmy%20%28singer%29")) && !http.Requests.Any(r => r.Url.Contains("generator=search")));
        t.True("find: only MusicBrainz gets album titles", http.Requests.Where(r => !r.Url.Contains("musicbrainz.org")).All(r => !r.Url.Contains("Solo")));
        t.True("find: the usual User-Agent, no cookies", http.Requests.All(r => r.UserAgent.StartsWith("Wheelhouse/") && !r.HasCookie));

        async Task<string> With(string part, string json)
        {
            var result = await Find(Chain(u => u.Contains(part) ? Json(json) : null).Finder);
            return $"{Names(result)} {result.Complete}";
        }
        t.Equal("find: not sure who it is: by name, best first", "first,second True", await With("/release-group?", Groups()));
        t.Equal("find: no Wikidata entry: by name", "first,second True", await With("/artist/", """{ "relations": [] }"""));
        t.Equal("find: an entry without pictures: by name", "first,second True", await With("wbgetclaims", """{ "claims": {} }"""));
        t.Equal("find: a main picture that is gone", "live,main,park True", await With("titles=", """{ "query": { "pages": { "-1": { "missing": "" } } } }"""));
        t.Equal("find: an empty category", "main True", await With("categorymembers", """{ "batchcomplete": "" }"""));
        t.Equal("find: a picture from another address isn't fetched, and the search says it isn't complete", "live,main,park False", await With("titles=", Files(CommonsAnswer("main2", host: "elsewhere.example"))));

        foreach (var part in new[] { "/release-group?", "/artist/", "wbgetclaims", "titles=", "categorymembers", "thumb.wikimedia.org/live" })
        {
            var result = await Find(Chain(u => u.Contains(part) ? new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway) : null).Finder);
            t.True($"find: no answer from {part}: it goes on, and says there may be more", !result.Complete && result.Photos.Count > 0);
        }
        var text = await Find(Chain(u => u.StartsWith("https://thumb") ? Json("not a picture") : null).Finder);
        t.True("find: something that isn't a picture is left out", text.Complete && text.Photos.Count == 0);

        var busyAnswers = 0;
        var nameOnly = await Find(Chain(u => u.Contains("/release-group?") ? Json(Groups()) : u.Contains("generator=search") && busyAnswers++ < 2 ? Json(TooBusy) : null).Finder);
        t.Equal("find: Commons' search too busy is tried again", "first,second", Names(nameOnly));
        var alwaysBusy = await Find(Chain(u => u.Contains("/release-group?") ? Json(Groups()) : u.Contains("generator=search") ? Json(TooBusy) : null).Finder);
        t.True("find: … and always too busy isn't 'none'", alwaysBusy is { Complete: false, Photos.Count: 0 });

        var refused = 0;
        var (limited, limitedHttp) = Chain(u =>
        {
            if (!u.Contains("wbgetclaims") || refused++ > 0) return null;
            var no = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            no.Headers.RetryAfter = new(TimeSpan.FromSeconds(45));
            return no;
        });
        var before = limitedHttp.Clock!.Now;
        t.True("find: 'too many requests' is waited out, as long as it says", await Find(limited) is { Complete: true, Photos.Count: 3 } && limitedHttp.Clock.Now - before >= TimeSpan.FromSeconds(45));

        var (full, fullHttp) = Chain(u =>
        {
            if (u.Contains("categorymembers")) return Json(Files(CommonsAnswer("s1", host: "upload.wikimedia.org"), CommonsAnswer("live"), CommonsAnswer("s2", host: "upload.wikimedia.org"), CommonsAnswer("s3", host: "upload.wikimedia.org")));
            if (!u.StartsWith("https://upload.")) return null;
            var no = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            no.Headers.RetryAfter = new(TimeSpan.FromMinutes(10));
            return no;
        });
        int Refused() => fullHttp.Requests.Count(r => r.Url.StartsWith("https://upload."));
        var partly = await Find(full);
        t.True("find: a picture server that says 'not for 10 minutes' is left alone, the other one's pictures come", Names(partly) == "main,live" && !partly.Complete && Refused() == 2, $"{Names(partly)} {Refused()}");
        await Find(full);
        t.Equal("find: … also in the next search", 2, Refused());
        fullHttp.Clock!.Now += TimeSpan.FromMinutes(11);
        await Find(full);
        t.Equal("find: … until the time is over", 4, Refused());

        var cdAnswer = new TaskCompletionSource<HttpResponseMessage>();
        var clock = new CdLookupTests.FakeClock();
        var busy = new CdLookupTests.FakeHttp { Clock = clock, Respond = (url, _) => url.Contains("/discid/") ? cdAnswer.Task : Task.FromResult(Json(Groups())) };
        var options = new LookupOptions { Now = () => clock.Now, Delay = clock.Delay };
        var brainz = new MusicBrainzClient(busy, options);
        var cd = brainz.LookupAsync(new Wheelhouse.Cd.CdToc([new Wheelhouse.Cd.CdTrack(1, 0, true)], 20000), default);
        var waits = 0;
        var waiting = Find(new ArtistPhotoFinder(brainz, new WikimediaClient(busy, options), async (_, _) =>
        {
            if (++waits == 2) cdAnswer.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            await Task.Yield();
        }));
        await Task.WhenAll(cd, waiting);
        t.True("find: waits while a CD is being looked up", waits >= 2 && busy.Requests.FindIndex(r => r.Url.Contains("release-group?")) > busy.Requests.FindLastIndex(r => r.Url.Contains("/discid/")));
    }

    private static void Store(Check t, string folder)
    {
        var store = new ArtistPhotoStore(folder);
        t.True("store: album art to begin with", store.PathOf("amy") is null && store.CreditOf("amy") is null);
        store.Remove("amy");
        t.True("store: nothing is written until a photo is chosen", !Directory.Exists(folder));
        store.Save("amy", Photo);
        var again = new ArtistPhotoStore(folder);
        var first = again.PathOf("amy")!;
        t.True("store: the photo and its credit are kept", File.ReadAllBytes(first).AsSpan().SequenceEqual(Jpeg) && again.CreditOf("amy") is { Author: "Jo", License: "CC BY 4.0" });
        again.Save("amy", Photo with { Bytes = [.. Jpeg, 9], Author = "Al" });
        t.True("store: another photo replaces it, under another name, so the page notices", again.PathOf("amy") is { } second && second != first && !File.Exists(first) && again.CreditOf("amy")!.Author == "Al");
        again.Remove("amy");
        t.True("store: back to album art, the file gone", new ArtistPhotoStore(folder).PathOf("amy") is null && again.PathOf("amy") is null && Directory.GetFiles(folder).Single().EndsWith(ArtistPhotoStore.IndexName));
        File.WriteAllBytes(Path.Combine(folder, "old.jpg"), Jpeg);
        File.WriteAllText(Path.Combine(folder, ArtistPhotoStore.IndexName), """{"bo":{"File":"old.jpg","Date":"2026-12-16T15:20:16Z","Author":"X","License":"Y","Page":"","UseAlbumArt":false}}""");
        t.True("store: a photo that was looked up by itself (an early version) isn't shown", new ArtistPhotoStore(folder).PathOf("bo") is null);
        File.WriteAllText(Path.Combine(folder, ArtistPhotoStore.IndexName), "{ damaged");
        t.True("store: a damaged index starts afresh", new ArtistPhotoStore(folder).PathOf("bo") is null);
        t.True("store: nothing half-written is left", !Directory.EnumerateFiles(folder, "*.tmp").Any());
    }

    /// <summary>Finds what it is told to, and notes what was asked.</summary>
    private sealed class FakeSearch : IArtistPhotoSearch
    {
        public readonly List<ArtistPhotoQuestion> Asked = [];
        public List<ArtistPhoto> Found = [Photo, Photo with { Bytes = [.. Jpeg, 9], Author = "Al", Title = "B" }];
        public bool Complete = true;
        public Exception? Throw;
        public TaskCompletionSource? Pending;
        public Action<ArtistPhoto>? Late;

        public async Task<bool> SearchAsync(ArtistPhotoQuestion question, Action<ArtistPhoto> found, CancellationToken ct)
        {
            Asked.Add(question);
            Late = found;
            var complete = Complete;
            if (Throw is not null) throw Throw;
            foreach (var photo in Found) found(photo);
            if (Pending is { } pending) await pending.Task;
            return complete;
        }
    }

    private static async Task Window(Check t)
    {
        var search = new FakeSearch();
        using var w = new ArtistPhotoViewModel(search, new FakeUi(), new ArtistPhotoQuestion("", ["Solo"]));
        await w.SearchAsync();
        t.True("photo window: without a name it asks for one", search.Asked.Count == 0 && w.Status == ArtistPhotoViewModel.AskForName && !w.SearchCommand.CanExecute(null));
        w.Artist = " Amy ";
        search.Pending = new();
        var first = w.SearchAsync();
        for (var i = 0; i < 400 && w.Photos.Count < 2; i++) await Task.Delay(5);
        t.True("photo window: photos show while it still searches", w is { IsSearching: true, Status: ArtistPhotoViewModel.Searching, Photos.Count: 2, CanUse: false } && search.Asked[0] is { Artist: "Amy", Albums: ["Solo"] });
        var (late, hold) = (search.Late!, search.Pending);
        w.Selected = w.Photos[0];
        (search.Pending, search.Found, search.Complete) = (null, [Photo with { Title = "C" }], false);
        await w.SearchAsync();
        late(Photo with { Title = "Late" });
        hold.SetResult();
        await first;
        t.True("photo window: a new search replaces the old one's photos, even late ones", w is { IsSearching: false, CanUse: false } && w.Photos.Single().Title == "C" && w.Status == "1 photo found." + ArtistPhotoViewModel.SomeMissing, w.Status);
        (search.Found, search.Complete) = ([], true);
        await w.SearchAsync();
        t.Equal("photo window: nothing found", ArtistPhotoViewModel.NoneFound, w.Status);

        var ui = new FakeUi();
        using var own = new ArtistPhotoViewModel(search, ui, new ArtistPhotoQuestion("Amy", []));
        (search.Found, search.Complete) = ([Photo], true);
        await own.SearchAsync();
        own.FromFileCommand.Execute(null);
        await own.FileRead;
        t.True("photo window: from file, cancelled: nothing changes", own is { Photos.Count: 1, CanUse: false } && ui.Errors.Count == 0);
        ui.PictureAnswer = @"C:\Pictures\amy live.webp";
        own.FromFileCommand.Execute(null);
        await own.FileRead;
        t.True("photo window: a file that isn't a picture is said so", own is { Photos.Count: 1, CanUse: false } && ui.Errors.Count == 1);
        ui.PictureBytes = [.. Jpeg, 7];
        own.FromFileCommand.Execute(null);
        await own.FileRead;
        t.True("photo window: a picture of one's own comes first, selected", own is { Photos.Count: 2, CanUse: true } && own.Selected == own.Photos[0] && own.Selected is { Title: "amy live", IsOwn: true, Credit: "From this PC" });
        await own.SearchAsync();
        t.True("photo window: … and stays in a new search, uncounted", own.Photos.Count == 2 && own.Selected is { IsOwn: true } && own.Status == "1 photo found.", own.Status);

        search.Throw = new InvalidOperationException("odd");
        await w.SearchAsync();
        t.True("photo window: something unforeseen ends the search", w is { IsSearching: false, Status: ArtistPhotoViewModel.NoAnswer });
    }

    private static async Task InViewModel(Check t, string folder)
    {
        using var rig = new LibraryViewsTests.Rig([LibraryViewsTests.Song(0, "Amy", "Solo", 1), LibraryViewsTests.Song(0, "Bo", "Duo", 1), LibraryViewsTests.Song(0, "Various Artists", "Mix", 1)]);
        var vm = rig.Vm;
        var search = new FakeSearch();
        vm.AttachArtistPhotos(search, new ArtistPhotoStore(folder), (_, _) => { });
        await rig.Show(SourceKind.Artists);
        LibraryTile Tile(string name) => vm.ArtistsPage.Tiles.Single(a => a.Title == name);
        async Task Choose(string name, Func<ArtistPhotoViewModel, bool> answer)
        {
            rig.Ui.OnArtistPhotos = answer;
            vm.ChooseArtistPhotoCommand.Execute(Tile(name));
            await vm.PhotoChange;
        }
        // The search runs in the background and the fake window has no dispatcher, so wait for what it found.
        static bool Pick(ArtistPhotoViewModel w, int n)
        {
            for (var i = 0; i < 400 && w.IsSearching; i++) Thread.Sleep(5);
            w.Selected = w.Photos[n];
            return true;
        }

        t.True("photos: album art by default, and nothing is looked up by itself", vm.ArtistsPage.Tiles.All(a => a.Photo is null && !vm.HasChosenPhoto(a)) && search.Asked.Count == 0);
        t.True("photos: one can be chosen for an artist, not for Various Artists or an album", vm.CanChoosePhoto(Tile("Amy")) && !vm.ArtistsPage.Tiles.Any(a => a.Title == "Various Artists" && vm.CanChoosePhoto(a)) && !vm.CanChoosePhoto(Tile("Amy").AlbumTiles[0]));
        await Choose("Amy", w => { Pick(w, 1); return false; });
        t.True("photos: Cancel changes nothing", Tile("Amy").Photo is null && search.Asked.Single() is { Artist: "Amy", Albums: ["Solo"] });
        await Choose("Amy", w => Pick(w, 1));
        var first = Tile("Amy").Photo;
        t.True("photos: the chosen one shows, on that artist only", first is not null && File.ReadAllBytes(first).Length == Jpeg.Length + 1 && vm.HasChosenPhoto(Tile("Amy")) && Tile("Bo").Photo is null);
        vm.PhotoCreditCommand.Execute(Tile("Amy"));
        t.True("photos: the credit names author and licence", rig.Ui.PhotoCredits.Single() is var c && c.Message.Contains("Al") && c.Message.Contains("CC BY 4.0") && c.Page.StartsWith("https://commons.wikimedia.org/"));
        await Choose("Amy", w => Pick(w, 0));
        t.True("photos: another one can be chosen", Tile("Amy").Photo is { } second && second != first && File.ReadAllBytes(second).Length == Jpeg.Length);
        vm.Refresh();
        await vm.WhenRefreshed;
        t.True("photos: it stays after a refresh", Tile("Amy").Photo is not null);
        t.True("photos: one from Commons has a credit to show", vm.HasPhotoCredit(Tile("Amy")));
        (rig.Ui.PictureAnswer, rig.Ui.PictureBytes) = (@"C:\Pictures\me.jpg", [.. Jpeg, 5, 6]);
        await Choose("Amy", w =>
        {
            w.FromFileCommand.Execute(null);
            for (var i = 0; i < 400 && w.Selected is null; i++) Thread.Sleep(5);
            return true;
        });
        t.True("photos: one's own picture shows, without a credit", Tile("Amy").Photo is { } mine && File.ReadAllBytes(mine).Length == Jpeg.Length + 2 && vm.HasChosenPhoto(Tile("Amy")) && !vm.HasPhotoCredit(Tile("Amy")));
        vm.UseAlbumArtCommand.Execute(Tile("Amy"));
        await vm.PhotoChange;
        t.True("photos: back to album art", Tile("Amy").Photo is null && !vm.HasChosenPhoto(Tile("Amy")));
        vm.Refresh();
        await vm.WhenRefreshed;
        t.True("photos: … also after a refresh", Tile("Amy").Photo is null);
    }
}
