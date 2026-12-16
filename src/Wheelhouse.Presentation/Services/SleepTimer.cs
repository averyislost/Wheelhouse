using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Services;

/// <summary>What the sleep timer is waiting for (Controls menu).</summary>
public enum SleepTimerMode
{
    Off,

    /// <summary>Stop when the song that is playing ends.</summary>
    AfterSong,

    /// <summary>Stop when the album that is playing ends (the next song is from another album, or there is none).</summary>
    AfterAlbum,

    /// <summary>Fade out and pause after a number of minutes.</summary>
    AfterMinutes,
}

/// <summary>
/// "Stop after this song", "Stop after this album" and the 15 / 30 / 45 / 60 minute sleep timer. It only decides; the
/// main view model does the stopping. One-shot: once it has stopped playback it turns itself off. The clock can be
/// swapped for a fake one in tests.
/// </summary>
public sealed class SleepTimer
{
    /// <summary>The minute choices in the Sleep Timer menu.</summary>
    public static readonly IReadOnlyList<int> MinuteChoices = [15, 30, 45, 60];

    /// <summary>How long the sleep timer's fade-out lasts.</summary>
    public const int FadeOutMs = 5000;

    private DateTime _endsAtUtc;

    public SleepTimer(Func<DateTime>? clock = null) => Clock = clock ?? (() => DateTime.UtcNow);

    /// <summary>The current time (UTC). Tests replace it.</summary>
    public Func<DateTime> Clock { get; set; }

    public SleepTimerMode Mode { get; private set; }

    /// <summary>The minutes chosen for <see cref="SleepTimerMode.AfterMinutes"/>; 0 otherwise.</summary>
    public int Minutes { get; private set; }

    public bool IsSet => Mode != SleepTimerMode.Off;

    public void StopAfterSong() => Set(SleepTimerMode.AfterSong, 0);

    public void StopAfterAlbum() => Set(SleepTimerMode.AfterAlbum, 0);

    /// <summary>Fades out and pauses <paramref name="minutes"/> from now; 0 or less turns the timer off.</summary>
    public void StopAfterMinutes(int minutes)
    {
        if (minutes <= 0) Cancel();
        else
        {
            Set(SleepTimerMode.AfterMinutes, minutes);
            _endsAtUtc = Clock() + TimeSpan.FromMinutes(minutes);
        }
    }

    public void Cancel() => Set(SleepTimerMode.Off, 0);

    private void Set(SleepTimerMode mode, int minutes)
    {
        Mode = mode;
        Minutes = minutes;
    }

    /// <summary>
    /// True when playback should stop at the end of <paramref name="current"/> instead of going on to
    /// <paramref name="next"/> (null = nothing follows). Used to hold back the next song from the player. With
    /// <paramref name="repeatOne"/> the song would only play again, so the album counts as ending with this play.
    /// </summary>
    public bool StopsAfter(Track? current, Track? next, bool repeatOne = false) => Mode switch
    {
        SleepTimerMode.AfterSong => current is not null,
        SleepTimerMode.AfterAlbum => current is not null && (repeatOne || next is null || !SameAlbum(current, next)),
        _ => false,
    };

    /// <summary>True when <paramref name="next"/> belongs to the same album as <paramref name="current"/>. Songs with
    /// no album name never count as one album; a CD always does.</summary>
    public static bool SameAlbum(Track current, Track next) =>
        CdTracks.SameCd(current, next) || (current.Album.Trim().Length > 0 && current.AlbumKey == next.AlbumKey);

    /// <summary>True once the minutes have run out (only for <see cref="SleepTimerMode.AfterMinutes"/>).</summary>
    public bool IsDue => Mode == SleepTimerMode.AfterMinutes && Clock() >= _endsAtUtc;

    /// <summary>Time left on the minute timer; zero for the other modes.</summary>
    public TimeSpan Remaining => Mode == SleepTimerMode.AfterMinutes && _endsAtUtc > Clock() ? _endsAtUtc - Clock() : TimeSpan.Zero;

    /// <summary>The short note for the status line, or null when the timer is off.</summary>
    public string? Note => Mode switch
    {
        SleepTimerMode.AfterSong => "Stopping after this song",
        SleepTimerMode.AfterAlbum => "Stopping after this album",
        SleepTimerMode.AfterMinutes => Remaining is var left && left > TimeSpan.Zero
            ? $"Sleep timer: {Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} min left"
            : "Sleep timer: stopping now",
        _ => null,
    };
}
