using Wheelhouse.Presentation.Mvvm;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The mini player (View ▸ Mini Player, Ctrl+Shift+M): a small strip shown instead of the main window. Its window binds to
/// this view model (Now Playing's text, times, volume, play state), so only the switch, the pin and its spot live here.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>True while the mini player is shown instead of the main window. Remembered between runs.</summary>
    public bool IsMiniPlayer => _settings.MiniPlayerOpen;

    /// <summary>The mini player stays above other windows (the pin; on by default).</summary>
    public bool MiniPlayerOnTop
    {
        get => _settings.MiniPlayerOnTop;
        set
        {
            if (_settings.MiniPlayerOnTop == value) return;
            _settings.MiniPlayerOnTop = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public RelayCommand ShowMiniPlayerCommand { get; private set; } = null!;
    public RelayCommand ShowFullWindowCommand { get; private set; } = null!;
    public RelayCommand ToggleMiniPlayerCommand { get; private set; } = null!;

    private void CreateMiniPlayerCommands()
    {
        ShowMiniPlayerCommand = new RelayCommand(() => SetMiniPlayer(true));
        ShowFullWindowCommand = new RelayCommand(() => SetMiniPlayer(false));
        ToggleMiniPlayerCommand = new RelayCommand(() => SetMiniPlayer(!IsMiniPlayer));
    }

    /// <summary>Switches between the mini player and the full window (the main window does the showing and hiding).</summary>
    public void SetMiniPlayer(bool open)
    {
        if (open == IsMiniPlayer) return;
        _settings.MiniPlayerOpen = open;
        SaveSettings();
        OnPropertyChanged(nameof(IsMiniPlayer));
    }

    /// <summary>Where the mini player was moved to (saved when a move ends; nonsense values are ignored).</summary>
    public void SaveMiniPlayerPosition(double left, double top)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top)) return;
        if (_settings.MiniPlayerLeft == left && _settings.MiniPlayerTop == top) return;
        _settings.MiniPlayerLeft = left;
        _settings.MiniPlayerTop = top;
        SaveSettings();
    }
}
