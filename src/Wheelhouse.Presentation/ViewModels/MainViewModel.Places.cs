using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>Audiobooks and podcast episodes carry on where they were left: the place is kept in the library
/// (<see cref="Track.ResumeMs"/>), so it also travels to and from the iPod.</summary>
public sealed partial class MainViewModel
{
    /// <summary>While playing, the place is saved this often, so a crash loses at most this much.</summary>
    private const double SavePlaceEveryMs = 30_000;

    /// <summary>A place this close to the start or the end isn't worth keeping: it plays from the start next time.</summary>
    internal const double PlaceMarginMs = 5_000;

    /// <summary>The place to keep for a file of this length; 0 = none.</summary>
    internal static long PlaceToKeep(double positionMs, double durationMs) =>
        positionMs < PlaceMarginMs || (durationMs > 0 && positionMs > durationMs - PlaceMarginMs) ? 0 : (long)positionMs;

    /// <summary>Keeps where the audiobook or episode playing (or paused) is. Nothing for music.</summary>
    private void SavePlace()
    {
        if (_nowPlaying is not { IsMusic: false } track || _currentFinishedCounted) return;
        if (!IsHeld && _player.CurrentTrackId != track.Id) return;   // the player has moved on already
        var position = (IsHeld ? _heldPosition : _player.Position).TotalMilliseconds;
        SetPlace(track.Id, PlaceToKeep(position, track.DurationMs));
    }

    /// <summary>It was heard to the end.</summary>
    private void ForgetPlace(long id) => SetPlace(id, 0);

    private void SetPlace(long id, long ms)
    {
        if (_library.Get(id) is { } track && track.ResumeMs != ms)
            _library.Update([id], t => t.ResumeMs = ms, LibraryChangeKind.StatsUpdated);
    }

    /// <summary>Starts an audiobook or episode where it was left. False when there is no such place (or the file can't be
    /// opened there), so the caller plays it the usual way.</summary>
    private bool TryStartWhereLeft(Track track)
    {
        if (track.IsMusic || track.ResumeMs <= 0) return false;
        var position = TimeSpan.FromMilliseconds(track.ResumeMs);
        switch (_player.Load(track.Path, track.Id, position, LevellingGain(track)))
        {
            case LoadResult.Ok:
                ShowLoaded(track, position);
                _player.Resume();
                IsPlaying = true;
                return true;
            case LoadResult.DeviceFailed:
                HoldForDevice(track, position);
                return true;
            default:
                return false;
        }
    }
}
