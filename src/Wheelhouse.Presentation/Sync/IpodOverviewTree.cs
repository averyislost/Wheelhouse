using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// One line of the Sync Overview: what happens (Add, Remove…), then a group, an album or a song under it. Made off the UI
/// thread with the plan; only the ticks change afterwards, on the UI thread.
/// </summary>
public sealed class IpodOverviewNode
{
    private IpodOverviewNode? _parent;
    private int _ticked;

    public IpodOverviewNode(string id, IpodPreviewKind kind, string title, string? detail, string sizeText,
        IReadOnlyList<IpodOverviewNode> children)
    {
        (Id, Kind, Title, Detail, SizeText, Children) = (id, kind, title, detail, sizeText, children);
        foreach (var child in children)
        {
            child._parent = this;
            Tickable += child.Tickable;
            _ticked += child._ticked;
        }
    }

    /// <summary>A single song (or playlist).</summary>
    public IpodOverviewNode(string id, IpodPreviewKind kind, IpodPreviewLine line)
        : this(id, kind, line.Label, line.Detail, line.Bytes == 0 ? "" : TimeFormat.Size(line.Bytes), [])
    {
        Key = line.Key;
        if (Key is null) return;
        Tickable = 1;
        _ticked = line.Ticked ? 1 : 0;
    }

    /// <summary>The same line in the next plan has the same id, so it stays open and in its place.</summary>
    public string Id { get; }
    public IpodPreviewKind Kind { get; }
    public string Title { get; }
    /// <summary>The short reason, or the song's detail.</summary>
    public string? Detail { get; }
    public string SizeText { get; }
    /// <summary>The plan item's key, for a song that can be unticked.</summary>
    public string? Key { get; }
    public IReadOnlyList<IpodOverviewNode> Children { get; }
    /// <summary>How many songs here can be ticked.</summary>
    public int Tickable { get; }

    /// <summary>All ticked, none, or null for some (a dash).</summary>
    public bool? Ticked => _ticked == 0 ? false : _ticked == Tickable ? true : null;

    /// <summary>The songs here (this one, when it is a song).</summary>
    public IEnumerable<IpodOverviewNode> Leaves() => Children.Count == 0 ? [this] : Children.SelectMany(c => c.Leaves());

    /// <summary>Ticks or unticks every song here; the lines above follow. Returns the keys.</summary>
    internal IReadOnlyList<string> SetTicked(bool on)
    {
        var keys = new List<string>();
        var before = _ticked;
        SetDown(on, keys);
        for (var p = _parent; p is not null; p = p._parent) p._ticked += _ticked - before;
        return keys;
    }

    private void SetDown(bool on, List<string> keys)
    {
        _ticked = on ? Tickable : 0;
        if (Key is { } key) keys.Add(key);
        foreach (var child in Children) child.SetDown(on, keys);
    }
}

/// <summary>Turns the preview's sections into the overview's lines: what happens → album → song. Pure; off the UI thread.</summary>
public static class IpodOverviewTree
{
    public static IReadOnlyList<IpodOverviewNode> Make(IReadOnlyList<IpodPreviewSection> sections) => sections.Select(Line).ToList();

    private static IpodOverviewNode Line(IpodPreviewSection s)
    {
        var id = s.Kind.ToString();
        var children = s.Lines.Any(l => l.Group is not null)
            ? s.Lines.GroupBy(l => l.Group ?? "").Select((g, i) =>
            {
                var groupId = $"{id}/{i}:{g.Key}";
                var songs = g.ToList();
                return new IpodOverviewNode(groupId, s.Kind, IpodPreview.Items(songs), g.Key, "", Albums(groupId, s.Kind, songs));
            }).ToList()
            : Albums(id, s.Kind, s.Lines);
        return new IpodOverviewNode(id, s.Kind, s.Title, s.Reason, s.SizeText, children);
    }

    /// <summary>The songs under their albums, by artist then album; lines without an album (playlists) as they come.</summary>
    private static List<IpodOverviewNode> Albums(string id, IpodPreviewKind kind, IReadOnlyList<IpodPreviewLine> lines)
    {
        if (lines.All(l => l.Album is null)) return Songs(id, kind, lines);
        return lines.GroupBy(l => l.Album is { } a ? (a.Artist + "\u001f" + a.Title + (a.Media == MediaKind.Music ? "" : "\u001f" + a.Media)).ToLowerInvariant() : "",
                StringComparer.Ordinal)
            .Select(g => (g.Key, Lines: g.ToList(), g.First().Album))
            .OrderBy(g => g.Album?.Artist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Album?.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(g =>
            {
                var albumId = $"{id}/{g.Key}";
                var bytes = g.Lines.Where(l => l.Ticked).Sum(l => l.Bytes);
                var (one, many, none) = g.Album?.Media switch
                {
                    MediaKind.Podcast => ("podcast episode", "podcast episodes", "No podcast name"),
                    MediaKind.Audiobook => ("audiobook file", "audiobook files", "No book title"),
                    _ => ("song", "songs", "No album"),
                };
                var title = g.Album is { Title.Length: > 0 } a ? a.Title : none;
                var count = TimeFormat.Count(g.Lines.Count, one, many);
                return new IpodOverviewNode(albumId, kind, title, g.Album is { Artist.Length: > 0 } b ? $"{b.Artist} · {count}" : count,
                    bytes == 0 ? "" : TimeFormat.Size(bytes), Songs(albumId, kind, g.Lines));
            }).ToList();
    }

    private static List<IpodOverviewNode> Songs(string id, IpodPreviewKind kind, IReadOnlyList<IpodPreviewLine> lines) =>
        lines.Select((l, i) => new IpodOverviewNode($"{id}/{l.Key ?? $"{i}:{l.Label}"}", kind, l with { Label = UnderAlbum(l) })).ToList();

    /// <summary>"Song - Artist" without the artist when the album above already names them.</summary>
    private static string UnderAlbum(IpodPreviewLine l) =>
        l.Album is { Artist.Length: > 0 } a && l.Label.EndsWith(" - " + a.Artist, StringComparison.CurrentCultureIgnoreCase)
            ? l.Label[..^(a.Artist.Length + 3)] : l.Label;
}
