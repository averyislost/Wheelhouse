using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    private Track? _nowPlaying;
    private bool _isPlaying;
    private double _positionSeconds;
    private double _durationSeconds;
    private bool _isSeeking;
    private bool _currentFinishedCounted;

    // Where listening to the current song began (seconds): 0 normally, the saved spot for a song put back paused at
    // start, so only time actually listened in this run counts towards a play or a skip.
    private double _listenFromSeconds;

    public IAudioPlayer Player => _player;

    public Track? NowPlayingTrack => _nowPlaying;
    public long NowPlayingId => _nowPlaying?.Id ?? 0;
    public bool HasNowPlaying => _nowPlaying is not null;
    public string NowTitle => _nowPlaying?.DisplayTitle ?? "Wheelhouse";
    public string NowSubtitle => _nowPlaying is null
        ? (_library.Count == 0 ? "Add your music to get started" : "Double-click a song to play it")
        : NowPlayingDisplay.Line(_nowPlaying, _settings.NowPlayingLine);
    /// <summary>Null for a CD's song, see <see cref="NowArtworkPicture"/>.</summary>
    public string? NowArtworkPath => CdTracks.IsCd(NowPlayingId) ? null : _nowPlaying?.Path;

    /// <summary>Format shown in place of the visualizer, e.g. "FLAC".</summary>
    public string NowFormatName => _nowPlaying is null ? "" : CdTracks.IsCd(_nowPlaying.Id) ? "CD" : Core.Formats.FormatInfo.ShortName(_nowPlaying.Format);

    /// <summary>e.g. "24-bit · 44.1 kHz" for lossless, "256 kbps" for lossy.</summary>
    public string NowFormatDetail => _nowPlaying is null ? "" : FormatDetail(_nowPlaying);

    public static string FormatDetail(Track t)
    {
        var khz = t.SampleRate > 0 ? (t.SampleRate / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " kHz" : "";
        if (Core.Formats.FormatInfo.IsLossless(t.Format))
        {
            var bits = t.BitsPerSample > 0 ? t.BitsPerSample : 16;
            return khz.Length > 0 ? $"{bits}-bit · {khz}" : $"{bits}-bit";
        }
        return t.Bitrate > 0 ? $"{t.Bitrate} kbps" : khz;
    }

    /// <summary>Visualizer or audio-format readout in the Now Playing display (click toggles).</summary>
    public bool ShowVisualizer
    {
        get => _settings.ShowVisualizer;
        set
        {
            if (_settings.ShowVisualizer == value) return;
            _settings.ShowVisualizer = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    /// <summary>View ▸ Smooth Scrolling: the mouse wheel glides (the App's <c>SmoothScrolling</c> follows this).</summary>
    public bool SmoothScrolling
    {
        get => _settings.SmoothScrolling;
        set
        {
            if (_settings.SmoothScrolling == value) return;
            _settings.SmoothScrolling = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (Set(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayPauseLabel));
        }
    }

    public string PlayPauseLabel => _isPlaying ? "Pause" : "Play";

    /// <summary>Bound to the progress slider. The view sets IsSeeking while the person drags it.</summary>
    public double PositionSeconds
    {
        get => _positionSeconds;
        set
        {
            if (!Set(ref _positionSeconds, value)) return;
            OnPropertyChanged(nameof(ElapsedText));
            OnPropertyChanged(nameof(RemainingText));
            OnPropertyChanged(nameof(LeftTimeText));
            OnPropertyChanged(nameof(RightTimeText));
        }
    }

    public double DurationSeconds
    {
        get => _durationSeconds;
        private set
        {
            if (Set(ref _durationSeconds, value)) OnPropertyChanged(nameof(RightTimeText));
        }
    }

    public string ElapsedText => TimeFormat.Clock(TimeSpan.FromSeconds(_positionSeconds));
    public string RemainingText => "-" + TimeFormat.Clock(TimeSpan.FromSeconds(Math.Max(0, _durationSeconds - _positionSeconds)));

    public bool IsSeeking
    {
        get => _isSeeking;
        set
        {
            if (_isSeeking == value) return;
            _isSeeking = value;
            if (!value && _nowPlaying is not null) SeekPlayer(_positionSeconds);
        }
    }

    public double Volume
    {
        get => _settings.Volume;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(_settings.Volume - value) < 0.0001) return;
            _settings.Volume = value;
            _player.Volume = (float)value;
            OnPropertyChanged();
        }
    }

    public bool Shuffle
    {
        get => _queue.Shuffle;
        set
        {
            if (_queue.Shuffle == value) return;
            _queue.Shuffle = value;
            _settings.Shuffle = value;
            OnPropertyChanged();
        }
    }

    public RepeatMode Repeat
    {
        get => _queue.Repeat;
        set
        {
            if (_queue.Repeat == value) return;
            _queue.Repeat = value;
            _settings.Repeat = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRepeatOn));
            OnPropertyChanged(nameof(IsRepeatOne));
            OnPropertyChanged(nameof(RepeatLabel));
            PreloadNext();
        }
    }

    public bool IsRepeatOn => Repeat != RepeatMode.Off;
    public bool IsRepeatOne => Repeat == RepeatMode.One;
    public string RepeatLabel => Repeat switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat one", _ => "Repeat off" };

    /// <summary>Called by the view about four times a second.</summary>
    public void Tick()
    {
        TickSleepTimer();
        TickPodcasts();
        UpdateTaskbar();   // the red "sync failed" bar goes after a while
        if (_nowPlaying is null) return;
        IsPlaying = _player.State == PlayerState.Playing;
        var duration = _player.Duration.TotalSeconds;
        if (duration <= 0) duration = _nowPlaying.Duration.TotalSeconds;
        DurationSeconds = duration;
        if (_isSeeking || IsHeld) return;   // a held song keeps showing its saved spot
        var position = _player.Position.TotalSeconds;
        if (_seekTarget >= 0)
        {
            // Just seeked: the player jumps a moment later (after its short fade). Keep the bar on the target
            // until it gets there, so it doesn't flick back to the old spot and forward again.
            if (Math.Abs(position - _seekTarget) > 1.0 && DateTime.UtcNow < _seekHoldUntil) return;
            _seekTarget = -1;
        }
        PositionSeconds = Math.Min(position, duration);
        if (IsPlaying && !_nowPlaying.IsMusic && Math.Abs(position * 1000 - _nowPlaying.ResumeMs) > SavePlaceEveryMs) SavePlace();
    }

    private double _seekTarget = -1;
    private DateTime _seekHoldUntil;

    private void SeekPlayer(double seconds)
    {
        seconds = Math.Max(0, seconds);
        // Going back to before where listening began: the part heard again counts too.
        if (seconds < _listenFromSeconds) _listenFromSeconds = seconds;
        if (IsHeld)
        {
            // Nothing is loaded in the player: just move the spot Play will start from.
            _heldPosition = TimeSpan.FromSeconds(seconds);
            // Never later than before: listening already earned before the hold (e.g. a device that dropped out
            // mid-song) still counts.
            _listenFromSeconds = Math.Min(_listenFromSeconds, seconds);
            return;
        }
        _seekTarget = seconds;
        _seekHoldUntil = DateTime.UtcNow.AddMilliseconds(1500);
        _player.Seek(TimeSpan.FromSeconds(seconds));
    }

    // ---------- Starting playback ----------

    /// <summary>Plays a row from the current list, then continues through the rest of the list.</summary>
    public void PlayRow(TrackRowViewModel? row)
    {
        if (row is null) return;
        var list = _tracks.Select(r => r.Track).ToList();
        var index = list.FindIndex(t => t.Id == row.Id);
        if (index < 0) return;
        PlayFrom(list, index, ShowCoverFlow && CenterAlbum is { } a ? a.Title : SourceTitle);
    }

    public void PlayAlbum(AlbumViewModel? album)
    {
        if (album is null) return;
        PlayFrom(album.Group.Tracks, 0, album.Title);
    }

    public void PlayFrom(IReadOnlyList<Track> list, int index, string contextName)
    {
        if (list.Count == 0) return;
        CountCurrentListen(finished: false);
        ClearHeldSong();   // a song picked from a list plays from the start, even the held one
        _queue.Start(list.Select(t => t.Id).ToList(), index, contextName, inOrder: list.All(t => !t.IsMusic));
        StartQueueCurrent();
    }

    private void StartQueueCurrent()
    {
        // Skip over songs whose files can't be found.
        for (var attempts = 0; attempts < 50; attempts++)
        {
            var id = _queue.Current;
            if (id == 0) break;
            var track = FindTrack(id);
            if (track is not null && CanPlayTrack(track))
            {
                if (TryResumeHeld(track) || TryStartWhereLeft(track)) return;
                _currentFinishedCounted = false;
                _listenFromSeconds = 0;
                _player.Play(track.Path, track.Id, LevellingGain(track));
                return;
            }
            if (_queue.MoveNext(userInitiated: true) == 0) break;
        }
        StopPlayback();
        Activity = "Couldn't find the song's file. It may have been moved, or its drive unplugged.";
        ClearActivityLater();
    }

    public void PlayPause()
    {
        switch (_player.State)
        {
            case PlayerState.Playing:
                _player.Pause();
                IsPlaying = false;
                SavePlace();
                break;
            case PlayerState.Paused:
                _player.Resume();
                IsPlaying = true;
                break;
            default:
                if (_queue.Current != 0) StartQueueCurrent();
                else if (IsCdPlayerShown) CurrentCdPlayer?.PlaySelected();
                else if (CurrentTilePage is { } page) page.PlayWhatIsHere();
                else if (SelectedTrackList().FirstOrDefault() is { } sel) PlayRow(_tracks.FirstOrDefault(r => r.Id == sel.Id));
                else if (ShowCoverFlow && CenterAlbum is { } album) PlayAlbum(album);
                else if (_tracks.Count > 0) PlayRow(_tracks[0]);
                break;
        }
    }

    public void Next()
    {
        if (_queue.Current == 0) return;
        CountCurrentListen(finished: false);
        if (_queue.MoveNext(userInitiated: true) == 0)
        {
            StopPlayback();
            return;
        }
        StartQueueCurrent();
    }

    public void Previous()
    {
        if (_queue.Current == 0) return;
        var position = IsHeld ? _heldPosition : _player.Position;
        if (position > TimeSpan.FromSeconds(3) || _queue.MovePrevious() == 0)
        {
            PositionSeconds = 0;
            SeekPlayer(0);
            return;
        }
        CountCurrentListen(finished: false);
        StartQueueCurrent();
    }

    public void StopPlayback()
    {
        CountCurrentListen(finished: false);
        ClearHeldSong();
        _player.Stop();
        _queue.Stop();
        SetNowPlaying(null);
        if (_sleep.Mode is SleepTimerMode.AfterSong or SleepTimerMode.AfterAlbum)
        {
            _sleep.Cancel();   // nothing left to stop after
            OnSleepTimerChanged();
        }
    }

    public void SeekTo(double seconds)
    {
        PositionSeconds = seconds;
        SeekPlayer(seconds);
    }

    /// <summary>The Left and Right keys: moves within the current song, playing or paused, never past its start or end.
    /// False when no song is loaded: the keys are then free for moving through covers and tiles.</summary>
    public bool SkipSeconds(double seconds)
    {
        if (_nowPlaying is null) return false;
        if (_isSeeking || _durationSeconds <= 0) return true;   // the seek bar is being dragged, or the length isn't known
        SeekTo(Math.Clamp(_positionSeconds + seconds, 0, _durationSeconds));
        return true;
    }

    // ---------- Player events ----------

    private void OnTrackStarted(TrackStartedEventArgs e)
    {
        if (e.PreviousFinished && e.PreviousTrackId != 0)
        {
            ForgetPlace(e.PreviousTrackId);
            if (FinishCountsAsPlay(e.PreviousTrackId)) RecordPlay(e.PreviousTrackId);
            if (IsLate(e.TrackId))
            {
                PassMissedCdSong(e.PreviousTrackId, e.TrackId);
                return;
            }
            _queue.SyncTo(e.TrackId); // the player moved on by itself (gapless)
        }
        if (IsLate(e.TrackId)) return;
        _currentFinishedCounted = false;
        _listenFromSeconds = 0;
        ClearHeldSong();
        SetNowPlaying(FindTrack(e.TrackId));
        IsPlaying = true;
        PreloadNext();
    }

    /// <summary>A CD's song was stopped (its CD is being imported, ejected or has gone) or failed after the player said that it
    /// began, but before that arrived here.</summary>
    private bool IsLate(long id) => CdTracks.IsCd(id) && (_player.CurrentTrackId != id || FindTrack(id) is null);

    private void OnQueueEnded(long finishedId)
    {
        if (CdTracks.IsCd(finishedId) && finishedId != NowPlayingId) return;   // as above
        if (finishedId != 0 && !_currentFinishedCounted && FinishCountsAsPlay(finishedId)) RecordPlay(finishedId);
        _currentFinishedCounted = true;
        ForgetPlace(finishedId);
        if (StopForSleepTimer()) return;
        if (_queue.Current != 0 && FindTrack(_queue.PeekNext()) is { ResumeMs: > 0 })
        {
            // Not got ready ahead (PreloadNext): it carries on where it was left.
            _queue.MoveNext();
            StartQueueCurrent();
            return;
        }
        IsPlaying = false;
        _queue.Stop();
        SetNowPlaying(null);
    }

    private void OnPlaybackError(PlaybackErrorEventArgs e)
    {
        if (e.DeviceFailed)
        {
            // Every other song would fail too: never walk the queue. Keep the song to play showing, held where it was,
            // so Play tries again once the device is back (and closing still saves the queue).
            if (_player.State == PlayerState.Stopped && FindTrack(_queue.Current) is { } song)
            {
                // Where it was: the spot the player reported when it dropped out mid-song, else the held spot.
                var at = e.Position is { } p && e.TrackId == song.Id ? p
                    : IsHeld && _heldId == song.Id ? _heldPosition : TimeSpan.Zero;
                HoldForDevice(song, at);
            }
            else if (_player.State == PlayerState.Stopped)
            {
                Activity = DeviceFailedMessage;
                ClearActivityLater(8);
            }
            // Not stopped: the player is going again (music is playing), so there is nothing to tell.
            return;
        }
        if (CdTracks.IsCd(e.TrackId))
        {
            OnCdPlaybackError(e);
            return;
        }
        var name = _library.Get(e.TrackId)?.DisplayTitle;
        Activity = (name is null ? "" : $"“{name}”: ") + e.Message;
        ClearActivityLater(8);
        if (_player.State == PlayerState.Stopped && _queue.Current == e.TrackId)
        {
            // Try the next song rather than stopping everything.
            if (_queue.MoveNext(userInitiated: true) != 0) StartQueueCurrent();
            else SetNowPlaying(null);
        }
    }

    private void CountCurrentListen(bool finished)
    {
        if (_nowPlaying is null || _currentFinishedCounted) return;
        if (!finished) SavePlace();
        if (!_nowPlaying.IsMusic && !finished)
        {
            // An audiobook or episode is heard in pieces: only its end counts, and leaving it is no skip.
            var heard = IsHeld ? _heldPosition : _player.Position;
            if (_nowPlaying.DurationMs > 0 && heard > TimeSpan.Zero && heard.TotalMilliseconds > _nowPlaying.DurationMs - PlaceMarginMs) RecordPlay(_nowPlaying.Id);
            _currentFinishedCounted = true;
            return;
        }
        var listened = (IsHeld ? _heldPosition : _player.Position) - TimeSpan.FromSeconds(_listenFromSeconds);
        if (listened < TimeSpan.Zero) listened = TimeSpan.Zero;
        var outcome = ListenCounter.Classify(listened, _player.Duration > TimeSpan.Zero ? _player.Duration : _nowPlaying.Duration, finished);
        if (outcome == ListenOutcome.Play) RecordPlay(_nowPlaying.Id);
        else if (outcome == ListenOutcome.Skip) RecordSkip(_nowPlaying.Id);
        _currentFinishedCounted = true;
    }

    /// <summary>
    /// Whether the song that just played to its end counts as a play. Always for a song played from the start; for one
    /// put back part-way at start-up, only if the part listened in this run reaches the usual play threshold.
    /// </summary>
    private bool FinishCountsAsPlay(long finishedId)
    {
        if (_listenFromSeconds <= 0 || _nowPlaying is null || _nowPlaying.Id != finishedId || !_nowPlaying.IsMusic) return true;
        var duration = _nowPlaying.Duration;
        var listened = duration - TimeSpan.FromSeconds(_listenFromSeconds);
        return ListenCounter.Classify(listened, duration, finished: false) == ListenOutcome.Play;
    }

    private void PreloadNext()
    {
        ApplyEqualizer();   // first: a song about to start or to be got ready then has its setting there already
        if (_nowPlaying is null) return;
        var nextId = _queue.PeekNext();
        var next = nextId == 0 ? null : FindTrack(nextId);
        // "Stop after this song / album": hold the next song back, so the player stops at the end of this one.
        if (_sleep.StopsAfter(_nowPlaying, next, repeatOne: _queue.Repeat == RepeatMode.One)) _player.SetNext(null, 0);
        else if (next is not null && CanPlayTrack(next) && next.ResumeMs == 0)   // one left part-way: see OnQueueEnded
            _player.SetNext(next.Path, next.Id, _settings.KeepAlbumsGapless && IsAlbumContinuation(_nowPlaying, next), LevellingGain(next));
        else _player.SetNext(null, 0);
    }

    /// <summary>The song's volume-levelling multiplier for the chosen setting (1 when levelling is off).</summary>
    private float LevellingGain(Track track) => VolumeLevelling.Gain(track, _settings.VolumeLevelling);

    /// <summary>True when <paramref name="next"/> is the following track of the same album (same disc, next number) or CD.</summary>
    public static bool IsAlbumContinuation(Track current, Track next) =>
        (CdTracks.SameCd(current, next) || (current.AlbumKey == next.AlbumKey && current.Album.Trim().Length > 0)) &&
        Math.Max(current.DiscNumber, 1) == Math.Max(next.DiscNumber, 1) &&
        current.TrackNumber > 0 && next.TrackNumber == current.TrackNumber + 1;

    /// <summary>Opens the Playback settings window; changes apply immediately and are saved when it closes.</summary>
    private void OpenPlaybackSettings()
    {
        var vm = new PlaybackSettingsViewModel(_settings, _player);
        _ui.ShowPlaybackSettings(vm);
        SaveSettings();
        PreloadNext(); // "Keep albums gapless" may have changed
    }

    private void SetNowPlaying(Track? track)
    {
        if (_nowPlaying is not null && _rows.TryGetValue(_nowPlaying.Id, out var oldRow)) oldRow.IsNowPlaying = false;
        _nowPlaying = track;
        _ = _editor.RetryPendingWritesAsync();   // a change that couldn't be written while the old song played
        _seekTarget = -1;
        if (track is not null && _rows.TryGetValue(track.Id, out var newRow)) newRow.IsNowPlaying = true;
        foreach (var cd in _cds) cd.Player.ShowNowPlaying(NowPlayingId);
        if (track is null)
        {
            IsPlaying = false;
            PositionSeconds = 0;
            DurationSeconds = 0;
            ApplyEqualizer();   // no PreloadNext follows when nothing plays
        }
        else
        {
            DurationSeconds = track.Duration.TotalSeconds;
            PositionSeconds = 0;
        }
        UpdateNowPlaying();
        RebuildUpNext();
    }

    private void UpdateNowPlaying()
    {
        OnPropertyChanged(nameof(NowPlayingTrack));
        OnPropertyChanged(nameof(NowPlayingId));
        OnPropertyChanged(nameof(HasNowPlaying));
        OnPropertyChanged(nameof(NowTitle));
        OnPropertyChanged(nameof(NowSubtitle));
        OnPropertyChanged(nameof(NowFormatName));
        OnPropertyChanged(nameof(NowFormatDetail));
        OnPropertyChanged(nameof(NowArtworkPath));
        OnPropertyChanged(nameof(NowArtworkPicture));
    }

    private void ClearActivityLater(int seconds = 5)
    {
        var message = _activity;
        _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => _ui.Post(() =>
        {
            if (_activity == message) Activity = null;
        }));
    }
}
