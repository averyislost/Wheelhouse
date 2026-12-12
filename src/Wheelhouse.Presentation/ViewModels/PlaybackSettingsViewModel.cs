using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The Playback settings window. Every change is written to <see cref="AppSettings"/> and applied to the player
/// straight away, so it can be heard while music plays. The caller saves settings when the window closes.
/// </summary>
public sealed class PlaybackSettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IAudioPlayer _player;

    public PlaybackSettingsViewModel(AppSettings settings, IAudioPlayer player)
    {
        _settings = settings;
        _player = player;
        Devices = new List<AudioDevice> { new("", "System default") };
        Devices.AddRange(player.GetOutputDevices());
        // A remembered device that is unplugged right now still shows, so the choice isn't silently lost.
        if (!string.IsNullOrEmpty(settings.OutputDeviceId) && Devices.All(d => d.Id != settings.OutputDeviceId))
            Devices.Add(new AudioDevice(settings.OutputDeviceId, "Saved device (not connected)"));
        ResetCommand = new RelayCommand(ResetToDefaults);
    }

    public List<AudioDevice> Devices { get; }

    public AudioDevice SelectedDevice
    {
        get => Devices.FirstOrDefault(d => d.Id == (_settings.OutputDeviceId ?? "")) ?? Devices[0];
        set
        {
            var id = string.IsNullOrEmpty(value?.Id) ? null : value!.Id;
            if (_settings.OutputDeviceId == id) return;
            _settings.OutputDeviceId = id;
            _player.OutputDeviceId = id;
            OnPropertyChanged();
        }
    }

    public bool SmoothTransport
    {
        get => _settings.SmoothTransport;
        set { _settings.SmoothTransport = value; Apply(); }
    }

    public int SmoothTransportMs
    {
        get => _settings.SmoothTransportMs;
        set { _settings.SmoothTransportMs = Math.Clamp(value, 20, 1000); Apply(); }
    }

    public int FadeInMs
    {
        get => _settings.FadeInMs;
        set { _settings.FadeInMs = Math.Clamp(value, 0, 10000); Apply(); }
    }

    public int FadeOutMs
    {
        get => _settings.FadeOutMs;
        set { _settings.FadeOutMs = Math.Clamp(value, 0, 10000); Apply(); }
    }

    public int GapMs
    {
        get => _settings.GapMs;
        set { _settings.GapMs = Math.Clamp(value, -10000, 10000); Apply(); }
    }

    public bool KeepAlbumsGapless
    {
        get => _settings.KeepAlbumsGapless;
        set { _settings.KeepAlbumsGapless = value; Apply(); }
    }

    /// <summary>The Volume levelling choices, in the order the drop-down shows them.</summary>
    public IReadOnlyList<LevellingChoice> LevellingChoices { get; } =
    [
        new(VolumeLevellingMode.Off, "Off"),
        new(VolumeLevellingMode.BySong, "By song"),
        new(VolumeLevellingMode.ByAlbum, "By album"),
    ];

    public LevellingChoice SelectedLevelling
    {
        get => LevellingChoices.FirstOrDefault(c => c.Mode == _settings.VolumeLevelling) ?? LevellingChoices[0];
        set
        {
            var mode = value?.Mode ?? VolumeLevellingMode.Off;
            if (_settings.VolumeLevelling == mode) return;
            _settings.VolumeLevelling = mode;
            OnPropertyChanged();
        }
    }

    public string SmoothTransportText => $"{_settings.SmoothTransportMs} ms";
    public string FadeInText => Seconds(_settings.FadeInMs, "Off");
    public string FadeOutText => Seconds(_settings.FadeOutMs, "Off");

    public string GapText => _settings.GapMs switch
    {
        0 => "None (gapless)",
        > 0 => $"{Seconds(_settings.GapMs, "")} of silence",
        _ => $"{Seconds(-_settings.GapMs, "")} crossfade",
    };

    public RelayCommand ResetCommand { get; }

    private void ResetToDefaults()
    {
        var d = new AppSettings();
        _settings.SmoothTransport = d.SmoothTransport;
        _settings.SmoothTransportMs = d.SmoothTransportMs;
        _settings.FadeInMs = d.FadeInMs;
        _settings.FadeOutMs = d.FadeOutMs;
        _settings.GapMs = d.GapMs;
        _settings.KeepAlbumsGapless = d.KeepAlbumsGapless;
        _settings.VolumeLevelling = d.VolumeLevelling;
        Apply();
    }

    private void Apply()
    {
        _player.Options = _settings.ToPlaybackOptions();
        // Refresh every bound value and label (cheap; a handful of properties).
        OnPropertyChanged(string.Empty);
    }

    public static string Seconds(int ms, string zero) =>
        ms == 0 ? zero : ms % 1000 == 0 ? $"{ms / 1000} s" : $"{ms / 1000.0:0.0} s";
}

/// <summary>One Volume levelling choice in the Playback settings drop-down.</summary>
public sealed record LevellingChoice(VolumeLevellingMode Mode, string Name);
