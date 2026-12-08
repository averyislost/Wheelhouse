using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.Presentation.Services;

/// <summary>Things only the window layer can do. The WPF app implements this.</summary>
public interface IUiServices
{
    /// <summary>Runs an action on the UI thread.</summary>
    void Post(Action action);

    string? PickFolder(string title);

    /// <summary>Shows Get Info; returns true if the person clicked Save.</summary>
    bool ShowGetInfo(GetInfoViewModel viewModel);

    /// <summary>Shows the Playback settings window (modal). Changes apply live.</summary>
    void ShowPlaybackSettings(PlaybackSettingsViewModel viewModel);

    /// <summary>Shows the smart playlist editor (modal). True if the person saved.</summary>
    bool ShowSmartPlaylistEditor(SmartPlaylistEditorViewModel viewModel);

    /// <summary>Asks for a line of text (e.g. a playlist name). Null if cancelled.</summary>
    string? Prompt(string title, string message, string initialText);

    bool Confirm(string title, string message);

    void ShowError(string title, string message);

    void RevealInExplorer(string path);
}
