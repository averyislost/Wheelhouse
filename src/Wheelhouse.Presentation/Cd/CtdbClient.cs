using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// The CUETools Database's entries for a disc (<see cref="DiscIds.CtdbUrl"/>: only the disc's table of contents is in it).
/// 404 → <see cref="CtdbLookupStatus.NotInDatabase"/>; offline, a timeout, a server error or a damaged answer →
/// <see cref="CtdbLookupStatus.Unavailable"/>, never an exception (only the caller's own cancel throws). Requests are at
/// least a second apart. Nothing is ever submitted to the database.
/// </summary>
public sealed class CtdbClient(HttpMessageHandler handler, LookupOptions? options = null) : ICtdbLookup, IDisposable
{
    private readonly LookupHttp _http = new(handler, options);

    public async Task<CtdbLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
    {
        var response = await _http.GetAsync(DiscIds.CtdbUrl(toc), null, ct).ConfigureAwait(false);
        if (response.NotFound) return new CtdbLookupResult(CtdbLookupStatus.NotInDatabase);
        if (!response.Ok) return new CtdbLookupResult(CtdbLookupStatus.Unavailable);
        try
        {
            var parsed = Ctdb.Parse(response.Body!, toc);
            return parsed.Entries.Count == 0
                ? new CtdbLookupResult(CtdbLookupStatus.NotInDatabase)
                : new CtdbLookupResult(CtdbLookupStatus.Found, parsed);
        }
        catch (FormatException)
        {
            return new CtdbLookupResult(CtdbLookupStatus.Unavailable);
        }
    }

    public void Dispose() => _http.Dispose();
}
