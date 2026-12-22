using System.Text.Json;
using System.Text.Json.Serialization;
using Wheelhouse.Core.Library;

namespace Wheelhouse.Presentation.Services;

public enum AppTheme
{
    Light,
    Dark,
}

public enum LibraryViewMode
{
    CoverFlow,
    Browser,
}

public enum RepeatMode
{
    Off,
    All,
    One,
}

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Light;
    /// <summary>The accent colour's name (see <see cref="AccentPalette"/>). Null, or a name not in the list, = Blue;
    /// older settings files don't have it.</summary>
    public string? Accent { get; set; }
    /// <summary>The Now Playing display's colour (see <see cref="DisplayPalette"/>). Null, or a name not in the list, = Original.</summary>
    public string? DisplayColour { get; set; }
    public double Volume { get; set; } = 1.0;
    public LibraryViewMode ViewMode { get; set; } = LibraryViewMode.CoverFlow;
    public bool ShowUpNext { get; set; } = true;
    /// <summary>What the left of Now Playing shows: "Bars", "Porthole" or "Format". Null (older settings files) or anything else = what
    /// <see cref="ShowVisualizer"/> says. Text, so that a name this version doesn't know can't spoil the whole file.</summary>
    public string? NowPlayingShows { get; set; }
    /// <summary>The older setting: the visualizer (true) or the song's audio format (false).</summary>
    public bool ShowVisualizer { get; set; } = true;
    /// <summary>The mouse wheel glides instead of jumping (View ▸ Smooth Scrolling). Older settings files don't have it: on.</summary>
    public bool SmoothScrolling { get; set; } = true;
    /// <summary>What the clickable time in Now Playing shows (see <see cref="NowPlayingDisplay"/>).</summary>
    public NowPlayingTimeMode NowPlayingTime { get; set; } = NowPlayingTimeMode.Remaining;
    /// <summary>What Now Playing's second line shows.</summary>
    public NowPlayingLineMode NowPlayingLine { get; set; } = NowPlayingLineMode.ArtistAlbum;
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; } = RepeatMode.Off;
    public TrackSortColumn SortColumn { get; set; } = TrackSortColumn.None;
    public bool SortAscending { get; set; } = true;
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 840;
    public bool WindowMaximized { get; set; }

    // Sizes the person dragged the areas around the song list to (see PaneLayout). Null = the usual size; older
    // settings files don't have them.
    public double? SidebarWidth { get; set; }
    public double? UpNextWidth { get; set; }
    public double? CoverFlowHeight { get; set; }
    public double? BrowserHeight { get; set; }

    /// <summary>The song list's columns: order, shown or not, widths (one layout for every list; see
    /// <see cref="SongColumns"/>). Null = the usual layout; older settings files don't have it.</summary>
    public List<SongColumnSetting>? SongListColumns { get; set; }

    // Playback (see PlaybackSettingsViewModel)
    /// <summary>Output device id; null = the Windows default device.</summary>
    public string? OutputDeviceId { get; set; }
    public bool SmoothTransport { get; set; } = true;
    public int SmoothTransportMs { get; set; } = 150;
    public int FadeInMs { get; set; }
    public int FadeOutMs { get; set; }
    /// <summary>Positive = silence between songs, negative = overlap (crossfade).</summary>
    public int GapMs { get; set; }
    /// <summary>Never fade, gap or overlap between consecutive tracks of the same album.</summary>
    public bool KeepAlbumsGapless { get; set; } = true;
    /// <summary>Play songs (or albums) at about the same loudness. Off unless the person turns it on; a change applies
    /// from the next song.</summary>
    public Wheelhouse.Core.Playback.VolumeLevellingMode VolumeLevelling { get; set; } = Wheelhouse.Core.Playback.VolumeLevellingMode.Off;

    // Equalizer (see EqualizerViewModel; cleaned on load by EqualizerChooser.Normalize)
    public bool EqualizerOn { get; set; }
    public double EqualizerPreamp { get; set; }
    /// <summary>The 10 bands in dB; null = flat.</summary>
    public double[]? EqualizerBands { get; set; }
    /// <summary>The preset name shown; null = Custom.</summary>
    public string? EqualizerPreset { get; set; } = Wheelhouse.Core.Playback.EqualizerPresets.FlatName;
    /// <summary>The person's own presets.</summary>
    public List<Wheelhouse.Core.Playback.EqualizerPreset>? EqualizerUserPresets { get; set; }
    public double? EqualizerLeft { get; set; }
    public double? EqualizerTop { get; set; }

    /// <summary>The main equalizer setting from the fields above.</summary>
    [JsonIgnore]
    public Wheelhouse.Core.Playback.EqualizerSettings EqualizerMain => new(EqualizerPreamp, EqualizerBands ?? []);

    // Mini player
    public bool MiniPlayerOpen { get; set; }
    public bool MiniPlayerOnTop { get; set; } = true;
    public double? MiniPlayerLeft { get; set; }
    public double? MiniPlayerTop { get; set; }

    // CD import (see Cd/RipSettings for the defaults). All optional: older settings files don't have them. A choice this
    // version doesn't know is read as null (LenientEnumConverter).
    /// <summary>The import format; null = FLAC.</summary>
    [JsonConverter(typeof(LenientEnumConverter<Wheelhouse.Core.Conversion.RipCodec>))]
    public Wheelhouse.Core.Conversion.RipCodec? RipFormat { get; set; }
    /// <summary>AAC/MP3 bit rate in kbps (one of RipFormat.Bitrates); null or another value = 256. Kept while ALAC or FLAC
    /// is chosen.</summary>
    public int? RipBitrate { get; set; }
    /// <summary>null = Careful + checked.</summary>
    [JsonConverter(typeof(LenientEnumConverter<Wheelhouse.Cd.RipAccuracy>))]
    public Wheelhouse.Cd.RipAccuracy? RipAccuracy { get; set; }
    /// <summary>Where imported songs go; null = the first watched music folder.</summary>
    public string? RipFolder { get; set; }
    /// <summary>The folders inside it; null = Artist\Album.</summary>
    [JsonConverter(typeof(LenientEnumConverter<Wheelhouse.Cd.RipFolderLayout>))]
    public Wheelhouse.Cd.RipFolderLayout? RipFolderLayout { get; set; }
    public bool? RipEjectWhenDone { get; set; }
    public bool? RipAddToIpod { get; set; }
    /// <summary>Where podcast episodes are saved; null = Podcasts in the person's Music folder.</summary>
    public string? PodcastFolder { get; set; }
    /// <summary>Delete old iPod backups after a sync (IpodBackupStore.ToCleanUp); null = not asked yet.</summary>
    public bool? IpodBackupCleanup { get; set; }

    /// <summary>Where songs copied from an iPod go (see Sync/IpodImportSettings); null = the first watched music folder.</summary>
    public string? IpodImportFolder { get; set; }
    /// <summary>The folders inside it; null = Artist\Album.</summary>
    [JsonConverter(typeof(LenientEnumConverter<Wheelhouse.Cd.RipFolderLayout>))]
    public Wheelhouse.Cd.RipFolderLayout? IpodImportLayout { get; set; }
    /// <summary>CD drives' read offsets in samples, by drive identity (vendor|model|revision; never a serial).</summary>
    public Dictionary<string, int>? DriveOffsets { get; set; }
    /// <summary>Other offsets that one disc gave for a drive with a saved one, by drive identity: a second, different
    /// disc must agree before the saved one is replaced (see Cd/RipSettings.OffsetFound).</summary>
    public Dictionary<string, Wheelhouse.Presentation.Cd.DoubtedOffset>? DriveOffsetDoubts { get; set; }

    public Wheelhouse.Core.Playback.PlaybackOptions ToPlaybackOptions() => new(
        SmoothTransport ? Math.Clamp(SmoothTransportMs, 20, 1000) : 0,
        Math.Clamp(FadeInMs, 0, 10000),
        Math.Clamp(FadeOutMs, 0, 10000),
        Math.Clamp(GapMs, -10000, 10000));
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}

public sealed class SettingsStore
{
    private readonly string _path;

    public SettingsStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var settings = JsonSerializer.Deserialize(File.ReadAllText(_path), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
                PaneLayout.Normalize(settings);   // remembered area sizes back within their limits
                if (!Enum.IsDefined(settings.VolumeLevelling)) settings.VolumeLevelling = Wheelhouse.Core.Playback.VolumeLevellingMode.Off;
                if (!Enum.IsDefined(settings.NowPlayingTime)) settings.NowPlayingTime = NowPlayingTimeMode.Remaining;
                if (!Enum.IsDefined(settings.NowPlayingLine)) settings.NowPlayingLine = NowPlayingLineMode.ArtistAlbum;
                if (!Enum.IsDefined(settings.SortColumn)) settings.SortColumn = TrackSortColumn.None;
                if (settings.SongListColumns is not null) settings.SongListColumns = SongColumns.Normalize(settings.SongListColumns);
                Cd.RipSettings.Normalize(settings);
                EqualizerChooser.Normalize(settings);
                return settings;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Bad settings are not worth failing over; start fresh.
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not critical.
        }
    }
}
