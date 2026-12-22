using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

public enum CtdbLookupStatus
{
    /// <summary>The CUETools Database knows the disc: <see cref="CtdbLookupResult.Response"/> has its entries.</summary>
    Found,
    /// <summary>It answered that it doesn't know the disc, or has no checksums per song for it.</summary>
    NotInDatabase,
    /// <summary>Offline, a timeout, a server error or an answer that can't be read.</summary>
    Unavailable,
}

public sealed record CtdbLookupResult(CtdbLookupStatus Status, CtdbResponse? Response = null);

/// <summary>Asks the CUETools Database about a disc. Never throws for network trouble; only the caller's own cancel throws.</summary>
public interface ICtdbLookup
{
    Task<CtdbLookupResult> LookupAsync(CdToc toc, CancellationToken ct);
}
