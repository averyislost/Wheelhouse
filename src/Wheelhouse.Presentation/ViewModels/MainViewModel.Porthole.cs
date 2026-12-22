using Wheelhouse.Presentation.Mvvm;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>What the left of the Now Playing display shows. The names are saved.</summary>
public enum NowPlayingSpot { Bars, Porthole, Format }

/// <summary>View ▸ Now Playing Shows, and the big porthole (View ▸ Porthole) over the page.</summary>
public sealed partial class MainViewModel
{
    public RelayCommand ClickSpotCommand { get; private set; } = null!;
    /// <summary>Parameter: a <see cref="NowPlayingSpot"/>'s name.</summary>
    public RelayCommand SetSpotCommand { get; private set; } = null!;
    public RelayCommand TogglePortholeCommand { get; private set; } = null!;

    private void CreatePortholeCommands()
    {
        ClickSpotCommand = new RelayCommand(() =>
        {
            if (Spot == NowPlayingSpot.Porthole) IsPortholeOpen = true;
            else Spot = Spot == NowPlayingSpot.Bars ? NowPlayingSpot.Format : NowPlayingSpot.Bars;
        });
        SetSpotCommand = new RelayCommand(p => { if (Enum.TryParse<NowPlayingSpot>(p as string, out var spot)) Spot = spot; });
        TogglePortholeCommand = new RelayCommand(() => IsPortholeOpen = !IsPortholeOpen);
    }

    /// <summary>The saved choice; before there was one, the old visualizer tick decides.</summary>
    public NowPlayingSpot Spot
    {
        get => Enum.TryParse<NowPlayingSpot>(_settings.NowPlayingShows, out var spot) && Enum.IsDefined(spot) ? spot
            : _settings.ShowVisualizer ? NowPlayingSpot.Bars : NowPlayingSpot.Format;
        set
        {
            if (!Enum.IsDefined(value) || Spot == value) return;
            _settings.NowPlayingShows = value.ToString();
            _settings.ShowVisualizer = value != NowPlayingSpot.Format;   // for an older Wheelhouse
            foreach (var name in new[] { nameof(Spot), nameof(SpotIsBars), nameof(SpotIsPorthole), nameof(SpotIsFormat), nameof(SpotToolTip) }) OnPropertyChanged(name);
            SaveSettings();
        }
    }

    public bool SpotIsBars => Spot == NowPlayingSpot.Bars;
    public bool SpotIsPorthole => Spot == NowPlayingSpot.Porthole;
    public bool SpotIsFormat => Spot == NowPlayingSpot.Format;
    public string SpotToolTip => SpotIsPorthole ? "Click to open the big porthole" : "Click to switch between the visualizer and the audio format";

    private bool _isPortholeOpen;
    /// <summary>The big porthole covers the page. Not remembered; whatever shows a page closes it.</summary>
    public bool IsPortholeOpen
    {
        get => _isPortholeOpen;
        set
        {
            if (!Set(ref _isPortholeOpen, value)) return;
            // The songs behind it can't be seen, so the menus and keys leave them alone.
            OnPropertyChanged(nameof(ShowsSongs));
            OnPropertyChanged(nameof(CanEditSelection));
            GetInfoCommand.RaiseCanExecuteChanged();
        }
    }

    public void ClosePorthole() => IsPortholeOpen = false;

    /// <summary>Under the big porthole.</summary>
    public string PortholeTitle => _nowPlaying?.DisplayTitle ?? "Nothing playing";
    public string PortholeArtist => _nowPlaying?.Artist ?? "";
}
