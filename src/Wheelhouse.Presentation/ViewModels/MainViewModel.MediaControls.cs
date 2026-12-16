using Wheelhouse.Core.Playback;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// Windows' media controls (the volume pop-up, the lock screen, the media keys): the song they show and what their buttons do.
/// App/Services/WindowsMediaControls passes it all to and from Windows.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The song for Windows' media controls; null when nothing is loaded (they then don't show Wheelhouse).</summary>
    public MediaSong? MediaSong => _nowPlaying is not { } song ? null : new MediaSong(
        song.Id, song.DisplayTitle,
        (string.IsNullOrWhiteSpace(song.Artist) ? song.AlbumArtist : song.Artist).Trim(),
        song.Album.Trim(), song.AlbumArtist.Trim(), Math.Max(0, song.TrackNumber));

    /// <summary>A button on Windows' media controls, or a media key. Unlike the Play/Pause button, "Play" never pauses and
    /// "Pause" never starts: Windows may send either twice.</summary>
    public void OnMediaButton(MediaButton button)
    {
        switch (button)
        {
            case MediaButton.PlayPause: PlayPause(); break;
            case MediaButton.Play when _player.State != PlayerState.Playing: PlayPause(); break;
            case MediaButton.Pause when _player.State == PlayerState.Playing: PlayPause(); break;
            case MediaButton.Stop: StopPlayback(); break;
            case MediaButton.Next: Next(); break;
            case MediaButton.Previous: Previous(); break;
        }
    }

    /// <summary>The seek bar on Windows' media controls was moved.</summary>
    public void OnMediaSeek(TimeSpan position)
    {
        if (_nowPlaying is null) return;
        SeekTo(Math.Clamp(position.TotalSeconds, 0, Math.Max(0, _durationSeconds)));
    }
}
