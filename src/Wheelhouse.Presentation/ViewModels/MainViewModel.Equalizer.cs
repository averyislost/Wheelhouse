using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The equalizer: tells the player which setting each song gets, and saves the person's changes.</summary>
public sealed partial class MainViewModel
{
    private EqualizerViewModel? _equalizer;
    private int _equalizerSaveVersion;

    /// <summary>What the Equalizer window shows (made when first asked for).</summary>
    public EqualizerViewModel Equalizer
    {
        get
        {
            if (_equalizer is null)
            {
                _equalizer = new EqualizerViewModel(_settings, _ui, OnEqualizerChanged, CountSongsUsingPresetAsync, ClearPresetFromSongsAsync,
                    saveNow: FlushEqualizerSave);
                UpdateEqualizerNote();
            }
            return _equalizer;
        }
    }

    public RelayCommand EqualizerCommand { get; private set; } = null!;

    private void CreateEqualizerCommands() => EqualizerCommand = new RelayCommand(() => _ui.ShowEqualizer(Equalizer));

    /// <summary>
    /// Sends the player the setting of the playing song and of the next one, and updates the window's note. The sound
    /// changes at the join between two songs only if the next one's setting is there already, so this runs whenever
    /// either song, their presets or a setting changes: from <see cref="PreloadNext"/> (every song start, load and queue
    /// change), when nothing plays any more, when the library's songs change and from the Equalizer window.
    /// </summary>
    private void ApplyEqualizer()
    {
        // The queue's song and the player's can be ahead of the one showing for a moment: a song about to start, or one
        // the player went on to by itself before that news arrived here.
        long[] ids = [_queue.Current, _player.CurrentTrackId, _queue.PeekNext()];
        // The showing song itself comes last: it keeps its setting even when it has just been removed from the library.
        var songs = ids.Select(id => id == 0 ? null : FindTrack(id)).Append(_nowPlaying);
        _player.SetEqualizer(EqualizerChooser.Plan(_settings.EqualizerOn, _settings.EqualizerMain, songs, _settings.EqualizerUserPresets));
        UpdateEqualizerNote();
    }

    private void UpdateEqualizerNote()
    {
        if (_equalizer is null) return;
        var own = _settings.EqualizerOn && _nowPlaying is { } song && !CdTracks.IsCd(song.Id)
            ? EqualizerPresets.Find(song.EqPreset, _settings.EqualizerUserPresets) : null;
        _equalizer.NowPlayingNote = own is null ? null : $"Now playing uses “{own.Name}” (set on this song)";
    }

    private void OnEqualizerChanged()
    {
        ApplyEqualizer();
        // Saved after 400 ms without another change: dragging a slider changes it many times a second.
        var version = ++_equalizerSaveVersion;
        _ = Task.Delay(400).ContinueWith(_ => _ui.Post(() => { if (version == _equalizerSaveVersion) SaveSettings(); }), TaskScheduler.Default);
    }

    /// <summary>Saves the settings now instead of a moment after the last equalizer change (on exit, and in tests).</summary>
    internal void FlushEqualizerSave()
    {
        _equalizerSaveVersion++;
        SaveSettings();
    }

    private static bool UsesPreset(Track song, string name) => string.Equals(song.EqPreset, name, StringComparison.OrdinalIgnoreCase);

    // Both go through the whole library, so not on the UI thread.
    private Task<int> CountSongsUsingPresetAsync(string name) => Task.Run(() => _library.Snapshot().Count(t => UsesPreset(t, name)));

    // Asked again for each song as it is changed: an edit may have given it another preset since the snapshot.
    private Task ClearPresetFromSongsAsync(string name) => Task.Run(() =>
        _library.Update(_library.Snapshot().Where(t => UsesPreset(t, name)).Select(t => t.Id).ToList(),
            t => { if (UsesPreset(t, name)) t.EqPreset = null; }));
}
