// Ported from iOpenPod (src/iPodDB/SQLiteDB/retention.py, validation.py, genius_projection.py, genius.py, genius/codec.py),
// Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Wheelhouse.IPod.Nano;

internal static partial class NanoDatabases
{
    // Columns the song list says nothing about: the iPod's own value stays.
    private static readonly Dictionary<string, string[]> KeptColumns = new()
    {
        ["db_info"] = ["media_folder_url", "audio_language", "subtitle_language", "genius_cuid", "bib", "rib"],
        ["item"] = ["revision_level", "content_rating_level", "chosen_by_auto_fill", "total_burn_time_ms", "radio_stream_status", "genius_id", "collection_description"],
        ["avformat_info"] = ["channels", "analysis_inhibit_flags", "audio_fingerprint"],
        ["album"] = ["user_rating"],
        ["video_info"] = ["has_alternate_audio", "has_subtitles", "characteristics_valid", "has_closed_captions", "is_self_contained", "is_compressed", "is_anamorphic", "is_hd",
            "audio_language", "audio_track_index", "audio_track_id", "subtitle_language", "subtitle_track_index", "subtitle_track_id", "extended_content_rating", "movie_info"],
        ["item_stats"] = ["play_count_recent", "skip_count_recent", "rental_expired", "genius_id"],
        ["container_ui"] = ["play_order", "is_reversed", "album_field_order", "repeat_mode", "shuffle_items", "has_been_shuffled"],
        ["container"] = ["workout_template_id", "smart_is_genius"],
        ["location"] = ["file_creator", "file_type", "num_dir_levels_file", "num_dir_levels_lib"],
    };
    private static readonly Dictionary<string, string[]> ExtraKeys = new()
    {
        ["item_to_container"] = ["item_pid", "container_pid", "physical_order"],
        ["container_seed"] = ["container_pid", "item_pid"],
        ["video_characteristics"] = ["item_pid", "sub_id", "track_id"],
    };
    // Some nanos' own tables don't have these; they aren't added.
    private static readonly Dictionary<string, string[]> OptionalColumns = new()
    {
        ["item"] = ["is_home_video", "is_tone"], ["item_stats"] = ["genius_id"], ["album"] = ["item_count", "has_movies"], ["genre_map"] = ["compilation_count_calc"],
    };
    private static readonly Dictionary<string, string> GroupLinks = new()
    {
        ["album"] = "album_pid", ["artist"] = "artist_pid", ["track_artist"] = "track_artist_pid", ["composer"] = "composer_pid",
        ["genre_map"] = "genre_id", ["category_map"] = "category_id",
    };
    // Tables whose rows stay as they are while their song is there.
    private static readonly HashSet<string> KeptTables = ["store_info", "store_link", "container_seed", "rental_info", "chapter", "lyrics", "video_characteristics"];

    private static string KeyOf(string table) => table.EndsWith("_map") ? "id" : "pid";

    /// <summary>retain_database: the new rows go into the iPod's own database (its layout and version stay), together with what only it knows.</summary>
    private static SqliteFile Keep(string file, SqliteFile made, SqliteFile own, Builder build)
    {
        var schemas = made.Query("SELECT name,sql FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'");
        var existing = own.Tables();
        var isLibrary = file == LibraryFile;
        var groups = isLibrary && existing.Contains("item") ? MatchGroups(made, own, existing) : [];
        var videos = isLibrary ? made.Query("SELECT item_pid FROM video_info").Select(r => (long)r[0]!).ToHashSet() : [];
        foreach (var schema in schemas)
        {
            var table = (string)schema[0]!;
            if (!existing.Contains(table)) own.Run((string)schema[1]!);
            else if (table == "version_info" || file == GeniusFile) continue;

            var newColumns = made.Columns(table);
            var columns = own.Columns(table).Select(c => c.Name).ToList();
            var missing = newColumns.Select(c => c.Name).Except(columns).Except(OptionalColumns.GetValueOrDefault(table, [])).ToList();
            if (missing.Count > 0) throw Damaged($"{file} has no {missing[0]} in {table}");
            var keys = newColumns.Where(c => c.Key > 0).OrderBy(c => c.Key).Select(c => c.Name).ToArray();
            if (keys.Length == 0) keys = ExtraKeys.GetValueOrDefault(table, []);
            string Key(Dictionary<string, object?> row) => string.Join('|', keys.Select(k => row[k] ?? "-"));

            var oldRows = own.Rows(table);
            var newRows = made.Rows(table);
            var byKey = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            if (keys.Length > 0)
                foreach (var row in oldRows)
                    if (!byKey.TryAdd(Key(row), row)) throw Damaged($"{file} lists something twice in {table}");

            var rows = new List<Dictionary<string, object?>>();
            if (KeptTables.Contains(table))
            {
                var gone = table switch
                {
                    "lyrics" => build.ClearedLyrics,
                    "chapter" or "store_info" or "rental_info" or "video_characteristics" => build.Replaced,
                    _ => [],
                };
                var merged = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                foreach (var row in oldRows)
                {
                    if (row.TryGetValue("item_pid", out var song) && !(song is long s && build.Songs.Contains(s) && !gone.Contains(s))) continue;
                    if (row.TryGetValue("container_pid", out var list) && !(list is long l && build.Containers.Contains(l))) continue;
                    if (table == "video_characteristics" && !videos.Contains((long)row["item_pid"]!)) continue;
                    merged[Key(row)] = row;
                }
                foreach (var row in newRows)
                {
                    // New chapters and lyrics win; an account or a rental is never overwritten by an empty one.
                    if (!merged.TryGetValue(Key(row), out var old)) merged[Key(row)] = row;
                    else if (table is "chapter" or "lyrics") foreach (var (name, value) in row) old[name] = value;
                }
                rows.AddRange(merged.Values);
            }
            else
            {
                var stays = KeptColumns.GetValueOrDefault(table, []);
                foreach (var row in newRows)
                {
                    var old = table == "db_info" && oldRows.Count == 1 ? oldRows[0]
                        : GroupLinks.ContainsKey(table) ? groups.GetValueOrDefault(table)?.GetValueOrDefault((long)row[KeyOf(table)]!)
                        : keys.Length > 0 ? byKey.GetValueOrDefault(Key(row)) : null;
                    if (table is "avformat_info" or "video_info" or "location" && row["item_pid"] is long song && build.Replaced.Contains(song)) old = null;
                    if (old is null) { rows.Add(row); continue; }
                    var both = new Dictionary<string, object?>(old, StringComparer.Ordinal);
                    foreach (var (name, value) in row)
                        if (!stays.Contains(name) || !old.ContainsKey(name)) both[name] = value;
                    rows.Add(both);
                }
            }

            own.Run($"DELETE FROM {SqliteFile.Quote(table)}");
            foreach (var row in rows)
            {
                var given = columns.Where(row.ContainsKey).ToList();
                own.Run($"INSERT INTO {SqliteFile.Quote(table)} ({string.Join(',', given.Select(SqliteFile.Quote))}) VALUES ({string.Join(',', given.Select(_ => '?'))})",
                    given.Select(c => row[c]).ToArray());
            }
        }
        return own;
    }

    /// <summary>_group_rows: an album (artist, genre …) is the same one as before when it has the same songs, whatever its number.</summary>
    private static Dictionary<string, Dictionary<long, Dictionary<string, object?>>> MatchGroups(SqliteFile made, SqliteFile own, HashSet<string> existing)
    {
        List<Dictionary<string, object?>> before = own.Rows("item"), after = made.Rows("item");
        var common = before.Select(r => (long)r["pid"]!).Intersect(after.Select(r => (long)r["pid"]!)).ToHashSet();
        var result = new Dictionary<string, Dictionary<long, Dictionary<string, object?>>>();
        foreach (var (table, link) in GroupLinks)
        {
            if (!existing.Contains(table)) continue;
            Dictionary<long, string> Members(List<Dictionary<string, object?>> items) =>
                items.Where(r => common.Contains((long)r["pid"]!) && r.GetValueOrDefault(link) is long and not 0).GroupBy(r => (long)r[link]!)
                    .ToDictionary(g => g.Key, g => string.Join(',', g.Select(r => (long)r["pid"]!).Order()));
            var (oldMembers, newMembers) = (Members(before), Members(after));
            var byMembers = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            foreach (var row in own.Rows(table))
                if (oldMembers.TryGetValue((long)row[KeyOf(table)]!, out var songs)) byMembers[songs] = row;
            result[table] = newMembers.Where(p => byMembers.ContainsKey(p.Value)).ToDictionary(p => p.Key, p => byMembers[p.Value]);
        }
        return result;
    }

    // ---------- Genius ----------

    /// <summary>
    /// reconcile_genius: songs that are gone, or have a new file, leave the Genius data (which other songs go well with which). It is
    /// refused when it's in a form that can't be read, rather than left pointing at songs that aren't there.
    /// </summary>
    private static void ForgetGenius(SqliteFile library, SqliteFile dynamic, SqliteFile genius, SqliteFile oldLibrary, HashSet<long> replaced)
    {
        var inStats = dynamic.Columns("item_stats").Any(c => c.Name == "genius_id");
        foreach (var pid in replaced)
        {
            library.Run("UPDATE item SET genius_id=0 WHERE pid=?", pid);
            if (inStats) dynamic.Run("UPDATE item_stats SET genius_id=0 WHERE item_pid=?", pid);
            library.Run("DELETE FROM container_seed WHERE item_pid=? AND container_pid IN (SELECT pid FROM container WHERE distinguished_kind=32)", pid);
        }
        HashSet<long> Ids(SqliteFile f) => f.Query("SELECT genius_id FROM item WHERE genius_id!=0").Select(r => (long)r[0]!).ToHashSet();
        var removed = Ids(oldLibrary);
        removed.ExceptWith(Ids(library));
        if (removed.Count == 0) return;
        var tables = genius.Tables();
        foreach (var table in new[] { "genius_metadata", "genius_similarities" }.Where(tables.Contains))
            foreach (var id in removed) genius.Run($"DELETE FROM {table} WHERE genius_id=?", id);
        if (!tables.Contains("genius_similarities")) return;
        foreach (var row in genius.Query("SELECT genius_id,version,data FROM genius_similarities"))
        {
            if (row[2] is null) continue;
            if (row[1] is not (1L or 2L) || row[2] is not byte[] data) throw Damaged("its Genius data is of an unknown kind");
            if (WithoutSongs(data, removed) is { } shorter) genius.Run("UPDATE genius_similarities SET data=? WHERE genius_id=?", shorter, row[0]);
        }
    }

    /// <summary>A song's list of similar songs without some of them; null when none of them is in it.</summary>
    internal static byte[]? WithoutSongs(byte[] data, IReadOnlySet<long> removed)
    {
        const int limit = 16 * 1024 * 1024;
        static NotSupportedException Unknown() => Damaged("its Genius data is of an unknown kind");
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) != data.Length - 8) throw Unknown();
        var packed = BinaryPrimitives.ReadUInt32LittleEndian(data) != 0;
        var body = data[8..];
        if (packed)
            try
            {
                using var zip = new ZLibStream(new MemoryStream(body), CompressionMode.Decompress);
                using var plain = new MemoryStream();
                var buffer = new byte[8192];
                for (int n; (n = zip.Read(buffer)) > 0;)
                    if (plain.Length + n > limit) throw Unknown(); else plain.Write(buffer, 0, n);
                body = plain.ToArray();
            }
            catch (InvalidDataException) { throw Unknown(); }
        if (body.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(body) * 8L + 4 != body.Length) throw Unknown();
        var songs = Enumerable.Range(0, (body.Length - 4) / 8).Select(i => BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(4 + i * 8))).ToList();
        if (songs.RemoveAll(removed.Contains) == 0) return null;
        byte[] shorter = [.. BitConverter.GetBytes(songs.Count), .. songs.SelectMany(BitConverter.GetBytes)];
        if (packed)
        {
            using var output = new MemoryStream();
            using (var zip = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(shorter);
            shorter = output.ToArray();
        }
        return [.. data[..4], .. BitConverter.GetBytes(shorter.Length), .. shorter];
    }

    // ---------- the last check ----------

    /// <summary>validate_databases: every song and playlist is there once, and everything that points at something points at one that exists.</summary>
    private static void Validate(IReadOnlyDictionary<string, SqliteFile> files, Builder build)
    {
        foreach (var file in files.Values) file.Check();
        var (library, locations, dynamic, extras) = (files[LibraryFile], files[LocationsFile], files[DynamicFile], files[ExtrasFile]);
        static List<long> Ids(SqliteFile file, string table, string column) => file.Query($"SELECT {column} FROM {table}").Select(r => r[0] as long? ?? 0).ToList();
        foreach (var (file, table, column, expected) in new[]
        {
            (library, "item", "pid", build.Songs), (library, "avformat_info", "item_pid", build.Songs), (locations, "location", "item_pid", build.Songs),
            (dynamic, "item_stats", "item_pid", build.Songs), (library, "container", "pid", build.Containers), (dynamic, "container_ui", "container_pid", build.Containers),
        })
            if (!expected.SetEquals(Ids(file, table, column))) throw Damaged($"{table} doesn't fit the song list");
        var members = library.Query("SELECT item_pid,container_pid,physical_order FROM item_to_container").Select(r => (r[0] as long? ?? 0, r[1] as long? ?? 0, r[2] as long? ?? 0));
        if (!members.Order().SequenceEqual(build.Membership.Order())) throw Damaged("its playlists don't fit the song list");
        foreach (var (file, table) in new[] { (extras, "chapter"), (extras, "lyrics"), (library, "video_info"), (library, "video_characteristics"), (library, "podcast_info"),
            (library, "store_info"), (dynamic, "rental_info") })
            if (!build.Songs.IsSupersetOf(Ids(file, table, "item_pid"))) throw Damaged($"{table} names a song that isn't there");
        foreach (var (table, column, target, key) in new[]
        {
            ("item", "album_pid", "album", "pid"), ("item", "artist_pid", "artist", "pid"), ("item", "track_artist_pid", "track_artist", "pid"),
            ("item", "composer_pid", "composer", "pid"), ("item", "genre_id", "genre_map", "id"), ("item", "category_id", "category_map", "id"),
            ("album", "artist_pid", "artist", "pid"), ("album", "artwork_item_pid", "item", "pid"), ("artist", "artwork_album_pid", "album", "pid"),
            ("container", "parent_pid", "container", "pid"), ("container_seed", "container_pid", "container", "pid"), ("container_seed", "item_pid", "item", "pid"),
            ("db_info", "primary_container_pid", "container", "pid"), ("store_info", "store_link_id", "store_link", "id"),
        })
            if (library.Query($"SELECT 1 FROM {table} s LEFT JOIN {target} t ON s.{column}=t.{key} WHERE s.{column}!=0 AND t.{key} IS NULL LIMIT 1").Count > 0)
                throw Damaged($"{table} names a missing {target}");
        var bases = Ids(locations, "base_location", "id").ToHashSet();
        var kinds = Ids(library, "location_kind_map", "id").Append(0).ToHashSet();
        if (!Ids(locations, "location", "base_location_id").All(bases.Contains) || !Ids(locations, "location", "kind_id").All(kinds.Contains))
            throw Damaged("a song's place is unknown");
    }
}
