using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// Playing CDs without importing them: which of a CD's two pages shows, and its songs among the library's in the queue. A CD
/// song has an id below 0 (<see cref="CdTracks"/>) and is found here, never in the library.
/// </summary>
public sealed partial class MainViewModel
{
    private const string DriveUnplugged = "The CD drive was unplugged.";

    // ---------- Songs of the library and of CDs ----------

    /// <summary>The song with this id: a CD's or the library's; null when it has gone.</summary>
    private Track? FindTrack(long id) => CdTracks.IsCd(id) ? CdOf(id)?.Player.Find(id) : _library.Get(id);

    private Cd? CdOf(long id) => CdTracks.IsCd(id) ? _cds.FirstOrDefault(c => c.Player.TrackIds.Contains(id)) : null;

    /// <summary>The song could start now: its CD is in and free, or its file is there.</summary>
    private bool CanPlayTrack(Track track) => CdTracks.IsCd(track.Id) ? CdOf(track.Id)?.Player.CanPlay == true : File.Exists(track.Path);

    /// <summary>A CD's songs have no play counts.</summary>
    private void RecordPlay(long id) { if (!CdTracks.IsCd(id)) _library.RecordPlay(id); }
    private void RecordSkip(long id) { if (!CdTracks.IsCd(id)) _library.RecordSkip(id); }

    /// <summary>The cover of the CD that is playing; null for a library song (its cover comes from <see cref="NowArtworkPath"/>).</summary>
    public byte[]? NowArtworkPicture => _nowPlaying is { } song ? CdOf(song.Id)?.Page.Cover : null;

    // ---------- The two pages ----------

    /// <summary>The player page for the selected CD, else null.</summary>
    public CdPlayerViewModel? CurrentCdPlayer => _currentCd?.Player;

    public bool IsCdPlayerShown => IsCdSource && _currentCd is { ShowImport: false };
    public bool IsCdImportShown => IsCdSource && _currentCd is { ShowImport: true };

    /// <summary>The CD's item was clicked while it was selected already: back to the player page. While it is being imported
    /// the import page stays.</summary>
    public void CdClicked(SourceItem item)
    {
        if (_currentCd is { } cd && ReferenceEquals(cd.Item, item) && !cd.Page.IsImporting) ShowPage(cd, import: false);
    }

    /// <summary>The player page of a CD under DEVICES, for its menu; null for anything else.</summary>
    public CdPlayerViewModel? CdPlayerFor(SourceItem item) => _cds.FirstOrDefault(c => ReferenceEquals(c.Item, item))?.Player;

    /// <summary>Play in the CD's menu: shows its player page and plays it from the start.</summary>
    public void PlayCd(CdPlayerViewModel player)
    {
        if (!player.CanPlay) return;
        Show(player, import: false);
        player.PlayCommand.Execute(null);
    }

    /// <summary>Import CD…: shows the import page. Nothing is imported until Import is pressed there.</summary>
    public void ShowCdImport(CdPlayerViewModel player) => Show(player, import: true);

    private void Show(CdPlayerViewModel player, bool import)
    {
        if (_cds.FirstOrDefault(c => ReferenceEquals(c.Player, player)) is not { } cd) return;
        SelectedSource = cd.Item;
        ClosePorthole();   // also when it was selected already
        ShowPage(cd, import);
    }

    private void ShowPage(Cd cd, bool import)
    {
        if (cd.ShowImport != import)
        {
            if (!import) LeaveImportPage(cd);
            cd.ShowImport = import;
        }
        if (!ReferenceEquals(cd, _currentCd)) return;
        RaiseCdPageChanged();
        // A disc that has gone only stayed to show its results.
        if (!import && cd.Page is { IsDiscOut: true, IsImporting: false }) _ui.Post(SyncCds);
    }

    /// <summary>The results have been seen: coming back to this CD shows its player page.</summary>
    private static void LeaveImportPage(Cd cd)
    {
        if (cd.ShowImport && !cd.Page.IsImporting) cd.ResultsSeen = true;
    }

    private void RaiseCdPageChanged()
    {
        OnPropertyChanged(nameof(CurrentCdPlayer));
        OnPropertyChanged(nameof(IsCdPlayerShown));
        OnPropertyChanged(nameof(IsCdImportShown));
        OnPropertyChanged(nameof(CanPlayPause));
    }

    // ---------- What the player pages report ----------

    internal void OnCdCanPlayChanged() => OnPropertyChanged(nameof(CanPlayPause));

    internal void OnCdNamesChanged(CdPlayerViewModel player)
    {
        if (_nowPlaying is { } song && player.Find(song.Id) is { } renamed)
        {
            _nowPlaying = renamed;
            UpdateNowPlaying();
        }
        if (UpNext.Any(q => player.TrackIds.Contains(q.Id))) RebuildUpNext();
    }

    internal void OnCdCoverChanged(CdPlayerViewModel player)
    {
        if (player.TrackIds.Contains(NowPlayingId)) OnPropertyChanged(nameof(NowArtworkPicture));
    }

    internal void OnCdPartUnreadable(string title)
    {
        Activity = $"Part of “{title}” couldn't be read, so it is silent.";
        ClearActivityLater(8);
    }

    // ---------- The CD can't be played any more ----------

    /// <summary>
    /// The drive is needed for something else, or the disc has gone: the CD's songs leave the queue, and if one of them was playing,
    /// playback stops. Library songs that were waiting stay, the next one loaded paused, so Play carries on with them.
    /// </summary>
    private void TakeCdOutOfPlayback(Cd cd)
    {
        var ids = cd.Player.TrackIds;
        // The player went on to the CD by itself and that news hasn't arrived yet: the song before is over.
        if (_queue.Current != 0 && !ids.Contains(_queue.Current) && _player.State != PlayerState.Stopped && ids.Contains(_player.CurrentTrackId))
            _queue.SyncTo(_player.CurrentTrackId);
        if (!ids.Contains(_queue.Current) && !ids.Contains(NowPlayingId))
        {
            if (_queue.Contains(ids)) _queue.RemoveTracks(ids);
            return;
        }
        ClearHeldSong();
        _player.Stop();
        var rest = _queue.SaveState() is { } state ? PlaybackQueue.Clean(state, id => !ids.Contains(id), Repeat == RepeatMode.All) : null;
        if (rest is not null && _queue.RestoreState(rest))
        {
            LoadQueueCurrentPaused(TimeSpan.Zero);
            return;
        }
        _queue.Stop();
        SetNowPlaying(null);
        if (_sleep.Mode is SleepTimerMode.AfterSong or SleepTimerMode.AfterAlbum)
        {
            _sleep.Cancel();   // nothing left to stop after
            OnSleepTimerChanged();
        }
    }

    /// <summary>
    /// A song ended and the CD song after it failed at once, so it never counted as playing. Without this the finished song would
    /// stay, and Play would start it again.
    /// </summary>
    private void PassMissedCdSong(long finishedId, long cdSongId)
    {
        // Something else was started, stopped or held since: that stands.
        if (_queue.Current != finishedId || IsHeld || (_player.State != PlayerState.Stopped && _player.CurrentTrackId != 0)) return;
        _currentFinishedCounted = true;
        if (FindTrack(cdSongId) is not null)
        {
            _queue.SyncTo(cdSongId);   // the player's error comes next, and goes on from this song
            return;
        }
        // The CD has gone, and its songs have left the queue.
        _player.Stop();
        if (_queue.MoveNext() != 0)
        {
            LoadQueueCurrentPaused(TimeSpan.Zero);
            return;
        }
        _queue.Stop();
        SetNowPlaying(null);
    }

    /// <summary>A CD song couldn't be opened or read on: the CD or its drive is the trouble, so its other songs aren't tried.</summary>
    private void OnCdPlaybackError(PlaybackErrorEventArgs e)
    {
        if (CdOf(e.TrackId) is not { } cd) return;   // already dealt with: the CD is no longer there
        TakeCdOutOfPlayback(cd);
        Activity = e.Message;
        ClearActivityLater(8);
    }
}
