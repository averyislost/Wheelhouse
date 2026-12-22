using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>Remembering the queue between runs: saved on close, put back (paused) on start.</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// What to save when Wheelhouse closes: the song, how far into it, Up Next, the list it plays from and the shuffle
    /// order. Null when nothing is loaded (the old file is then removed). A CD's songs are left out.
    /// </summary>
    public PlaybackQueueState? CapturePlaybackState()
    {
        if (_nowPlaying is null) return null;
        SavePlace();
        var state = _queue.SaveState();
        if (state is null) return null;
        var position = IsHeld ? _heldPosition : _player.Position;
        state.PositionMs = Math.Max(0, (long)position.TotalMilliseconds);
        // The next run may have another CD in the drive: only library songs are kept. (An older list of songs has none to lose.)
        var hasCd = CdTracks.IsCd(state.CurrentId) || state.Order.Any(CdTracks.IsCd) || state.UpNext.Any(CdTracks.IsCd) || state.Context.Any(CdTracks.IsCd);
        return hasCd ? PlaybackQueue.Clean(state, id => !CdTracks.IsCd(id), _queue.Repeat == RepeatMode.All) : state;
    }

    /// <summary>
    /// Reads playback-state.json and loads the saved song paused at its position, with Up Next and the shuffle order as
    /// they were. Reading and checking the ids runs off the UI thread. Songs removed since are skipped quietly; a missing
    /// or damaged file, or nothing left to play, starts empty with no message. Does nothing if a song was started
    /// meanwhile.
    /// </summary>
    public async Task RestorePlaybackAsync(PlaybackStateStore store)
    {
        PlaybackQueueState? state;
        var repeatAll = _queue.Repeat == RepeatMode.All;
        try
        {
            state = await Task.Run(() => store.Load() is { } saved ? PlaybackQueue.Clean(saved, id => _library.Get(id) is not null, repeatAll) : null);
        }
        catch (Exception)
        {
            return;   // not worth a message: start empty
        }
        if (state is null) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try { ApplyRestoredState(state); }
            finally { done.TrySetResult(); }
        });
        await done.Task;
    }

    private void ApplyRestoredState(PlaybackQueueState state)
    {
        if (_nowPlaying is not null || _queue.Current != 0) return;   // the person already started something
        if (!_queue.RestoreState(state)) return;
        if (_settings.Shuffle != _queue.Shuffle)
        {
            _settings.Shuffle = _queue.Shuffle;
            OnPropertyChanged(nameof(Shuffle));
        }
        LoadQueueCurrentPaused(TimeSpan.FromMilliseconds(state.PositionMs));
    }

    /// <summary>
    /// Loads the queue's current song paused at <paramref name="position"/> (Play carries on from there). Songs whose
    /// files are gone are passed over, starting the next one from the beginning. False, with the queue emptied, when
    /// none could be loaded.
    /// </summary>
    private bool LoadQueueCurrentPaused(TimeSpan position)
    {
        ClearHeldSong();
        for (var attempts = 0; attempts < 50; attempts++)
        {
            var id = _queue.Current;
            if (id == 0) break;
            var track = FindTrack(id);
            var result = track is not null && CanPlayTrack(track)
                ? _player.Load(track.Path, track.Id, position, LevellingGain(track))
                : LoadResult.FileFailed;
            if (result == LoadResult.Ok)
            {
                ShowLoaded(track!, position);
                return true;
            }
            if (result == LoadResult.DeviceFailed)
            {
                // The sound device is the problem, not the song: every other song would fail too. Keep the queue
                // and show the song where it was, so Play can try again (and closing still saves it).
                HoldForDevice(track!, position);
                return true;
            }
            position = TimeSpan.Zero;
            if (_queue.MoveNext(userInitiated: true) == 0) break;
        }
        _queue.Stop();
        SetNowPlaying(null);
        return false;
    }

    /// <summary>Shows a song opened (or held) paused at <paramref name="position"/>. With <paramref name="sameListen"/>
    /// it is the song already showing carrying on (after a device drop-out), so what was listened to so far still
    /// counts; otherwise only time listened from here on counts as a play.</summary>
    private void ShowLoaded(Track track, TimeSpan position, bool sameListen = false)
    {
        if (!sameListen)
        {
            _currentFinishedCounted = false;
            _listenFromSeconds = position.TotalSeconds;
        }
        SetNowPlaying(track);
        IsPlaying = false;
        PositionSeconds = Math.Min(position.TotalSeconds, Math.Max(DurationSeconds, 0));
        PreloadNext();
    }

    // A song shown in Now Playing that the player couldn't open because the audio device failed: where it was, so the
    // position shows, is saved on exit and is where Play starts.
    private long _heldId;
    private TimeSpan _heldPosition;

    /// <summary>True when the song showing is one the audio device couldn't open (the player has nothing loaded).</summary>
    private bool IsHeld => _heldId != 0 && _nowPlaying?.Id == _heldId;

    private void ClearHeldSong()
    {
        _heldId = 0;
        _heldPosition = TimeSpan.Zero;
    }

    /// <summary>
    /// Play on a held song: open it at its saved spot (0:00 included) and start it. True when that was dealt with:
    /// it plays, or the device still fails and the song stays held with a message. False (nothing held any more) when
    /// it isn't the held song, or its file now fails, so the caller plays it the usual way.
    /// </summary>
    private bool TryResumeHeld(Track track)
    {
        if (!IsHeld || track.Id != _heldId) { ClearHeldSong(); return false; }
        var position = _heldPosition;
        switch (_player.Load(track.Path, track.Id, position, LevellingGain(track)))
        {
            case LoadResult.Ok:
                ClearHeldSong();
                ShowLoaded(track, position, sameListen: true);
                _player.Resume();
                IsPlaying = true;
                return true;
            case LoadResult.DeviceFailed:
                HoldForDevice(track, position);
                return true;
            default:
                ClearHeldSong();
                return false;
        }
    }

    /// <summary>
    /// The sound device couldn't be opened for <paramref name="track"/>: keep it showing (not playing) at
    /// <paramref name="position"/> with the queue untouched, so Play can try again and closing still saves it.
    /// </summary>
    private void HoldForDevice(Track track, TimeSpan position)
    {
        var sameListen = _nowPlaying?.Id == track.Id && !_currentFinishedCounted;   // dropped out mid-song
        _heldId = track.Id;
        _heldPosition = position;
        ShowLoaded(track, position, sameListen);
        Activity = DeviceFailedMessage;
        ClearActivityLater(8);
    }

    internal const string DeviceFailedMessage = "Couldn't open the audio device. Check it's plugged in, then press Play.";
}
