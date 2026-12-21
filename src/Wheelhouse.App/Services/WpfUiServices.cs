using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Wheelhouse.App.Views;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Services;

public sealed class WpfUiServices : IUiServices
{
    private readonly Dispatcher _dispatcher;

    public WpfUiServices(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <summary>The window a dialog belongs to: the active one (e.g. Music Folders when it asks), else the main window.</summary>
    private static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsLoaded)
        ?? (Application.Current?.MainWindow is { IsLoaded: true } w ? w : null);

    public void Post(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    public string? PickFolder(string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Directory.Exists(music)) dialog.InitialDirectory = music;
        var ok = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return ok == true ? dialog.FolderName : null;
    }

    public bool ShowGetInfo(GetInfoViewModel viewModel)
    {
        var window = new GetInfoWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true;
    }

    public void ShowPlaybackSettings(PlaybackSettingsViewModel viewModel)
    {
        var window = new PlaybackSettingsWindow { DataContext = viewModel, Owner = Owner };
        window.ShowDialog();
    }

    /// <summary>Does nothing yet: the Equalizer window isn't made, and nothing in the app calls this.</summary>
    public void ShowEqualizer(EqualizerViewModel viewModel)
    {
    }

    public bool ShowSmartPlaylistEditor(SmartPlaylistEditorViewModel viewModel)
    {
        var window = new SmartPlaylistWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true;
    }

    public void ShowMusicFolders(MusicFoldersViewModel viewModel)
    {
        var window = new MusicFoldersWindow { DataContext = viewModel, Owner = Owner };
        window.ShowDialog();
    }

    public string? Prompt(string title, string message, string initialText)
    {
        var window = new PromptWindow(title, message, initialText) { Owner = Owner };
        return window.ShowDialog() == true ? window.Answer : null;
    }

    public bool Confirm(string title, string message)
    {
        // "Delete Playlist" → a "Delete" button, so the choice reads clearly.
        var verb = title.Split(' ', 2)[0];
        var ok = verb is "Delete" or "Remove" or "Replace" ? verb : "OK";
        return MessageWindow.Ask(Owner, title, message, ok);
    }

    public void ShowError(string title, string message) => MessageWindow.Inform(Owner, title, message);

    public RemoveChoice AskRemoveFromLibrary(string title, string message, bool cancelIsDefault) =>
        MessageWindow.Choose(Owner, title, message, "Move to Recycle Bin", "Remove from Library Only", cancelIsDefault) switch
        {
            1 => RemoveChoice.RecycleBin,
            2 => RemoveChoice.LibraryOnly,
            _ => RemoveChoice.Cancel,
        };

    public void ShowMessageWithList(string title, string message, string listHeader, IReadOnlyList<string> items) =>
        MessageWindow.InformWithList(Owner, title, message, listHeader, items);

    public void ShowIpodOverview(IpodOverviewViewModel viewModel) =>
        new IpodOverviewWindow { DataContext = viewModel, Owner = Owner }.ShowDialog();

    public void ShowIpodContentsAction(IpodContentsActionViewModel viewModel) =>
        new IpodContentsActionWindow { DataContext = viewModel, Owner = Owner }.ShowDialog();

    public bool ShowIpodReview(IpodReviewViewModel viewModel)
    {
        var window = new IpodReviewWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true;
    }

    public void ShowIpodFormats(IpodFormatsListViewModel viewModel)
    {
        var window = new IpodFormatsWindow { DataContext = viewModel, Owner = Owner };
        window.ShowDialog();
    }

    public bool ShowCoverLookup(CoverLookupViewModel viewModel)
    {
        var window = new CoverLookupWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true;
    }

    public Presentation.Cd.ExistingSongsAnswer AskAboutExistingSongs(Presentation.Cd.ExistingSongsQuestion question) =>
        MessageWindow.Choose(Owner, question.Title, question.Message, question.Primary, question.Others,
            listHeader: question.Files.Count == 1 ? "Show the file" : $"Show the files ({question.Files.Count})", items: question.Files) switch
        {
            1 => Presentation.Cd.ExistingSongsAnswer.Import,
            2 => Presentation.Cd.ExistingSongsAnswer.OnlyTheOthers,
            _ => Presentation.Cd.ExistingSongsAnswer.Cancel,
        };

    public bool ShowArtistPhotos(ArtistPhotoViewModel viewModel)
    {
        var window = new ArtistPhotoWindow { DataContext = viewModel, Owner = Owner };
        return window.ShowDialog() == true;
    }

    public string? PickPicture(string title)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title, Filter = "Pictures|*.jpg;*.jpeg;*.jfif;*.png;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.avif|All files|*.*",
        };
        var ok = Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return ok == true ? dialog.FileName : null;
    }

    public byte[]? ReadPicture(string path, int shortSide = 600) => PictureFile.Read(path, shortSide);

    public void ShowPhotoCredit(string title, string message, string page)
    {
        if (!MessageWindow.Ask(Owner, title, message, "Open File Page", "Close")
            || !page.StartsWith("https://commons.wikimedia.org/", StringComparison.Ordinal)) return;
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError("Couldn't open the file page", ex.Message); }
    }

    public void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"");
        }
        catch (Exception ex)
        {
            ShowError("Couldn't open File Explorer", ex.Message);
        }
    }
}
