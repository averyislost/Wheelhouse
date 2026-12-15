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
    public string Description
    {
        get
        {
            if (FromCd) return Album.Length > 0 ? $"Names on the CD: {Album}" : "Names on the CD";
            var extras = new List<string>();
            if (Year > 0) extras.Add(Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(Country)) extras.Add(Country!);
            if (DiscCount > 1) extras.Add($"disc {DiscNumber} of {DiscCount}");
            if (!string.IsNullOrWhiteSpace(Disambiguation)) extras.Add(Disambiguation!);
            return extras.Count == 0 ? Album : $"{Album} ({string.Join(", ", extras)})";
        }
    }
}
