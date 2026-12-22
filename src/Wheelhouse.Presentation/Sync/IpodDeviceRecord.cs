using System.Text.Json;
using Wheelhouse.Core.Library;
using Wheelhouse.IPod.Device;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Which songs go on the iPod: the whole library, or only what is ticked.</summary>
public enum IpodSyncMode { EntireLibrary, Selected }

/// <summary>What Wheelhouse remembers about one iPod (spec "Device record"). Stored as JSON, named by IpodIdentity.FileKey.</summary>
public sealed class IpodDeviceRecord
{
    public int Version { get; set; } = 1;
    public DateTime? LastSyncedUtc { get; set; }
    /// <summary>IpodSnapshot.Fingerprint right after the last sync (Play Counts consumed).</summary>
    public string? Fingerprint { get; set; }
    public IpodSyncMode Mode { get; set; } = IpodSyncMode.EntireLibrary;
    public IpodSelection Selection { get; set; } = new();
    public bool EjectWhenDone { get; set; }
    /// <summary>The iPod's model number (e.g. "MC297") as last recognised; not personal. Null in older records.</summary>
    public string? ModelNumber { get; set; }
    public List<IpodSongLink> Songs { get; set; } = [];
    public List<IpodPlaylistLink> Playlists { get; set; } = [];
    /// <summary>Library playlists that aren't made on this iPod: it was taken off there, or the iPod has its own version
    /// that Wheelhouse can't change. Their songs are synced as before. Older records have none.</summary>
    public List<long> KeptOffPlaylists { get; set; } = [];
    /// <summary>iPod songs the user chose to keep in Review (persistent ids); not asked about again.</summary>
    public List<ulong> KeptUnmatched { get; set; } = [];
    /// <summary>The target format (<see cref="Wheelhouse.Core.Formats.IpodFormatChoices.Key"/>); default "alac".</summary>
    public string ConvertTo { get; set; } = "alac";
    /// <summary>
    /// The person chose the format themselves ("Choose target format"). Off: Wheelhouse uses ALAC, the best one.
    /// Null in older records: on when their <see cref="ConvertTo"/> isn't ALAC.
    /// </summary>
    public bool? ChooseFormat { get; set; }
    /// <summary>From older versions (a tick box that is gone; the rule is always on now). Read and ignored.</summary>
    public bool ShrinkLossy { get; set; }
    /// <summary>Playlists and albums with their own format (spec "Per-playlist/album overrides").</summary>
    public List<IpodFormatOverride> Overrides { get; set; } = [];

    /// <summary>
    /// Set by the store when this came from a backup. It is an older copy: per-song last-sync plays may be stale,
    /// so the planner must not add plays from the difference.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LoadedFromBackup { get; set; }

    /// <summary>The notes of an iPod that was never synced: its ticks follow what is on it (<see cref="IpodFirstMatch"/>).</summary>
    public static IpodDeviceRecord ForNewIpod() => new() { Selection = new IpodSelection { ArtistsLinked = true, FollowIpod = true } };

    /// <summary>A hand-edited or damaged file may say null for a list or the format: read those as the defaults.</summary>
    internal IpodDeviceRecord WithoutNulls()
    {
        Selection ??= new();
        Selection.PlaylistIds ??= [];
        Selection.Artists = (Selection.Artists ?? []).OfType<string>().ToList();
        Selection.Genres = (Selection.Genres ?? []).OfType<string>().ToList();
        Selection.AlbumKeys = (Selection.AlbumKeys ?? []).OfType<string>().ToList();
        Selection.SongIds ??= [];
        Selection.FoundOnIpod ??= [];
        Songs ??= [];
        Playlists ??= [];
        KeptOffPlaylists ??= [];
        KeptUnmatched ??= [];
        ConvertTo ??= "alac";
        Overrides = (Overrides ?? []).Where(o => o is not null).ToList();
        foreach (var o in Overrides) o.ConvertTo ??= "alac";
        Songs.RemoveAll(s => s is null);
        return this;
    }
}

/// <summary>What is ticked in "Selected" mode.</summary>
public sealed class IpodSelection
{
    public List<long> PlaylistIds { get; set; } = [];
    /// <summary>Album artists (Track.EffectiveAlbumArtist, any case): every album of theirs, also ones added later.</summary>
    public List<string> Artists { get; set; } = [];
    public List<string> Genres { get; set; } = [];
    /// <summary>Track.AlbumKey of albums ticked one by one (not those of a ticked artist).</summary>
    public List<string> AlbumKeys { get; set; } = [];
    /// <summary>Library ids of the chosen songs of albums that are only partly chosen (a dash).</summary>
    public List<long> SongIds { get; set; } = [];
    /// <summary>False for choices saved before artists and albums were linked: <see cref="IpodSelectionUpgrade"/> converts them once.</summary>
    public bool ArtistsLinked { get; set; }
    /// <summary>
    /// Nothing was ticked by hand yet since this iPod was first connected: the ticks are worked out from what is on it
    /// (<see cref="IpodFirstMatch"/>), so they aren't saved.
    /// </summary>
    public bool FollowIpod { get; set; }
    /// <summary>
    /// The iPod songs (persistent ids) matched with the library at the first connection. Unticking one removes it at the
    /// next sync. Empty after the first successful sync, whose links say the same.
    /// </summary>
    public List<ulong> FoundOnIpod { get; set; } = [];
    /// <summary>"Sync audiobooks" is off (in both modes): none go on this iPod. Older records have false: on.</summary>
    public bool SkipAudiobooks { get; set; }
    /// <summary>"Sync podcasts" is off, as <see cref="SkipAudiobooks"/>.</summary>
    public bool SkipPodcasts { get; set; }

    /// <summary>The <paramref name="albumKeys"/> that aren't ticked yet, by themselves or through their artist, each once.</summary>
    public List<string> MissingAlbums(IEnumerable<string> albumKeys)
    {
        var albums = new HashSet<string>(AlbumKeys, StringComparer.OrdinalIgnoreCase);
        var artists = new HashSet<string>(Artists.Select(a => a.Trim()), StringComparer.OrdinalIgnoreCase);
        return albumKeys.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(k => !albums.Contains(k) && !artists.Contains(k.Split('\u001f')[0])).ToList();
    }

    /// <summary>A deep copy (the page hands copies to background work and never changes a shared one).</summary>
    public IpodSelection Clone() => new()
    {
        PlaylistIds = [.. PlaylistIds], Artists = [.. Artists], Genres = [.. Genres], AlbumKeys = [.. AlbumKeys],
        SongIds = [.. SongIds], ArtistsLinked = ArtistsLinked, FollowIpod = FollowIpod, FoundOnIpod = [.. FoundOnIpod],
        SkipAudiobooks = SkipAudiobooks, SkipPodcasts = SkipPodcasts,
    };
}

/// <summary>A playlist (<see cref="PlaylistId"/>) or an album (<see cref="AlbumKey"/>, <c>Track.AlbumKey</c>) with its own format.</summary>
public sealed class IpodFormatOverride
{
    public long? PlaylistId { get; set; }
    public string? AlbumKey { get; set; }
    /// <summary><see cref="Wheelhouse.Core.Formats.IpodFormatChoices.Key"/> of the format.</summary>
    public string ConvertTo { get; set; } = "alac";
    /// <summary>The playlist's name or "Artist – Album" when it was added (shown if it has left the library).</summary>
    public string? Name { get; set; }

    public IpodFormatOverride Clone() => new() { PlaylistId = PlaylistId, AlbumKey = AlbumKey, ConvertTo = ConvertTo, Name = Name };

    /// <summary>Whether both are about the same playlist or album (the format may differ).</summary>
    public bool SameTarget(IpodFormatOverride other) =>
        PlaylistId == other.PlaylistId && string.Equals(AlbumKey, other.AlbumKey, StringComparison.Ordinal);
}

/// <summary>An iPod's format settings as one value (the page saves them, the runner keeps them in the record).</summary>
public sealed record IpodFormatSettings(string ConvertTo, IReadOnlyList<IpodFormatOverride> Overrides, bool ChooseFormat = false)
{
    public static IpodFormatSettings Default { get; } = new("alac", []);

    /// <summary>The record's settings (copies; the record is not shared).</summary>
    public static IpodFormatSettings From(IpodDeviceRecord? record) => record is null ? Default
        : new(record.ConvertTo ?? "alac", (record.Overrides ?? []).OfType<IpodFormatOverride>().Select(o => o.Clone()).ToList(),
            record.ChooseFormat ?? !string.Equals(record.ConvertTo ?? "alac", "alac", StringComparison.Ordinal));

    /// <summary>Writes these settings into <paramref name="record"/> (copies of the overrides).</summary>
    public void ApplyTo(IpodDeviceRecord record)
    {
        record.ConvertTo = ConvertTo;
        record.ChooseFormat = ChooseFormat;
        record.Overrides = Overrides.Select(o => o.Clone()).ToList();
    }
}

/// <summary>One linked song and the values both sides had at the last sync.</summary>
public sealed class IpodSongLink
{
    public ulong IpodPersistentId { get; set; }
    public long LibraryTrackId { get; set; }
    /// <summary>
    /// The library file's path when the link's file facts were taken. Only a hint for finding the song again after it was
    /// removed and added back (new id). Older records have null.
    /// </summary>
    public string? LibraryPath { get; set; }
    public long FileSize { get; set; }
    public DateTime FileModifiedUtc { get; set; }
    /// <summary>format|sampleRate|bitrate|durationSeconds (decision 2).</summary>
    public string AudioKey { get; set; } = "";
    public string? LyricsHash { get; set; }
    /// <summary>IpodSongFacts.TagHash of what was sent.</summary>
    public string TagHash { get; set; } = "";
    /// <summary>
    /// The fingerprint of the library file's cover at the last sync; <see cref="NoCover"/> when it had none. Null = not looked at yet
    /// (a song just added or matched): that isn't "no cover", so a difference from it says nothing. The runner fills it in after a sync.
    /// </summary>
    public string? CoverHash { get; set; }
    public const string NoCover = "none";
    /// <summary>0-100, both sides equal after the sync.</summary>
    public int Rating { get; set; }
    public int PlayCount { get; set; }
    /// <summary>0 = never.</summary>
    public long LastPlayedUnix { get; set; }
    /// <summary>The place in an audiobook or episode, in ms.</summary>
    public long ResumeMs { get; set; }
    /// <summary>Made by the user's "Pair with" in Review: kept on the iPod even when the library song isn't chosen. Older records have false.</summary>
    public bool HandPaired { get; set; }
    /// <summary>
    /// How Wheelhouse last sent this song's audio (<see cref="Wheelhouse.Core.Formats.FormatInfo.SentAsKey"/>: "copy",
    /// "alac", "aac256", …). Null for songs Wheelhouse found already on the iPod and older records: left alone.
    /// </summary>
    public string? SentAs { get; set; }
}

/// <summary>A library playlist and the iPod playlist it was sent as.</summary>
public sealed class IpodPlaylistLink
{
    public ulong IpodPlaylistId { get; set; }
    public long LibraryPlaylistId { get; set; }
}

/// <summary>
/// Saves and loads device records safely: temp file, then swap, with 3 rotating backups. File names come from
/// <see cref="IpodIdentity.FileKey"/>, so the iPod's identity never appears on disk.
/// </summary>
public class IpodDeviceRecordStore
{
    public const int BackupCount = 3;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly string _folder;
    private readonly object _ioLock = new();

    /// <summary>The usual place: %LOCALAPPDATA%\Wheelhouse\Devices.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse", "Devices");

    public IpodDeviceRecordStore(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
    }

    /// <summary>The record file for an iPod.</summary>
    public string PathFor(string identity) => Path.Combine(_folder, IpodIdentity.FileKey(identity) + ".json");

    /// <summary>
    /// Null = no record yet. A main file with bad or empty contents falls back to the newest good backup
    /// (<see cref="IpodDeviceRecord.LoadedFromBackup"/> is then set). A file that can't be opened right now (locked,
    /// no access) is not treated as damaged: an IOException is thrown so the caller can ask the user to try again.
    /// If every copy is damaged, an InvalidDataException is thrown; the sync runner/page then offers "start fresh".
    /// </summary>
    public IpodDeviceRecord? Load(string identity)
    {
        lock (_ioLock) return LoadKey(IpodIdentity.FileKey(identity));
    }

    /// <summary><see cref="Load"/> by file key (the record's file name without ".json"). Call inside <c>_ioLock</c>.</summary>
    private IpodDeviceRecord? LoadKey(string key)
    {
        var main = Path.Combine(_folder, key + ".json");
        var backups = Enumerable.Range(1, BackupCount).Select(n => Path.Combine(_folder, $"{key}.bak{n}.json")).Where(File.Exists).ToList();
        if (!File.Exists(main) && backups.Count == 0) return null;
        if (File.Exists(main) && ReadMain(main) is { } record) return record;
        foreach (var backup in backups)
            if (TryRead(backup) is { } older)
            {
                older.LoadedFromBackup = true;
                return older;
            }
        throw new InvalidDataException(
            "Wheelhouse's saved notes about this iPod are damaged and its backup copies couldn't be read either. You can start fresh; the next sync will re-match the songs.");
    }

    private static IpodDeviceRecord? ReadMain(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<IpodDeviceRecord>(stream, Json)?.WithoutNulls();
        }
        catch (JsonException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Wheelhouse couldn't read its saved notes about this iPod right now. Nothing was changed. Please try again.", ex);
        }
    }

    public virtual void Save(string identity, IpodDeviceRecord record)
    {
        lock (_ioLock) SaveKey(IpodIdentity.FileKey(identity), record);
    }

    /// <summary><see cref="Save"/> by file key. Call inside <c>_ioLock</c>.</summary>
    private void SaveKey(string key, IpodDeviceRecord record)
    {
        var path = Path.Combine(_folder, key + ".json");
        var temp = path + ".tmp";
        AtomicFile.WriteTemp(temp, stream => JsonSerializer.Serialize(stream, record, Json));
        // Only a readable file is worth keeping as a backup; a damaged one must not push good backups out.
        if (File.Exists(path) && TryRead(path) is not null) AtomicFile.RotateBackups(path, n => Path.Combine(_folder, $"{key}.bak{n}.json"), BackupCount);
        AtomicFile.Swap(temp, path);
    }

    /// <summary>
    /// Runs <paramref name="edit"/> on every iPod this store remembers (read as <see cref="Load"/> does) and saves the
    /// ones it changed (it returns true). Records that can't be read are skipped, and so are those that came from
    /// a backup (<see cref="IpodDeviceRecord.LoadedFromBackup"/>): saving one would make the old copy look current, and
    /// plays could be counted twice. Returns how many were saved. It doesn't know about a running sync or an open
    /// page: use <see cref="IIpodAccess.AddAlbums"/> for choices.
    /// </summary>
    public virtual int EditAll(Func<IpodDeviceRecord, bool> edit)
    {
        var saved = 0;
        lock (_ioLock)
        {
            if (!Directory.Exists(_folder)) return 0;
            foreach (var key in Keys())
            {
                IpodDeviceRecord? record;
                try { record = LoadKey(key); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { continue; }
                if (record is null || record.LoadedFromBackup || !edit(record)) continue;
                try
                {
                    SaveKey(key, record);
                    saved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return saved;
    }

    /// <summary>Every record's file key. Main files are "&lt;key&gt;.json"; backups are "&lt;key&gt;.bak&lt;n&gt;.json"
    /// (a key may have only backups left).</summary>
    private List<string> Keys() => Directory.EnumerateFiles(_folder, "*.json")
        .Select(f => Path.GetFileNameWithoutExtension(f))
        .Select(name => name.Contains('.') ? name[..name.IndexOf('.')] : name)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Library song ids that are linked on any iPod this store remembers. Each iPod's record is read the same way as
    /// <see cref="Load"/>: a damaged main file falls back to its newest good backup. A record that can't be read at all
    /// (every copy damaged, or locked) is skipped. Read-only. Used to warn before songs are removed from the library.
    /// </summary>
    public virtual IReadOnlySet<long> LinkedLibraryIds()
    {
        var ids = new HashSet<long>();
        lock (_ioLock)
        {
            if (!Directory.Exists(_folder)) return ids;
            foreach (var key in Keys())
            {
                IpodDeviceRecord? record;
                try { record = LoadKey(key); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { continue; }
                if (record is not null)
                    foreach (var link in record.Songs) ids.Add(link.LibraryTrackId);
            }
        }
        return ids;
    }

    private static IpodDeviceRecord? TryRead(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<IpodDeviceRecord>(stream, Json)?.WithoutNulls();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;   // damaged or locked: try the next backup
        }
    }
}
