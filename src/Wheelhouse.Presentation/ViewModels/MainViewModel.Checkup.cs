using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>File ▸ Library Checkup…: the window finds things, and its buttons are the tools the rest of Wheelhouse uses.</summary>
public sealed partial class MainViewModel
{
    public RelayCommand LibraryCheckupCommand { get; private set; } = null!;

    /// <summary>What is ignored there; the app gives one that is saved.</summary>
    public CheckupIgnored CheckupIgnored { get; set; } = new(null);

    private void OpenLibraryCheckup()
    {
        var tools = new CheckupTools(
            GetInfo: GetInfoAsync,
            LookUpCover: _coverSearch is null ? null : songs => LookUpAlbumArtAsync(songs.ToList()),
            ChooseCover: songs => ChooseAlbumArtAsync(songs.ToList()),
            Remove: RemoveFromLibraryAsync);
        using var checkup = new LibraryCheckupViewModel(_library, _ui, CheckupIgnored, tools, isScanning: () => _isScanning);
        void OnChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IsScanning)) checkup.ScanningChanged();
        }
        PropertyChanged += OnChanged;
        try
        {
            _ = checkup.CheckAgainAsync();
            _ui.ShowLibraryCheckup(checkup);
        }
        finally { PropertyChanged -= OnChanged; }
    }
}
