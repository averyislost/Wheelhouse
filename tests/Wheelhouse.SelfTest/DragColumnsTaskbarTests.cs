using System.Text.Json;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// UI polish Top 10, group C: drag and drop rules (where songs may drop, reorder maths, files for File Explorer),
/// the song list's column chooser and remembered layout, the new columns' texts and sorts, and the taskbar progress
/// state. Made-up songs, a fake player and temp folders only.
/// </summary>
public static class DragColumnsTaskbarTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("Drag and drop, song list columns, taskbar:");
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-polish-c-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            DropRuleChecks(t);
            MoveChecks(t);
            FilesForChecks(t);
            ColumnChecks(t);
            ColumnSettingsFile(t, folder);
            TaskbarChecks(t);
            SortAndTextChecks(t);
            LibraryAndQueueChecks(t);
            await InViewModel(t, folder);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }

    // ---------- Where songs may drop ----------

    private static void DropRuleChecks(Check t)
    {
        var fromList = new SongDrag(SongDragOrigin.SongList, [1, 2]);
        var fromMix = new SongDrag(SongDragOrigin.SongList, [1, 2], fromPlaylistId: 7);
        var album = new SongDrag(SongDragOrigin.Album, [3]);
        t.Equal("songs onto a regular playlist: added", DropAction.AddToPlaylist, DropRules.For(fromList, DropTargetKind.Playlist, 9));
        t.Equal("an album onto a regular playlist: added", DropAction.AddToPlaylist, DropRules.For(album, DropTargetKind.Playlist, 9));
        t.Equal("a playlist's songs onto another playlist: added", DropAction.AddToPlaylist, DropRules.For(fromMix, DropTargetKind.Playlist, 9));
        t.Equal("a playlist's songs onto the same playlist: refused", DropAction.None, DropRules.For(fromMix, DropTargetKind.Playlist, 7));
        t.Equal("a playlist without an id: refused", DropAction.None, DropRules.For(fromList, DropTargetKind.Playlist, 0));
        t.Equal("smart playlists refuse drops", DropAction.None, DropRules.For(fromList, DropTargetKind.SmartPlaylist, 9));
        t.Equal("Music refuses drops", DropAction.None, DropRules.For(fromList, DropTargetKind.Music));
        t.Equal("the iPod refuses drops", DropAction.None, DropRules.For(fromList, DropTargetKind.Device));
        t.Equal("anything onto Up Next: added", DropAction.AddToUpNext, DropRules.For(album, DropTargetKind.UpNext));
        t.Equal("reorder: the playlist's own rows in its own order", DropAction.ReorderPlaylist, DropRules.For(fromMix, DropTargetKind.SongList, 7, listInPlaylistOrder: true));
        t.Equal("reorder: not while sorted or searched", DropAction.None, DropRules.For(fromMix, DropTargetKind.SongList, 7, listInPlaylistOrder: false));
        t.Equal("reorder: not rows from another list", DropAction.None, DropRules.For(fromMix, DropTargetKind.SongList, 8, listInPlaylistOrder: true));
        t.Equal("reorder: not from Music", DropAction.None, DropRules.For(fromList, DropTargetKind.SongList, 0, listInPlaylistOrder: true));
        t.Equal("reorder: not an album from Cover Flow", DropAction.None,
            DropRules.For(new SongDrag(SongDragOrigin.Album, [1], 7), DropTargetKind.SongList, 7, listInPlaylistOrder: true));

        t.Equal("insert: upper half of a row goes before it", 2, DropRules.InsertIndex(2, false, 5));
        t.Equal("insert: lower half goes after it", 3, DropRules.InsertIndex(2, true, 5));
        t.Equal("insert: below the rows goes at the end", 5, DropRules.InsertIndex(null, false, 5));
        t.Equal("insert: an index out of range goes at the end", 5, DropRules.InsertIndex(9, false, 5));
        t.Equal("insert: an empty list", 0, DropRules.InsertIndex(null, true, 0));
    }

    private static void MoveChecks(Check t)
    {
        long[] order = [1, 2, 3, 4, 5];
        t.Equal("move: 4 to the top", "4,1,2,3,5", string.Join(',', DropRules.Move(order, new HashSet<long> { 4 }, 0)));
        t.Equal("move: 1 to the end", "2,3,4,5,1", string.Join(',', DropRules.Move(order, new HashSet<long> { 1 }, 5)));
        t.Equal("move: 1 and 3 before 5, in their old order", "2,4,1,3,5", string.Join(',', DropRules.Move(order, new HashSet<long> { 3, 1 }, 4)));
        t.Equal("move: onto itself changes nothing", "1,2,3,4,5", string.Join(',', DropRules.Move(order, new HashSet<long> { 3 }, 3)));
        t.Equal("move: a far insert point is clamped", "2,3,4,5,1", string.Join(',', DropRules.Move(order, new HashSet<long> { 1 }, 99)));
        t.Equal("move: a negative insert point is clamped", "5,1,2,3,4", string.Join(',', DropRules.Move(order, new HashSet<long> { 5 }, -3)));
        t.Equal("move: every copy of a song in a playlist moves", "2,1,1,3", string.Join(',', DropRules.Move([1, 2, 1, 3], new HashSet<long> { 1 }, 3)));
        t.Equal("move: nothing moving keeps the order", "1,2,3", string.Join(',', DropRules.Move([1, 2, 3], new HashSet<long>(), 0)));

        t.Equal("Up Next row: down two places", 2, DropRules.MoveTarget(0, 3, 5));
        t.Equal("Up Next row: up to the top", 0, DropRules.MoveTarget(3, 0, 5));
        t.Equal("Up Next row: to the end", 4, DropRules.MoveTarget(1, 5, 5));
        t.True("Up Next row: just above or below itself doesn't move", DropRules.MoveTarget(2, 2, 5) is null && DropRules.MoveTarget(2, 3, 5) is null);
        t.True("Up Next row: a stale row index does nothing", DropRules.MoveTarget(7, 0, 5) is null && DropRules.MoveTarget(-1, 0, 5) is null);
    }

    private static void FilesForChecks(Check t)
    {
        var asked = false;
        t.True("files: too many songs offers none, without looking any up",
            SongDrag.FilesFor(SongDrag.MaxFilesOut + 1, () => { asked = true; return []; }) is null && !asked);
        t.True("files: no songs offers none", SongDrag.FilesFor(0, () => { asked = true; return []; }) is null && !asked);
        var files = SongDrag.FilesFor(4, () => [@"C:\m\a.mp3", @"C:\M\A.MP3", "", @"C:\m\b.mp3"]);
        t.Equal("files: same file once (any case), blanks skipped", 2, files?.Length ?? -1);
        t.True("files: nothing found offers none", SongDrag.FilesFor(2, () => ["", " "]) is null);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var big = new SongDrag(SongDragOrigin.SongList, Enumerable.Range(1, 50_000).Select(i => (long)i).ToList());
        var none = SongDrag.FilesFor(big.Ids.Count, () => throw new InvalidOperationException("looked up"));
        t.True("files: a 50,000-song drag offers no files and looks nothing up", none is null);
        t.Timed("files: a 50,000-song drag starts at once", sw.ElapsedMilliseconds, 200);
    }

    // ---------- Columns ----------

    private static void ColumnChecks(Check t)
    {
        var defaults = SongColumns.Defaults();
        t.Equal("columns: every column is in the layout once", SongColumns.All.Count, defaults.Select(c => c.Id).Distinct().Count());
        t.True("columns: the usual ones show by default, the new ones don't",
            defaults.First(c => c.Id == SongColumns.Artist).Visible && !defaults.First(c => c.Id == SongColumns.Composer).Visible
            && !defaults.First(c => c.Id == SongColumns.Size).Visible);
        t.True("columns: Name can't be hidden", SongColumns.Info(SongColumns.Name) is { CanHide: false });

        var layout = SongColumns.Defaults();
        t.True("hide Name: refused", !SongColumns.SetVisible(layout, SongColumns.Name, false) && layout.First(c => c.Id == SongColumns.Name).Visible);
        t.True("show Composer", SongColumns.SetVisible(layout, SongColumns.Composer, true) && layout.First(c => c.Id == SongColumns.Composer).Visible);
        t.True("hide Genre", SongColumns.SetVisible(layout, SongColumns.Genre, false) && !layout.First(c => c.Id == SongColumns.Genre).Visible);
        t.True("an unknown column: refused", !SongColumns.SetVisible(layout, "mood", true));

        var odd = SongColumns.Normalize(
        [
            null,
            new SongColumnSetting { Id = "size", Visible = true, Width = 90 },
            new SongColumnSetting { Id = "mood", Visible = true },
            new SongColumnSetting { Id = "name", Visible = false, Width = double.NaN },
            new SongColumnSetting { Id = "size", Visible = false },
            new SongColumnSetting { Id = "artist", Visible = true, Width = 5, Star = false },
            new SongColumnSetting { Id = "album", Visible = true, Width = 900, Star = true },
            new SongColumnSetting { Id = "time", Visible = true, Width = 99_999 },
            new SongColumnSetting { Id = "year", Visible = true, Width = -4 },
        ]);
        t.Equal("normalize: a saved order comes first", "size,name,artist,album,time,year", string.Join(',', odd.Take(6).Select(c => c.Id)));
        t.Equal("normalize: unknown and repeated columns dropped, missing ones added", SongColumns.All.Count, odd.Select(c => c.Id).Distinct().Count());
        t.Equal("normalize: the layout has each column once", odd.Count, odd.Select(c => c.Id).Distinct().Count());
        t.True("normalize: Name always shows, a bad width forgotten", odd.First(c => c.Id == "name") is { Visible: true, Width: null });
        t.Equal("normalize: a too-narrow column gets its minimum", 48.0, odd.First(c => c.Id == "artist").Width);
        t.True("normalize: an old star share (older builds) becomes the usual pixel width",
            odd.First(c => c.Id == "album") is { Width: null, Star: false } && SongColumns.WidthOf(odd.First(c => c.Id == "album")) == 210);
        t.Equal("normalize: a huge width is capped", SongColumns.MaxWidth, odd.First(c => c.Id == "time").Width);
        t.True("normalize: a negative width is forgotten", odd.First(c => c.Id == "year").Width is null);
        t.True("normalize: a missing column comes back hidden if new", odd.First(c => c.Id == "composer") is { Visible: false });
        t.Equal("normalize: nothing saved = the defaults", SongColumns.Defaults().Count, SongColumns.Normalize(null).Count);

        var captured = SongColumns.Capture(
        [
            ("artist", 3, true, 143.4),
            ("name", 1, true, 200),
            ("number", 2, false, 40),
        ]);
        t.Equal("capture: in the order shown", "name,number,artist", string.Join(',', captured.Take(3).Select(c => c.Id)));
        t.True("capture: widths (whole pixels) and shown kept",
            captured[0] is { Width: 200, Star: false, Visible: true } && captured[1] is { Visible: false } && captured[2] is { Width: 143, Star: false });

        // Short columns can be narrow; every column has a usual pixel width at or above its minimum.
        t.True("columns: #, Time, Plays, Disc, Year, Skips can be 36 px or narrower",
            new[] { SongColumns.Number, SongColumns.Time, SongColumns.Plays, SongColumns.Disc, SongColumns.Year, SongColumns.Skips }
                .All(id => SongColumns.Info(id)!.MinWidth <= 36));
        t.True("columns: Bit Rate, Sample Rate, Size can be 40 px or narrower",
            new[] { SongColumns.BitRate, SongColumns.SampleRate, SongColumns.Size }.All(id => SongColumns.Info(id)!.MinWidth <= 40));
        t.True("columns: Rating is never narrower than its five stars", SongColumns.Info(SongColumns.Rating)!.MinWidth >= 78);
        t.True("columns: every minimum fits a short header (≥ 28 px)", SongColumns.All.All(c => c.MinWidth >= 28));
        t.True("columns: every usual width is pixels at or above the minimum", SongColumns.All.All(c => c.DefaultWidth >= c.MinWidth && c.DefaultWidth <= SongColumns.MaxWidth));
        var narrow = SongColumns.Normalize([new SongColumnSetting { Id = SongColumns.Time, Visible = true, Width = 30 }]);
        t.Equal("normalize: a saved Time width below the new minimum is raised to it", 36.0, narrow.First(c => c.Id == SongColumns.Time).Width);
        var kept = SongColumns.Normalize([new SongColumnSetting { Id = SongColumns.Plays, Visible = true, Width = 40 }]);
        t.Equal("normalize: a narrow saved Plays width (allowed now) is kept", 40.0, kept.First(c => c.Id == SongColumns.Plays).Width);
        t.Equal("capture: the columns not on screen are added", SongColumns.All.Count, captured.Count);

        t.True("startup: sorted by a hidden column (Composer, hidden by default) → clear the sort",
            SongColumns.SortIsHidden(null, TrackSortColumn.Composer));
        t.True("startup: sorted by a shown column → keep it", !SongColumns.SortIsHidden(null, TrackSortColumn.Artist));
        t.True("startup: no sort → nothing to clear", !SongColumns.SortIsHidden(null, TrackSortColumn.None));
        var hiddenGenre = SongColumns.Defaults();
        SongColumns.SetVisible(hiddenGenre, SongColumns.Genre, false);
        t.True("startup: sorted by Genre after hiding it → clear", SongColumns.SortIsHidden(hiddenGenre, TrackSortColumn.Genre));
        t.True("columns: every sortable column maps to its own sort",
            SongColumns.All.Select(c => SongColumns.SortOf(c.Id)).Where(s => s != TrackSortColumn.None).Distinct().Count() == SongColumns.All.Count - 2);
    }

    private static void ColumnSettingsFile(Check t, string folder)
    {
        var dir = Path.Combine(folder, "columns-settings");
        var store = new SettingsStore(dir);
        var s = store.Load();
        t.True("settings: no column layout saved at first", s.SongListColumns is null);
        var layout = SongColumns.Defaults();
        SongColumns.SetVisible(layout, SongColumns.Size, true);
        layout.First(c => c.Id == SongColumns.Name).Width = 300;
        layout.Reverse();
        s.SongListColumns = layout;
        store.Save(s);
        var back = new SettingsStore(dir).Load().SongListColumns;
        t.True("settings: the column layout comes back (order, shown, widths)",
            back is not null && back[0].Id == layout[0].Id && back.First(c => c.Id == SongColumns.Size).Visible
            && back.First(c => c.Id == SongColumns.Name) is { Width: 300, Star: false });

        // An old or hand-edited settings.json.
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "settings.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            SortColumn = 999,
            SongListColumns = new object?[] { new { Id = "name", Visible = false }, null, new { Id = "nope", Visible = true } },
        }));
        var odd = new SettingsStore(dir).Load();
        t.True("settings: an odd column list is cleaned on load",
            odd.SongListColumns is { } c && c.Count == SongColumns.All.Count && c[0] is { Id: "name", Visible: true });
        t.Equal("settings: an unknown sort column becomes none", TrackSortColumn.None, odd.SortColumn);
        File.WriteAllText(file, "{}");
        t.True("settings: an old file without columns loads", new SettingsStore(dir).Load().SongListColumns is null);
    }

    // ---------- Taskbar ----------

    private static void TaskbarChecks(Check t)
    {
        var now = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        t.Equal("taskbar: nothing going on", TaskbarState.Off, TaskbarStatus.Compute(false, 0, false, false, 0, 0, null, now));
        t.Equal("taskbar: a sync shows its progress", new TaskbarState(TaskbarProgressKind.Normal, 0.4), TaskbarStatus.Compute(true, 0.4, false, false, 0, 0, null, now));
        t.Equal("taskbar: a sync step without a count", TaskbarProgressKind.Indeterminate, TaskbarStatus.Compute(true, 0.4, true, false, 0, 0, null, now).Kind);
        t.Equal("taskbar: a bad progress value is clamped", 1.0, TaskbarStatus.Compute(true, 7, false, false, 0, 0, null, now).Value);
        t.Equal("taskbar: NaN progress counts as 0", 0.0, TaskbarStatus.Compute(true, double.NaN, false, false, 0, 0, null, now).Value);
        t.Equal("taskbar: red just after a failed sync", TaskbarProgressKind.Error, TaskbarStatus.Compute(false, 0, false, false, 0, 0, now.AddSeconds(-2), now).Kind);
        t.Equal("taskbar: the red goes after a while", TaskbarState.Off, TaskbarStatus.Compute(false, 0, false, false, 0, 0, now - TaskbarStatus.ErrorShownFor, now));
        t.Equal("taskbar: a failure time in the future is ignored", TaskbarState.Off, TaskbarStatus.Compute(false, 0, false, false, 0, 0, now.AddMinutes(5), now));
        t.Equal("taskbar: a running sync outranks an old failure", TaskbarProgressKind.Normal, TaskbarStatus.Compute(true, 0.1, false, false, 0, 0, now.AddSeconds(-1), now).Kind);
        t.Equal("taskbar: a big scan shows its progress", new TaskbarState(TaskbarProgressKind.Normal, 0.5), TaskbarStatus.Compute(false, 0, false, true, 400, 200, null, now));
        t.Equal("taskbar: a small scan doesn't", TaskbarState.Off, TaskbarStatus.Compute(false, 0, false, true, 50, 20, null, now));
        t.Equal("taskbar: a scan still looking for files doesn't", TaskbarState.Off, TaskbarStatus.Compute(false, 0, false, true, 5000, 0, null, now));
        t.Equal("taskbar: a sync outranks a scan", 0.9, TaskbarStatus.Compute(true, 0.9, false, true, 400, 200, null, now).Value);
    }

    // ---------- New columns: sorting and texts ----------

    private static void SortAndTextChecks(Check t)
    {
        var a = new Track { Id = 1, Title = "a", AlbumArtist = "Zed", Composer = "Bach", DiscNumber = 2, Bitrate = 128, SampleRate = 44100, FileSize = 3_000_000, SkipCount = 5 };
        var b = new Track { Id = 2, Title = "b", AlbumArtist = "The Alpha", Composer = "Adams", DiscNumber = 1, Bitrate = 320, SampleRate = 96000, FileSize = 9_000_000, SkipCount = 0 };
        var c = new Track { Id = 3, Title = "c", Artist = "Mid", Composer = "", DiscNumber = 3, Bitrate = 256, SampleRate = 48000, FileSize = 1_000, SkipCount = 2 };
        Track[] songs = [a, b, c];
        string Ids(TrackSortColumn col, bool up = true) => string.Join(',', LibraryQuery.Sort(songs, col, up).Select(s => s.Id));
        t.Equal("sort: album artist (\"The\" ignored, falls back to the artist)", "2,3,1", Ids(TrackSortColumn.AlbumArtist));
        t.Equal("sort: composer (blank last)", "2,1,3", Ids(TrackSortColumn.Composer));
        t.Equal("sort: disc", "2,1,3", Ids(TrackSortColumn.Disc));
        t.Equal("sort: bit rate", "1,3,2", Ids(TrackSortColumn.BitRate));
        t.Equal("sort: sample rate", "1,3,2", Ids(TrackSortColumn.SampleRate));
        t.Equal("sort: size", "3,1,2", Ids(TrackSortColumn.Size));
        t.Equal("sort: skips, most first", "1,3,2", Ids(TrackSortColumn.Skips, up: false));

        var row = new TrackRowViewModel(new Track { DiscNumber = 1, DiscCount = 2, Bitrate = 1411, SampleRate = 44100, FileSize = 0, SkipCount = 1234, Composer = "Bach" });
        t.Equal("text: disc 1 of 2", "1 of 2", row.Disc);
        t.Equal("text: single disc shows just the number", "1", new TrackRowViewModel(new Track { DiscNumber = 1, DiscCount = 1 }).Disc);
        t.Equal("text: no disc number is blank", "", new TrackRowViewModel(new Track()).Disc);
        t.Equal("text: bit rate", $"{1411:N0} kbps", row.BitRate);
        t.Equal("text: sample rate", $"{44.1:0.#} kHz", row.SampleRate);
        t.Equal("text: unknown size is blank", "", row.Size);
        t.Equal("text: skips", $"{1234:N0}", row.Skips);
        t.Equal("text: no skips is blank", "", new TrackRowViewModel(new Track()).Skips);
        t.Equal("text: never played is blank", "", new TrackRowViewModel(new Track()).LastPlayed);
        t.Equal("text: an unknown date added is blank", "", new TrackRowViewModel(new Track()).DateAdded);
        var when = new DateTime(2026, 3, 4, 15, 30, 0, DateTimeKind.Utc);
        t.Equal("text: dates show in local time", when.ToLocalTime().ToString("g"), TrackRowViewModel.DateText(when));
        t.True("type to jump: album artist and composer are text columns",
            TypeToJump.IsTextColumn(TrackSortColumn.AlbumArtist) && TypeToJump.IsTextColumn(TrackSortColumn.Composer) && !TypeToJump.IsTextColumn(TrackSortColumn.Size));
    }

    // ---------- Library and queue edits ----------

    private static void LibraryAndQueueChecks(Check t)
    {
        var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan(Enumerable.Range(1, 4).Select(i => new Track { Path = $@"C:\made-up\{i}.mp3", Title = $"S{i}" }).ToList());
        var ids = library.Snapshot().Select(s => s.Id).OrderBy(i => i).ToList();
        var mix = library.CreatePlaylist("Mix");
        library.AddToPlaylist(mix.Id, ids);
        var changed = 0;
        library.Changed += (_, e) => { if (e.Kind == LibraryChangeKind.PlaylistsChanged) changed++; };
        List<long> Order() => library.Playlists.First(p => p.Id == mix.Id).TrackIds.ToList();
        long[] reversed = [ids[3], ids[2], ids[1], ids[0]];
        t.True("playlist order: a new order of the same songs is saved", library.SetPlaylistOrder(mix.Id, reversed) && Order().SequenceEqual(reversed) && changed == 1);
        t.True("playlist order: the same order again changes nothing", !library.SetPlaylistOrder(mix.Id, reversed) && changed == 1);
        t.True("playlist order: a song missing is refused", !library.SetPlaylistOrder(mix.Id, [ids[0], ids[1], ids[2]]) && Order().SequenceEqual(reversed));
        t.True("playlist order: a different song is refused", !library.SetPlaylistOrder(mix.Id, [ids[0], ids[1], ids[2], 999]) && Order().SequenceEqual(reversed));
        t.True("playlist order: an unknown playlist is refused", !library.SetPlaylistOrder(12345, reversed));
        var smart = library.CreatePlaylist("Smart", new SmartRules());
        t.True("playlist order: a smart playlist is refused", !library.SetPlaylistOrder(smart.Id, []));

        var queue = new PlaybackQueue();
        queue.Start([1, 2, 3, 4], 0, "List");
        queue.InsertUpcoming(0, [10, 11]);
        t.Equal("Up Next insert: at the top", "10,11,2,3,4", string.Join(',', queue.Upcoming().Select(x => x.id)));
        queue.InsertUpcoming(3, [12]);
        t.Equal("Up Next insert: among the list's songs", "10,11,2,12,3,4", string.Join(',', queue.Upcoming().Select(x => x.id)));
        queue.InsertUpcoming(99, [13]);
        t.Equal("Up Next insert: past the end goes last", "10,11,2,12,3,4,13", string.Join(',', queue.Upcoming().Select(x => x.id)));
        t.Equal("Up Next insert: the order sticks as the songs play", 10L, queue.MoveNext());
        queue.InsertUpcoming(0, []);
        t.Equal("Up Next insert: nothing to add changes nothing", "11,2,12,3,4,13", string.Join(',', queue.Upcoming().Select(x => x.id)));
        QueueKeepsItsShape(t);
    }

    private static string Upcoming(PlaybackQueue q) => string.Join(',', q.Upcoming(int.MaxValue).Select(x => x.id));

    private static string Plays(PlaybackQueue q, int count) =>
        string.Join(',', Enumerable.Range(0, count).Select(_ => q.MoveNext()));

    /// <summary>Songs put into the list part of Up Next join the list: Repeat All, Shuffle and a restart keep them.</summary>
    private static void QueueKeepsItsShape(Check t)
    {
        var q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4, 5], 0, "Album");
        q.InsertUpcoming(2, [9]);
        t.Equal("insert in the list: lands at the drop point", "2,3,9,4,5", Upcoming(q));
        t.True("insert in the list: not marked as queued", q.Upcoming().All(x => !x.queued));
        q.Repeat = RepeatMode.All;
        t.Equal("Repeat All after an insert: the whole album, then it starts over (with the new song)",
            "2,3,9,4,5,1,2,3,9,4,5,1", Plays(q, 12));

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4, 5], 0, "Album");
        q.InsertUpcoming(1, [9]);
        q.Shuffle = true;
        var shuffled = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("Shuffle on after an insert: every song once, the new one too",
            shuffled.Count == 5 && shuffled.Distinct().Count() == 5 && shuffled.Contains(9) && !shuffled.Contains(1));
        q.Shuffle = false;
        t.Equal("Shuffle off again: the list order with the song where it was dropped", "2,9,3,4,5", Upcoming(q));

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4, 5], 0, "Album");
        q.Shuffle = true;
        q.InsertUpcoming(2, [8]);
        var withNew = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("insert while shuffled: lands at the drop point", withNew.Count == 5 && withNew[2] == 8);
        q.Shuffle = false;
        var after = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("insert while shuffled, then Shuffle off: kept once, nothing lost",
            after.Count == 5 && after.Distinct().Count() == 5 && after.Contains(8) && after[0] == 8);

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.MoveUpcoming(2, 0);
        t.Equal("reorder Up Next: 4 to the front", "4,2,3", Upcoming(q));
        t.True("reorder Up Next: the list's songs stay the list's", q.Upcoming().All(x => !x.queued));
        q.Repeat = RepeatMode.All;
        t.Equal("reorder then Repeat All: the whole list in its new order, then again", "4,2,3,1,4,2,3", Plays(q, 7));

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.AddToUpNext([7]);
        q.MoveUpcoming(0, 2);
        t.Equal("reorder Up Next: a queued song moved down joins the list there", "2,3,7,4", Upcoming(q));
        q.MoveUpcoming(3, 0);
        t.Equal("reorder Up Next: a list song moved to the top", "4,2,3,7", Upcoming(q));
        q.Shuffle = true;
        q.Shuffle = false;
        var again = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("reorder then Shuffle on and off: no song lost or doubled",
            again.Count == 4 && again.Distinct().Count() == 4 && again.All(id => id is 2 or 3 or 4 or 7));

        // A list song moved up among the queued songs stays part of the album.
        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.AddToUpNext([7]);
        q.MoveUpcoming(3, 0);
        t.True("a list song moved into the queued part: queued now", Upcoming(q) == "4,7,2,3" && q.Upcoming()[0].queued);
        q.Repeat = RepeatMode.All;
        t.Equal("…and Repeat All's next round has it back in its album place", "4,7,2,3,1,2,3,4", Plays(q, 8));
        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.AddToUpNext([7]);
        q.MoveUpcoming(3, 0);
        q.Shuffle = true;
        q.Shuffle = false;
        t.Equal("…and Shuffle on and off keeps it queued, played once this round", "4,7,2,3", Upcoming(q));
        q.Repeat = RepeatMode.All;
        t.Equal("…and it's back in the album on the next round", "4,7,2,3,1,2,3,4", Plays(q, 8));
        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.AddToUpNext([7]);
        q.MoveUpcoming(3, 0);
        q.Shuffle = true;
        var shuffledUp = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("a list song moved up into the queue, then Shuffle on: it plays once this round",
            shuffledUp.Count(id => id == 4) == 1 && shuffledUp.Take(2).SequenceEqual([4L, 7L]) && shuffledUp.Count == 4);

        // Repeat All with Shuffle: the song shown next (and preloaded) is the one that plays.
        var peekOk = true;
        var syncOk = true;
        for (var seed = 1; seed <= 25; seed++)
        {
            q = new PlaybackQueue(new Random(seed));
            q.Start([1, 2, 3, 4, 5, 6], 0, "Album");
            q.Shuffle = true;
            q.Repeat = RepeatMode.All;
            for (var i = 0; i < 5; i++) q.MoveNext();   // the last song of the round
            for (var round = 0; round < 3; round++)
            {
                var peek = q.PeekNext();
                if (q.PeekNext() != peek) peekOk = false;
                if (q.MoveNext() != peek) peekOk = false;
                for (var i = 0; i < 5; i++) q.MoveNext();
            }
            var next = q.PeekNext();
            q.SyncTo(next);
            if (q.Current != next) syncOk = false;
        }
        t.True("Shuffle + Repeat All: PeekNext at the wrap is the song MoveNext plays (25 seeds)", peekOk);
        t.True("Shuffle + Repeat All: SyncTo(PeekNext()) at the wrap leaves that song playing", syncOk);
        q = new PlaybackQueue(new Random(3));
        q.Start([1, 2, 3], 2, "Album");
        q.Shuffle = true;
        q.Repeat = RepeatMode.All;
        while (q.Upcoming().Count > 0) q.MoveNext();
        var before = q.PeekNext();
        q.InsertUpcoming(0, [9]);
        q.RemoveUpcomingAt(0);
        t.True("…a change to the list makes a fresh next round (still one it plays)", q.PeekNext() == q.MoveNext() && before != 0);

        // Shuffle off goes back to the copy of the song that is playing.
        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 1, 3], 2, "Album");
        t.Equal("Start on the second copy plays from there", "3", Upcoming(q));
        q.Shuffle = true;
        q.Shuffle = false;
        t.Equal("…Shuffle on and off keeps that place (not the first copy)", "3", Upcoming(q));

        // Removing and clearing keep the starting list in step.
        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.RemoveUpcomingAt(1);
        t.Equal("remove a list song from Up Next", "2,4", Upcoming(q));
        q.Shuffle = true;
        t.True("…Shuffle on doesn't bring it back", !q.Upcoming().Any(x => x.id == 3) && q.Upcoming().Count == 2);
        q.Shuffle = false;
        t.Equal("…nor Shuffle off", "2,4", Upcoming(q));
        q.Repeat = RepeatMode.All;
        t.Equal("…nor Repeat All's next round", "2,4,1,2,4", Plays(q, 5));

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4, 5], 2, "Album");
        q.AddToUpNext([9]);
        q.ClearUpcoming();
        t.Equal("Clear Up Next: nothing left", "", Upcoming(q));
        q.Repeat = RepeatMode.All;
        t.Equal("Clear Up Next then Repeat All: loops the songs played so far and the one playing", "1,2,3,1,2", Plays(q, 5));
        q.Shuffle = true;
        var cleared = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("Clear Up Next then Shuffle: the cleared songs don't come back", cleared.All(id => id is 1 or 2 or 3) && cleared.Count == 2);
        q.Shuffle = false;
        t.True("…nor with Shuffle off again", q.Upcoming(int.MaxValue).All(x => x.id is 1 or 2 or 3));

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4, 5], 1, "Album");
        q.Shuffle = true;
        q.ClearUpcoming();
        q.Shuffle = false;
        t.Equal("Clear Up Next while shuffled, then Shuffle off: only the playing song is left", "", Upcoming(q));

        // A list holding the playing song twice keeps its second copy when shuffled.
        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 1, 3], 0, "Album");
        q.Shuffle = true;
        var twice = q.Upcoming(int.MaxValue).Select(x => x.id).ToList();
        t.True("Shuffle: a song in the list twice still plays its second time", twice.Count == 3 && twice.Count(id => id == 1) == 1);

        q = new PlaybackQueue(new Random(7));
        q.Start([1, 2, 3, 4], 0, "Album");
        q.InsertUpcoming(0, [7]);
        q.InsertUpcoming(3, [8]);
        var saved = q.SaveState()!;
        var back = new PlaybackQueue(new Random(7));
        t.True("save and restore after inserts: Up Next is the same",
            back.RestoreState(PlaybackQueue.Clean(saved, _ => true)!) && Upcoming(back) == Upcoming(q) && Upcoming(q) == "7,2,3,8,4");
        back.Repeat = RepeatMode.All;
        t.Equal("save and restore: Repeat All plays the queued song once, then the list with the new song", "7,2,3,8,4,1,2,3,8", Plays(back, 9));
    }

    // ---------- In the main view model ----------

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20);
    }

    private static async Task InViewModel(Check t, string folder)
    {
        var media = Directory.CreateDirectory(Path.Combine(folder, "media")).FullName;
        var library = new MusicLibrary(null);
        var songs = new List<Track>();
        for (var i = 0; i < 5; i++)
        {
            var path = Path.Combine(media, $"song{i}.mp3");
            File.WriteAllBytes(path, [1, 2, 3]);
            songs.Add(new Track { Path = path, Title = $"Song {i}", Artist = "Artist", Album = "Album", TrackNumber = i + 1, DurationMs = 100_000, FileSize = 3 });
        }
        library.AddOrUpdateFromScan(songs);
        var ids = library.Snapshot().OrderBy(s => s.TrackNumber).Select(s => s.Id).ToList();
        var mix = library.CreatePlaylist("Mix");
        library.AddToPlaylist(mix.Id, ids.Take(4));
        var other = library.CreatePlaylist("Other");
        var smart = library.CreatePlaylist("Smart", new SmartRules());

        var store = new SettingsStore(Path.Combine(folder, "vm-settings"));
        var player = new FakePlayer();
        var ui = new FakeUi();
        using var vm = new MainViewModel(library, new LibraryScanner(library), TagEditor.LibraryOnly(library), player, ui, store.Load(), store);
        await WaitFor(() => vm.Playlists.Count == 3);
        var mixItem = vm.Playlists.First(p => p.PlaylistId == mix.Id);
        var otherItem = vm.Playlists.First(p => p.PlaylistId == other.Id);
        var smartItem = vm.Playlists.First(p => p.PlaylistId == smart.Id);

        // Drag from Music onto a playlist.
        await WaitFor(() => vm.Tracks.Count == 5);
        await vm.WhenRefreshed;
        vm.SelectedRows = vm.Tracks.Take(2).Cast<object>().ToList();
        var drag = vm.DragSelection();
        t.True("drag from Music: the selected ids, not from a playlist", drag is { FromPlaylistId: 0 } && drag.Ids.SequenceEqual(ids.Take(2)));
        t.Equal("drag from Music: offers both files to File Explorer", 2, vm.FilesForDrag(drag!)?.Length ?? -1);
        await vm.DropOnSourceAsync(drag!, otherItem);
        t.True("drop on a playlist: the songs are added", library.Playlists.First(p => p.Id == other.Id).TrackIds.SequenceEqual(ids.Take(2)));
        t.True("drop on a playlist: a note says so", vm.Activity?.Contains("Other") == true);
        await vm.DropOnSourceAsync(drag!, smartItem);
        t.True("drop on a smart playlist: nothing changes", library.Playlists.First(p => p.Id == smart.Id).TrackIds.Count == 0);
        t.Equal("drop on Music: refused", DropAction.None, MainViewModel.DropActionFor(drag!, vm.MusicSource));
        vm.SelectedRows = new List<object>();
        t.True("nothing selected: no drag", vm.DragSelection() is null);

        // Reorder inside a playlist.
        vm.SelectedSource = mixItem;
        await WaitFor(() => vm.Tracks.Count == 4);
        await vm.WhenRefreshed;
        t.True("a playlist in its own order can be reordered", vm.ListInPlaylistOrder);
        vm.SelectedRows = new List<object> { vm.Tracks[3] };
        var fromMix = vm.DragSelection()!;
        t.Equal("drag from a playlist: remembers which", mix.Id, fromMix.FromPlaylistId);
        await vm.DropOnSourceAsync(fromMix, mixItem);
        t.Equal("drop a playlist's songs on itself: not added again", 4, library.Playlists.First(p => p.Id == mix.Id).TrackIds.Count);
        t.True("reorder: the last song to the top", vm.DropInList(fromMix, 0));
        t.True("reorder: saved in the playlist", library.Playlists.First(p => p.Id == mix.Id).TrackIds.SequenceEqual([ids[3], ids[0], ids[1], ids[2]]));
        await WaitFor(() => vm.Tracks.Count == 4 && vm.Tracks[0].Id == ids[3]);
        await vm.WhenRefreshed;
        t.True("reorder: dropping where they already are does nothing", !vm.DropInList(fromMix, 0) && !vm.DropInList(fromMix, 1));

        // The playlist changes before the list on screen catches up: the drop is refused, with a note.
        ui.QueuePosts = true;
        library.AddToPlaylist(mix.Id, [ids[4]]);
        vm.Activity = null;
        t.True("reorder of a playlist that changed meanwhile: refused", !vm.DropInList(fromMix, 4));
        t.True("reorder refused: a note says so", vm.Activity?.Contains("Mix") == true && vm.Activity.Contains("changed"));
        t.Equal("reorder refused: the playlist keeps its new song", 5, library.Playlists.First(p => p.Id == mix.Id).TrackIds.Count);
        ui.RunQueuedPosts();
        await WaitFor(() => vm.Tracks.Count == 5);
        await vm.WhenRefreshed;

        vm.SortBy(TrackSortColumn.Title);
        await WaitFor(() => vm.Tracks.Count == 5 && vm.Tracks[0].Id == ids[0]);
        await vm.WhenRefreshed;
        t.True("a sorted playlist can't be reordered", !vm.ListInPlaylistOrder && !vm.DropInList(fromMix, 0));
        t.True("hiding a column the list isn't sorted by keeps the sort", !vm.ClearSortIfBy(TrackSortColumn.Composer) && vm.SortColumn == TrackSortColumn.Title);
        t.True("hiding the sorted column: back to the playlist's own order",
            vm.ClearSortIfBy(TrackSortColumn.Title) && vm.SortColumn == TrackSortColumn.None && vm.ListInPlaylistOrder);
        await WaitFor(() => vm.Tracks.Count == 5 && vm.Tracks[0].Id == ids[3]);
        await vm.WhenRefreshed;
        t.Equal("hiding the sorted column: the list shows the playlist order", ids[3], vm.Tracks[0].Id);

        // Up Next.
        var album = new SongDrag(SongDragOrigin.Album, [ids[4]]);
        await vm.DropOnUpNextAsync(album, 0);
        t.True("drop on Up Next with nothing playing: plays the songs", vm.HasNowPlaying && vm.NowTitle == "Song 4");
        vm.PlayFrom(library.Snapshot().OrderBy(s => s.TrackNumber).ToList(), 0, "Music");
        await WaitFor(() => vm.UpNext.Count == 4);
        await vm.DropOnUpNextAsync(album, 1);
        await WaitFor(() => vm.UpNext.Count == 5);
        t.True("drop on Up Next: goes where it was dropped", vm.UpNext.Count == 5 && vm.UpNext[1].Track.Id == ids[4] && vm.UpNext[0].Track.Id == ids[1]);
        await vm.DropOnUpNextAsync(album, 99);
        await WaitFor(() => vm.UpNext.Count == 6);
        t.True("drop below Up Next: goes last", vm.UpNext.Count == 6 && vm.UpNext[5].Track.Id == ids[4]);

        // A queued song that isn't in the library isn't shown: rows and queue places differ by one.
        await vm.DropOnUpNextAsync(new SongDrag(SongDragOrigin.Album, [987_654]), 0);
        await WaitFor(() => vm.UpNext.Count == 6 && vm.UpNext[0].Index == 1);
        t.True("a missing song isn't shown in Up Next", vm.UpNext.Count == 6 && vm.UpNext[0].Index == 1);
        var third = vm.UpNext[2].Track.Id;
        vm.MoveUpNextRow(2, 0);
        await WaitFor(() => vm.UpNext[0].Track.Id == third);
        t.Equal("move an Up Next row with a hidden song before it: lands at the top row", third, vm.UpNext[0].Track.Id);
        var last = vm.UpNext[^1].Track.Id;
        var first = vm.UpNext[0].Track.Id;
        vm.MoveUpNextRow(0, vm.UpNext.Count);
        await WaitFor(() => vm.UpNext[^1].Track.Id == first);
        t.True("move the top Up Next row below the last: it goes last", vm.UpNext[^1].Track.Id == first && vm.UpNext[^2].Track.Id == last);
        var before = string.Join(',', vm.UpNext.Select(r => r.Track.Id));
        vm.MoveUpNextRow(1, 1);
        vm.MoveUpNextRow(1, 2);
        t.Equal("move an Up Next row onto itself: nothing changes", before, string.Join(',', vm.UpNext.Select(r => r.Track.Id)));

        // The taskbar's red uses the view model's clock.
        var clock = new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);
        vm.UtcNow = () => clock;
        vm.UpdateTaskbar();
        t.Equal("taskbar: off with no sync or scan", TaskbarState.Off, vm.Taskbar);
    }
}
