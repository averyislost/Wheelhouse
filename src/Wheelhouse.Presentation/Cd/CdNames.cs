using Wheelhouse.Cd;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// The names a CD carries itself (<see cref="CdText"/>) as a <see cref="ReleaseChoice"/>, and what MusicBrainz adds to them:
/// CD-Text has no cover, year or genre. Pure.
/// </summary>
public static class CdNames
{
    public const string VariousArtists = "Various Artists";

    /// <summary>The CD's names; what it doesn't say is "". Null when it says nothing about this disc's songs or album.</summary>
    public static ReleaseChoice? From(CdText? text, CdToc toc)
    {
        if (text is null) return null;
        var numbers = toc.AudioTracks.Select(t => t.Number).ToList();
        var artists = numbers.Select(n => text.Track(n)?.Artist ?? "").ToList();
        var different = artists.Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        // Without an album artist, the songs' own: the one they share, or "Various Artists". Only when every song has one.
        var albumArtist = text.Artist.Length > 0 ? text.Artist
            : artists.Contains("") ? "" : different == 1 ? artists[0] : VariousArtists;
        var songs = numbers.Select((n, i) => new ReleaseTrack(n, text.Track(n)?.Title ?? "", artists[i].Length > 0 ? artists[i] : albumArtist)).ToList();
        if (text.Album.Length == 0 && songs.All(s => s.Title.Length == 0)) return null;
        var compilation = different > 1 && albumArtist.StartsWith("Various", StringComparison.OrdinalIgnoreCase);
        return new ReleaseChoice("", text.Album, albumArtist, 0, "", 0, 0, songs, compilation, FromCd: true);
    }

    /// <summary>The album, its artist and every song have a name, so nobody else has to be asked for them.</summary>
    public static bool IsComplete(ReleaseChoice names) =>
        names.Album.Length > 0 && names.AlbumArtist.Length > 0 && names.Tracks.All(t => t.Title.Length > 0);

    /// <summary>The release that is this album, or null. All of <paramref name="releases"/> fit the disc's track lengths, but
    /// that alone can be chance: the album's name must fit too (one may go on, as in "Album (Deluxe)"), or MusicBrainz must
    /// list this very disc.</summary>
    public static ReleaseChoice? Match(ReleaseChoice names, IReadOnlyList<ReleaseChoice> releases)
    {
        var album = Letters(names.Album);
        return (album.Length == 0 ? null : releases.FirstOrDefault(r => Letters(r.Album) == album)
                ?? releases.FirstOrDefault(r => Letters(r.Album) is { Length: > 0 } other
                    && (other.StartsWith(album, StringComparison.Ordinal) || album.StartsWith(other, StringComparison.Ordinal))))
            ?? releases.FirstOrDefault(r => r.DiscId is not null);
    }

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    /// <summary>The CD's names with the release's year, genre, disc number and ids.</summary>
    public static ReleaseChoice WithDetails(ReleaseChoice names, ReleaseChoice release) => release with
    {
        Album = names.Album,
        AlbumArtist = names.AlbumArtist,
        Compilation = names.Compilation || release.Compilation,
        Tracks = names.Tracks.Select(t => release.TrackFor(t.Number) is { } known ? known with { Title = t.Title, Artist = t.Artist } : t).ToList(),
        FromCd = true,
    };
}
