using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// Drag and drop of songs (UI polish, Dec 2026): what a drag carries (song ids, never view models) and what a drop does.
/// The rules are <see cref="DropRules"/>; the window only finds where the mouse is and calls these.
/// </summary>
public sealed partial class MainViewModel
{
    // ---------- Starting a drag ----------

    /// <summary>
    /// A drag of the selected songs, in the selection's order (as the menu's Add to Playlist adds them), or null when
    /// nothing is selected. Only the ids are copied (no lookups), so even 50,000 selected songs start at once.
    /// </summary>
    public SongDrag? DragSelection()
    {
        var ids = new List<long>(_selectedRows.Count);
        foreach (var row in _selectedRows)
            if (row is TrackRowViewModel r) ids.Add(r.Id);
        if (ids.Count == 0) return null;
        var from = _selectedSource is { Kind: SourceKind.Playlist } p ? p.PlaylistId : 0;
        return new SongDrag(SongDragOrigin.SongList, ids, from);
    }

    /// <summary>A drag of a Cover Flow album's songs.</summary>
    public static SongDrag DragAlbum(AlbumViewModel album) =>
        new(SongDragOrigin.Album, album.Group.Tracks.Select(t => t.Id).ToList());

    /// <summary>A drag of a column-browser artist or album (not "All", not a genre); its songs are worked out on drop.</summary>
    public static SongDrag? DragBrowserItem(BrowserTarget target) =>
        target.Item.Value is null || target.Column == BrowserColumn.Genre ? null : new SongDrag(SongDragOrigin.Browser, [], browserTarget: target);

    /// <summary>The files a drag offers File Explorer (copied there, never moved); null when none or too many.</summary>
    public string[]? FilesForDrag(SongDrag drag) => drag.Origin == SongDragOrigin.Browser
        ? null   // an artist can be thousands of songs: not worked out on the UI thread while dragging
        : SongDrag.FilesFor(drag.Ids.Count, () => drag.Ids.Select(id => _library.Get(id)?.Path ?? ""));

    // ---------- Where it may drop ----------

    /// <summary>The song list shows the selected regular playlist in its own order, so rows can be dragged to reorder it.</summary>
    public bool ListInPlaylistOrder =>
        _selectedSource is { Kind: SourceKind.Playlist } && _settings.SortColumn == TrackSortColumn.None && string.IsNullOrWhiteSpace(_searchText);

    /// <summary>What dropping on a sidebar item would do.</summary>
    public static DropAction DropActionFor(SongDrag drag, SourceItem? target) => target switch
    {
        { Kind: SourceKind.Playlist } => DropRules.For(drag, DropTargetKind.Playlist, target.PlaylistId),
        { Kind: SourceKind.SmartPlaylist } => DropRules.For(drag, DropTargetKind.SmartPlaylist),
        { Kind: SourceKind.Ipod } => DropRules.For(drag, DropTargetKind.Device),
        { Kind: SourceKind.Music } => DropRules.For(drag, DropTargetKind.Music),
        _ => DropAction.None,
    };

    /// <summary>What dropping on the song list would do (reorder the playlist shown, or nothing).</summary>
    public DropAction DropActionOnList(SongDrag drag) =>
        DropRules.For(drag, DropTargetKind.SongList, _selectedSource?.PlaylistId ?? 0, ListInPlaylistOrder);

    // ---------- Dropping ----------

    /// <summary>Drops on a sidebar playlist: adds the songs (the same edit as Add to Playlist).</summary>
    public async Task DropOnSourceAsync(SongDrag drag, SourceItem target)
    {
        if (DropActionFor(drag, target) != DropAction.AddToPlaylist) return;
        var ids = await IdsOf(drag);
        if (ids.Count == 0) return;
        _library.AddToPlaylist(target.PlaylistId, ids);
        Activity = $"Added {TimeFormat.Count(ids.Count, "song", "songs")} to “{target.Name}”";
        ClearActivityLater(3);
    }

    /// <summary>
    /// Drops on Up Next before the row at <paramref name="index"/> (Up Next's count = after the last row shown). With
    /// nothing playing they play, as Add to Up Next does.
    /// </summary>
    public async Task DropOnUpNextAsync(SongDrag drag, int index)
    {
        // The songs of a browser item are worked out first, and Up Next may move on meanwhile (a song ends): remember
        // the row dropped before by its song, and find it again afterwards.
        index = Math.Clamp(index, 0, UpNext.Count);
        var anchor = index < UpNext.Count ? UpNext[index].Track.Id : (long?)null;
        var ids = await IdsOf(drag);
        if (ids.Count == 0) return;
        if (_queue.Current == 0)
        {
            var tracks = await Task.Run(() => ids.Select(_library.Get).OfType<Track>().ToList());
            if (_queue.Current == 0)
            {
                PlayFrom(tracks, 0, "Up Next");
                return;
            }
        }
        var row = UpNext.Count;
        if (anchor is { } id)
        {
            var best = -1;
            for (var i = 0; i < UpNext.Count; i++)
                if (UpNext[i].Track.Id == id && (best < 0 || Math.Abs(i - index) < Math.Abs(best - index))) best = i;
            if (best >= 0) row = best;
        }
        _queue.InsertUpcoming(QueueIndexOfRow(row), ids);
        ShowUpNext = true;
    }

    /// <summary>
    /// Moves an Up Next row so it lands before row <paramref name="insertRow"/> (Up Next's count = after the last row
    /// shown). Rows and queue places differ when a queued song is missing from the library (it isn't shown).
    /// </summary>
    public void MoveUpNextRow(int fromRow, int insertRow)
    {
        if (DropRules.MoveTarget(fromRow, insertRow, UpNext.Count) is null) return;
        var from = UpNext[fromRow].Index;
        var at = QueueIndexOfRow(insertRow);
        _queue.MoveUpcoming(from, at > from ? at - 1 : at);
    }

    /// <summary>The queue place of Up Next row <paramref name="row"/>; past the last row = just after it.</summary>
    internal int QueueIndexOfRow(int row) =>
        row >= 0 && row < UpNext.Count ? UpNext[row].Index : UpNext.Count > 0 ? UpNext[^1].Index + 1 : 0;

    /// <summary>Drops rows of a regular playlist back into its list before row <paramref name="insertAt"/>: a new order.</summary>
    public bool DropInList(SongDrag drag, int insertAt)
    {
        if (DropActionOnList(drag) != DropAction.ReorderPlaylist || _selectedSource is not { } source) return false;
        var order = _tracks.Select(r => r.Id).ToList();
        var moved = DropRules.Move(order, drag.Ids.ToHashSet(), insertAt);
        if (moved.SequenceEqual(order)) return false;   // dropped where they already were
        if (_library.SetPlaylistOrder(source.PlaylistId, moved)) return true;
        // Refused: the playlist changed meanwhile (or the list on screen hadn't caught up with it yet).
        Activity = $"Couldn't move the songs: “{source.Name}” changed. Try again.";
        ClearActivityLater(4);
        return false;
    }

    /// <summary>The songs a drag carries; a browser item's are worked out now, off the UI thread.</summary>
    private async Task<IReadOnlyList<long>> IdsOf(SongDrag drag)
    {
        if (drag.BrowserTarget is BrowserTarget target)
            return (await BrowserSongsAsync(target)).Select(t => t.Id).ToList();
        return drag.Ids;
    }
}
