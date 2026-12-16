namespace Wheelhouse.Presentation.Services;

/// <summary>Where a drag of songs started.</summary>
public enum SongDragOrigin
{
    /// <summary>Selected rows of the song list.</summary>
    SongList,
    /// <summary>A Cover Flow album, or an artist, album or genre tile.</summary>
    Album,
    /// <summary>A genre, artist or album in the column browser (its songs are worked out when it is dropped).</summary>
    Browser,
}

/// <summary>What a drag of songs carries: song ids (never view models), plus where it came from.</summary>
public sealed class SongDrag
{
    /// <summary>Above this many songs, no files are offered to File Explorer (the drag still works inside Wheelhouse).</summary>
    public const int MaxFilesOut = 5000;

    public SongDrag(SongDragOrigin origin, IReadOnlyList<long> ids, long fromPlaylistId = 0, object? browserTarget = null)
    {
        Origin = origin;
        Ids = ids;
        FromPlaylistId = fromPlaylistId;
        BrowserTarget = browserTarget;
    }

    public SongDragOrigin Origin { get; }

    /// <summary>The songs, in list order. Empty for a browser item (see <see cref="BrowserTarget"/>).</summary>
    public IReadOnlyList<long> Ids { get; }

    /// <summary>The regular playlist whose song list the drag started in; 0 otherwise.</summary>
    public long FromPlaylistId { get; }

    /// <summary>The column-browser item dragged (a <c>BrowserTarget</c>); null otherwise.</summary>
    public object? BrowserTarget { get; }

    /// <summary>
    /// The files to offer File Explorer (it copies them; Wheelhouse never offers a move): each file once, in order.
    /// Null when there are none or more than <see cref="MaxFilesOut"/>, so a huge selection never builds a huge list.
    /// </summary>
    public static string[]? FilesFor(int count, Func<IEnumerable<string>> paths)
    {
        if (count <= 0 || count > MaxFilesOut) return null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(count);
        foreach (var p in paths())
        {
            if (string.IsNullOrWhiteSpace(p) || !seen.Add(p)) continue;
            list.Add(p);
            if (list.Count > MaxFilesOut) return null;
        }
        return list.Count == 0 ? null : list.ToArray();
    }
}

/// <summary>What songs can be dropped on.</summary>
public enum DropTargetKind
{
    /// <summary>A regular playlist in the sidebar.</summary>
    Playlist,
    /// <summary>A smart playlist in the sidebar (its songs come from its rules).</summary>
    SmartPlaylist,
    /// <summary>Music in the sidebar (the songs are already in the library).</summary>
    Music,
    /// <summary>An iPod under DEVICES (not in this round: syncing is setting-based).</summary>
    Device,
    /// <summary>The Up Next list.</summary>
    UpNext,
    /// <summary>The song list itself (only to reorder a regular playlist).</summary>
    SongList,
}

public enum DropAction
{
    None,
    AddToPlaylist,
    AddToUpNext,
    ReorderPlaylist,
}

/// <summary>The "what happens when songs are dropped here" rules.</summary>
public static class DropRules
{
    /// <param name="targetPlaylistId">The playlist dropped on (sidebar), or the one the song list shows (song list).</param>
    /// <param name="listInPlaylistOrder">The song list shows the playlist in its own order (no sort column, no search).</param>
    public static DropAction For(SongDrag drag, DropTargetKind target, long targetPlaylistId = 0, bool listInPlaylistOrder = false) => target switch
    {
        // Dropping a playlist's songs on that same playlist would only add them twice.
        DropTargetKind.Playlist => targetPlaylistId != 0 && drag.FromPlaylistId != targetPlaylistId ? DropAction.AddToPlaylist : DropAction.None,
        DropTargetKind.UpNext => DropAction.AddToUpNext,
        DropTargetKind.SongList => drag.Origin == SongDragOrigin.SongList && drag.FromPlaylistId != 0
                                   && drag.FromPlaylistId == targetPlaylistId && listInPlaylistOrder
            ? DropAction.ReorderPlaylist
            : DropAction.None,
        _ => DropAction.None,
    };

    /// <summary>
    /// Where a drop lands in a list of <paramref name="count"/> rows: before the row under the mouse, or after it when
    /// the mouse is on its lower half; below the last row (or no row) = the end.
    /// </summary>
    public static int InsertIndex(int? overIndex, bool lowerHalf, int count)
    {
        if (overIndex is not { } i || i < 0 || i >= count) return Math.Max(0, count);
        return lowerHalf ? i + 1 : i;
    }

    /// <summary>
    /// Moving one row from <paramref name="from"/> to the drop point <paramref name="insertAt"/> (from
    /// <see cref="InsertIndex"/>): the index it ends up at once taken out of its old place, or null when it wouldn't move.
    /// </summary>
    public static int? MoveTarget(int from, int insertAt, int count)
    {
        if (from < 0 || from >= count) return null;
        var to = insertAt > from ? insertAt - 1 : insertAt;
        to = Math.Clamp(to, 0, count - 1);
        return to == from ? null : to;
    }

    /// <summary>
    /// A playlist's new order after moving songs: every copy of the moved songs leaves its place and they go, in their
    /// old order, before the item that was at <paramref name="insertAt"/> (an index into <paramref name="order"/>; at or
    /// past the end = the end).
    /// </summary>
    public static List<long> Move(IReadOnlyList<long> order, IReadOnlySet<long> moving, int insertAt)
    {
        insertAt = Math.Clamp(insertAt, 0, order.Count);
        var before = new List<long>();
        var after = new List<long>();
        var moved = new List<long>();
        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];
            if (moving.Contains(id)) moved.Add(id);
            else if (i < insertAt) before.Add(id);
            else after.Add(id);
        }
        before.AddRange(moved);
        before.AddRange(after);
        return before;
    }
}
