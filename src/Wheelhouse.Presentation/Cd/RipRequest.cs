using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;

namespace Wheelhouse.Presentation.Cd;

/// <summary>A ticked song with its (possibly edited) name and artist.</summary>
public sealed record RipSong(int Number, string Title, string Artist);

/// <summary>
/// Everything one import needs: the drive and its TOC, the ticked songs, the album's names (as edited on the page),
/// the cover and MusicBrainz release (for the ids in the tags; null when none was found), and the settings.
/// <see cref="KnownOffset"/> is the drive's saved read offset, if any. When an import finds it, or finds that the saved
/// one is wrong, <see cref="OnOffsetFound"/> gets the drive key (<see cref="DriveIdentity.Key"/>) and the offset to save,
/// once, after the last song. <see cref="Overwrite"/>: song number → the existing file that the person agreed to replace
/// with it; any other existing file is left alone.
/// </summary>
public sealed record RipRequest(
    ICdDrive Drive,
    CdToc Toc,
    IReadOnlyList<RipSong> Songs,
    string AlbumArtist,
    string Album,
    int Year,
    string Genre,
    bool Compilation,
    int DiscNumber,
    int DiscCount,
    byte[]? Cover,
    ReleaseChoice? Release,
    RipFormat Format,
    RipAccuracy Accuracy,
    string Folder,
    bool EjectWhenDone = false,
    bool AddToIpod = false,
    int? KnownOffset = null,
    Action<string, int>? OnOffsetFound = null,
    RipFolderLayout Layout = RipFolderLayout.ArtistAlbum,
    IReadOnlyDictionary<int, string>? Overwrite = null);
