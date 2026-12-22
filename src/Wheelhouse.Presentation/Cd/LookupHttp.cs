using System.Net;

namespace Wheelhouse.Presentation.Cd;

/// <summary>Settings shared by the look-up clients. The clock and delay are seams for the tests (a fake clock checks
/// the 1-second spacing without waiting).</summary>
public sealed class LookupOptions
{
    /// <summary>A request (answer included) that takes longer than this counts as offline.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Requests to one service are at least this far apart (MusicBrainz asks for at most one a second).</summary>
    public TimeSpan Spacing { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>How often a service that says it is busy (503 or 429) is asked again. MusicBrainz often is, for a second.</summary>
    public int BusyRetries { get; init; } = 4;
    /// <summary>The longest wait before that, whatever the service asks for.</summary>
    public TimeSpan MaxBusyWait { get; init; } = TimeSpan.FromSeconds(3);
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
    /// <summary>The version in the User-Agent; the app's own by default.</summary>
    public string Version { get; init; } = AppVersion;

    /// <summary>Wheelhouse's own page: where a service can reach the people behind the app. MusicBrainz asks every app for one.</summary>
    public const string ProjectPage = "https://github.com/averyislost/Wheelhouse";

    public static string AppVersion => typeof(LookupOptions).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
}

/// <summary>What came back: the status and body, or <see cref="Offline"/> when there was no answer (network error,
/// timeout, answer too large).</summary>
internal sealed record LookupResponse(HttpStatusCode? Status, byte[]? Body, TimeSpan? RetryAfter = null)
{
    public bool Busy => Status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests;
    public bool Offline => Status is null;
    public bool Ok => Status == HttpStatusCode.OK && Body is not null;
    public bool NotFound => Status == HttpStatusCode.NotFound;
}

/// <summary>
/// The one way the look-ups reach the network: GET only, the User-Agent <c>Wheelhouse/&lt;version&gt; (the
/// project's page)</c> and nothing about the person using it (no email, no cookies), requests spaced at least
/// <see cref="LookupOptions.Spacing"/> apart, a timeout per request, and answers capped at 16 MB. A busy
/// service is asked again a few times. Network trouble is
/// an <see cref="LookupResponse.Offline"/> response; only the caller's own cancel throws.
/// </summary>
internal sealed class LookupHttp : IDisposable
{
    private const int MaxBody = 16 * 1024 * 1024;
    private readonly HttpClient _client;
    private readonly LookupOptions _options;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTimeOffset? _last;

    public LookupHttp(HttpMessageHandler handler, LookupOptions? options)
    {
        _options = options ?? new LookupOptions();
        // The handler belongs to the caller (the app shares one); the timeout is ours, per request.
        _client = new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    public string UserAgent => $"Wheelhouse/{_options.Version} ({LookupOptions.ProjectPage})";

    public async Task<LookupResponse> GetAsync(string url, string? accept, CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var retry = 0; ; retry++)
            {
                var response = await AskAsync(url, accept, ct).ConfigureAwait(false);
                if (!response.Busy || retry >= _options.BusyRetries) return response;
                // As long as it asks for (within reason); the next request keeps the usual spacing anyway.
                var wait = response.RetryAfter ?? TimeSpan.Zero;
                if (wait > _options.MaxBusyWait) wait = _options.MaxBusyWait;
                if (wait > TimeSpan.Zero) await _options.Delay(wait, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>One request, once its turn has come.</summary>
    private async Task<LookupResponse> AskAsync(string url, string? accept, CancellationToken ct)
    {
        if (_last is { } last)
        {
            var wait = last + _options.Spacing - _options.Now();
            if (wait > _options.Spacing) wait = _options.Spacing;   // the PC's clock was set back
            if (wait > TimeSpan.Zero) await _options.Delay(wait, ct).ConfigureAwait(false);
        }
        _last = _options.Now();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (accept is not null) request.Headers.TryAddWithoutValidation("Accept", accept);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return new LookupResponse(response.StatusCode, null, response.Headers.RetryAfter?.Delta);
            if (response.Content.Headers.ContentLength > MaxBody) return new LookupResponse(null, null);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var body = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (body.Length + n > MaxBody) return new LookupResponse(null, null);
                body.Write(buffer, 0, n);
            }
            return new LookupResponse(response.StatusCode, body.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new LookupResponse(null, null);   // our timeout, not the caller's cancel
        }
        catch (HttpRequestException)
        {
            return new LookupResponse(null, null);
        }
        catch (IOException)
        {
            return new LookupResponse(null, null);
        }
    }

    public void Dispose()
    {
        _client.Dispose();
        _turn.Dispose();
    }
}
