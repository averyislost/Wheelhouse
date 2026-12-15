namespace Wheelhouse.Presentation.Cd;

/// <summary>One song of a release's medium as MusicBrainz names it. <see cref="Number"/> is its position on the disc
/// (= the CD's track number).</summary>
public sealed record ReleaseTrack(int Number, string Title, string Artist, string? ArtistId = null, string? RecordingId = null, string? TrackId = null);

/// <summary>
/// One release that matches the CD, with the medium (disc) of it that this CD is: what the page shows and what the
/// songs are tagged with. Ids are MusicBrainz ids (written into the files' tags).
/// With <see cref="FromCd"/> the names are the CD's own (<see cref="CdNames"/>); without a MusicBrainz release that fits
/// them, <see cref="ReleaseId"/> is then "".
/// </summary>
public sealed record ReleaseChoice(
    string ReleaseId,
    string Album,
    string AlbumArtist,
    int Year,
    string Genre,
    int DiscNumber,
    int DiscCount,
    IReadOnlyList<ReleaseTrack> Tracks,
    bool Compilation,
    string? ReleaseGroupId = null,
    string? AlbumArtistId = null,
    string? DiscId = null,
    string? Country = null,
    string? Disambiguation = null,
    bool FromCd = false)
{
    /// <summary>The song for CD track <paramref name="number"/>, or null.</summary>
    public ReleaseTrack? TrackFor(int number) => Tracks.FirstOrDefault(t => t.Number == number);

    /// <summary>A short line for the "Choose release…" list: album, year, country and what tells it apart.</summary>
    public string Description =>
        FromCd ? Album.Length > 0 ? $"Names on the CD: {Album}" : "Names on the CD"
        : Describe(Album, Year, Country, DiscCount > 1 ? $"disc {DiscNumber} of {DiscCount}" : null, Disambiguation);

    /// <summary>"Album (1999, GB, remastered)": what isn't known is left out.</summary>
    internal static string Describe(string album, int year, params string?[] extras)
    {
        var known = extras.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (year > 0) known.Insert(0, year.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return known.Count == 0 ? album : $"{album} ({string.Join(", ", known)})";
    }
}
