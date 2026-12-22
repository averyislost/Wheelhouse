// Ported from iOpenPod (src/iPodDB/library/_browse_index.py, _browse_groups.py), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later. Text folding and ordering reproduce Python's str.casefold(), NFKD
// normalization and code-point tuple comparison so the indexes match iOpenPod's byte for byte.

using System.Globalization;
using System.Text;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>The fields a browse index sorts by, read from one MHIT.</summary>
public sealed record BrowseTrack(
    uint TrackId, string Title, string Artist, string Album, string AlbumArtist, string Genre, string Composer,
    string Show, string SortTitle, string SortArtist, string SortAlbum, string SortAlbumArtist, string SortComposer,
    string SortShow, uint TrackNumber, uint DiscNumber, uint SeasonNumber, uint EpisodeNumber, bool Compilation)
{
    public static BrowseTrack FromMhit(Chunk mhit)
    {
        var s = new Dictionary<int, string>();
        foreach (var m in mhit.ChildrenWith("mhod"))
            if (m.StringValue() is { } v) s[m.MhodType] = v; // last wins, like iOpenPod's group_text
        string T(int t) => s.TryGetValue(t, out var v) ? v : "";
        return new BrowseTrack(mhit.U32(0x10), T(MhodType.Title), T(MhodType.Artist), T(MhodType.Album),
            T(MhodType.AlbumArtist), T(MhodType.Genre), T(MhodType.Composer), T(MhodType.Show),
            T(MhodType.SortTitle), T(MhodType.SortArtist), T(MhodType.SortAlbum), T(MhodType.SortAlbumArtist),
            T(MhodType.SortComposer), T(MhodType.SortShow),
            mhit.U32(0x2C), mhit.U32(0x5C), mhit.U32(0xD4), mhit.U32(0xD8), mhit.U8(0x1E) != 0);
    }
}

/// <summary>One rebuilt index: MHOD 52 order (positions in the master playlist) and MHOD 53 jump table.</summary>
public sealed record BrowseIndexResult(uint SortType, uint[] Order, (ushort Letter, uint Start, uint Count)[] Jumps);

public static class BrowseIndex
{
    /// <summary>Sort types iOpenPod can rebuild. Others (e.g. 0x24) must be left alone and block structural edits.</summary>
    public static readonly uint[] Kinds = [3, 4, 5, 7, 0x12, 0x1D, 0x1E, 0x1F, 0x23];
    /// <summary>The standard pairs a master playlist should carry, in iOpenPod's creation order.</summary>
    public static readonly uint[] StandardKinds = [3, 5, 4, 7, 0x12];

    public static BrowseIndexResult Build(IReadOnlyList<BrowseTrack> tracks, uint kind)
    {
        var keys = Keys(tracks, kind);
        var order = Enumerable.Range(0, keys.Length).ToArray();
        // List.Sort isn't stable; Python's sorted is. OrderBy is stable.
        order = order.OrderBy(i => keys[i], KeyComparer.Instance).ToArray();
        var jumps = new List<(ushort Letter, uint Start, uint Count)>();
        for (var index = 0; index < order.Length; index++)
        {
            var letter = Jump(keys[order[index]][0]);
            if (jumps.Count > 0 && jumps[^1].Letter == letter)
                jumps[^1] = (letter, jumps[^1].Start, jumps[^1].Count + 1);
            else
                jumps.Add((letter, (uint)index, 1));
        }
        return new BrowseIndexResult(kind, order.Select(i => (uint)i).ToArray(), jumps.ToArray());
    }

    /// <summary>
    /// resolve_indexes' "affected": the same tracks in the same order produce different keys for this index
    /// (for albums, also when any track's album sort pair changed).
    /// </summary>
    public static bool Affected(IReadOnlyList<BrowseTrack> before, IReadOnlyList<BrowseTrack> after, uint kind)
    {
        if (!before.Select(t => t.TrackId).SequenceEqual(after.Select(t => t.TrackId))) return true;
        var a = Keys(before, kind);
        var b = Keys(after, kind);
        if (a.Length != b.Length || a.Zip(b).Any(p => !p.First.AsSpan().SequenceEqual(p.Second))) return true;
        // Sort type 4 = albums: a member's album sort pair can pick a different album representative even when every
        // track's key stays the same.
        return kind == 4 && !before.Select(AlbumSort).Zip(after.Select(AlbumSort)).All(p => p.First.AsSpan().SequenceEqual(p.Second));
    }

    private static string[][] Keys(IReadOnlyList<BrowseTrack> tracks, uint kind)
    {
        if (kind != 4) return tracks.Select(t => Key(t, kind)).ToArray();

        // Sort complete albums (group key = album, album artist or artist, compilation, show, season),
        // each represented by its lowest disc/track member, then members within them.
        var prefixes = new Dictionary<string, string[]>();
        var groups = new Dictionary<string, List<BrowseTrack>>();
        var groupOrder = new List<string>();
        foreach (var t in tracks)
        {
            var id = GroupId(t);
            if (!groups.TryGetValue(id, out var list)) { groups[id] = list = new(); groupOrder.Add(id); }
            list.Add(t);
        }
        foreach (var id in groupOrder)
        {
            var members = groups[id];
            var rep = members[0];
            foreach (var m in members.Skip(1))
                if (m.DiscNumber < rep.DiscNumber || (m.DiscNumber == rep.DiscNumber && m.TrackNumber < rep.TrackNumber)) rep = m;
            prefixes[id] = [.. AlbumSort(rep), .. GroupKey(members[0])];
        }
        return tracks.Select(t => (string[])[.. prefixes[GroupId(t)], Num(t.DiscNumber), Num(t.TrackNumber),
            Text(Or(t.SortTitle, t.Title))]).ToArray();
    }

    private static string[] Key(BrowseTrack t, uint kind)
    {
        string title = Text(Or(t.SortTitle, t.Title)), album = Text(Or(t.SortAlbum, t.Album)), artist = Text(Or(t.SortArtist, t.Artist));
        string disc = Num(t.DiscNumber), number = Num(t.TrackNumber);
        string show = Text(Or(t.SortShow, t.Show)), season = Num(t.SeasonNumber), episode = Num(t.EpisodeNumber);
        return kind switch
        {
            3 => [title],
            5 => [artist, album, disc, number, title],
            7 => [Text(t.Genre), artist, album, disc, number, title],
            0x12 => [Text(Or(t.SortComposer, t.Composer)), album, disc, number, title],
            0x1D => [show, season, episode, title],
            0x1E => [season, episode, show, title],
            0x1F => [episode, season, show, title],
            0x23 => [Text(Or(t.SortAlbumArtist, t.AlbumArtist, t.SortArtist, t.Artist)), album, disc, number, title],
            _ => throw new NotSupportedException($"Library index sort type {kind} is not understood."),
        };
    }

    private static string[] AlbumSort(BrowseTrack t) =>
        [Text(Or(t.SortAlbum, t.Album)), Text(Or(t.SortAlbumArtist, t.AlbumArtist, t.SortArtist, t.Artist))];

    // group_key(album=True): (album, album_artist or artist, str(compilation), show, str(season))
    private static string[] GroupKey(BrowseTrack t) =>
        [t.Album, Or(t.AlbumArtist, t.Artist), t.Compilation ? "True" : "False", t.Show, t.SeasonNumber.ToString(CultureInfo.InvariantCulture)];

    private static string GroupId(BrowseTrack t) => string.Join("\u0000", GroupKey(t));

    private static string Or(params string[] values) => values.FirstOrDefault(v => v.Length > 0) ?? "";
    private static string Num(uint n) => n.ToString("D20", CultureInfo.InvariantCulture);

    /// <summary>_text: drop one leading "the "/"an "/"a ", then NFKD + casefold.</summary>
    public static string Text(string value)
    {
        foreach (var article in new[] { "the ", "an ", "a " })
        {
            if (CaseFold(value).StartsWith(article, StringComparison.Ordinal)) { value = value[article.Length..]; break; }
        }
        return CaseFold(value.Normalize(NormalizationForm.FormKD));
    }

    /// <summary>Python str.casefold(): lowercase plus the full case-folding specials that matter after NFKD.</summary>
    public static string CaseFold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var rune in s.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case 0x00DF or 0x1E9E: sb.Append("ss"); continue;   // ß ẞ
                case 0x03C2: sb.Append('σ'); continue;         // final sigma → σ
                case 0x0345: sb.Append('ι'); continue;         // combining ypogegrammeni → ι
                case 0x0130: sb.Append("i̇"); continue;        // İ
                case 0x0149: sb.Append("ʼn"); continue;        // ŉ
                case 0x01F0: sb.Append("ǰ"); continue;        // ǰ
                case 0x1E96: sb.Append("ẖ"); continue;
                case 0x1E97: sb.Append("ẗ"); continue;
                case 0x1E98: sb.Append("ẘ"); continue;
                case 0x1E99: sb.Append("ẙ"); continue;
                case 0x1E9A: sb.Append("aʾ"); continue;
                case 0x1E9B: sb.Append('ṡ'); continue;
            }
            if (rune.Value is >= 0x13F8 and <= 0x13FD) { sb.Append((char)(rune.Value - 8)); continue; } // Cherokee small → capital
            if (rune.Value is >= 0xAB70 and <= 0xABBF) { sb.Append((char)(rune.Value - 0xAB70 + 0x13A0)); continue; }
            sb.Append(Rune.ToLowerInvariant(rune).ToString());
        }
        return sb.ToString();
    }

    /// <summary>_jump: first alphanumeric's uppercase code (any digit → '0'); none → '0'; empty → 0.</summary>
    public static ushort Jump(string value)
    {
        if (value.Length == 0) return 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (!IsAlnum(rune)) continue;
            var upper = rune.Value == 0xDF ? 'S' : Rune.ToUpperInvariant(rune).Value; // 'ß'.upper() == 'SS'
            if (upper > 0xFFFF) continue;
            return IsDigit(rune) ? (ushort)'0' : (ushort)upper;
        }
        return '0';
    }

    // Python isalnum = isalpha (L*) or isnumeric (Nd/Nl/No); isdigit = Nd or digit-valued No.
    private static bool IsAlnum(Rune r) => Rune.GetUnicodeCategory(r) switch
    {
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber => true,
        _ => false,
    };

    internal static bool IsDigit(Rune r)
    {
        var cat = Rune.GetUnicodeCategory(r);
        if (cat == UnicodeCategory.DecimalDigitNumber) return true;
        if (cat != UnicodeCategory.OtherNumber) return false;
        var v = Rune.GetNumericValue(r);
        return v >= 0 && v <= 9 && Math.Abs(v - Math.Round(v)) < 1e-9;
    }

    /// <summary>Python str ordering: code point by code point.</summary>
    internal static int CompareText(string a, string b) => KeyComparer.CodePointCompare(a, b);

    /// <summary>Python tuple-of-str ordering: element by element, code point by code point.</summary>
    private sealed class KeyComparer : IComparer<string[]>
    {
        public static readonly KeyComparer Instance = new();

        public int Compare(string[]? x, string[]? y)
        {
            for (var i = 0; i < Math.Min(x!.Length, y!.Length); i++)
            {
                var c = CodePointCompare(x[i], y[i]);
                if (c != 0) return c;
            }
            return x.Length.CompareTo(y.Length);
        }

        public static int CodePointCompare(string a, string b)
        {
            var n = Math.Min(a.Length, b.Length);
            for (var i = 0; i < n; i++)
            {
                if (a[i] == b[i]) continue;
                return Fix(a[i]).CompareTo(Fix(b[i]));
            }
            return a.Length.CompareTo(b.Length);
        }

        // UTF-16 order differs from code point order only for surrogates vs U+E000–U+FFFF.
        private static int Fix(char c) => c >= 0xD800 ? (c >= 0xE000 ? c - 0x800 : c + 0x2000) : c;
    }
}
