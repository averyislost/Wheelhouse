// Ported from iOpenPod (src/iPodDB/library/_browse_groups.py, _artist_groups.py, models.py), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later.

using System.Globalization;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>What the album and artist tables need to know about one song, read from its MHIT.</summary>
/// <param name="Stored">The song was in the database before this write (so its ids below mean something).</param>
internal sealed record BrowseSong(uint TrackId, ulong PersistentId, bool Stored, uint AlbumId, uint ArtistId, uint ComposerId, uint StoreAlbumId,
    string Title, string Artist, string Album, string AlbumArtist, string Show, string SortArtist, string SortAlbum, string SortAlbumArtist,
    string PodcastFeed, bool Compilation, bool Podcast, uint Season, uint Disc, uint Number, uint Released)
{
    private const int OffStoreAlbumId = 0xF0, OffMediaType = 0xD0, OffPodcastFlag = 0xA7;
    private const uint PodcastBit = 4;

    public static BrowseSong FromMhit(Chunk m, bool stored)
    {
        var text = new Dictionary<int, string>();
        foreach (var c in m.ChildrenWith("mhod"))
            if ((c.StringValue() ?? c.UrlValue()) is { } v) text[c.MhodType] = v;     // the last one of a kind wins
        string T(int type) => text.GetValueOrDefault(type, "");
        return new BrowseSong(m.U32(0x10), m.U64(0x70), stored,
            stored ? m.U32(0x120) : 0, stored ? m.U32(0x1E0) : 0, stored ? m.U32(0x1F4) : 0, stored ? m.U32(OffStoreAlbumId) : 0,
            T(MhodType.Title), T(MhodType.Artist), T(MhodType.Album), T(MhodType.AlbumArtist), T(MhodType.Show),
            T(MhodType.SortArtist), T(MhodType.SortAlbum), T(MhodType.SortAlbumArtist), T(MhodType.PodcastRssUrl),
            m.U8(0x1E) != 0, (m.U32(OffMediaType) & PodcastBit) != 0 || m.U8(OffPodcastFlag) != 0,
            m.U32(0xD4), m.U32(0x5C), m.U32(0x2C), m.U32(0x8C));
    }

    public string EffectiveAlbumArtist => AlbumArtist.Length > 0 ? AlbumArtist : Artist;

    /// <summary>browse_reference: the album or artist record the song points at (0 = none).</summary>
    public uint Reference(bool album) => album ? AlbumId : ArtistId;
}

/// <summary>Songs grouped by a key, in the order the groups first appear.</summary>
internal sealed class BrowseGroups
{
    private readonly Dictionary<string, List<BrowseSong>> _byKey = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    public IEnumerable<(string Key, IReadOnlyList<BrowseSong> Members)> All => _order.Select(k => (k, (IReadOnlyList<BrowseSong>)_byKey[k]));
    public IReadOnlyList<BrowseSong> Members(string key) => _byKey.TryGetValue(key, out var m) ? m : [];

    private void Add(string key, BrowseSong song)
    {
        if (!_byKey.TryGetValue(key, out var list)) { _byKey[key] = list = []; _order.Add(key); }
        list.Add(song);
    }

    private const string PodcastKey = "podcast";
    public static bool IsPodcastKey(string key) => key.StartsWith(PodcastKey + "\0", StringComparison.Ordinal);

    private static string Key(params string[] parts) => string.Join("\0", parts);

    private static string GroupKey(BrowseSong s, bool album) => album
        ? Key("browse", s.Album, s.EffectiveAlbumArtist, s.Compilation ? "True" : "False", s.Show, s.Season.ToString(CultureInfo.InvariantCulture))
        : Key("browse", s.Artist);

    /// <summary>
    /// native_browse_groups: songs with the same album key (or artist). A podcast show already on the iPod keeps its one
    /// album even when its episodes' tags differ; a new episode joins it when there's exactly one it can belong to.
    /// </summary>
    public static BrowseGroups Of(IReadOnlyList<BrowseSong> songs, bool album)
    {
        var groups = new BrowseGroups();
        if (!album)
        {
            foreach (var s in songs) groups.Add(GroupKey(s, false), s);
            return groups;
        }
        var feeds = new Dictionary<(uint, string), HashSet<string>>();
        foreach (var s in songs)
            if (s.Podcast && s.AlbumId != 0 && s.PodcastFeed.Length > 0)
            {
                if (!feeds.TryGetValue((s.AlbumId, s.Album), out var set)) feeds[(s.AlbumId, s.Album)] = set = [];
                set.Add(s.PodcastFeed);
            }
        var retained = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);    // album → key → feed
        var keys = new Dictionary<uint, string>();
        foreach (var s in songs)
        {
            if (!s.Podcast || s.AlbumId == 0) continue;
            var feed = s.PodcastFeed;
            if (feed.Length == 0 && feeds.TryGetValue((s.AlbumId, s.Album), out var known) && known.Count == 1) feed = known.First();
            var key = Key(PodcastKey, s.AlbumId.ToString(CultureInfo.InvariantCulture), s.Album, feed);
            keys[s.TrackId] = key;
            if (!retained.TryGetValue(s.Album, out var shows)) retained[s.Album] = shows = new(StringComparer.Ordinal);
            shows[key] = feed;
        }
        foreach (var s in songs)
        {
            var key = keys.GetValueOrDefault(s.TrackId) ?? GroupKey(s, true);
            if (s.Podcast && s.AlbumId == 0 && retained.TryGetValue(s.Album, out var shows))
            {
                var matches = shows.Where(k => s.PodcastFeed.Length == 0 || k.Value.Length == 0 || k.Value == s.PodcastFeed).Select(k => k.Key).ToList();
                if (matches.Count == 1) key = matches[0];
            }
            groups.Add(key, s);
        }
        return groups;
    }
}

/// <summary>album_values: what an album's record says, taken from its songs in library order.</summary>
internal sealed record AlbumValues(string Title, string Artist, string SortArtist, string PodcastFeed, string Show, bool Compilation, uint Season, ushort ContentType)
{
    public static AlbumValues Of(IReadOnlyList<BrowseSong> members)
    {
        var first = members[0];
        var sort = members.Select(m => m.SortAlbumArtist).FirstOrDefault(s => s.Length > 0)
            ?? members.Select(m => m.SortArtist).FirstOrDefault(s => s.Length > 0) ?? "";
        return new AlbumValues(first.Album, first.EffectiveAlbumArtist, sort,
            members.Select(m => m.PodcastFeed).FirstOrDefault(s => s.Length > 0) ?? "",
            first.Show, first.Compilation, first.Season, (ushort)(members.Any(m => m.Podcast) ? 3 : 2));
    }

    /// <summary>unchanged_podcast_album_fields: a show's details that its episodes didn't change keep what's stored.</summary>
    public static HashSet<string> KeptPodcastFields(IReadOnlyList<BrowseSong> before, IReadOnlyList<BrowseSong> after)
    {
        if (before.Count == 0 || !before.Concat(after).All(s => s.Podcast)) return [];
        AlbumValues a = Of(before), b = Of(after);
        var kept = new HashSet<string>();
        if (a.Title == b.Title) kept.Add(nameof(Title));
        if (a.Artist == b.Artist) kept.Add(nameof(Artist));
        if (a.SortArtist == b.SortArtist) kept.Add(nameof(SortArtist));
        if (a.PodcastFeed == b.PodcastFeed) kept.Add(nameof(PodcastFeed));
        if (a.Show == b.Show) kept.Add(nameof(Show));
        if (a.Compilation == b.Compilation) kept.Add(nameof(Compilation));
        if (a.Season == b.Season) kept.Add(nameof(Season));
        return kept;
    }
}
