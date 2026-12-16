using Wheelhouse.Cd;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.Cd;

/// <summary>
/// What every CD page shares: the look-ups, the importer, how to open a drive, and the settings. One for the whole app
/// (<see cref="Online"/>), so that there is one client of each kind (MusicBrainz allows one request a second in all).
/// The tests and the practice mode make one with fakes.
/// </summary>
public sealed class CdImportServices : IDisposable
{
    public required IReleaseLookup Releases { get; init; }
    public required ICoverLookup Covers { get; init; }
    /// <summary>"Look Up Cover…".</summary>
    public required ICoverSearch CoverSearch { get; init; }
    public required CdRipper Ripper { get; init; }
    /// <summary>Opens the CD drive with this root; slow, so never on the UI thread. It is disposed after use if it can be.</summary>
    public required Func<string, ICdDrive> OpenDrive { get; init; }
    public required AppSettings Settings { get; init; }
    public required Action SaveSettings { get; init; }
    public required Func<IReadOnlyList<string>> WatchFolders { get; init; }
    public required IUiServices Ui { get; init; }
    /// <summary>Asks for the import folder (with this title; null = cancelled). Left out, it is the usual folder window;
    /// the practice CD has its own, so that it can't import into a real music folder.</summary>
    public Func<string, string?>? PickFolder { get; init; }
    /// <summary>Logs something unforeseen (what failed, the exception).</summary>
    public Action<string, Exception>? OnError { get; init; }
    /// <summary>The CDs the player can play. An import and Eject have the drive freed here before they open it.</summary>
    public CdPlaybackDrives Playback { get; init; } = new();
    /// <summary>Artist photos from the same MusicBrainz client, so CDs and photos share its one request a second.
    /// Null in the tests and the practice mode, which have their own.</summary>
    public IArtistPhotoSearch? ArtistPhotos { get; private init; }

    private IReadOnlyList<IDisposable> _owned = [];

    /// <summary>The app's own: the real look-ups, all through one connection handler.</summary>
    /// <param name="ipods">The same one the iPod pages use: it holds the lock on the iPods' records, and tells open pages
    /// about added albums.</param>
    /// <param name="encoder">Null when ffmpeg isn't there.</param>
    /// <param name="handler">The tests pass a fake; disposed with the services.</param>
    /// <param name="fileReplaced"><see cref="CdRipper.FileReplaced"/>.</param>
    /// <param name="playback">The one the player opens CD songs from.</param>
    public static CdImportServices Online(MusicLibrary library, IIpodAccess ipods, IRipEncoder? encoder, Func<string, ICdDrive> openDrive,
        AppSettings settings, Action saveSettings, IUiServices ui, Action<string, Exception>? onError = null, HttpMessageHandler? handler = null,
        Action<string>? fileReplaced = null, CdPlaybackDrives? playback = null)
    {
        handler ??= NewHandler();
        var releases = new MusicBrainzClient(handler);
        var covers = new CoverArtClient(handler);
        var accurateRip = new AccurateRipClient(handler);
        var wikimedia = new WikimediaClient(handler);
        return new CdImportServices
        {
            Releases = releases,
            Covers = covers,
            CoverSearch = new CoverSearch(releases, covers),
            Ripper = new CdRipper(library, accurateRip, encoder, ipods) { FileReplaced = fileReplaced },
            OpenDrive = openDrive,
            Settings = settings,
            SaveSettings = saveSettings,
            WatchFolders = () => library.WatchFolders,
            Ui = ui,
            OnError = onError,
            Playback = playback ?? new(),
            ArtistPhotos = new ArtistPhotoFinder(releases, wikimedia),
            _owned = [releases, covers, accurateRip, wikimedia, handler],
        };
    }

    /// <summary>No cookies: the services get nothing that ties one look-up to another.</summary>
    internal static SocketsHttpHandler NewHandler() => new() { UseCookies = false };

    public void Dispose()
    {
        Playback.Dispose();
        foreach (var owned in _owned) owned.Dispose();
        _owned = [];
    }
}
