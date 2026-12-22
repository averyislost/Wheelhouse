// Ported from iOpenPod (src/iPodDB/library/_projection.py, _playlist_projection.py, _sqlite_projection.py), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using Wheelhouse.IPod.Nano;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>The finished song list as the nano's (5th to 7th generation) small databases need it. Dates are Unix seconds.</summary>
public sealed partial class ITunesDbDocument
{
    /// <param name="artworkId">The cover entry a song shows, from its persistent id and its own reference (0 = none).</param>
    internal NanoLibrary NanoView(Func<ulong, uint, uint> artworkId, TimeZoneInfo? zone)
    {
        var offset = HeaderTimeZoneOffset;
        long Local(uint raw) => MacTime.ToUnix(raw, zone, offset);
        static long Utc(uint raw) => raw == 0 ? 0 : raw - (long)MacEpochUnixOffset;

        // The first song table only; the last text of a kind wins.
        var songs = (Datasets(1).FirstOrDefault() is { } table ? Rows(table) : []).Where(c => c.Marker == "mhit").Select(m =>
        {
            var text = new Dictionary<int, string>();
            foreach (var c in m.ChildrenWith("mhod"))
                if ((c.StringValue() ?? c.UrlValue()) is { } v) text[c.MhodType] = v;
            string T(int type) => text.GetValueOrDefault(type, "");
            var plays = m.U32(OffPlayCount);
            var mark = m.U8(OffNotPlayed);
            var location = T(MhodType.Location).Trim();
            return new NanoSong
            {
                Id = m.U32(OffTrackId), PersistentId = m.U64(OffPersistentId), MediaType = m.Header.Length >= OffMediaTypeField + 4 ? m.U32(OffMediaTypeField) : 1,
                IsPodcast = IsPodcast(m), FileType = m.U32(0x18), Compilation = m.U8(0x1E) != 0, Rating = m.U8(0x1F), LastModified = Local(m.U32(0x20)),
                Size = m.U32(0x24), LengthMs = m.U32(0x28), Number = m.U32(0x2C), TotalNumber = m.U32(0x30), Year = m.U32(0x34), BitRate = m.U32(0x38),
                SampleRate = m.U32(0x3C) >> 16, Volume = (int)m.U32(0x40), StartMs = m.U32(0x44), StopMs = m.U32(0x48), SoundCheck = m.U32(0x4C),
                Plays = plays, LastPlayed = Local(m.U32(0x58)), Disc = m.U32(0x5C), TotalDiscs = m.U32(0x60), DateAdded = Local(m.U32(0x68)),
                BookmarkMs = m.U32(OffBookmark), Unticked = m.U8(0x78) != 0, AppRating = m.U8(0x79), Bpm = m.U16(0x7A), Released = Utc(m.U32(OffReleased)),
                MpegType = m.U16(0x90), Advisory = m.U8(0x92) is 1 or 2 ? m.U8(0x92) : 0, Purchased = m.U8(OffPurchased) != 0, Skips = m.U32(0x98),
                LastSkipped = Local(m.U32(0xA0)), SkipWhenShuffling = m.U8(OffSkipWhenShuffling) != 0, RememberPosition = m.U8(OffRememberPosition) != 0,
                HasLyrics = (m.U8(OffLyricsFlag) & 1) != 0, Played = mark is 1 or 2 ? mark == 1 : plays > 0, Pregap = m.U32(0xB8), SampleCount = m.U64(0xBC),
                Postgap = m.U32(0xC8), Season = m.U32(OffSeason), EpisodeNumber = m.U32(OffEpisode), GaplessPayload = m.U64(0xF8),
                Gapless = m.U16(0x100) != 0, GaplessAlbum = m.U16(0x102) != 0, ArtworkId = artworkId(m.U64(OffPersistentId), m.U32(0x160)),
                Title = T(MhodType.Title), Artist = T(MhodType.Artist), Album = T(MhodType.Album), AlbumArtist = T(MhodType.AlbumArtist), Genre = T(MhodType.Genre),
                Composer = T(MhodType.Composer), Show = T(MhodType.Show), Episode = T(MhodType.Episode), Category = T(MhodType.Category),
                Equalizer = T(MhodType.EqSetting), Comment = T(MhodType.Comment), Grouping = T(MhodType.Grouping), Description = T(MhodType.Description),
                Subtitle = T(MhodType.Subtitle), Copyright = T(MhodType.Copyright), PodcastGuid = T(MhodType.PodcastGuid), PodcastFeed = T(MhodType.PodcastRssUrl),
                Keywords = T(MhodType.Keywords), Network = T(MhodType.TvNetwork), SortTitle = T(MhodType.SortTitle), SortArtist = T(MhodType.SortArtist),
                SortAlbum = T(MhodType.SortAlbum), SortAlbumArtist = T(MhodType.SortAlbumArtist), SortComposer = T(MhodType.SortComposer), SortShow = T(MhodType.SortShow),
                Location = location.StartsWith(':') ? location[1..].Replace(':', '/') : location,
                Chapters = m.ChildrenWith("mhod").LastOrDefault(c => c.MhodType == MhodType.ChapterData)?.Body,
            };
        }).ToList();

        var known = songs.Select(s => s.Id).ToHashSet();
        var main = Datasets(MainPlaylists).FirstOrDefault();
        var lists = main is null ? [] : Rows(main).Where(r => r.Marker == "mhyp").ToList();
        var masters = lists.Where(MasterFlag).ToList();
        var containers = lists.Where(r => !MasterFlag(r) && Mhsd5Type(r) == 0 && !IsGeniusMix(r)).Select(r => Container(r, 0))
            .Concat(Datasets(5).SelectMany(d => Rows(d).Where(r => r.Marker == "mhyp")).Select(r => Container(r, 5))).ToList();
        if (containers.GroupBy(c => (c.IsCategory, c.Id)).Any(g => g.Count() > 1))
            throw new NotSupportedException($"Two playlists on this iPod have the same id. {NothingChanged}");
        DetachBrokenFolders(containers);
        var master = masters.FirstOrDefault();
        var id = Root.U64(0x48) is var own and not 0 ? own : Root.U64(0x18);
        return new NanoLibrary(songs, containers, id, (int)Root.U32(OffVersion), masters.Count == 1 ? PlaylistName(masters[0]) : "",
            master is null ? 0 : PlaylistIdOf(master), master is null ? 0 : Local(master.U32(0x18)), master is null ? 0 : Local(Modified(master)));

        static uint Modified(Chunk row) => row.U32(0x58) is var m and not 0 ? m : row.U32(0x18);

        NanoContainer Container(Chunk row, int dataset)
        {
            // In dataset 5 the folder bit doesn't mean a folder: these are the iPod's own menu entries.
            var category = dataset == 5;
            var folder = !category && IsFolder(row);
            var mhods = row.ChildrenWith("mhod").ToList();
            var seeds = mhods.Where(m => m.MhodType == MhodType.GeniusSeed).ToList();
            var ids = seeds.Select(m => m.Body is { Length: >= 8 } b ? BinaryPrimitives.ReadUInt64LittleEndian(b) : 0).Distinct().ToList();
            var genius = !folder && !category && seeds.Count > 0;
            var prefs = mhods.FirstOrDefault(m => m.MhodType == MhodType.SmartPrefs && m.Body is { Length: >= 14 })?.Body;
            var description = mhods.Where(m => m.MhodType == MhodType.PlaylistPlist && m.Body is not null)
                .Select(m => (Plist.TryRead(m.Body!) as Dictionary<string, object>)?.GetValueOrDefault("description") as string).FirstOrDefault(s => s is not null)
                ?? mhods.Where(m => m.MhodType == MhodType.Album).Select(m => m.StringValue()).FirstOrDefault(s => s is not null) ?? "";
            return new NanoContainer
            {
                Id = PlaylistIdOf(row), Name = PlaylistName(row), Description = description, IsCategory = category, Category = category ? Mhsd5Type(row) : 0,
                Hidden = category && row.U8(0x14) != 0, IsFolder = folder, IsGenius = genius, Seed = genius && ids.Count == 1 ? ids[0] : 0,
                Parent = category ? 0 : row.U64(0x30), Created = Local(row.U32(0x18)), Modified = Local(Modified(row)),
                IsPodcasts = !category && HasPodcastFlag(row) && !folder,
                Songs = folder ? [] : row.ChildrenWith("mhip").Where(ip => !IsGroup(ip)).Select(TrackIdOf).Where(known.Contains).ToList(),
                Rules = prefs is not null ? new NanoSmartRules(prefs[0], prefs[1], prefs[2], prefs[3], BinaryPrimitives.ReadUInt32LittleEndian(prefs.AsSpan(4)),
                    BinaryPrimitives.ReadUInt32LittleEndian(prefs.AsSpan(8)), prefs[12], prefs[13]) : category ? new NanoSmartRules(1, 1, 0, 2, 2, 25, 0, 0) : null,
                Criteria = mhods.FirstOrDefault(m => m.MhodType == MhodType.SmartRules)?.Body,
            };
        }
    }

    /// <summary>_repair_hierarchy: a playlist in a folder that isn't there, or in a ring of folders, counts as in no folder.</summary>
    private static void DetachBrokenFolders(List<NanoContainer> containers)
    {
        var folders = containers.Where(c => c.IsFolder).ToDictionary(c => c.Id);
        foreach (var c in containers)
            if (c.Parent != 0 && (c.Parent == c.Id || !folders.ContainsKey(c.Parent))) c.Parent = 0;
        foreach (var start in folders.Values)
        {
            var path = new List<NanoContainer>();
            for (var at = start; at is not null; at = at.Parent == 0 ? null : folders[at.Parent])
            {
                var ring = path.IndexOf(at);
                if (ring >= 0) { foreach (var member in path.Skip(ring)) member.Parent = 0; break; }
                path.Add(at);
            }
        }
    }
}
