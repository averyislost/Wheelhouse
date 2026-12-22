using System.Net;
using System.Text.Json;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.Presentation.Podcasts;

/// <summary>A show found in the directory.</summary>
public sealed record PodcastFound(string Feed, string Title, string Author, string Genre, int EpisodeCount, string? ImageUrl);

/// <summary>Something online didn't work; the message is for the person.</summary>
public sealed class PodcastException(string message) : Exception(message);

/// <summary>Everything podcasts need from the internet. The tests use a fake.</summary>
public interface IPodcastClient
{
    Task<IReadOnlyList<PodcastFound>> SearchAsync(string words, CancellationToken ct);
    Task<PodcastShow> ReadFeedAsync(string feed, CancellationToken ct);
    /// <summary>A picture's bytes, or null when it can't be had.</summary>
    Task<byte[]?> PictureAsync(string url, CancellationToken ct);
    /// <summary>Writes an episode's audio to <paramref name="path"/>; <paramref name="progress"/> gets bytes so far and in all (0 = unknown).</summary>
    Task DownloadAsync(string url, string path, Action<long, long>? progress, CancellationToken ct);
}

/// <summary>
/// The real one. Apple's podcast directory gets the search words and nothing else; a feed, a cover and an episode are asked for
/// at the address the show itself gives. Always the app's plain User-Agent, no cookies, nothing about the person. Addresses are never
/// logged: a paid show's feed address is a private key.
/// </summary>
public sealed class PodcastClient : IPodcastClient, IDisposable
{
    private const string Offline = "There was no answer. Check your internet connection, then try again.";
    private readonly LookupHttp _directory;
    private readonly LookupHttp _feeds;
    private readonly HttpClient _files;
    private readonly HttpMessageHandler _handler;
    private readonly TimeSpan _stall;
    private readonly string _userAgent;

    /// <param name="stall">A download that brings nothing for this long has failed.</param>
    public PodcastClient(HttpMessageHandler? handler = null, LookupOptions? options = null, TimeSpan? stall = null)
    {
        _handler = handler ?? new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.All, MaxAutomaticRedirections = 10 };
        _directory = new LookupHttp(_handler, options);
        // Different servers each time, so no waiting between them; a long show's feed can take a while.
        _feeds = new LookupHttp(_handler, new LookupOptions
        {
            Spacing = TimeSpan.Zero, BusyRetries = 1, Timeout = options?.Timeout ?? TimeSpan.FromSeconds(45),
            Now = options?.Now ?? (() => DateTimeOffset.UtcNow), Delay = options?.Delay ?? Task.Delay,
        });
        _files = new HttpClient(_handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _stall = stall ?? TimeSpan.FromSeconds(45);
        _userAgent = _directory.UserAgent;
    }

    public async Task<IReadOnlyList<PodcastFound>> SearchAsync(string words, CancellationToken ct)
    {
        var answer = await _directory.GetAsync("https://itunes.apple.com/search?media=podcast&limit=50&term=" + Uri.EscapeDataString(words.Trim()), "application/json", ct)
            .ConfigureAwait(false);
        if (answer.Offline) throw new PodcastException(Offline);
        if (!answer.Ok) throw new PodcastException("Apple's podcast directory is busy right now. Try again in a minute.");
        try
        {
            using var json = JsonDocument.Parse(answer.Body!);
            var found = new List<PodcastFound>();
            foreach (var r in json.RootElement.GetProperty("results").EnumerateArray())
            {
                // Some shows are listed without a public feed: they can't be subscribed to.
                if (PodcastFeed.FeedAddress(Text(r, "feedUrl")) is not { } feed || found.Any(f => f.Feed == feed)) continue;
                var count = r.TryGetProperty("trackCount", out var n) && n.TryGetInt32(out var c) ? c : 0;
                found.Add(new PodcastFound(feed, Text(r, "collectionName") ?? Text(r, "trackName") ?? feed, Text(r, "artistName") ?? "", Text(r, "primaryGenreName") ?? "",
                    count, PodcastFeed.FeedAddress(Text(r, "artworkUrl100"))));
            }
            return found;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new PodcastException("Apple's podcast directory gave an answer Wheelhouse doesn't understand. Try again later.");
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    public async Task<PodcastShow> ReadFeedAsync(string feed, CancellationToken ct)
    {
        var answer = await _feeds.GetAsync(feed, "application/rss+xml, application/xml;q=0.9, text/xml;q=0.9, */*;q=0.5", ct).ConfigureAwait(false);
        if (answer.Offline) throw new PodcastException(Offline);
        if (answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new PodcastException("This podcast's server refused. Its feed may need a paid subscription.");
        if (answer.NotFound || answer.Status == HttpStatusCode.Gone) throw new PodcastException("There is no podcast at this address any more.");
        if (!answer.Ok) throw new PodcastException("This podcast's server has a problem right now. Try again later.");
        var body = answer.Body!;
        return await Task.Run(() => PodcastFeed.Parse(body, feed), ct).ConfigureAwait(false)
            ?? throw new PodcastException("This address isn't a podcast feed. A show's web page often has a link called RSS: use that one.");
    }

    public async Task<byte[]?> PictureAsync(string url, CancellationToken ct)
    {
        var answer = await _feeds.GetAsync(url, "image/*", ct).ConfigureAwait(false);
        return answer.Ok ? answer.Body : null;
    }

    public async Task DownloadAsync(string url, string path, Action<long, long>? progress, CancellationToken ct)
    {
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stalled.CancelAfter(_stall);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");   // the length then is the file's own
            using var response = await _files.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stalled.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new PodcastException(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                    ? "The episode isn't on the show's server any more." : "The show's server refused the download. Try again later.");
            var kind = response.Content.Headers.ContentType?.MediaType ?? "";
            if (kind.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) throw new PodcastException("The show's server sent a web page instead of the episode.");
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var from = await response.Content.ReadAsStreamAsync(stalled.Token).ConfigureAwait(false);
            await using var to = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            long done = 0;
            int n;
            while ((n = await from.ReadAsync(buffer, stalled.Token).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, n), stalled.Token).ConfigureAwait(false);
                done += n;
                stalled.CancelAfter(_stall);
                progress?.Invoke(done, total);
            }
            if (done == 0 || (total > 0 && done != total)) throw new PodcastException("The download stopped before the end. Try again.");
            await to.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new PodcastException("The download stopped before the end. Try again."); }
        catch (HttpRequestException) { throw new PodcastException(Offline); }
        catch (HttpIOException) { throw new PodcastException("The download stopped before the end. Try again."); }
    }

    public void Dispose()
    {
        _directory.Dispose();
        _feeds.Dispose();
        _files.Dispose();
        _handler.Dispose();
    }
}
