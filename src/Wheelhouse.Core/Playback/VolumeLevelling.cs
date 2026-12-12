using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Playback;

/// <summary>How songs are made equally loud while playing (Playback Settings).</summary>
public enum VolumeLevellingMode
{
    /// <summary>Songs play exactly as they are.</summary>
    Off,

    /// <summary>Each song at about the same loudness (its own ReplayGain / Sound Check value).</summary>
    BySong,

    /// <summary>Each album at about the same loudness, keeping the quiet and loud songs of an album as they are.</summary>
    ByAlbum,
}

/// <summary>
/// The fixed gain a song plays at for volume levelling. It comes from the song's ReplayGain or Sound Check value
/// (<see cref="Track.SoundCheckDb"/>) or, "By album", the album gain (falling back to the song's own value). Turning a
/// song down is always fine; turning one up never makes it clip: the boost is limited by the song's peak, or to
/// <see cref="MaxBoostWithoutPeakDb"/> when the peak isn't known.
/// </summary>
public static class VolumeLevelling
{
    /// <summary>The most a song is turned up when its peak isn't known.</summary>
    public const double MaxBoostWithoutPeakDb = 6.0;

    /// <summary>The gain in dB for a song (0 = unchanged).</summary>
    public static double GainDb(Track track, VolumeLevellingMode mode)
    {
        // Off, or a value from a damaged or newer settings file: leave the song as it is.
        if (mode is not (VolumeLevellingMode.BySong or VolumeLevellingMode.ByAlbum)) return 0;
        var byAlbum = mode == VolumeLevellingMode.ByAlbum;
        var gain = byAlbum ? track.AlbumGainDb ?? track.SoundCheckDb : track.SoundCheckDb;
        if (gain is not { } db || !double.IsFinite(db)) return 0;
        if (db <= 0) return db;
        // By album, the whole album is raised together, so the album's loudest moment sets the limit (keeping the
        // songs' balance); by song, the song's own peak (the album peak is never lower, so it is a safe stand-in).
        var peak = byAlbum ? track.AlbumPeak ?? track.TrackPeak : track.TrackPeak ?? track.AlbumPeak;
        var limit = peak is { } p && p > 0 ? Math.Max(0, -20 * Math.Log10(p)) : MaxBoostWithoutPeakDb;
        return Math.Min(db, limit);
    }

    /// <summary>The same gain as a multiplier for the samples (1 = unchanged).</summary>
    public static float Gain(Track track, VolumeLevellingMode mode) => (float)Math.Pow(10, GainDb(track, mode) / 20);
}
