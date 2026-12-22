using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.Presentation.Services;

/// <summary>The answer to "Remove from Library": nothing, the library only, or the library plus the files to the Recycle Bin.</summary>
public enum RemoveChoice { Cancel, LibraryOnly, RecycleBin }

/// <summary>Things only the window layer can do. The WPF app implements this.</summary>
public interface IUiServices
{
    /// <summary>Shows the "Choose Artist Photo" window (modal). True if the person clicked "Use This Photo".</summary>
    bool ShowArtistPhotos(ArtistPhotoViewModel viewModel);

    /// <summary>Asks for a picture file; null = cancelled.</summary>
    string? PickPicture(string title);

    /// <summary>The file as a JPEG or PNG of a sensible size; null = not a picture. Slow: not for the UI thread.</summary>
    byte[]? ReadPicture(string path, int shortSide = 600);

    /// <summary>Shows a photo's credit; "Open File Page" opens <paramref name="page"/> in the browser.</summary>
    void ShowPhotoCredit(string title, string message, string page);

    /// <summary>Runs an action on the UI thread.</summary>
    void Post(Action action);

    string? PickFolder(string title);

    /// <summary>Shows Get Info; returns true if the person clicked Save.</summary>
    bool ShowGetInfo(GetInfoViewModel viewModel);

    /// <summary>Shows the Playback settings window (modal). Changes apply live.</summary>
    void ShowPlaybackSettings(PlaybackSettingsViewModel viewModel);

    /// <summary>Opens the Equalizer window (not modal; one at a time: brings an open one to the front).</summary>
    void ShowEqualizer(EqualizerViewModel viewModel);

    /// <summary>Shows the smart playlist editor (modal). True if the person saved.</summary>
    bool ShowSmartPlaylistEditor(SmartPlaylistEditorViewModel viewModel);

    /// <summary>Shows the Music Folders window (modal).</summary>
    void ShowMusicFolders(MusicFoldersViewModel viewModel);

    /// <summary>Shows the Library Checkup window (modal).</summary>
    void ShowLibraryCheckup(LibraryCheckupViewModel viewModel);

    /// <summary>Asks for a line of text (e.g. a playlist name). Null if cancelled.</summary>
    string? Prompt(string title, string message, string initialText);

    bool Confirm(string title, string message);

    /// <summary>
    /// Asks how to remove songs: [Move to Recycle Bin] (default), [Remove from Library Only] or [Cancel].
    /// Esc or closing the window = Cancel. <paramref name="cancelIsDefault"/> (big removals): Enter means Cancel.
    /// </summary>
    RemoveChoice AskRemoveFromLibrary(string title, string message, bool cancelIsDefault);

    /// <summary>Shows a message with a list one click away (e.g. files that couldn't be moved), and an OK button.</summary>
    void ShowMessageWithList(string title, string message, string listHeader, IReadOnlyList<string> items);

    void ShowError(string title, string message);

    /// <summary>
    /// Shows the Sync Overview window (modal) until the view model closes (Sync now, or the iPod went away) or the person
    /// cancels. The view model's <see cref="IpodOverviewViewModel.Accepted"/> says whether to sync.
    /// </summary>
    void ShowIpodOverview(IpodOverviewViewModel viewModel);

    /// <summary>
    /// Shows what an import or removal from the On This iPod tab will do (modal), until Import now / Remove now, Cancel, or the
    /// iPod went away. <see cref="IpodContentsActionViewModel.Accepted"/> says whether to go ahead.
    /// </summary>
    void ShowIpodContentsAction(IpodContentsActionViewModel viewModel);

    /// <summary>Shows the iPod Review dialog (modal). True if the person clicked Done.</summary>
    bool ShowIpodReview(IpodReviewViewModel viewModel);

    /// <summary>Shows the iPod's "Formats for albums and playlists" window (modal; changes apply at once).</summary>
    void ShowIpodFormats(IpodFormatsListViewModel viewModel);

    /// <summary>Shows the "Look Up Cover" window (modal). True if the person clicked "Use This Cover".</summary>
    bool ShowCoverLookup(CoverLookupViewModel viewModel);

    /// <summary>Shows the "Add Podcast" window (modal).</summary>
    void ShowAddPodcast(ViewModels.Podcasts.AddPodcastViewModel viewModel);

    /// <summary>Asks what to do about songs of a CD that are already in the folder; their files are one click away.
    /// Esc or closing the window = Cancel.</summary>
    Cd.ExistingSongsAnswer AskAboutExistingSongs(Cd.ExistingSongsQuestion question);

    void RevealInExplorer(string path);
}
