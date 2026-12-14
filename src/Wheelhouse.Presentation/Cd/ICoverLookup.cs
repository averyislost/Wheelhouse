namespace Wheelhouse.Presentation.Cd;

/// <summary>Finds a release's front cover (the Cover Art Archive in the app). Null = no cover, or it couldn't ask;
/// never throws for network trouble.</summary>
public interface ICoverLookup
{
    Task<byte[]?> FrontCoverAsync(string releaseId, CancellationToken ct);
}
