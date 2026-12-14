namespace Wheelhouse.Core.Tags;

/// <summary>The tags an imported CD song gets (<see cref="TagWriter.WriteImported"/>). MusicBrainz ids are null when
/// the names didn't come from MusicBrainz; the recording id goes in the usual "MusicBrainz Track Id" field.</summary>
public sealed record ImportTags(
    string Title,
    string Artist,
    string AlbumArtist,
    string Album,
    int TrackNumber,
    int TrackCount,
    int DiscNumber,
    int DiscCount,
    int Year,
    string Genre,
    bool Compilation,
    byte[]? Cover = null,
    string? MusicBrainzReleaseId = null,
    string? MusicBrainzReleaseGroupId = null,
    string? MusicBrainzAlbumArtistId = null,
    string? MusicBrainzArtistId = null,
    string? MusicBrainzRecordingId = null,
    string? MusicBrainzDiscId = null);
