// Ported from iOpenPod (src/iPodDB/library/_album_index.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Globalization;
using System.Text;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// The main song list's album order (MHOD 52, sort type 36), which newer iTunes versions write: whole albums one after
/// another, by album artist then album. iTunes itself sorts text in slightly different ways on different computers, so the
/// rules that fit the order already on the iPod are used again.
/// </summary>
internal static class AlbumIndex
{
    public const uint SortType = 36;
    private const ulong NoNumber = 0x100000000;

    private enum Punctuation { Kept, ArtistHyphensIgnored, Ignored }
    /// <param name="Revised">The three rules that came together in the newer captures: sort texts taken as they are, and
    /// albums without a name and compilations without an album artist last.</param>
    private sealed record Rules(Punctuation Punctuation, bool Revised);
    private static readonly Rules Default = new(Punctuation.Kept, true);
    private static readonly Rules[] All = [.. new[] { true, false }.SelectMany(r => Enum.GetValues<Punctuation>().Select(p => new Rules(p, r)))];

    /// <summary>What the order depends on: the main list's songs in its order, and which song stands for each album.</summary>
    public sealed record Source(IReadOnlyList<BrowseSong> Songs, IReadOnlyList<(uint Album, ulong Song)> Albums);

    private sealed record Group(string Id, string Artist, string Album, IReadOnlyList<BrowseSong> Members, bool ArtistOverride, bool AlbumOverride,
        bool CompilationWithoutAlbumArtist)
    {
        public bool IsPodcast => Members.All(m => m.Podcast);
        public (string, string, bool, bool, bool) SortValues => (Artist, Album, ArtistOverride, AlbumOverride, CompilationWithoutAlbumArtist);
    }

    private static string IdOf(BrowseSong s) => s.AlbumId != 0 ? $"native\0{s.AlbumId}" : $"unreferenced\0{s.Album}\0{s.EffectiveAlbumArtist}\0{s.Show}";
    private static (ulong Disc, ulong Number) Numbers(BrowseSong s) => (s.Disc == 0 ? NoNumber : s.Disc, s.Number == 0 ? NoNumber : s.Number);

    private static bool SameInputs(Source a, Source b)
    {
        static object Song(BrowseSong t) => (t.TrackId, t.AlbumId, t.PersistentId, t.Artist, t.SortArtist, t.AlbumArtist, t.SortAlbumArtist,
            (t.Album, t.SortAlbum, t.Compilation, t.Show, t.Podcast, t.Podcast ? t.Released : 0, Numbers(t)));
        return a.Albums.SequenceEqual(b.Albums) && a.Songs.Select(Song).SequenceEqual(b.Songs.Select(Song));
    }

    /// <summary>The order after an edit: positions in <paramref name="now"/>'s song list. Null = leave it as it is.</summary>
    /// <exception cref="NotSupportedException">The order on the iPod isn't one Wheelhouse understands.</exception>
    /// <param name="podcasts">Put podcasts in order even if nothing else changed; music albums with the same songs keep theirs.</param>
    public static uint[]? Rebuild(Source was, Source now, uint[] stored, bool podcasts = false)
    {
        if (!podcasts && SameInputs(was, now)) return null;
        if (!stored.Order().SequenceEqual(Enumerable.Range(0, was.Songs.Count).Select(i => (uint)i)) || was.Songs.DistinctBy(s => s.TrackId).Count() != was.Songs.Count)
            throw NotUnderstood();
        var source = stored.Select(i => was.Songs[(int)i]).ToList();
        var oldGroups = Groups(was with { Songs = source });
        var oldOrder = GroupOrder(source);
        var newGroups = Groups(now);
        var byId = newGroups.ToDictionary(g => g.Id);
        var known = oldOrder.ToHashSet();
        var order = oldOrder.Where(byId.ContainsKey).Select(id => byId[id]).Concat(newGroups.Where(g => !known.Contains(g.Id))).ToList();
        var before = oldGroups.ToDictionary(g => g.Id);
        if (newGroups.Any(g => !before.TryGetValue(g.Id, out var b) || b.SortValues != g.SortValues))
        {
            var rules = All.FirstOrDefault(r => InOrder(oldGroups, r)) ?? Default;
            order = [.. order.OrderBy(g => KeyOf(g, rules), KeyOrder.Instance)];
        }
        var ranks = source.Select((s, i) => (s.TrackId, i)).ToDictionary(x => x.TrackId, x => x.i);
        var positions = now.Songs.Select((s, i) => (s.TrackId, i)).ToDictionary(x => x.TrackId, x => x.i);
        int Rank(BrowseSong s) => ranks.TryGetValue(s.TrackId, out var r) ? r : ranks.Count + positions[s.TrackId];
        bool SameMusic(Group g) => before.TryGetValue(g.Id, out var b) && !b.IsPodcast && !g.IsPodcast && b.Members.Count == g.Members.Count
            && b.Members.Select(m => (m.TrackId, Numbers(m))).ToHashSet().SetEquals(g.Members.Select(m => (m.TrackId, Numbers(m))));
        return [.. order.SelectMany(g => podcasts && SameMusic(g) ? g.Members.OrderBy(Rank)
                : g.IsPodcast ? g.Members.OrderBy(m => m.Released == 0).ThenByDescending(m => m.Released).ThenBy(Rank)
                : g.Members.OrderBy(Numbers).ThenBy(Rank))
            .Select(m => (uint)positions[m.TrackId])];
    }

    /// <summary>A new index (for a main list that has none).</summary>
    public static uint[] Build(Source now) => Rebuild(new Source([], []), now, []) ?? [];

    private static NotSupportedException NotUnderstood() =>
        new($"This iPod's album order is stored in a way Wheelhouse can't rebuild. {ITunesDbDocument.NothingChanged}");

    private static List<Group> Groups(Source s)
    {
        var standsFor = s.Albums.Where(a => a.Song != 0).ToLookup(a => a.Album, a => a.Song);
        var members = new Dictionary<string, List<BrowseSong>>(StringComparer.Ordinal);
        var ids = new List<string>();
        foreach (var t in s.Songs)
        {
            if (!members.TryGetValue(IdOf(t), out var list)) { members[IdOf(t)] = list = []; ids.Add(IdOf(t)); }
            list.Add(t);
        }
        return ids.Select(id =>
        {
            var values = members[id];
            var first = values.OrderBy(t => !(t.AlbumId != 0 && t.PersistentId != 0 && standsFor[t.AlbumId].Contains(t.PersistentId))).ThenBy(Numbers).First();
            string Or(params string[] v) => v.FirstOrDefault(x => x.Length > 0) ?? "";
            return new Group(id, Or(first.SortAlbumArtist, first.AlbumArtist, first.SortArtist, first.Artist), Or(first.SortAlbum, first.Album), values,
                first.SortAlbumArtist.Length > 0 || (first.AlbumArtist.Length == 0 && first.SortArtist.Length > 0), first.SortAlbum.Length > 0,
                first.Compilation && first.SortAlbumArtist.Length == 0 && first.AlbumArtist.Length == 0);
        }).ToList();
    }

    private static List<string> GroupOrder(IReadOnlyList<BrowseSong> songs)
    {
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in songs)
        {
            var id = IdOf(s);
            if (order.Count > 0 && order[^1] == id) continue;
            if (!seen.Add(id)) throw NotUnderstood();   // an album in two places
            order.Add(id);
        }
        return order;
    }

    private static bool InOrder(List<Group> groups, Rules rules)
    {
        var keys = groups.Select(g => KeyOf(g, rules)).ToList();
        return keys.Zip(keys.Skip(1)).All(p => KeyOrder.Instance.Compare(p.First, p.Second) <= 0);
    }

    private sealed record Key(bool Compilation, int ArtistBucket, string Artist, int AlbumBucket, string Album);

    private static Key KeyOf(Group g, Rules rules)
    {
        var compilation = rules.Revised && g.CompilationWithoutAlbumArtist;
        var (artistBucket, artist) = Text(compilation ? "" : g.Artist, rules, true, g.ArtistOverride);
        var (albumBucket, album) = Text(g.Album, rules, false, g.AlbumOverride);
        return new Key(compilation, artistBucket, artist, albumBucket, album);
    }

    private static (int Bucket, string Value) Text(string value, Rules rules, bool artist, bool isOverride)
    {
        if (!(isOverride && rules.Revised) && BrowseIndex.CaseFold(value).StartsWith("the ", StringComparison.Ordinal)) value = value[4..];
        var sb = new StringBuilder();
        foreach (var rune in BrowseIndex.CaseFold(value).Normalize(NormalizationForm.FormKD).EnumerateRunes())
        {
            if (IsCombining(rune)) continue;
            var r = rune.Value is 0x2018 or 0x2019 ? new Rune('\'') : rune;
            if (rules.Punctuation == Punctuation.Ignored && Rune.GetUnicodeCategory(r) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
                or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
                or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation) continue;
            if (rules.Punctuation == Punctuation.ArtistHyphensIgnored && artist && r.Value == '-') continue;
            sb.Append(r.ToString());
        }
        value = sb.ToString();
        if (value.Length == 0) return (artist || rules.Revised ? 2 : -1, value);
        return (BrowseIndex.IsDigit(value.EnumerateRunes().First()) ? 1 : 0, value);
    }

    /// <summary>
    /// Python's unicodedata.combining(c) != 0. .NET doesn't expose the combining class, but normalization shows it: only
    /// characters with a class other than 0 change places with a mark of a lower or higher class.
    /// </summary>
    private static bool IsCombining(Rune r)
    {
        if (r.Value < 0x300) return false;
        if (Rune.GetUnicodeCategory(r) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)) return false;
        const string low = "\u0334", high = "\u0345";      // classes 1 and 240
        var c = r.ToString();
        return !(c + low).IsNormalized(NormalizationForm.FormD) || !(high + c).IsNormalized(NormalizationForm.FormD) || c is low or high;
    }

    private sealed class KeyOrder : IComparer<Key>
    {
        public static readonly KeyOrder Instance = new();

        public int Compare(Key? a, Key? b)
        {
            var c = a!.Compilation.CompareTo(b!.Compilation);
            if (c == 0) c = a.ArtistBucket.CompareTo(b.ArtistBucket);
            if (c == 0) c = BrowseIndex.CompareText(a.Artist, b.Artist);
            if (c == 0) c = a.AlbumBucket.CompareTo(b.AlbumBucket);
            return c != 0 ? c : BrowseIndex.CompareText(a.Album, b.Album);
        }
    }
}
