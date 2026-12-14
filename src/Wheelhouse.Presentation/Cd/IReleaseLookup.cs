using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

/// <summary>What a name look-up found. <see cref="Offline"/> = it couldn't ask (no network, timeout, server busy), so
/// "no releases" means "unknown" rather than "not in the database".</summary>
public sealed record ReleaseLookupResult(IReadOnlyList<ReleaseChoice> Releases, bool Offline)
{
    public static ReleaseLookupResult NotFound { get; } = new([], false);
    public static ReleaseLookupResult Unavailable { get; } = new([], true);
}

/// <summary>Finds a CD's names from its TOC (MusicBrainz in the app; a fake in the tests). Never throws for network
/// trouble; only the caller's own cancel throws.</summary>
public interface IReleaseLookup
{
    Task<ReleaseLookupResult> LookupAsync(CdToc toc, CancellationToken ct);
}
