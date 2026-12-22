using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One row in the song list. Reads straight from the track, so a refresh is just a property-changed event.</summary>
public sealed class TrackRowViewModel : ObservableObject
{
    private bool _isNowPlaying;

    public TrackRowViewModel(Track track) => Track = track;

    public Track Track { get; }
    public long Id => Track.Id;
    public string TrackNumber => Track.TrackNumber > 0 ? Track.TrackNumber.ToString() : "";
    public string Title => Track.DisplayTitle;
    public string Time => TimeFormat.Clock(Track.Duration);
    public string Artist => Track.Artist;
    public string Album => Track.Album;
    public string Genre => Track.Genre;
    public string Year => Track.Year > 0 ? Track.Year.ToString() : "";
    public int Stars => Track.Stars;
    public string RatingText => Track.Stars == 0 ? "" : new string('★', Track.Stars) + new string('☆', 5 - Track.Stars);
    public string Plays => Track.PlayCount > 0 ? Track.PlayCount.ToString("N0") : "";
    public string SourceFormat => FormatInfo.Describe(Track);
    public string IpodFormat => FormatInfo.PlanForIpod(Track).Label;
    public bool IpodConverts => FormatInfo.PlanForIpod(Track).Action is not IpodAction.Copy;

    // Columns the column chooser can add.
    public string AlbumArtist => Track.AlbumArtist;
    public string Composer => Track.Composer;
    public string Disc => Track.DiscNumber <= 0 ? "" : Track.DiscCount > 1 ? $"{Track.DiscNumber} of {Track.DiscCount}" : Track.DiscNumber.ToString();
    public string DateAdded => DateText(Track.DateAddedUtc == default ? null : Track.DateAddedUtc);
    public string LastPlayed => DateText(Track.LastPlayedUtc);
    public string Skips => Track.SkipCount > 0 ? Track.SkipCount.ToString("N0") : "";
    public string BitRate => Track.Bitrate > 0 ? $"{Track.Bitrate:N0} kbps" : "";
    public string SampleRate => Track.SampleRate > 0 ? $"{Track.SampleRate / 1000.0:0.#} kHz" : "";
    public string Size => Track.FileSize > 0 ? TimeFormat.Size(Track.FileSize) : "";

    /// <summary>A date and time in the PC's own short format, local time; empty when unknown.</summary>
    public static string DateText(DateTime? utc) =>
        utc is { } d && d != default ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime().ToString("g") : "";

    public bool IsNowPlaying
    {
        get => _isNowPlaying;
        set => Set(ref _isNowPlaying, value);
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>Two letters shown where there is no picture.</summary>
public static class TileText
{
    public static string Initials(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !w.Equals("the", StringComparison.OrdinalIgnoreCase) && char.IsLetterOrDigit(w[0])).ToList();
        if (words.Count == 0) return "♪";
        return words.Count == 1 ? words[0][..Math.Min(2, words[0].Length)] : $"{words[0][0]}{words[1][0]}";
    }
}

public sealed class AlbumViewModel
{
    public AlbumViewModel(LibraryQuery.AlbumGroup group) => Group = group;

    public LibraryQuery.AlbumGroup Group { get; }
    public string Key => Group.Key;
    public string Title => Group.Title;
    public string Artist => Group.Artist;
    public string YearText => Group.Year > 0 ? Group.Year.ToString() : "";
    public string Subtitle => Group.Year > 0 ? $"{Group.Artist} · {Group.Year}" : Group.Artist;

    /// <summary>The file the cover is read from (embedded art or an image beside it).</summary>
    public string ArtworkPath => Group.FirstTrack.Path;

    /// <summary>Two letters shown on albums with no artwork.</summary>
    public string Initials => TileText.Initials(Group.Title);
}

/// <summary>An entry in a column of the column browser. Value null means "All".</summary>
public sealed record BrowserItem(string Label, string? Value)
{
    public override string ToString() => Label;
}

public enum SourceKind
{
    Music,
    Playlist,
    SmartPlaylist,
    /// <summary>A plugged-in iPod (shown under DEVICES; its page replaces the song list).</summary>
    Ipod,
    /// <summary>An audio CD in a drive (also under DEVICES, with its own page).</summary>
    Cd,
    /// <summary>The pages of tiles under Music.</summary>
    Artists,
    Albums,
    Genres,
    /// <summary>The song list with the newest songs.</summary>
    RecentlyAdded,
    /// <summary>A page of tiles, a book each.</summary>
    Audiobooks,
    /// <summary>The page of subscribed shows and their episodes.</summary>
    Podcasts,
}

public sealed class SourceItem : ObservableObject
{
    private string _name;

    public SourceItem(SourceKind kind, string name, long playlistId = 0, string? deviceRoot = null)
    {
        Kind = kind;
        _name = name;
        PlaylistId = playlistId;
        DeviceRoot = deviceRoot;
    }

    public SourceKind Kind { get; }
    public long PlaylistId { get; }
    /// <summary>The drive root of an iPod or CD source ("E:\"); null for everything else.</summary>
    public string? DeviceRoot { get; }
    public bool IsIpod => Kind == SourceKind.Ipod;
    public bool IsCd => Kind == SourceKind.Cd;
    /// <summary>It has a page of its own in place of the song list.</summary>
    public bool IsDevice => IsIpod || IsCd;
    /// <summary>Which sidebar list shows it: "Library", "Devices" or "Playlists".</summary>
    public string Group => Kind switch
    {
        SourceKind.Music or SourceKind.Artists or SourceKind.Albums or SourceKind.Genres or SourceKind.RecentlyAdded
            or SourceKind.Audiobooks or SourceKind.Podcasts => "Library",
        SourceKind.Ipod or SourceKind.Cd => "Devices",
        _ => "Playlists",
    };
    /// <summary>Shown indented under Music.</summary>
    public bool IsNested => Kind is SourceKind.Artists or SourceKind.Albums or SourceKind.Genres or SourceKind.RecentlyAdded;
    /// <summary>A page of tiles in place of the song list.</summary>
    public bool IsTilePage => Kind is SourceKind.Artists or SourceKind.Albums or SourceKind.Genres or SourceKind.Audiobooks;
    public bool IsPlaylist => Kind is SourceKind.Playlist or SourceKind.SmartPlaylist;
    public bool IsSmart => Kind == SourceKind.SmartPlaylist;
    public bool CanAcceptSongs => Kind == SourceKind.Playlist;

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public override string ToString() => Name;
}

public sealed class QueueItemViewModel
{
    public QueueItemViewModel(int index, Track track, bool queued)
    {
        Index = index;
        Track = track;
        IsQueued = queued;
    }

    public int Index { get; }
    public Track Track { get; }
    public long Id => Track.Id;
    public string Title => Track.DisplayTitle;
    public string Artist => Track.Artist;
    public string Time => TimeFormat.Clock(Track.Duration);
    public bool IsQueued { get; }
    public string ArtworkPath => Track.Path;
}
