namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// The front cover (500 px) of a MusicBrainz release from the Cover Art Archive:
/// <c>https://coverartarchive.org/release/{mbid}/front-500</c>, or, when that edition has none, the one the archive chose
/// for the album: <c>…/release-group/{mbid}/front-500</c>. Only those ids are sent, and only when they are
/// real ids (GUIDs). 404, offline, a timeout or an answer that isn't a JPEG/PNG picture → null, never an exception
/// (only the caller's own cancel throws). Requests are at least a second apart.
/// </summary>
public sealed class CoverArtClient(HttpMessageHandler handler, LookupOptions? options = null) : ICoverLookup, IDisposable
{
    public const string Root = "https://coverartarchive.org/release/";
    public const string AlbumRoot = "https://coverartarchive.org/release-group/";
    private readonly LookupHttp _http = new(handler, options);

    public async Task<byte[]?> FrontCoverAsync(string releaseId, CancellationToken ct, string? releaseGroupId = null)
    {
        var (own, offline) = await GetAsync(Root, releaseId, ct).ConfigureAwait(false);
        if (own is not null || offline) return own;
        return (await GetAsync(AlbumRoot, releaseGroupId, ct).ConfigureAwait(false)).Picture;
    }

    private async Task<(byte[]? Picture, bool Offline)> GetAsync(string root, string? mbid, CancellationToken ct)
    {
        if (!Guid.TryParseExact(mbid, "D", out var id)) return (null, false);
        var response = await _http.GetAsync($"{root}{id:D}/front-500", "image/*", ct).ConfigureAwait(false);
        return (response.Ok && IsPicture(response.Body!) ? response.Body : null, response.Offline);
    }

    /// <summary>JPEG (FF D8 FF) or PNG (89 'PNG').</summary>
    internal static bool IsPicture(byte[] b) =>
        b.Length >= 4 && ((b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) || (b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G'));

    public void Dispose() => _http.Dispose();
}
