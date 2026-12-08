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

    private static Window? Owner => Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;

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

    public string? Prompt(string title, string message, string initialText)
    {
        var window = new PromptWindow(title, message, initialText) { Owner = Owner };
        return window.ShowDialog() == true ? window.Answer : null;
    }

    public bool Confirm(string title, string message) =>
        Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    public void ShowError(string title, string message) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage icon) =>
        Owner is { } owner
            ? MessageBox.Show(owner, message, title, buttons, icon)
            : MessageBox.Show(message, title, buttons, icon);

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
