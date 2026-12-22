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

    /// <summary>The slider's name for screen readers: "Preamp", "32 Hz", "1 kHz".</summary>
    public string SpokenName => Index < 0 ? Label : Label.EndsWith('K') ? $"{Label[..^1]} kHz" : $"{Label} Hz";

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

/// <summary>A line of the Equalizer window's preset drop-down: a preset, the greyed "Custom", or a dividing line.</summary>
public sealed record EqualizerPresetChoice(string Name, bool IsEnabled = true, bool IsSeparator = false)
{
    public static readonly EqualizerPresetChoice Separator = new("", IsEnabled: false, IsSeparator: true);

    /// <summary>What screen readers say for a line (WPF reads a data item's text from here).</summary>
    public override string ToString() => Name;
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
    private readonly Action? _saveNow;
    private bool _deleting;
    private string? _nowPlayingNote;

    /// <param name="changed">A setting or preset changed: send it to the player and save it.</param>
    /// <param name="songsUsing">How many songs have this preset (counted off the UI thread).</param>
    /// <param name="clearSongs">Takes this preset off every song that has it (off the UI thread).</param>
    /// <param name="saveNow">Saves the settings at once (when the window closes).</param>
    public EqualizerViewModel(AppSettings settings, IUiServices ui, Action changed, Func<string, Task<int>> songsUsing, Func<string, Task> clearSongs,
        Action? saveNow = null)
    {
        _settings = settings;
        _ui = ui;
        _changed = changed;
        _songsUsing = songsUsing;
        _clearSongs = clearSongs;
        _saveNow = saveNow;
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

    /// <summary>
    /// The drop-down's lines: the built-in presets, then (after a line) the person's own. While the sliders match no
    /// preset, a greyed "Custom" comes first, with a line under it, so the drop-down can show it without offering it.
    /// </summary>
    public IReadOnlyList<EqualizerPresetChoice> PresetChoices
    {
        get
        {
            var choices = new List<EqualizerPresetChoice>();
            if (_settings.EqualizerPreset is null) choices.AddRange([new(CustomName, IsEnabled: false), EqualizerPresetChoice.Separator]);
            var builtIn = EqualizerPresets.BuiltIn.Count;
            var names = PresetNames;
            for (var i = 0; i < names.Count; i++)
            {
                if (i == builtIn) choices.Add(EqualizerPresetChoice.Separator);
                choices.Add(new(names[i]));
            }
            return choices;
        }
    }

    /// <summary>
    /// The preset to choose when the drop-down moves from line <paramref name="from"/> to line <paramref name="to"/>:
    /// that line, or else the next real preset in the same direction, so the arrow keys pass over dividing lines and the
    /// greyed Custom; null = none that way (stay on the preset in use).
    /// </summary>
    public string? ChoiceMovingTo(int from, int to)
    {
        var choices = PresetChoices;
        var step = to >= from ? 1 : -1;
        for (var i = to; i >= 0 && i < choices.Count; i += step)
            if (choices[i] is { IsEnabled: true, IsSeparator: false } choice) return choice.Name;
        return null;
    }

    /// <summary>The line of the preset in use (Custom included), or -1.</summary>
    public int SelectedLine()
    {
        var choices = PresetChoices;
        for (var i = 0; i < choices.Count; i++)
            if (!choices[i].IsSeparator && choices[i].Name == SelectedPreset) return i;
        return -1;
    }

    /// <summary>Where the window opens: its remembered spot, moved onto a screen if need be (<see cref="WindowPlacement"/>);
    /// null = nothing usable saved, so it opens over the main window.</summary>
    public (double Left, double Top)? StartPosition(IReadOnlyList<ScreenArea> screens, double width, double height) =>
        WindowPlacement.Place(_settings.EqualizerLeft, _settings.EqualizerTop, width, height, screens);

    /// <summary>The window closed at this spot: remembers it and saves the settings now (with any change still waiting
    /// for its delayed save).</summary>
    public void WindowClosed(double left, double top)
    {
        if (double.IsFinite(left) && double.IsFinite(top))
        {
            _settings.EqualizerLeft = left;
            _settings.EqualizerTop = top;
        }
        _saveNow?.Invoke();
    }

    /// <summary>The preset shown, or <see cref="CustomName"/>. Setting a name loads that preset and turns the equalizer on
    /// (choosing a preset means wanting to hear it; averyislost, Dec 21 2026).</summary>
    public string SelectedPreset
    {
        get => _settings.EqualizerPreset ?? CustomName;
        set
        {
            if (EqualizerPresets.Find(value, _settings.EqualizerUserPresets) is not { } preset) return;
            _settings.EqualizerPreset = preset.Name;
            Store(preset.ToSettings());
            ShowMain();
            _settings.EqualizerOn = true;
            OnPropertyChanged(nameof(IsOn));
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
        ShowPresetName();
        OnPropertyChanged(nameof(Preamp));
        DeleteCommand.RaiseCanExecuteChanged();
        _changed();
    }

    /// <summary>The drop-down's lines first (they gain or lose "Custom"), then the name to show among them.</summary>
    private void ShowPresetName()
    {
        OnPropertyChanged(nameof(PresetChoices));
        OnPropertyChanged(nameof(SelectedPreset));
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
        ShowPresetName();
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
