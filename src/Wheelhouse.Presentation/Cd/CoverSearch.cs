namespace Wheelhouse.Presentation.Cd;

/// <summary>A front cover that was found (JPEG or PNG, up to 500 px) and which edition it is from.</summary>
public sealed record CoverFound(byte[] Picture, string Label);

/// <summary>What to look for. <paramref name="ReleaseGroupId"/>: the album on MusicBrainz, when the CD's look-up already
/// found it; its covers come first.</summary>
public sealed record CoverQuestion(string Artist, string Album, string? ReleaseGroupId = null);

/// <summary>Finds covers to choose from, for an artist and album the person asked about.</summary>
public interface ICoverSearch
{
    /// <summary>Hands each cover to <paramref name="found"/> as it arrives (on any thread). False = something couldn't be
    /// asked or downloaded, so there may be more. Only the caller's own cancel throws.</summary>
    Task<bool> SearchAsync(CoverQuestion question, Action<CoverFound> found, CancellationToken ct);
}

/// <summary>
/// "Look Up Cover…": albums with that name on MusicBrainz, and the front cover of each of their editions from the Cover Art
/// Archive. The artist and album are sent to MusicBrainz; this runs only when the person asks for it. It shares the app's
/// clients, so it keeps to their one request a second.
/// </summary>
public sealed class CoverSearch(MusicBrainzClient musicBrainz, ICoverLookup covers) : ICoverSearch
{
    internal const int MaxAlbums = 5, MaxCovers = 24;

    public async Task<bool> SearchAsync(CoverQuestion question, Action<CoverFound> found, CancellationToken ct)
    {
        var shown = new List<byte[]>();
        var complete = true;
        if (question.ReleaseGroupId is { Length: > 0 } known) await AlbumAsync(known).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(question.Album)) return complete;

        if (await musicBrainz.FindAlbumsAsync(question.Artist, question.Album, ct).ConfigureAwait(false) is not { } albums) return false;
        foreach (var album in albums.Where(a => a != question.ReleaseGroupId).Take(MaxAlbums)) await AlbumAsync(album).ConfigureAwait(false);
        return complete;

        async Task AlbumAsync(string album)
        {
            if (shown.Count >= MaxCovers) return;
            if (await musicBrainz.EditionsWithCoverAsync(album, ct).ConfigureAwait(false) is not { } editions)
            {
                complete = false;
                return;
            }
            foreach (var edition in editions)
            {
                if (shown.Count >= MaxCovers) return;
                var picture = await covers.FrontCoverAsync(edition.ReleaseId, ct).ConfigureAwait(false);
                if (picture is null) complete = false;   // MusicBrainz says there is one
                else if (!shown.Any(s => s.AsSpan().SequenceEqual(picture)))
                {
                    shown.Add(picture);
                    found(new CoverFound(picture, edition.Label));
                }
            }
        }
    }
}
