namespace Wheelhouse.Presentation.Cd;

/// <summary>Finds a release's front cover (the Cover Art Archive in the app). Null = no cover, or it couldn't ask;
/// never throws for network trouble.</summary>
public interface ICoverLookup
{
    /// <param name="releaseGroupId">The album the release is an edition of: when the release has no cover itself, the cover
    /// of another edition is used. Null = only the release's own.</param>
    Task<byte[]?> FrontCoverAsync(string releaseId, CancellationToken ct, string? releaseGroupId = null);
}
