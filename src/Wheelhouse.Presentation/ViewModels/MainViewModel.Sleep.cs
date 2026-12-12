using System.Globalization;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>Controls menu: "Stop After This Song", "Stop After This Album" and the sleep timer.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The timer behind the menu items (tests swap its clock).</summary>
    internal SleepTimer SleepTimer => _sleep;

    public bool IsStopAfterSong => _sleep.Mode == SleepTimerMode.AfterSong;
    public bool IsStopAfterAlbum => _sleep.Mode == SleepTimerMode.AfterAlbum;

    /// <summary>The minutes the sleep timer was set to; 0 when it isn't counting down.</summary>
    public int SleepTimerMinutes => _sleep.Mode == SleepTimerMode.AfterMinutes ? _sleep.Minutes : 0;

    public RelayCommand StopAfterSongCommand { get; private set; } = null!;
    public RelayCommand StopAfterAlbumCommand { get; private set; } = null!;

    /// <summary>Parameter: the minutes (15, 30, 45, 60); 0 turns the sleep timer off.</summary>
    public RelayCommand SleepTimerCommand { get; private set; } = null!;

    private void CreateSleepTimerCommands()
    {
        StopAfterSongCommand = new RelayCommand(() =>
        {
            if (IsStopAfterSong) _sleep.Cancel();
            else _sleep.StopAfterSong();
            OnSleepTimerChanged();
        });
        StopAfterAlbumCommand = new RelayCommand(() =>
        {
            if (IsStopAfterAlbum) _sleep.Cancel();
            else _sleep.StopAfterAlbum();
            OnSleepTimerChanged();
        });
        SleepTimerCommand = new RelayCommand(p =>
        {
            _sleep.StopAfterMinutes(Convert.ToInt32(p, CultureInfo.InvariantCulture));
            OnSleepTimerChanged();
        });
    }

    private void OnSleepTimerChanged()
    {
        OnPropertyChanged(nameof(IsStopAfterSong));
        OnPropertyChanged(nameof(IsStopAfterAlbum));
        OnPropertyChanged(nameof(SleepTimerMinutes));
        ComposeStatus();
        PreloadNext();   // holds back (or brings back) the next song
    }

    /// <summary>Called on every tick: fades out and pauses when the minutes are up, and keeps the note current.</summary>
    private void TickSleepTimer()
    {
        if (_sleep.IsDue)
        {
            _sleep.Cancel();
            if (_player.State == PlayerState.Playing)
            {
                _player.Pause(Services.SleepTimer.FadeOutMs);
                IsPlaying = false;
            }
            OnSleepTimerChanged();
        }
        else if (_sleep.Note != _sleepNote) ComposeStatus();
    }

    /// <summary>
    /// The player stopped at the end of a song. If that was "Stop after this song / album", the timer turns off and the
    /// next song is loaded paused at its start, so Play carries on. False when the timer wasn't the reason (or nothing
    /// follows), and playback ends as usual.
    /// </summary>
    private bool StopForSleepTimer()
    {
        if (_sleep.Mode is not (SleepTimerMode.AfterSong or SleepTimerMode.AfterAlbum)) return false;
        _sleep.Cancel();
        OnSleepTimerChanged();
        if (_queue.MoveNext() == 0) return false;
        LoadQueueCurrentPaused(TimeSpan.Zero);
        return true;
    }
}
