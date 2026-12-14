using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// AccurateRip's results for a disc: the dBAR file at <see cref="DiscIds.AccurateRipUrl"/> (only the TOC-derived ids
/// are in it). 404 → <see cref="ArLookupStatus.NotInDatabase"/>; offline, a timeout, a server error or a damaged file →
/// <see cref="ArLookupStatus.Unavailable"/>, never an exception (only the caller's own cancel throws). Requests are at
/// least a second apart.
/// </summary>
public sealed class AccurateRipClient(HttpMessageHandler handler, LookupOptions? options = null) : IAccurateRipLookup, IDisposable
{
    private readonly LookupHttp _http = new(handler, options);

    public async Task<ArLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
    {
        var response = await _http.GetAsync(DiscIds.AccurateRipUrl(toc), null, ct).ConfigureAwait(false);
        if (response.NotFound) return new ArLookupResult(ArLookupStatus.NotInDatabase);
        if (!response.Ok) return new ArLookupResult(ArLookupStatus.Unavailable);
        try
        {
            var parsed = AccurateRip.ParseDbar(response.Body!);
            return parsed.Pressings.Count == 0
                ? new ArLookupResult(ArLookupStatus.NotInDatabase)
                : new ArLookupResult(ArLookupStatus.Found, parsed);
        }
        catch (FormatException)
        {
            return new ArLookupResult(ArLookupStatus.Unavailable);
        }
    }

    public void Dispose() => _http.Dispose();
}
