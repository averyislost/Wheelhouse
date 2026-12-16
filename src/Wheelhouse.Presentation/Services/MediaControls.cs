namespace Wheelhouse.Presentation.Services;

/// <summary>A press on Windows' media controls (or a media key, which Windows sends to the same place).</summary>
public enum MediaButton { PlayPause, Play, Pause, Stop, Next, Previous }

/// <summary>The song as Windows' media controls show it. Empty texts are left out there.</summary>
public sealed record MediaSong(long Id, string Title, string Artist, string Album, string AlbumArtist, int TrackNumber);

/// <summary>
/// Decides when Windows is told the position again. Windows moves its own seek bar along while a song plays, so it only needs
/// to hear when something changed (another song, play/pause, a seek) and now and then to stay in step. Pure: the caller
/// passes the time.
/// </summary>
public sealed class MediaPositionPacer
{
    /// <summary>While playing, the position is sent again after this long.</summary>
    public static readonly TimeSpan ResendAfter = TimeSpan.FromSeconds(5);

    /// <summary>A position this far from where playing on would have got to is a seek (or Repeat One starting over).</summary>
    public const double JumpSeconds = 1.0;

    private bool _sent;
    private long _songId;
    private double _position, _duration;
    private bool _playing;
    private DateTime _at;

    /// <summary>True when Windows should be told this position now; it then counts as sent.</summary>
    public bool ShouldSend(long songId, double position, double duration, bool playing, DateTime nowUtc)
    {
        var since = nowUtc - _at;
        var expected = _position + (_playing ? since.TotalSeconds : 0);
        var send = !_sent || songId != _songId || playing != _playing || Math.Abs(duration - _duration) > 0.5
                   || Math.Abs(position - expected) > JumpSeconds
                   || (playing && since >= ResendAfter) || since < TimeSpan.Zero;   // (the PC's clock was set back)
        if (!send) return false;
        (_sent, _songId, _position, _duration, _playing, _at) = (true, songId, position, duration, playing, nowUtc);
        return true;
    }

    /// <summary>Nothing is showing any more: the next position is always sent.</summary>
    public void Reset() => _sent = false;
}
