// Ported from iOpenPod (src/iPodDB/SQLiteDB/database.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later. The .sql files are
// its schema.py: the tables as an iPod nano (6th generation) has them.

using System.Security.Cryptography;
using System.Text;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Nano;

/// <summary>What changed in this save, beyond what the song list itself says. Songs are named by persistent id.</summary>
/// <param name="Replaced">Songs with a new audio file: what was known about the old file goes.</param>
/// <param name="ClearedLyrics">Songs whose stored lyrics no longer hold.</param>
/// <param name="Lyrics">Lyrics of new songs and new files.</param>
internal sealed record NanoChanges(IReadOnlySet<ulong> Replaced, IReadOnlySet<ulong> ClearedLyrics, IReadOnlyDictionary<ulong, string> Lyrics);

/// <summary>
/// The iPod nano 5th to 7th generation reads its library from five small SQLite databases instead of the song list. They're made
/// from the finished song list every time; what an iPod's own copies hold beyond that (their layout, Store and rental details,
/// chapters, lyrics, Genius) is kept.
/// </summary>
internal static partial class NanoDatabases
{
    public const string Folder = "iPod_Control/iTunes/iTunes Library.itlp", LocationsFile = "Locations.itdb", BookFile = "Locations.itdb.cbk";
    private const string LibraryFile = "Library.itdb", DynamicFile = "Dynamic.itdb", ExtrasFile = "Extras.itdb", GeniusFile = "Genius.itdb";
    public static readonly string[] Files = [LibraryFile, LocationsFile, DynamicFile, ExtrasFile, GeniusFile];

    private const uint Audio = 1, Video = 2, Podcast = 4, Audiobook = 8, MusicVideo = 0x20, TvShow = 0x40, Ringtone = 0x4000, Rental = 0x8000,
        Memo = 0x100000, ITunesU = 0x200000, Epub = 0x400000, Pdf = 0x800000, AnyVideo = Video | MusicVideo | TvShow;

    private static NotSupportedException Damaged(string why) =>
        new($"This iPod's own library files can't be brought up to date ({why}). {ITunesDbDocument.NothingChanged}");

    /// <summary>The five databases, by file name. <paramref name="kept"/> are the iPod's current ones (missing = a new one is made).</summary>
    public static Dictionary<string, byte[]> Build(NanoLibrary library, IReadOnlyDictionary<string, byte[]> kept, NanoChanges changes)
    {
        var open = new List<SqliteFile>();
        SqliteFile Mine(SqliteFile file) { open.Add(file); return file; }
        try
        {
            var made = Files.ToDictionary(f => f, f => Mine(SqliteFile.Create(Schema(f))), StringComparer.Ordinal);
            var mixes = kept.TryGetValue(LibraryFile, out var oldLibrary) ? Mine(SqliteFile.Open(oldLibrary)) : null;
            var build = new Builder(library, changes, made, mixes);
            build.Fill();
            var files = made.ToDictionary(p => p.Key, p => kept.TryGetValue(p.Key, out var old) ? Keep(p.Key, p.Value, Mine(SqliteFile.Open(old)), build) : p.Value);
            build.Finish(files);
            Validate(files, build);
            return files.ToDictionary(p => p.Key, p => p.Value.Finish(), StringComparer.Ordinal);
        }
        catch (SqliteException e) { throw Damaged(e.Message); }
        finally { foreach (var file in open) file.Dispose(); }
    }

    private static string Schema(string file)
    {
        using var stream = typeof(NanoDatabases).Assembly.GetManifestResourceStream(Path.GetFileNameWithoutExtension(file) + ".sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private const long CoreDataEpoch = 978307200;
    private static long Date(long unix) => unix == 0 ? 0 : unix - CoreDataEpoch;
    private static string? OrNull(string text) => text.Length > 0 ? text : null;
    private static string Or(string text, string other) => text.Length > 0 ? text : other;

    private static ulong StablePid(string kind, params string[] parts) =>
        BitConverter.ToUInt64(SHA1.HashData(Encoding.UTF8.GetBytes(string.Join('\x1f', [kind, .. parts])))) is var id and not 0 ? id : 1;

    /// <summary>_allocate_pids: every id is kept when it's the only one like it; otherwise one is made from the names.</summary>
    private static List<ulong> AllocatePids(string kind, IReadOnlyList<(string[] Parts, ulong Own)> wanted, IEnumerable<ulong> reserved)
    {
        var used = reserved.ToHashSet();
        var keeps = wanted.Where(w => w.Own != 0).GroupBy(w => w.Own).Where(g => g.Count() == 1).Select(g => g.Key).Where(id => !used.Contains(id)).ToHashSet();
        var result = new List<ulong>();
        foreach (var (parts, own) in wanted)
        {
            var id = keeps.Contains(own) ? own : StablePid(kind, parts);
            for (var salt = 1; used.Contains(id) || (keeps.Contains(id) && id != own); salt++) id = StablePid(kind, [.. parts, salt.ToString()]);
            used.Add(id);
            result.Add(id);
        }
        return result;
    }

    // ---------- names and their order ----------

    private static string SortName(string value)
    {
        foreach (var article in new[] { "the ", "an ", "a " })
            if (BrowseIndex.CaseFold(value).StartsWith(article, StringComparison.Ordinal)) return value[article.Length..];
        return value;
    }

    private static readonly IComparer<string> CodePoints = Comparer<string>.Create(BrowseIndex.CompareText);

    /// <summary>Places in steps of 100; a missing name is 100 too.</summary>
    private static Func<string, int> NameRanks(IEnumerable<string> names)
    {
        var ranks = names.Distinct().Where(n => n.Length > 0).Select(n => BrowseIndex.CaseFold(SortName(n))).Distinct().Order(CodePoints)
            .Select((key, i) => (key, i)).ToDictionary(x => x.key, x => (x.i + 1) * 100, StringComparer.Ordinal);
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        return name => known.TryGetValue(name, out var rank) ? rank : known[name] = ranks.GetValueOrDefault(BrowseIndex.CaseFold(SortName(name)), 100);
    }

    /// <summary>Album names: letters, then names that start with a digit, then no name at all.</summary>
    private static Func<string, int> AlbumRanks(IEnumerable<string> names)
    {
        static int Group(string n) => n.Length == 0 ? 2 : Rune.TryGetRuneAt(n, 0, out var first) && BrowseIndex.IsDigit(first) ? 1 : 0;
        var ranks = names.Distinct().Select(BrowseIndex.CaseFold).Distinct().OrderBy(Group).ThenBy(n => n, CodePoints)
            .Select((key, i) => (key, i)).ToDictionary(x => x.key, x => (x.i + 1) * 100, StringComparer.Ordinal);
        return name => ranks[BrowseIndex.CaseFold(name)];
    }

    private static Dictionary<string, int> TextIds(IEnumerable<string> values) =>
        values.Where(v => v.Length > 0).Distinct().OrderBy(BrowseIndex.CaseFold, CodePoints).ThenBy(v => v, CodePoints)
            .Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i + 1, StringComparer.Ordinal);

    // ---------- the song files ----------

    private static uint Code(string four) => ((uint)four[0] << 24) | ((uint)four[1] << 16) | ((uint)four[2] << 8) | four[3];
    private static readonly uint Mp3 = Code("MP3 "), M4a = Code("M4A "), M4p = Code("M4P "), Wav = Code("WAV "), Aiff = Code("AIFF");
    private static readonly uint[] Mpeg4 = [Code("AAC "), M4a, Code("M4B "), M4p, Code("M4V "), Code("MP4 ")];

    private static (uint Extension, int AudioFormat, int Kind) FileFacts(NanoSong s)
    {
        var extension = s.FileType;
        if (extension == 0)
        {
            var name = s.Location[(s.Location.LastIndexOf('/') + 1)..];
            var end = name.LastIndexOf('.') is >= 0 and var dot ? name[(dot + 1)..].ToUpperInvariant() : "";
            if (end.Length > 0) extension = end == "AIF" ? Aiff : Code(new string(end.Take(4).Select(c => c < 128 ? c : '?').ToArray()).PadRight(4));
        }
        var format = extension == Mp3 ? 301 : extension == Wav ? 110 : extension == Aiff ? 111
            : extension == M4a && s.FileType != 0 && s.MpegType == 0 && !s.Purchased ? 503 : Mpeg4.Contains(extension) ? 502 : 0;
        return (extension, format, extension == M4p ? 2 : Mpeg4.Contains(extension) ? 3 : 1);
    }

    /// <summary>Where a song is inside iPod_Control/Music.</summary>
    private static string FileLocation(string location)
    {
        var parts = location.Trim(':', '/').Replace('\\', '/').Replace(':', '/').Split('/');
        return string.Join('/', parts.Length >= 4 && parts[0] == "iPod_Control" && parts[1] == "Music" ? parts[2..] : parts.TakeLast(2));
    }

    // ---------- filling new databases ----------

    private sealed record AlbumKey(string Name, string Artist, string Show, bool IsPodcast);

    /// <summary>One build: fills the new databases, and remembers what must be in the finished ones.</summary>
    private sealed class Builder(NanoLibrary lib, NanoChanges changes, IReadOnlyDictionary<string, SqliteFile> made, SqliteFile? oldLibrary)
    {
        private readonly SqliteFile _library = made[LibraryFile], _locations = made[LocationsFile], _dynamic = made[DynamicFile], _extras = made[ExtrasFile];
        private readonly Dictionary<uint, long> _pids = lib.Songs.ToDictionary(s => s.Id, Pid);
        private readonly List<NanoContainer> _containers = lib.Containers.Where(c => !c.IsCategory || !lib.HasPodcasts || c.Songs.Count > 0).ToList();
        private List<long> _containerPids = [];
        private long _master;

        public HashSet<long> Songs { get; } = lib.Songs.Select(Pid).ToHashSet();
        public HashSet<long> Containers { get; } = [];
        public List<(long Song, long Container, long Position)> Membership { get; } = [];
        public HashSet<long> Replaced { get; } = changes.Replaced.Select(Signed).ToHashSet();
        public HashSet<long> ClearedLyrics { get; } = changes.ClearedLyrics.Concat(changes.Replaced).Select(Signed).ToHashSet();
        public SqliteFile? OldLibrary => oldLibrary;

        private static long Signed(ulong id) => unchecked((long)id);
        private static long Pid(NanoSong s) => Signed(s.PersistentId != 0 ? s.PersistentId : s.Id);

        public void Fill()
        {
            if (Songs.Count != lib.Songs.Count) throw Damaged("two songs have the same id");
            _library.Run("INSERT INTO version_info VALUES (1,1,?,0,0,1104,2)", lib.Version);
            FillSongs();
            FillGroupDetails();
            FillContainers();
        }

        private void FillSongs()
        {
            foreach (var (id, kind) in new[] { (1, "MPEG audio file"), (2, "Purchased AAC audio file"), (3, "AAC audio file") })
                _library.Run("INSERT INTO location_kind_map VALUES (?,?)", id, kind);
            _locations.Run("INSERT INTO base_location VALUES (1,'iPod_Control/Music')");
            var genres = TextIds(lib.Songs.Select(s => s.Genre));
            var categories = TextIds(lib.Songs.Select(s => s.Category));
            foreach (var (name, id) in genres) _library.Run("INSERT INTO genre_map VALUES (?,?,?,0,1,0,0,0)", id, name, id);
            foreach (var (name, id) in categories) _library.Run("INSERT INTO category_map VALUES (?,?)", id, name);

            var keys = AlbumKeys();
            var albums = new List<(AlbumKey Key, List<NanoSong> Songs)>();
            var byKey = new Dictionary<AlbumKey, List<NanoSong>>();
            foreach (var s in lib.Songs)
            {
                if (!byKey.TryGetValue(keys[s.Id], out var members)) albums.Add((keys[s.Id], byKey[keys[s.Id]] = members = []));
                members.Add(s);
            }

            string AlbumSort(NanoSong s) => Or(s.SortAlbum, SortName(s.Album));
            string TitleSort(NanoSong s) => Or(s.SortTitle, SortName(s.Title));
            string ArtistSort(NanoSong s) => Or(s.SortArtist, SortName(s.Artist));
            string ComposerSort(NanoSong s) => Or(s.SortComposer, SortName(s.Composer));
            string AlbumArtistSort(NanoSong s) => Or(s.SortAlbumArtist, s.AlbumArtist.Length > 0 ? SortName(s.AlbumArtist) : ArtistSort(s));
            string ShowSort(NanoSong s) => Or(s.SortShow, SortName(s.Show));
            var albumNames = AlbumRanks(albums.Select(a => SortName(a.Key.Name)));
            var albumOrder = AlbumRanks(lib.Songs.Select(AlbumSort));
            var titles = NameRanks(lib.Songs.Select(TitleSort));
            var artists = NameRanks(lib.Songs.Select(ArtistSort));
            var composers = NameRanks(lib.Songs.Select(ComposerSort));
            var genreOrder = NameRanks(lib.Songs.Select(s => s.Genre));
            var albumArtists = NameRanks(lib.Songs.Select(AlbumArtistSort));
            var shows = NameRanks(lib.Songs.Select(ShowSort));

            // _browse_ids: numbered from 101 in the order they come up; no name = no record.
            var albumIds = new Dictionary<AlbumKey, int>();
            Dictionary<string, int> artistIds = new(StringComparer.Ordinal), trackArtistIds = new(StringComparer.Ordinal), composerIds = new(StringComparer.Ordinal);
            var next = 101;
            void Number(Dictionary<string, int> ids, string name) { if (name.Length > 0 && ids.TryAdd(name, next)) next++; }
            foreach (var s in lib.Songs)
            {
                if (albumIds.TryAdd(keys[s.Id], next)) next++;
                Number(artistIds, keys[s.Id].Artist);
                Number(trackArtistIds, s.Artist);
                Number(composerIds, s.Composer);
            }

            foreach (var (key, members) in albums)
            {
                var cover = members.FirstOrDefault(s => s.ArtworkId != 0);
                var sort = AlbumSort(members[0]);
                _library.Run("INSERT INTO album (pid,kind,artwork_status,artwork_item_pid,artist_pid,user_rating,name,name_order,all_compilations,feed_url,"
                    + "season_number,is_unknown,has_songs,has_music_videos,sort_order,artist_order,has_any_compilations,sort_name,artist_count_calc,has_movies,item_count) "
                    + "VALUES (?,?,?,?,?,0,?,?,?,?,?,?,1,0,?,100,?,?,0,0,?)",
                    albumIds[key], key.IsPodcast ? 3 : 2, cover is not null, cover is null ? 0 : Pid(cover), artistIds.GetValueOrDefault(key.Artist),
                    OrNull(key.Name), albumNames(SortName(key.Name)), members.All(s => s.Compilation), members.Select(s => s.PodcastFeed).FirstOrDefault(f => f.Length > 0),
                    members.FirstOrDefault(s => s.Show.Length > 0)?.Season ?? 0, key.Name.Length == 0, albumOrder(sort), members.Any(s => s.Compilation), OrNull(sort), members.Count);
            }
            foreach (var (name, id) in artistIds) _library.Run("INSERT INTO artist VALUES (?,2,0,0,?,100,?,0,1,0)", id, name, name);
            foreach (var (name, id) in trackArtistIds) _library.Run("INSERT INTO track_artist VALUES (?,?,100,?,1,0,1,0,0)", id, name, name);
            foreach (var (name, id) in composerIds) _library.Run("INSERT INTO composer VALUES (?,?,100,?,0,1)", id, name, name);

            var order = 0;
            foreach (var s in lib.Songs)
            {
                var pid = Pid(s);
                var kind = s.MediaType;
                bool Is(uint bits) => (kind & bits) != 0;
                var lyrics = changes.Lyrics.GetValueOrDefault(s.PersistentId, "");
                _library.Run("INSERT INTO item (pid,media_kind,is_song,is_audio_book,is_music_video,is_movie,is_tv_show,is_home_video,is_ringtone,is_tone,"
                    + "is_voice_memo,is_book,is_rental,is_itunes_u,is_digital_booklet,is_podcast,date_modified,year,content_rating,is_compilation,is_user_disabled,"
                    + "remember_bookmark,exclude_from_shuffle,part_of_gapless_album,artwork_status,artwork_cache_id,start_time_ms,stop_time_ms,total_time_ms,"
                    + "track_number,track_count,disc_number,disc_count,bpm,relative_volume,eq_preset,genre_id,category_id,album_pid,artist_pid,composer_pid,"
                    + "title,artist,album,album_artist,composer,sort_title,sort_artist,sort_album,sort_album_artist,sort_composer,"
                    + "title_order,artist_order,album_order,genre_order,composer_order,album_artist_order,album_by_artist_order,series_name_order,"
                    + "comment,grouping,description,description_long,copyright,track_artist_pid,physical_order,has_lyrics,date_released) VALUES ("
                    + string.Join(',', Enumerable.Repeat('?', 68)) + ")",
                    pid, kind, Is(Audio), Is(Audiobook), Is(MusicVideo), Is(Video), Is(TvShow), 0, Is(Ringtone), 0,
                    Is(Memo), Is(Epub | Pdf), Is(Rental), Is(ITunesU), Is(Pdf), Is(Podcast), Date(s.LastModified != 0 ? s.LastModified : s.DateAdded), s.Year, s.Advisory, s.Compilation, s.Unticked,
                    s.RememberPosition, s.SkipWhenShuffling, s.GaplessAlbum, s.ArtworkId != 0, s.ArtworkId, (double)s.StartMs, (double)s.StopMs, (double)s.LengthMs,
                    s.Number, s.TotalNumber, s.Disc, s.TotalDiscs, s.Bpm, s.Volume, OrNull(s.Equalizer), genres.GetValueOrDefault(s.Genre), categories.GetValueOrDefault(s.Category),
                    albumIds[keys[s.Id]], artistIds.GetValueOrDefault(keys[s.Id].Artist), composerIds.GetValueOrDefault(s.Composer),
                    s.Title, s.Artist, s.Album, s.AlbumArtist, s.Composer, OrNull(TitleSort(s)), OrNull(ArtistSort(s)), OrNull(AlbumSort(s)), OrNull(AlbumArtistSort(s)), OrNull(ComposerSort(s)),
                    titles(TitleSort(s)), artists(ArtistSort(s)), albumOrder(AlbumSort(s)), genreOrder(s.Genre), composers(ComposerSort(s)), artists(ArtistSort(s)), albumArtists(AlbumArtistSort(s)), shows(ShowSort(s)),
                    OrNull(s.Comment), OrNull(s.Grouping), OrNull(Is(Podcast) ? Or(s.Subtitle, First255(s.Description)) : s.Description), Is(Podcast) ? OrNull(s.Description) : null,
                    OrNull(s.Copyright), trackArtistIds.GetValueOrDefault(s.Artist), order++, s.HasLyrics || lyrics.Length > 0, Date(s.Released));

                var file = FileFacts(s);
                _library.Run("INSERT INTO avformat_info VALUES (?,0,?,?,0,?,?,?,?,?,?,0,0,?)", pid, file.AudioFormat, s.BitRate, (double)s.SampleRate,
                    s.SampleCount != 0 ? s.SampleCount : (ulong)s.LengthMs * s.SampleRate / 1000, s.Gapless, s.Pregap, s.Postgap, s.GaplessPayload, s.SoundCheck);
                if (Is(AnyVideo))
                    _library.Run("INSERT INTO video_info (item_pid,season_number,series_name,sort_series_name,episode_id,episode_sort_id,network_name) VALUES (?,?,?,?,?,?,?)",
                        pid, s.Season, s.Show, OrNull(ShowSort(s)), s.Episode, s.EpisodeNumber, s.Network);
                if (Is(Podcast))
                    _library.Run("INSERT INTO podcast_info VALUES (?,?,?,?,?)", pid, Date(s.Released), OrNull(Or(s.PodcastGuid, s.Episode)), s.PodcastFeed, s.Keywords);
                _locations.Run("INSERT INTO location VALUES (?,0,1,?,?,?,?,?,?,NULL,NULL,NULL,NULL)", pid, 0x46494C45, FileLocation(s.Location), file.Extension, file.Kind, Date(s.DateAdded), s.Size);
                if (Is(Rental)) _dynamic.Run("INSERT INTO rental_info (item_pid) VALUES (?)", pid);
                _dynamic.Run("INSERT INTO item_stats VALUES (?,?,?,?,0,?,?,0,?,?,?,?,0,?,?,0)", pid, s.Played || s.Plays > 0 || s.BookmarkMs > 0, Date(s.LastPlayed), s.Plays,
                    Date(s.LastSkipped), s.Skips, (double)s.BookmarkMs, (double)s.BookmarkMs, s.Rating, s.AppRating, s.Plays, s.Skips);
                if (lyrics.Length > 0)
                    _extras.Run("INSERT INTO lyrics VALUES (?,?,?)", pid, (uint)Encoding.UTF8.GetBytes(lyrics).Sum(b => (long)b), lyrics);
                if (s.Chapters is not null) _extras.Run("INSERT INTO chapter VALUES (?,?)", pid, s.Chapters);
            }

            long Total(Func<uint, bool> which) => lib.Songs.Where(s => which(s.MediaType)).Sum(s => (long)s.Size);
            _library.Run("INSERT INTO track_size_calc VALUES (1,'audio',?)", Total(k => (k & AnyVideo) == 0));
            _library.Run("INSERT INTO track_size_calc VALUES (2,'video',?)", Total(k => (k & (Video | TvShow)) != 0));
            _library.Run("INSERT INTO track_size_calc VALUES (3,'music_video',?)", Total(k => (k & MusicVideo) != 0));
        }

        private static string First255(string text) => text.Length <= 255 ? text : string.Concat(text.EnumerateRunes().Take(255));

        /// <summary>Podcast episodes belong to their show and feed, other songs to album, album artist and TV show.</summary>
        private Dictionary<uint, AlbumKey> AlbumKeys()
        {
            static string Artist(NanoSong s) => Or(s.AlbumArtist.Trim(), s.Artist.Trim());
            var feeds = lib.Songs.Where(s => s.IsPodcast && s.PodcastFeed.Length > 0).GroupBy(s => s.Album).ToDictionary(g => g.Key, g => g.Select(s => s.PodcastFeed).Distinct().ToList());
            var shows = new Dictionary<(string, string), AlbumKey>();
            var keys = new Dictionary<uint, AlbumKey>();
            foreach (var s in lib.Songs)
            {
                if (!s.IsPodcast) { keys[s.Id] = new AlbumKey(s.Album.Trim(), Artist(s), s.Show.Trim(), false); continue; }
                var feed = s.PodcastFeed.Length == 0 && feeds.TryGetValue(s.Album, out var known) && known.Count == 1 ? known[0] : s.PodcastFeed;
                if (!shows.TryGetValue((s.Album, feed), out var key)) shows[(s.Album, feed)] = key = new AlbumKey(s.Album, Artist(s), feed, true);
                keys[s.Id] = key;
            }
            return keys;
        }

        private sealed class Group
        {
            public readonly HashSet<long> Artists = [], Albums = [], Compilations = [];
            public bool Songs, MusicVideos, Movies, NonCompilation;
            public string SortName = "";
        }

        /// <summary>complete_browse_metadata: how many of what each genre, album, artist and composer has.</summary>
        private void FillGroupDetails()
        {
            string[] tables = ["genre_map", "album", "artist", "track_artist", "composer"];
            var groups = tables.ToDictionary(t => t, _ => new Dictionary<long, Group>());
            foreach (var r in _library.Query("SELECT genre_id,album_pid,artist_pid,track_artist_pid,composer_pid,is_song,is_music_video,is_movie,is_compilation,"
                + "sort_album_artist,sort_artist,sort_composer FROM item"))
            {
                bool On(int at) => r[at] is not (null or 0L);
                long album = (long)r[1]!, artist = (long)r[2]!, trackArtist = (long)r[3]!;
                for (var i = 0; i < tables.Length; i++)
                {
                    var members = groups[tables[i]];
                    if (!members.TryGetValue((long)r[i]!, out var g)) members[(long)r[i]!] = g = new Group();
                    g.Artists.Add(i == 1 ? trackArtist : artist);
                    g.Albums.Add(album);
                    if (On(8)) g.Compilations.Add(album); else g.NonCompilation = true;
                    g.Songs |= On(5); g.MusicVideos |= On(6); g.Movies |= On(7);
                    if (g.SortName.Length == 0 && i >= 2) g.SortName = r[7 + i] as string ?? "";
                }
            }
            foreach (var (id, g) in groups["genre_map"])
                _library.Run("UPDATE genre_map SET has_music=?,artist_count_calc=?,album_count_calc=?,compilation_count_calc=? WHERE id=?",
                    g.Songs || g.MusicVideos, g.Artists.Count, g.Albums.Count, g.Compilations.Count, id);
            foreach (var table in tables[2..])
            {
                var ranks = NameRanks(groups[table].Values.Select(g => g.SortName));
                foreach (var (id, g) in groups[table])
                {
                    _library.Run($"UPDATE {table} SET name_order=?,sort_name=? WHERE pid=?", ranks(g.SortName), OrNull(g.SortName), id);
                    if (table == "composer") _library.Run("UPDATE composer SET has_music=? WHERE pid=?", g.Songs || g.MusicVideos, id);
                    else _library.Run($"UPDATE {table} SET has_songs=?,has_music_videos=? WHERE pid=?", g.Songs, g.MusicVideos, id);
                    if (table == "track_artist") _library.Run("UPDATE track_artist SET has_non_compilation_tracks=?,album_count=? WHERE pid=?", g.NonCompilation, g.Albums.Count, id);
                }
            }
            var orders = _library.Query("SELECT pid,name_order FROM artist").ToDictionary(r => (long)r[0]!, r => (long)r[1]!);
            var covers = new Dictionary<long, long>();
            foreach (var r in _library.Query("SELECT pid,artist_pid,artwork_status FROM album"))
            {
                var (pid, artist) = ((long)r[0]!, (long)r[1]!);
                var g = groups["album"][pid];
                _library.Run("UPDATE album SET has_songs=?,has_music_videos=?,has_movies=?,artist_count_calc=?,artist_order=? WHERE pid=?",
                    g.Songs, g.MusicVideos, g.Movies, g.Artists.Count, orders.GetValueOrDefault(artist, 100), pid);
                if (r[2] is not (null or 0L)) covers.TryAdd(artist, pid);
            }
            foreach (var (artist, album) in covers) _library.Run("UPDATE artist SET artwork_status=1,artwork_album_pid=? WHERE pid=?", album, artist);
        }

        // ---------- playlists ----------

        private void FillContainers()
        {
            var kinds = lib.Songs.ToDictionary(s => s.Id, s => s.MediaType);
            uint Kinds(IEnumerable<uint> songs) => songs.Aggregate(0u, (all, id) => all | kinds[id]);
            var own = _containers.Where(c => !c.IsCategory).Select(c => c.Id).ToHashSet();
            var mixes = oldLibrary?.Rows("container").Where(r => r.GetValueOrDefault("distinguished_kind") is 32L).ToList() ?? [];
            var mixIds = mixes.Select(r => unchecked((ulong)(long)r["pid"]!)).ToHashSet();
            if (mixIds.Overlaps(own)) throw Damaged("a Genius Mix and a playlist have the same id");
            // Smart rules can name playlists by id, so those ids come before the main list's and the menu entries'.
            var master = AllocatePids("master", [([lib.Id.ToString()], lib.MasterId != 0 ? lib.MasterId : lib.Id != 0 ? lib.Id : 1)], own.Concat(mixIds))[0];
            _master = Signed(master);
            _library.Run("INSERT INTO db_info VALUES (?,?,NULL,-1,-1,NULL,NULL,NULL)", lib.Id, _master);
            var pids = AllocatePids("container", _containers.Select(c => ((string[])[c.IsCategory ? "5" : "3", c.Id.ToString()], c.IsCategory && own.Contains(c.Id) ? 0 : c.Id)).ToList(),
                mixIds.Append(master));
            _containerPids = pids.Select(Signed).ToList();
            var byId = _containers.Zip(_containerPids).Where(p => !p.First.IsCategory).ToDictionary(p => p.First.Id, p => p.Second);

            var now = Date(lib.Songs.Select(s => s.DateAdded).DefaultIfEmpty().Max());
            long When(long unix) => unix != 0 ? Date(unix) : now;
            Insert(_master, 0, When(lib.MasterCreated), When(lib.MasterModified), Or(lib.DeviceName, "iPod"), 100, 0, Kinds(kinds.Keys), true, false, false, null, null, null);
            Members(_master, lib.Songs.Select(s => s.Id));
            var order = 200;
            foreach (var (c, pid) in _containers.Zip(_containerPids))
            {
                Insert(pid, c.IsPodcasts ? 11 : c.Category is 4 or 5 ? c.Category : 0, When(c.Created), When(c.Modified), c.Name, order,
                    byId.GetValueOrDefault(c.Parent), c.IsPodcasts ? Kinds(c.Songs) : c.Category == 5 ? 0u : 1u, c.Hidden, c.IsFolder, c.IsGenius, c.Rules, c.Criteria, OrNull(c.Description));
                order += 100;
                Members(pid, c.Songs);
                if (HasSeed(c)) _library.Run("INSERT INTO container_seed (container_pid,item_pid,seed_order) VALUES (?,?,0)", pid, c.Seed);
            }
            foreach (var pid in Containers) _dynamic.Run("INSERT INTO container_ui VALUES (?,0,0,1,0,0,0)", pid);
            KeepMixes(mixes);
        }

        /// <summary>A Genius playlist whose first song is gone stays as it is, without the song it was made from.</summary>
        private bool HasSeed(NanoContainer c) => c.IsGenius && c.Seed != 0 && Songs.Contains(Signed(c.Seed));

        private void Insert(long pid, int distinguished, long created, long modified, string name, int order, long parent, uint media, bool hidden, bool folder, bool genius,
            NanoSmartRules? rules, byte[]? criteria, string? description)
        {
            Containers.Add(pid);
            _library.Run("INSERT INTO container VALUES (?,?,?,?,?,?,?,?,0,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", pid, distinguished, created, modified, name, order, parent, media,
                hidden, folder, rules?.LiveUpdate, rules?.CheckRules, genius, rules?.CheckedOnly ?? 0, rules?.CheckLimits, rules?.LimitType, rules?.LimitSort,
                rules is null ? null : 1, rules?.LimitValue, rules?.Reverse, criteria, description);
        }

        private void Members(long container, IEnumerable<uint> songs)
        {
            var position = 0L;
            foreach (var id in songs)
            {
                _library.Run("INSERT INTO item_to_container VALUES (?,?,?,NULL)", _pids[id], container, position);
                Membership.Add((_pids[id], container, position++));
            }
        }

        /// <summary>Genius Mixes live only in these databases: they stay, without songs that are gone or have a new file.</summary>
        private void KeepMixes(List<Dictionary<string, object?>> mixes)
        {
            if (mixes.Count == 0) return;
            var columns = _library.Columns("container").Select(c => c.Name).ToHashSet();
            var before = oldLibrary!.Query("SELECT pid FROM item").Select(r => (long)r[0]!).ToHashSet();
            foreach (var mix in mixes)
            {
                var pid = (long)mix["pid"]!;
                var members = oldLibrary.Query("SELECT item_pid,physical_order,shuffle_order FROM item_to_container WHERE container_pid=? ORDER BY rowid", pid);
                if (members.Any(m => before.Contains((long)m[0]!) && !Songs.Contains((long)m[0]!)) && !members.Any(m => Songs.Contains((long)m[0]!))) continue;
                var row = mix.Where(p => columns.Contains(p.Key)).ToList();
                _library.Run($"INSERT INTO container ({string.Join(',', row.Select(p => p.Key))}) VALUES ({string.Join(',', row.Select(_ => '?'))})", row.Select(p => p.Value).ToArray());
                Containers.Add(pid);
                foreach (var m in members)
                    if (m[0] is long song && Songs.Contains(song) && !Replaced.Contains(song))
                    {
                        _library.Run("INSERT INTO item_to_container VALUES (?,?,?,?)", song, pid, m[1], m[2]);
                        Membership.Add((song, pid, m[1] as long? ?? 0));
                    }
                _dynamic.Run("INSERT INTO container_ui VALUES (?,1,0,52,0,0,0)", pid);
            }
        }

        // ---------- after the iPod's own details are back in ----------

        public void Finish(IReadOnlyDictionary<string, SqliteFile> files)
        {
            var (library, dynamic, extras) = (files[LibraryFile], files[DynamicFile], files[ExtrasFile]);
            if (oldLibrary is not null) ForgetGenius(library, dynamic, files[GeniusFile], oldLibrary, Replaced);
            foreach (var (c, pid) in _containers.Zip(_containerPids))
            {
                if (!c.IsGenius) continue;
                library.Run("UPDATE container SET smart_is_genius=1 WHERE pid=?", pid);
                if (!HasSeed(c)) continue;
                library.Run("DELETE FROM container_seed WHERE container_pid=? AND item_pid!=?", pid, c.Seed);
                library.Run("UPDATE container_seed SET seed_order=0 WHERE container_pid=? AND item_pid=?", pid, c.Seed);
            }
            if (lib.HasPodcasts)
            {
                // Podcasts by release date, newest first.
                foreach (var (c, pid) in _containers.Zip(_containerPids))
                    if (c.IsPodcasts) dynamic.Run("UPDATE container_ui SET play_order=40,is_reversed=1 WHERE container_pid=?", pid);
                dynamic.Run("UPDATE container_ui SET play_order=7,is_reversed=0 WHERE container_pid=?", _master);
            }
            foreach (var row in extras.Query("SELECT item_pid FROM lyrics")) library.Run("UPDATE item SET has_lyrics=1 WHERE pid=?", row[0]);
        }
    }
}
