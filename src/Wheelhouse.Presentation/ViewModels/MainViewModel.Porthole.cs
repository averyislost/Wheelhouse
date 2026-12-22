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
    /// <summary>F11, and the porthole's right-click menu.</summary>
    public RelayCommand TogglePortholeFullScreenCommand { get; private set; } = null!;

    private void CreatePortholeCommands()
    {
        // Round in the menu's order. The big porthole opens only from View ▸ Porthole (averyislost).
        ClickSpotCommand = new RelayCommand(() => Spot = Spot switch
        {
            NowPlayingSpot.Bars => NowPlayingSpot.Porthole,
            NowPlayingSpot.Porthole => NowPlayingSpot.Format,
            _ => NowPlayingSpot.Bars,
        });
        SetSpotCommand = new RelayCommand(p => { if (Enum.TryParse<NowPlayingSpot>(p as string, out var spot)) Spot = spot; });
        TogglePortholeCommand = new RelayCommand(() => IsPortholeOpen = !IsPortholeOpen);
        TogglePortholeFullScreenCommand = new RelayCommand(() => IsPortholeFullScreen = !IsPortholeFullScreen);
    }

    /// <summary>While the big porthole is open: the song's format, so that two visualizers don't run at once (averyislost). Another choice made
    /// meanwhile counts until it closes. Null = closed.</summary>
    private NowPlayingSpot? _spotBesidePorthole;

    private NowPlayingSpot SavedSpot => Enum.TryParse<NowPlayingSpot>(_settings.NowPlayingShows, out var spot) && Enum.IsDefined(spot) ? spot
            : _settings.ShowVisualizer ? NowPlayingSpot.Bars : NowPlayingSpot.Format;

    /// <summary>What shows now: the saved choice (before there was one, the old visualizer tick decides), or the one beside the big porthole.</summary>
    public NowPlayingSpot Spot
    {
        get => _spotBesidePorthole ?? SavedSpot;
        set
        {
            if (!Enum.IsDefined(value) || Spot == value) return;
            if (_spotBesidePorthole is not null)
            {
                _spotBesidePorthole = value;
                RaiseSpot();
                return;
            }
            _settings.NowPlayingShows = value.ToString();
            _settings.ShowVisualizer = value != NowPlayingSpot.Format;   // for an older Wheelhouse
            RaiseSpot();
            SaveSettings();
        }
    }

    private void RaiseSpot()
    {
        foreach (var name in new[] { nameof(Spot), nameof(SpotIsBars), nameof(SpotIsPorthole), nameof(SpotIsFormat) }) OnPropertyChanged(name);
    }

    public bool SpotIsBars => Spot == NowPlayingSpot.Bars;
    public bool SpotIsPorthole => Spot == NowPlayingSpot.Porthole;
    public bool SpotIsFormat => Spot == NowPlayingSpot.Format;

    private bool _isPortholeOpen;
    /// <summary>The big porthole covers the page. Not remembered; whatever shows a page closes it.</summary>
    public bool IsPortholeOpen
    {
        get => _isPortholeOpen;
        set
        {
            if (!value) IsPortholeFullScreen = false;
            if (!Set(ref _isPortholeOpen, value)) return;
            _spotBesidePorthole = value ? NowPlayingSpot.Format : null;
            RaiseSpot();
            // The songs behind it can't be seen, so the menus and keys leave them alone.
            OnPropertyChanged(nameof(ShowsSongs));
            OnPropertyChanged(nameof(CanEditSelection));
            GetInfoCommand.RaiseCanExecuteChanged();
        }
    }

    private bool _isPortholeFullScreen;
    /// <summary>The big porthole covers the whole screen, from any page and from the mini player, which it closes. Leaving it shows the
    /// porthole in the window. Not remembered.</summary>
    public bool IsPortholeFullScreen
    {
        get => _isPortholeFullScreen;
        set
        {
            if (value)
            {
                SetMiniPlayer(false);
                IsPortholeOpen = true;
            }
            Set(ref _isPortholeFullScreen, value);
        }
    }

    public void ClosePorthole() => IsPortholeOpen = false;

    /// <summary>On the big porthole's glass.</summary>
    public string PortholeTitle => _nowPlaying?.DisplayTitle ?? "Nothing playing";
    public string PortholeArtist => _nowPlaying?.Artist ?? "";
}
