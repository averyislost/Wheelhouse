using System.Net;
using System.Text;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Podcasts;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using Wheelhouse.Presentation.ViewModels.Podcasts;

namespace Wheelhouse.SelfTest;

/// <summary>Podcasts: reading feeds, the directory, downloads, the saved subscriptions and the page. No network: fakes only.</summary>
public static class PodcastTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("podcasts:");
        Feeds(t);
        Merging(t);
        await Online(t);
        Store(t);
        await Library(t);
        await Page(t);
        await Window(t);
    }

    private const string Feed = "https://example.test/show/feed.xml";

    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE rss [ <!ENTITY x SYSTEM "file:///C:/Windows/win.ini"> ]>
        <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:content="http://purl.org/rss/1.0/modules/content/">
        <channel>
          <title> The  Show </title><description><![CDATA[<p>About &amp; more</p><p>Second<br/>line</p>]]></description>
          <itunes:author>Ann</itunes:author><itunes:image href="/cover.jpg"/>
          <item><title>Old</title><guid>g1</guid><pubDate>Mon, 02 Jun 2025 08:00:00 GMT</pubDate><enclosure url="https://cdn.test/1.mp3?x=1&amp;y=2" type="audio/mpeg" length="1000"/><itunes:duration>1:02:03</itunes:duration></item>
          <item><title>New</title><guid isPermaLink="false">g2</guid><pubDate>Wrong, 09 Jun 2025 08:00:00 -0400</pubDate><enclosure url="2.m4a" type="audio/x-m4a" length="oops"/><itunes:duration>95</itunes:duration><itunes:season>2</itunes:season><itunes:episode>5</itunes:episode></item>
          <item><title>Only text</title><guid>g3</guid></item>
          <item><title>Twice</title><guid>g2</guid><enclosure url="https://cdn.test/2b.mp3" type="audio/mpeg"/></item>
          <item><guid></guid><enclosure url="https://cdn.test/4.mp3"/></item>
          <item><title>Bad link</title><enclosure url="file:///C:/secret.mp3" type="audio/mpeg"/></item>
        </channel></rss>
        """;

    private static void Feeds(Check t)
    {
        var show = PodcastFeed.Parse(Encoding.UTF8.GetBytes(Xml), Feed)!;
        t.Equal("feed: the show", "The Show|Ann|https://example.test/cover.jpg", $"{show.Title}|{show.Author}|{show.ImageUrl}");
        t.Equal("feed: its description as plain text", "About & more\nSecond\nline", show.Description);
        t.Equal("feed: episodes with audio, once each, newest first", "New,Old,Untitled Episode", string.Join(",", show.Episodes.Select(e => e.Title)));
        var (fresh, old) = (show.Episodes[0], show.Episodes[1]);
        t.True("feed: a relative address, a wrong weekday, a time zone", fresh.AudioUrl == "https://example.test/show/2.m4a" && fresh.PublishedUtc == new DateTime(2025, 6, 9, 12, 0, 0, DateTimeKind.Utc));
        t.True("feed: numbers", fresh is { Season: 2, Number: 5, DurationMs: 95_000, Bytes: 0 } && old is { DurationMs: 3_723_000, Bytes: 1000 } && old.AudioUrl == "https://cdn.test/1.mp3?x=1&y=2");
        t.Equal("feed: without an id its audio address is the id", "https://cdn.test/4.mp3", show.Episodes[2].Guid);
        t.True("feed: a web page or damaged XML isn't one", PodcastFeed.Parse("<html><body>Hi</body></html>"u8.ToArray(), Feed) is null && PodcastFeed.Parse("<rss><chan"u8.ToArray(), Feed) is null && PodcastFeed.Parse([], Feed) is null);
        t.True("feed: durations", PodcastFeed.Duration("62:03") == 3_723_000 && PodcastFeed.Duration("") == 0 && PodcastFeed.Duration("an hour") == 0 && PodcastFeed.Duration("-5") == 0);
        t.True("feed: dates", PodcastFeed.Date("3 Jun 2025 09:05:00 EST") == new DateTime(2025, 6, 3, 14, 5, 0) && PodcastFeed.Date("2025-06-03T09:05:00Z") == new DateTime(2025, 6, 3, 9, 5, 0) && PodcastFeed.Date("soon") is null);
        t.True("feed: typed addresses", PodcastFeed.FeedAddress(" example.test/rss ") == "https://example.test/rss" && PodcastFeed.FeedAddress("feed://a.test/x") == "https://a.test/x" && PodcastFeed.FeedAddress("feed:https://a.test/x") == "https://a.test/x"
            && PodcastFeed.FeedAddress("two words.com") is null && PodcastFeed.FeedAddress("file:///C:/x") is null && PodcastFeed.FeedAddress("javascript:alert(1)") is null);
    }

    private static PodcastEpisode E(string guid, int day, string type = "audio/wav") => new()
    {
        Guid = guid, Title = "Episode " + guid, PublishedUtc = new DateTime(2025, 6, day, 12, 0, 0, DateTimeKind.Utc), AudioUrl = $"https://cdn.test/{guid}.wav", AudioType = type, Description = "About " + guid,
    };

    private static PodcastShow Show(string feed, params PodcastEpisode[] episodes) => new() { Feed = feed, Title = "Show: One", Author = "Ann", ImageUrl = "https://cdn.test/c.jpg", Episodes = episodes.ToList() };

    private static void Merging(Check t)
    {
        var show = Show(Feed, E("c", 3), E("b", 2), E("a", 1));
        show.Episodes[1].Played = true;
        var fresh = PodcastFeed.Merge(show, Show(Feed, E("e", 5), E("b", 2), E("before", 1), E("c", 3)), e => e.Guid == "a");
        t.Equal("merge: only episodes newer than any known are new", "e", string.Join(",", fresh.Select(e => e.Guid)));
        t.Equal("merge: what the feed dropped goes, unless it is downloaded", "e,c,b,before,a", string.Join(",", show.Episodes.Select(e => e.Guid)));
        t.True("merge: heard stays heard", show.Episodes.Single(e => e.Guid == "b").Played);
        t.True("merge: an empty show", PodcastFeed.Merge(Show(Feed), Show(Feed, E("a", 1)), _ => false).Count == 1);
    }

    private static async Task Online(Check t)
    {
        var http = new CdLookupTests.FakeHttp();
        using var client = new PodcastClient(http, new LookupOptions { Spacing = TimeSpan.Zero, BusyRetries = 0 }, stall: TimeSpan.FromMilliseconds(300));
        http.Respond = (_, _) => Task.FromResult(CdLookupTests.FakeHttp.Json("""
            { "resultCount": 4, "results": [
              { "collectionName": "One", "artistName": "Ann", "feedUrl": "https://a.test/1", "artworkUrl100": "https://a.test/1.jpg", "trackCount": 12, "primaryGenreName": "News" },
              { "collectionName": "No feed" }, { "collectionName": "One again", "feedUrl": "https://a.test/1" }, { "feedUrl": "ftp://a.test/2" } ] }
            """));
        var found = await client.SearchAsync(" one & two ", default);
        t.True("search: shows with a feed, once each", found.Count == 1 && found[0] is { Title: "One", Author: "Ann", EpisodeCount: 12, Genre: "News", Feed: "https://a.test/1" });
        t.True("search: only the words are sent", http.Requests.Single() is var r && r.Url == "https://itunes.apple.com/search?media=podcast&limit=50&term=one%20%26%20two" && !r.HasCookie
            && System.Text.RegularExpressions.Regex.IsMatch(r.UserAgent, @"^Wheelhouse/[\d.]+ \(https://github\.com/averyislost/Wheelhouse\)$"));

        async Task<string> Fails(Func<Task> work)
        {
            try { await work(); return ""; }
            catch (PodcastException e) { return e.Message; }
        }
        http.Respond = (_, _) => throw new HttpRequestException();
        t.True("search: offline says so", (await Fails(() => client.SearchAsync("x", default))).Contains("internet connection"));
        http.Respond = (_, _) => Task.FromResult(CdLookupTests.FakeHttp.Bytes("<html/>"u8.ToArray()));
        t.True("feed: a web page is explained", (await Fails(() => client.ReadFeedAsync(Feed, default))).Contains("isn't a podcast feed"));
        http.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        t.True("feed: refused is explained", (await Fails(() => client.ReadFeedAsync(Feed, default))).Contains("subscription"));

        var path = Path.Combine(Path.GetTempPath(), "wheelhouse-pod-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            http.Respond = (_, _) => Task.FromResult(CdLookupTests.FakeHttp.Bytes(new byte[200_000]));
            long done = 0, total = 0;
            await client.DownloadAsync("https://cdn.test/1.mp3", path, (d, all) => (done, total) = (d, all), default);
            t.True("download: the whole file, with progress", new FileInfo(path).Length == 200_000 && done == 200_000 && total == 200_000);
            http.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>", Encoding.UTF8, "text/html") });
            t.True("download: a web page isn't an episode", (await Fails(() => client.DownloadAsync("https://cdn.test/1.mp3", path, null, default))).Contains("web page"));
            http.Respond = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; };
            t.True("download: one that hangs gives up", (await Fails(() => client.DownloadAsync("https://cdn.test/1.mp3", path, null, default))).Contains("stopped"));
        }
        finally { File.Delete(path); }

        t.Equal("file names: safe for Windows", "Q- What- _CON|_CON|Episode|aux files", string.Join("|",
            PodcastLibrary.FileName("Q: What? _CON", "Episode").Replace("What _CON", "What- _CON"), PodcastLibrary.FileName("CON", "Episode"), PodcastLibrary.FileName("...", "Episode"), PodcastLibrary.FileName("aux files", "Episode")));
        string? Ext(string url, string type) => PodcastLibrary.ExtensionOf(new PodcastEpisode { AudioUrl = url, AudioType = type });
        t.Equal("file endings", ".mp3,.m4a,.m4a,.mp3,-,-", string.Join(",", Ext("https://a/x.mp3?k=.exe", "audio/mpeg"), Ext("https://a/x", "audio/x-m4a"), Ext("https://a/x.mp4", "audio/mp4"), Ext("https://a/x.exe", "audio/mpeg"),
            Ext("https://a/x.mp4", "video/mp4") ?? "-", Ext("https://a/x.mov", "") ?? "-"));
    }

    private static void Store(Check t)
    {
        using var temp = new Temp();
        var store = new PodcastStore(temp.Folder);
        t.True("store: nothing yet", store.Load().Shows.Count == 0 && store.CanSave);
        store.Save(new PodcastData { Shows = [Show(Feed, E("a", 1))] });
        store.Save(new PodcastData { Shows = [Show(Feed, E("b", 2), E("a", 1))] });
        t.Equal("store: kept", 2, new PodcastStore(temp.Folder).Load().Shows[0].Episodes.Count);
        File.WriteAllText(store.FilePath, "{ broken");
        t.Equal("store: a damaged file falls back to the one before", 1, new PodcastStore(temp.Folder).Load().Shows[0].Episodes.Count);
        foreach (var f in Directory.GetFiles(temp.Folder)) File.WriteAllText(f, "broken");
        var bad = new PodcastStore(temp.Folder);
        bad.Load();
        var refused = false;
        try { bad.Save(new PodcastData()); } catch (IOException) { refused = true; }
        t.True("store: unreadable files are never written over", refused && File.ReadAllText(store.FilePath) == "broken");
    }

    private sealed class Temp : IDisposable
    {
        public string Folder { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-podcasts-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        public void Dispose() => Directory.Delete(Folder, true);
    }

    /// <summary>Feeds and episodes from memory. An episode is a second of real (silent) WAV sound.</summary>
    private sealed class FakeClient : IPodcastClient
    {
        public readonly Dictionary<string, PodcastShow> Feeds = new();
        public readonly List<string> Asked = new();
        public Func<string, CancellationToken, Task>? OnDownload;
        public byte[] Audio = Wav();

        public Task<IReadOnlyList<PodcastFound>> SearchAsync(string words, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PodcastFound>>(Feeds.Values.Select(s => new PodcastFound(s.Feed, s.Title, s.Author, "", s.Episodes.Count, null)).ToList());

        public Task<PodcastShow> ReadFeedAsync(string feed, CancellationToken ct)
        {
            lock (Asked) Asked.Add(feed);
            return Feeds.TryGetValue(feed, out var s) ? Task.FromResult(Show(feed, s.Episodes.Select(e => E(e.Guid, e.PublishedUtc!.Value.Day, e.AudioType)).ToArray())) : throw new PodcastException("gone");
        }

        public Task<byte[]?> PictureAsync(string url, CancellationToken ct) => Task.FromResult<byte[]?>([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]);

        public async Task DownloadAsync(string url, string path, Action<long, long>? progress, CancellationToken ct)
        {
            await File.WriteAllBytesAsync(path, Audio, ct);
            progress?.Invoke(1, 2);
            if (OnDownload is { } act) await act(url, ct);
        }

        public static byte[] Wav()
        {
            const int rate = 8000;
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write("RIFF"u8); w.Write(36 + rate * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(rate * 2); w.Write(new byte[rate * 2]);
            return m.ToArray();
        }
    }

    private sealed class Bench : IDisposable
    {
        private readonly Temp _temp = new();
        public readonly MusicLibrary Library;
        public readonly FakeClient Client = new();
        public PodcastLibrary Podcasts;
        public readonly List<string> Errors = new();
        public string Folder => Path.Combine(_temp.Folder, "episodes");
        public string Data => Path.Combine(_temp.Folder, "data");

        public Bench()
        {
            Library = new MusicLibrary(new LibraryStore(Data));
            Podcasts = Open();
            Client.Feeds[Feed] = Show(Feed, E("c", 3), E("b", 2), E("a", 1));
        }

        public PodcastLibrary Open() => new(Library, new PodcastStore(Data), Client, () => Folder) { FreeSpace = _ => long.MaxValue, OnError = (what, e) => { lock (Errors) Errors.Add(what + ": " + e.Message); } };

        public async Task<Track?> Get(string guid)
        {
            Podcasts.Download(Feed, guid);
            await Podcasts.WhenIdleAsync();
            return Podcasts.Downloaded().GetValueOrDefault((Feed, guid));
        }

        public string[] Files => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*", SearchOption.AllDirectories) : [];

        public void Dispose()
        {
            Podcasts.Dispose();
            Library.Dispose();
            _temp.Dispose();
        }
    }

    private static async Task Library(Check t)
    {
        using var b = new Bench();
        await b.Podcasts.SubscribeAsync(Feed);
        await b.Podcasts.SubscribeAsync(Feed);
        t.True("subscribe: once, saved, with its cover", b.Podcasts.Shows.Count == 1 && b.Open().Shows.Count == 1 && b.Podcasts.CoverOf(Feed) is not null);

        var track = await b.Get("b");
        t.Equal("download: a file in the show's folder", @"Show- One\2025-06-02 Episode b.wav", track is null ? "" : Path.GetRelativePath(b.Folder, track.Path));
        t.True("download: a library entry named by the feed", track is { Kind: MediaKind.Podcast, Title: "Episode b", Album: "Show: One", Artist: "Ann", Year: 2025, Episode.Description: "About b", DurationMs: > 900 });
        t.True("download: it has the show's cover", track is { HasEmbeddedArtwork: true } && b.Errors.Count == 0, string.Join("; ", b.Errors));
        b.Podcasts.Download(Feed, "b");
        t.True("download: not twice", !b.Podcasts.IsDownloading && b.Files.Length == 1);
        var scanned = TagReader.Read(track!.Path);
        b.Library.AddOrUpdateFromScan([scanned]);
        t.True("download: a scan of its folder leaves the names alone", b.Library.GetByPath(track.Path) is { Title: "Episode b", Kind: MediaKind.Podcast });

        b.Client.Audio = "not audio"u8.ToArray();
        await b.Get("c");
        t.True("download: what isn't audio is thrown away and explained", b.Podcasts.DownloadOf(Feed, "c") is { State: EpisodeDownloadState.Failed, Problem.Length: > 0 } && b.Files.Length == 1);
        b.Client.Audio = FakeClient.Wav();
        var begun = new TaskCompletionSource();
        b.Client.OnDownload = async (_, ct) => { begun.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); };
        b.Podcasts.Download(Feed, "c");
        await begun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        b.Podcasts.Download(Feed, "a");
        t.True("download: one at a time", b.Podcasts.DownloadOf(Feed, "a").State == EpisodeDownloadState.Waiting && b.Podcasts.DownloadOf(Feed, "c") is { State: EpisodeDownloadState.Downloading, Percent: 50 });
        b.Podcasts.CancelDownload(Feed, "a");
        b.Podcasts.CancelDownload(Feed, "c");
        await b.Podcasts.WhenIdleAsync();
        t.True("download: cancelled leaves nothing behind", b.Files.Length == 1 && b.Podcasts.DownloadOf(Feed, "c").State == EpisodeDownloadState.None);
        b.Client.OnDownload = null;
        b.Podcasts.FreeSpace = _ => 1000;
        await b.Get("c");
        t.True("download: not on a full disk", b.Podcasts.DownloadOf(Feed, "c").Problem?.Contains("space") == true);
        b.Podcasts.FreeSpace = null;

        b.Client.Feeds[Feed].Episodes.Insert(0, E("d", 4));
        var (count, problems) = await b.Podcasts.CheckAsync();
        t.True("check: counts new episodes, downloads none by itself", count == 1 && problems.Count == 0 && !b.Podcasts.IsDownloading && b.Podcasts.DueForCheck(TimeSpan.Zero, DateTime.UtcNow).Count == 0);
        b.Podcasts.SetDownloadNew(Feed, true);
        foreach (var day in new[] { 5, 6, 7, 8 }) b.Client.Feeds[Feed].Episodes.Insert(0, E("n" + day, day));
        await b.Podcasts.CheckAsync();
        await b.Podcasts.WhenIdleAsync();
        t.Equal("check: downloads new ones when asked to, at most three", "b,n6,n7,n8", string.Join(",", b.Podcasts.Downloaded().Keys.Select(k => k.Guid).Order()));
        t.True("check: due again only after a while", b.Podcasts.DueForCheck(TimeSpan.FromHours(6), DateTime.UtcNow).Count == 0 && b.Podcasts.DueForCheck(TimeSpan.FromHours(6), DateTime.UtcNow.AddHours(7)).Count == 1);

        b.Library.RecordPlay(track.Id);
        b.Podcasts.DeleteDownloads(Feed, ["b"]);
        t.True("delete: the file and entry go, heard stays heard", b.Files.Length == 3 && b.Library.Get(track.Id) is null && b.Podcasts.Shows[0].Episodes.Single(e => e.Guid == "b").Played);
        var again = await b.Get("b");
        t.True("delete: it can be downloaded again, still heard", again is { PlayCount: 1 });
        b.Podcasts.SetPlayed(Feed, ["b"], false);
        t.True("played: can be taken back", b.Library.Get(again!.Id) is { PlayCount: 0 } && !b.Podcasts.Shows[0].Episodes.Single(e => e.Guid == "b").Played);

        b.Client.Feeds.Clear();
        t.True("check: a show that is gone is named, and stays", (await b.Podcasts.CheckAsync()).Problems.Single().Contains("Show: One") && b.Podcasts.Shows[0].Episodes.Count > 0);
        var other = Path.Combine(b.Folder, "Show- One", "mine.txt");
        File.WriteAllText(other, "x");
        b.Podcasts.Unsubscribe(Feed, deleteFiles: true);
        t.True("unsubscribe: its downloads go, other files stay", b.Podcasts.Shows.Count == 0 && b.Library.Count == 0 && b.Files.SequenceEqual([other]) && b.Podcasts.CoverOf(Feed) is null && b.Open().Shows.Count == 0);
    }

    private static async Task Page(Check t)
    {
        using var b = new Bench();
        var (ui, settings) = (new FakeUi(), new AppSettings());
        var played = new List<(IReadOnlyList<Track> List, int Index)>();
        var page = new PodcastsViewModel(b.Podcasts, ui, settings, () => { }, (list, i, _) => played.Add((list, i)), () => { });
        async Task Settle() { await b.Podcasts.WhenIdleAsync(); page.Refresh(""); await page.WhenRefreshedAsync(); }
        await Settle();
        t.True("page: empty", !page.HasShows && page.SelectedShow is null && page.StatusText == "No podcasts yet" && !page.CheckCommand.CanExecute(null));
        ui.OnAddPodcast = w => { w.Text = Feed; w.SearchAsync().GetAwaiter().GetResult(); };
        page.AddCommand.Execute(null);
        await Settle();
        t.True("page: the show added is open", page.SelectedShow is { Title: "Show: One", Picture: not null } && page.Episodes.Count == 3);
        page.Act(page.Episodes[1]);
        await Settle();
        page.Act(page.Episodes[0]);
        await Settle();
        t.True("page: downloaded", page.Episodes[1] is { IsDownloaded: true, ButtonText: "Play", IsPlayed: false } && page.Episodes[2].ButtonText == "Download" && page.SelectedShow!.Badge == "2");
        page.Act(page.Episodes[1]);
        t.True("page: plays it, then the later ones", played.Single() is { Index: 0, List.Count: 2 } p && p.List[1].Title == "Episode c");
        page.Refresh("EPISODE c");
        await page.WhenRefreshedAsync();
        t.True("page: search", page.Episodes.Single().Title == "Episode c" && !page.NoMatches);
        await Settle();
        async Task<string> Shown() { await page.WhenRefreshedAsync(); return string.Join(",", page.Episodes.Select(e => e.Guid)); }
        t.Equal("page: the tabs say how many", "All Episodes (3)|Downloaded (2)", $"{page.AllLabel}|{page.DownloadedLabel}");
        page.EpisodeSearch = " about C ";
        t.Equal("page: its own search looks in the descriptions too", "c", await Shown());
        page.Refresh("zebra");
        t.True("page: the library's search narrows it further", await Shown() == "" && page is { NoMatches: true, NoMatchesText: "No matches" });
        page.EpisodeSearch = "";
        page.Refresh("");
        page.ShowsDownloaded = true;
        t.True("page: only the downloaded ones", await Shown() == "c,b" && page is { ShowsAll: false, AllLabel: "All Episodes (3)" });
        page.EpisodeSearch = "episode c";
        t.Equal("page: … searched as well", "c", await Shown());
        page.EpisodeSearch = "zebra";
        t.True("page: … and says so when none match", await Shown() == "" && page.NoMatchesText == "No matches in the downloaded episodes");
        page.EpisodeSearch = "";
        b.Client.Feeds["https://two.test/feed"] = Show("https://two.test/feed", E("x", 1));
        await b.Podcasts.SubscribeAsync("https://two.test/feed");
        page.Refresh("");
        await Shown();
        page.EpisodeSearch = "episode b";
        await Shown();
        page.SelectedShow = page.Shows.Single(s => s.Feed != Feed);
        t.True("page: another show starts without the search, on the same tab", await Shown() == "" && page is { EpisodeSearch: "", ShowsDownloaded: true, NoMatchesText: "No downloaded episodes of this show" });
        b.Client.Feeds["https://three.test/feed"] = Show("https://three.test/feed", E("y", 1));
        ui.OnAddPodcast = w => { w.Text = "https://three.test/feed"; w.SearchAsync().GetAwaiter().GetResult(); };
        page.AddCommand.Execute(null);
        t.True("page: a show just added opens on all episodes", await Shown() == "y" && page.ShowsAll);
        foreach (var feed in new[] { "https://two.test/feed", "https://three.test/feed" }) b.Podcasts.Unsubscribe(feed, deleteFiles: true);
        await Settle();
        page.SelectedShow = page.Shows.Single();
        await Settle();
        t.Equal("page: the menu", "Play|Mark as Played|Delete Download…|Show in File Explorer", string.Join("|", page.MenuFor([page.Episodes[1]]).Select(m => m.Text)));
        page.SetPlayed([page.Episodes[1]], true);
        await Settle();
        t.True("page: marked as played", page.Episodes[1].IsPlayed && page.Episodes[1].Detail.EndsWith("Played") && page.SelectedShow!.Badge == "1");
        b.Library.Update([page.Episodes[0].Track!.Id], x => (x.ResumeMs, x.DurationMs, x.PlayCount) = (60_000, 3_660_000, 1));
        await Settle();
        t.True("page: one left half-way isn't played", !page.Episodes[0].IsPlayed && page.Episodes[0].Detail.Contains("1 hr left"));
        ui.ConfirmAnswer = false;
        page.UnsubscribeCommand.Execute(null);
        t.True("page: unsubscribing asks first", b.Podcasts.Shows.Count == 1 && ui.Confirms[^1].Message.Contains("2 downloaded episodes"));
        ui.PickFolderAnswer = @"C:\made-up";
        page.ChooseFolderCommand.Execute(null);
        t.True("page: another folder", settings.PodcastFolder == @"C:\made-up" && page.FolderText.Contains(@"C:\made-up"));
    }

    private static async Task Window(Check t)
    {
        using var b = new Bench();
        b.Client.Feeds["https://other.test/none"] = Show("https://other.test/none");
        using var w = new AddPodcastViewModel(b.Podcasts, new FakeUi());
        t.True("add: nothing typed", !w.SearchCommand.CanExecute(null) && w.ButtonText == "Search");
        w.Text = "show";
        await w.SearchAsync();
        t.True("add: found, not subscribed yet", w.Results.Count == 2 && w.Results.All(r => r.CanSubscribe) && w.Status == "2 shows found." && b.Client.Asked.Count == 0);
        await w.SubscribeAsync(w.Results[0]);
        t.True("add: subscribed", w.Results[0] is { IsSubscribed: true, ButtonText: "Subscribed" } && w.LastAdded == Feed && b.Podcasts.IsSubscribed(Feed));
        await w.SubscribeAsync(w.Results[1]);
        t.True("add: a feed without audio is refused with its reason", w.Results[1].CanSubscribe && w.Status.Contains("no episodes"));
        w.Text = "https://nowhere.test/feed";
        t.Equal("add: an address is subscribed to", "Subscribe", w.ButtonText);
        await w.SearchAsync();
        t.Equal("add: … or says why not", "gone", w.Status);
    }
}
