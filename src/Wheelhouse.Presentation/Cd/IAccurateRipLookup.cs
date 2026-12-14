using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

public enum ArLookupStatus
{
    /// <summary>AccurateRip knows the disc: <see cref="ArLookupResult.Response"/> has its pressings.</summary>
    Found,
    /// <summary>AccurateRip answered that it doesn't know the disc (404).</summary>
    NotInDatabase,
    /// <summary>Couldn't ask or couldn't read the answer (offline, timeout, busy, damaged file).</summary>
    Unavailable,
}

public sealed record ArLookupResult(ArLookupStatus Status, DbarResponse? Response = null);

/// <summary>Fetches AccurateRip's results for a disc. Never throws for network trouble; only the caller's own cancel throws.</summary>
public interface IAccurateRipLookup
{
    Task<ArLookupResult> LookupAsync(CdToc toc, CancellationToken ct);
}
