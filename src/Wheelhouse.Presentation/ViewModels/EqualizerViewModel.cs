using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One slider (a band or the preamp).</summary>
public sealed class EqualizerBandViewModel : ObservableObject
{
    private readonly Action<int, double> _changed;
    private double _db;

    public EqualizerBandViewModel(int index, string label, Action<int, double> changed)
    {
        Index = index;
        Label = label;
        _changed = changed;
    }

    /// <summary>−1 = the preamp, 0–9 = the bands.</summary>
    public int Index { get; }
    public string Label { get; }

    public double Db
    {
        get => _db;
        set
        {
            var clean = EqualizerSettings.Clean(value);
            if (!Set(ref _db, clean)) return;
            OnPropertyChanged(nameof(DbText));
            _changed(Index, clean);
        }
    }

    public string DbText => _db == 0 ? "0 dB" : $"{_db:+0.#;-0.#} dB";

    /// <summary>Double-click: back to 0 dB.</summary>
    public void Reset() => Db = 0;

    /// <summary>Sets the value without reporting it (when a preset sets all sliders).</summary>
    internal void Show(double db)
    {
        if (Set(ref _db, db, nameof(Db))) OnPropertyChanged(nameof(DbText));
    }
}

/// <summary>The Equalizer window: On, the preset list, the preamp and 10 sliders, own presets.</summary>
public sealed class EqualizerViewModel : ObservableObject
{
    public const string CustomName = EqualizerChooser.CustomName;

    private readonly AppSettings _settings;
    private readonly IUiServices _ui;
    private readonly Action _changed;
    private readonly Func<string, Task<int>> _songsUsing;
    private readonly Func<string, Task> _clearSongs;
    private bool _deleting;
    private string? _nowPlayingNote;

    /// <param name="changed">A setting or preset changed: send it to the player and save it.</param>
    /// <param name="songsUsing">How many songs have this preset (counted off the UI thread).</param>
    /// <param name="clearSongs">Takes this preset off every song that has it (off the UI thread).</param>
    public EqualizerViewModel(AppSettings settings, IUiServices ui, Action changed, Func<string, Task<int>> songsUsing, Func<string, Task> clearSongs)
    {
        _settings = settings;
        _ui = ui;
        _changed = changed;
        _songsUsing = songsUsing;
        _clearSongs = clearSongs;
        PreampBand = new EqualizerBandViewModel(-1, "Preamp", OnSlider);
        Bands = EqualizerSettings.Labels.Select((l, i) => new EqualizerBandViewModel(i, l, OnSlider)).ToArray();
        SaveAsCommand = new RelayCommand(SaveAs);
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(), () => CanDelete);
        ShowMain();
    }

    public EqualizerBandViewModel PreampBand { get; }
    public double Preamp => PreampBand.Db;
    public IReadOnlyList<EqualizerBandViewModel> Bands { get; }
    public RelayCommand SaveAsCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public bool IsOn
    {
        get => _settings.EqualizerOn;
        set
        {
            if (_settings.EqualizerOn == value) return;
            _settings.EqualizerOn = value;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>Built-in names, then own names in name order. "Custom" isn't in this list: the window shows it when
    /// <see cref="SelectedPreset"/> is Custom.</summary>
    public IReadOnlyList<string> PresetNames =>
        [.. EqualizerPresets.BuiltIn.Select(p => p.Name),
         .. (_settings.EqualizerUserPresets ?? []).Select(p => p.Name).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The preset shown, or <see cref="CustomName"/>. Setting a name loads that preset.</summary>
    public string SelectedPreset
    {
        get => _settings.EqualizerPreset ?? CustomName;
        set
        {
            if (EqualizerPresets.Find(value, _settings.EqualizerUserPresets) is not { } preset) return;
            _settings.EqualizerPreset = preset.Name;
            Store(preset.ToSettings());
            ShowMain();
            _changed();
        }
    }

    /// <summary>"Now playing uses “Classical” (set on this song)", or null.</summary>
    public string? NowPlayingNote
    {
        get => _nowPlayingNote;
        internal set => Set(ref _nowPlayingNote, value);
    }

    private bool CanDelete => !_deleting && _settings.EqualizerPreset is { } name && !EqualizerPresets.IsBuiltIn(name);

    private void OnSlider(int index, double db)
    {
        var main = _settings.EqualizerMain;
        Store(index < 0 ? main.WithPreamp(db) : main.WithBand(index, db));
        _settings.EqualizerPreset = EqualizerPresets.NameFor(_settings.EqualizerMain, _settings.EqualizerUserPresets);
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(Preamp));
        DeleteCommand.RaiseCanExecuteChanged();
        _changed();
    }

    private void Store(EqualizerSettings s)
    {
        _settings.EqualizerPreamp = s.Preamp;
        _settings.EqualizerBands = s.Bands.ToArray();
    }

    /// <summary>Puts the sliders and the preset's name on the main setting.</summary>
    private void ShowMain()
    {
        var main = _settings.EqualizerMain;
        PreampBand.Show(main.Preamp);
        for (var i = 0; i < Bands.Count; i++) Bands[i].Show(main.Bands[i]);
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(Preamp));
        DeleteCommand.RaiseCanExecuteChanged();
    }

    private void SaveAs()
    {
        var name = _ui.Prompt("Save as Preset", "Name of the new preset:", "")?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (EqualizerChooser.IsReserved(name))
        {
            _ui.ShowError("Couldn't save the preset", EqualizerPresets.IsBuiltIn(name)
                ? $"“{name}” is one of the built-in presets. Choose another name."
                : $"“{name}” already has a meaning in the preset list. Choose another name.");
            return;
        }
        var list = _settings.EqualizerUserPresets ??= [];
        var existing = list.FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0 && !_ui.Confirm("Replace Preset", $"A preset called “{list[existing].Name}” already exists. Replace it?")) return;
        var preset = EqualizerPreset.From(existing >= 0 ? list[existing].Name : name, _settings.EqualizerMain);
        if (existing >= 0) list[existing] = preset;
        else list.Add(preset);
        _settings.EqualizerPreset = preset.Name;
        OnPropertyChanged(nameof(PresetNames));
        ShowMain();
        _changed();
    }

    /// <summary>Asks, then deletes the selected own preset and takes it off the songs that use it.</summary>
    internal async Task DeleteAsync()
    {
        if (!CanDelete) return;
        var name = SelectedPreset;
        _deleting = true;
        DeleteCommand.RaiseCanExecuteChanged();
        try
        {
            var used = await _songsUsing(name);
            var message = used == 0
                ? $"Delete the preset “{name}”?"
                : $"{used:N0} {(used == 1 ? "song uses" : "songs use")} “{name}”. {(used == 1 ? "It" : "They")} will go back to None. Delete it?";
            if (!_ui.Confirm("Delete Preset", message)) return;
            _settings.EqualizerUserPresets?.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            _settings.EqualizerPreset = EqualizerPresets.NameFor(_settings.EqualizerMain, _settings.EqualizerUserPresets);
            OnPropertyChanged(nameof(PresetNames));
            ShowMain();
            _changed();
            await _clearSongs(name);
        }
        catch (Exception ex)
        {
            // Nothing waits for this command, so an error would otherwise go unseen.
            _ui.ShowError("Couldn't finish deleting the preset", ex.Message);
        }
        finally
        {
            _deleting = false;
            DeleteCommand.RaiseCanExecuteChanged();
        }
    }
}
