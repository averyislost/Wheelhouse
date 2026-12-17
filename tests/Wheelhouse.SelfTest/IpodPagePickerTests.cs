using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page's Selected picker (fake iPod, made-up library).</summary>
public static class IpodPagePickerTests
{
    private const string Identity = IpodSyncRunnerTests.Identity;

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: Selected picker (fake iPod):");
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        var trip = r.Library.CreatePlaylist("Road trip");
        r.Library.AddToPlaylist(trip.Id, [r.Songs[1].Id, r.Songs[2].Id]);
        r.Library.CreatePlaylist("Pop songs", new SmartRules { Rules = { new SmartRule(SmartField.Genre, SmartOperator.Is, "Pop") } });

        var spy = new PlanSpy();
        TestPage.NothingTicked(r);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        Lists(t, r, page);
        await Search(t, page);
        await Ticks(t, r, page, spy);
        await LibraryChange(t, r, page);
        await LatestFilter(t, dir);
        await TickAllLists(t, dir);
        await HeadingCheckBoxes(t, dir);
        await TickAllWhileSyncing(t, dir);
        await TickAllIsFast(t, dir);
        await ClickAndRange(t, dir);
        await FormatTicksAndUnticks(t, dir);
    }

    /// <summary>
    /// A format chosen from a picker row's menu ticks the rows it is for; unticking a playlist or album (click, range,
    /// heading box) takes its own format away. Each is one save and one re-plan.
    /// </summary>
    private static async Task FormatTicksAndUnticks(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        for (var i = 0; i < 30; i++) r.Library.CreatePlaylist($"List {i:00}");
        var spy = new PlanSpy();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        TestPage.NothingTicked(r);
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        var rows = page.Playlists;
        var albums = page.Albums;
        // The rig's own playlists come too; the checks below go by place in the list, so which ones they are doesn't matter.
        t.True("format and ticks setup: the 30 playlists and some albums, none ticked", rows.Count(x => x.Label.StartsWith("List "))
            == 30 && rows.Count > 21 && rows.All(x => x.FormatTarget is not null) && albums.Count > 1 && NoneTicked(rows)
            && NoneTicked(albums), $"{rows.Count} playlists, {albums.Count} albums");
        var (saves, plans) = (0, 0);
        void Mark() => (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        bool Once() => access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1;
        string Counts() => $"{access.SaveChoicesCalls - saves} saves, {spy.Calls - plans} plans";
        IpodDeviceRecord Saved() => r.Records.Load(Identity)!;
        void Choose(IpodFormatMenu? menu, IpodFormatChoice choice) =>
            menu!.Choices.Single(c => c.Choice == choice).Command.Execute(null);

        // A format on an unticked row ticks it, in one save and one re-plan.
        Mark();
        Choose(page.PickerFormatMenuFor(rows[3]), IpodFormatChoice.Aac256);
        await page.WhenIdleAsync();
        t.True("format on an unticked row: ticks it and gives it the format", rows[3].IsTicked && rows[3].FormatTag == "AAC 256"
            && Saved().Selection.PlaylistIds.Count == 1 && Saved().Overrides.Count == 1);
        t.True("format on an unticked row: one save and one re-plan", Once(), Counts());
        t.True("format on an unticked row: the summary line follows", page.FormatExceptionsText == IpodPageText.FormatExceptions(0, 1)
            && spy.LastInput.Selection!.PlaylistIds.Count == 1, page.FormatExceptionsText);

        // "Use the default format" takes the format away and leaves the tick.
        Mark();
        page.PickerFormatMenuFor(rows[3])!.UseDefaultCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("use the default format: the tick stays", rows[3].IsTicked && rows[3].FormatTag is null && Saved().Overrides.Count == 0
            && Once(), Counts());

        // Bulk: a menu for ticked rows still ticks a target that was unticked before the choice.
        page.ClickRow(rows, 5, range: false);
        page.ClickRow(rows, 6, range: false);
        await page.WhenIdleAsync();
        var bulk = page.PickerFormatMenuFor(rows[5]);
        page.ClickRow(rows, 6, range: false);   // unticked while the menu is open
        await page.WhenIdleAsync();
        Mark();
        Choose(bulk, IpodFormatChoice.Mp3192);
        await page.WhenIdleAsync();
        t.True("format on ticked rows: every target, ticked again where needed", bulk!.Targets.Count == 3
            && new[] { 3, 5, 6 }.All(i => rows[i].IsTicked && rows[i].FormatTag == "MP3 192") && rows.Count(x => x.IsTicked) == 3);
        t.True("format on ticked rows: one save and one re-plan", Once(), Counts());

        // Playlists and albums together: both lists ticked, still one change.
        var both = new[] { rows[7].FormatTarget!, albums[0].FormatTarget! };
        Mark();
        page.SetFormatAndTick(both, IpodFormatChoice.Aac128);
        await page.WhenIdleAsync();
        t.True("format and tick across lists: both ticked with the format, in one save and one re-plan", rows[7].IsTicked
            && albums[0].IsTicked && albums[0].FormatTag == "AAC 128" && Saved().Selection.AlbumKeys.Count == 1 && Once(), Counts());
        t.True("format and tick: the headings follow", page.PlaylistsHeader.StartsWith("Playlists (4 of ")
            && page.AlbumsHeader.StartsWith("Albums (1 of "), $"{page.PlaylistsHeader} | {page.AlbumsHeader}");
        t.True("format and tick: the summary line counts them", page.FormatExceptionsText == IpodPageText.FormatExceptions(1, 4),
            page.FormatExceptionsText);

        // Unticking by a click takes that row's format away; the others keep theirs.
        Mark();
        page.ClickRow(rows, 5, range: false);
        await page.WhenIdleAsync();
        t.True("untick by click: the row loses its format, others keep theirs", !rows[5].IsTicked && rows[5].FormatTag is null
            && rows[3].FormatTag == "MP3 192" && albums[0].FormatTag == "AAC 128" && Saved().Overrides.Count == 4);
        t.True("untick by click: one save and one re-plan", Once(), Counts());
        t.True("untick by click: the summary line follows", page.FormatExceptionsText == IpodPageText.FormatExceptions(1, 3),
            page.FormatExceptionsText);
        page.ClickRow(rows, 5, range: false);
        await page.WhenIdleAsync();
        t.True("ticking never adds a format", rows[5].IsTicked && rows[5].FormatTag is null && Saved().Overrides.Count == 4);

        // Unticking a range (from an unticked start row) takes the formats in it away.
        page.ClickRow(rows, 9, range: false);
        page.ClickRow(rows, 9, range: false);
        await page.WhenIdleAsync();
        Mark();
        page.ClickRow(rows, 3, range: true);
        await page.WhenIdleAsync();
        t.True("untick by range: rows 3 to 9 unticked and without formats", rows.Skip(3).Take(7).All(x => !x.IsTicked && x.FormatTag is null)
            && albums[0].FormatTag == "AAC 128" && Saved().Overrides.Count == 1 && Saved().Selection.PlaylistIds.Count == 0);
        t.True("untick by range: one save and one re-plan", Once(), Counts());

        // Ticking an album and unticking an artist never touches formats.
        page.Artists[0].IsTicked = true;
        page.Artists[0].IsTicked = false;
        await page.WhenIdleAsync();
        t.True("artists: ticking and unticking leaves formats alone", Saved().Overrides.Count == 1 && albums[0].FormatTag == "AAC 128");

        // The heading box unticks only the shown rows; formats of rows hidden by the search stay.
        var first = rows.Single(x => x.Label == "List 00");
        var hidden = rows.Single(x => x.Label == "List 20");
        page.SetFormatAndTick([first.FormatTarget!, hidden.FormatTarget!], IpodFormatChoice.Alac);
        await page.WhenIdleAsync();
        page.PickerSearch = "List 0";
        await page.WhenIdleAsync();
        t.True("heading setup: the search hides List 20", page.Playlists.Contains(first) && !page.Playlists.Contains(hidden)
            && first.IsTicked && hidden.IsTicked);
        Mark();
        page.PlaylistsAllSelected = false;
        await page.WhenIdleAsync();
        t.True("untick by heading: shown rows lose their format, hidden ones and albums keep theirs", !first.IsTicked
            && first.FormatTag is null && hidden.IsTicked && hidden.FormatTag == "ALAC" && albums[0].FormatTag == "AAC 128"
            && Saved().Overrides.Count == 2, $"{hidden.FormatTag} {Saved().Overrides.Count}");
        t.True("untick by heading: one save and one re-plan", Once(), Counts());
        t.True("untick by heading: the summary line follows", page.FormatExceptionsText == IpodPageText.FormatExceptions(1, 1),
            page.FormatExceptionsText);
        page.PickerSearch = "";
        await page.WhenIdleAsync();
        rows = page.Playlists;

        // Untick all on albums takes the album's format away too.
        Mark();
        page.UntickAllCommand.Execute(IpodPickerList.Albums);
        await page.WhenIdleAsync();
        t.True("untick all on albums: the album loses its format, in one save and one re-plan", NoneTicked(page.Albums)
            && page.Albums.All(a => a.FormatTag is null) && Saved().Overrides.Count == 1 && Once(), Counts());

        // Shift+click uses the start row's tick as it is now, not as it was when it was clicked.
        page.ClickRow(rows, 10, range: false);
        await page.WhenIdleAsync();
        page.UntickAllCommand.Execute(IpodPickerList.Playlists);
        rows[15].IsTicked = true;
        await page.WhenIdleAsync();
        page.ClickRow(rows, 20, range: true);
        await page.WhenIdleAsync();
        t.True("click row 10, Untick all, Shift+click 20: rows 10 to 20 unticked", rows.Skip(10).Take(11).All(x => !x.IsTicked),
            rows.Count(x => x.IsTicked).ToString());
    }

    /// <summary>
    /// Clicking rows (IpodPageViewModel.ClickRow): a click ticks one row, Shift+click ticks a range of thousands in one
    /// change; and the right-click Format menu on a ticked row is for every ticked row of its list.
    /// </summary>
    private static async Task ClickAndRange(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        for (var i = 0; i < 2500; i++) r.Library.CreatePlaylist($"List {i:0000}");
        var spy = new PlanSpy();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        TestPage.NothingTicked(r);
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        var rows = page.Playlists;
        t.True("click setup: 2500 playlists, none ticked", rows.Count >= 2500 && NoneTicked(rows), rows.Count.ToString());
        int Ticked() => rows.Count(x => x.IsTicked);

        page.ClickRow(rows, 10, range: false);
        await page.WhenIdleAsync();
        t.True("click: a click ticks the row", rows[10].IsTicked && Ticked() == 1);
        var (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        page.ClickRow(rows, 2409, range: true);
        await page.WhenIdleAsync();
        t.True("click range: Shift+click ticks the 2,400 rows from the last clicked one", Ticked() == 2400
            && rows.Skip(10).Take(2400).All(x => x.IsTicked) && !rows[9].IsTicked && !rows[2410].IsTicked, Ticked().ToString());
        t.True("click range: in one save and one re-plan", access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1,
            $"{access.SaveChoicesCalls - saves} saves, {spy.Calls - plans} plans");
        t.True("click range: the selection and the heading count follow", page.PlaylistsHeader.StartsWith($"Playlists ({2400.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} of "), page.PlaylistsHeader);

        page.ClickRow(rows, 5, range: true);
        await page.WhenIdleAsync();
        t.True("click range: another Shift+click starts from the same row", Ticked() == 2405 && rows[5].IsTicked && !rows[4].IsTicked);

        page.ClickRow(rows, 100, range: false);
        page.ClickRow(rows, 200, range: true);
        await page.WhenIdleAsync();
        t.True("click range: from an unticked row, Shift+click unticks the range", rows.Skip(100).Take(101).All(x => !x.IsTicked)
            && rows[99].IsTicked && rows[201].IsTicked && Ticked() == 2405 - 101);

        var albums = page.Albums;
        var albumWas = albums[0].IsTicked;
        page.ClickRow(albums, 0, range: true);
        await page.WhenIdleAsync();
        t.True("click range: Shift+click in another list (no start there) ticks just that row", albums[0].IsTicked != albumWas
            && albums.Skip(1).All(x => !x.IsTicked) && Ticked() == 2405 - 101);
        var before = Ticked();
        page.ClickRow(rows.ToList(), 300, range: false);
        await page.WhenIdleAsync();
        t.True("click: a click on a list that has been replaced does nothing", Ticked() == before);

        // The Format menu on a ticked row is for every ticked row of the list; on an unticked row, just that row.
        var ticked = page.PickerFormatMenuFor(rows[50]);
        t.True("format menu: on a ticked row, for every ticked playlist, saying how many", ticked is { } m
            && m.Targets.Count == before && m.Header == IpodPageText.FormatMenuFor(before, playlists: true), ticked?.Header);
        var single = page.PickerFormatMenuFor(rows[150]);
        t.True("format menu: on an unticked row, for that row only", single is { Header: "_Format" } && single.Targets.Count == 1
            && single.Targets[0].PlaylistId?.ToString() == rows[150].Key);
        t.True("format menu: none for artists and genres", page.PickerFormatMenuFor(page.Artists[0]) is null
            && page.PickerFormatMenuFor(page.Genres[0]) is null);
        (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        ticked!.Choices.Single(c => c.Choice == Wheelhouse.Core.Formats.IpodFormatChoice.Aac128).Command.Execute(null);
        await page.WhenIdleAsync();
        var overrides = r.Records.Load(Identity)!.Overrides;
        t.True("format menu: choosing a format sets it on every ticked playlist in one save", overrides.Count == before
            && access.SaveChoicesCalls == saves + 1 && rows[50].FormatTag == "AAC 128" && rows[150].FormatTag is null);

        page.ClickRow(albums, 1, range: false);
        await page.WhenIdleAsync();
        var albumMenu = page.PickerFormatMenuFor(albums[1]);
        var tickedAlbums = albums.Count(x => x.IsTicked);
        t.True("format menu: on a ticked album, for every ticked album", albumMenu is { } am && am.Targets.Count == tickedAlbums
            && am.Header == IpodPageText.FormatMenuFor(tickedAlbums, playlists: false) && tickedAlbums >= 1, albumMenu?.Header);
        t.Equal("format menu text: one and many", "_Format (1 album) | _Format (5 albums) | _Format (2 playlists)",
            $"{IpodPageText.FormatMenuFor(1, false)} | {IpodPageText.FormatMenuFor(5, false)} | {IpodPageText.FormatMenuFor(2, true)}");
    }

    private static bool AllTicked(IEnumerable<IpodPickerRowViewModel> rows) => rows.All(x => x.IsTicked);
    private static bool NoneTicked(IEnumerable<IpodPickerRowViewModel> rows) => rows.All(x => !x.IsTicked);

    /// <summary>Tick all / Untick all under each list: only that list's shown rows, in one selection change.</summary>
    private static async Task TickAllLists(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        var spy = new PlanSpy();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        TestPage.NothingTicked(r);
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        var albums = page.Albums.ToList();
        t.True("tick all: with nothing ticked, Tick all is on and Untick all is off", albums.Count > 2
            && page.TickAllCommand.CanExecute(IpodPickerList.Albums) && !page.UntickAllCommand.CanExecute(IpodPickerList.Albums));

        var (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        page.TickAllCommand.Execute(IpodPickerList.Albums);
        await page.WhenIdleAsync();
        var saved = r.Records.Load(IpodSyncRunnerTests.Identity)!.Selection;
        t.True("tick all: every album and so every artist is ticked, playlists and genres aren't", AllTicked(page.Albums) && AllTicked(page.Artists)
            && NoneTicked(page.Genres) && NoneTicked(page.Playlists));
        t.True("tick all: the record and the plan get every artist, so new albums are included", saved.AlbumKeys.Count == 0
            && saved.Artists.ToHashSet().SetEquals(page.Artists.Select(a => a.Key)) && spy.LastInput.Chosen.Count == r.Library.Count);
        t.True("tick all: one save and one re-plan", access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1,
            $"{access.SaveChoicesCalls - saves} saves, {spy.Calls - plans} plans");
        t.True("tick all: the header and the buttons follow", page.AlbumsHeader == $"Albums ({albums.Count} of {albums.Count} selected)"
            && !page.TickAllCommand.CanExecute(IpodPickerList.Albums) && page.UntickAllCommand.CanExecute(IpodPickerList.Albums), page.AlbumsHeader);
        var chosen = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, saved);
        var (songs, bytes) = IpodSyncSelection.Totals(r.Library, chosen);
        t.True("tick all: the total is worked out again", page.PickerTotalText == IpodPageText.PickerTotal(songs, bytes, page.PickerFits), page.PickerTotalText);

        (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        page.UntickAllCommand.Execute(IpodPickerList.Albums);
        await page.WhenIdleAsync();
        t.True("untick all: every album is unticked, in one save and one re-plan", NoneTicked(page.Albums)
            && r.Records.Load(IpodSyncRunnerTests.Identity)!.Selection.AlbumKeys.Count == 0
            && access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1 && page.AlbumsHeader.StartsWith("Albums (0 of "));

        // With a search: only the matching rows change; rows hidden by the search are never touched.
        var hidden = albums.First(a => !a.Label.Contains("alpha", StringComparison.OrdinalIgnoreCase));
        hidden.IsTicked = true;
        page.PickerSearch = "alpha";
        await page.WhenIdleAsync();
        var matching = page.Albums.ToList();
        t.True("setup: the search shows some albums but not all", matching.Count > 0 && matching.Count < albums.Count && !matching.Contains(hidden));
        (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        page.TickAllCommand.Execute(IpodPickerList.Albums);
        await page.WhenIdleAsync();
        var keys = r.Records.Load(IpodSyncRunnerTests.Identity)!.Selection.AlbumKeys.ToHashSet();
        t.True("tick all with a search ticks only the matching rows", AllTicked(matching) && keys.SetEquals(matching.Select(a => a.Key).Append(hidden.Key))
            && albums.Except(matching).Except([hidden]).All(a => !a.IsTicked) && access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1);
        page.UntickAllCommand.Execute(IpodPickerList.Albums);
        await page.WhenIdleAsync();
        t.True("untick all with a search leaves hidden rows alone", NoneTicked(matching) && hidden.IsTicked
            && r.Records.Load(IpodSyncRunnerTests.Identity)!.Selection.AlbumKeys.SequenceEqual([hidden.Key]));

        page.PickerSearch = "";
        page.ShowSelectedOnly = true;
        await page.WhenIdleAsync();
        t.True("show selected only: Tick all is off when every shown row is ticked", page.Albums.SequenceEqual([hidden])
            && !page.TickAllCommand.CanExecute(IpodPickerList.Albums) && page.UntickAllCommand.CanExecute(IpodPickerList.Albums));
        t.True("tick all: a list with nothing shown has both off", page.Genres.Count == 0
            && !page.TickAllCommand.CanExecute(IpodPickerList.Genres) && !page.UntickAllCommand.CanExecute(IpodPickerList.Genres));
        t.True("show selected only: the artist of one ticked album shows as a dash", page.Artists is [{ State: IpodTick.Some }]);
        page.ShowSelectedOnly = false;
        await page.WhenIdleAsync();

        page.TickAllCommand.Execute(IpodPickerList.Artists);
        await page.WhenIdleAsync();
        t.True("tick all on artists ticks every album too", AllTicked(page.Artists) && AllTicked(page.Albums) && page.ArtistsHeader == $"Artists ({page.Artists.Count} of {page.Artists.Count} selected)");
    }

    /// <summary>
    /// The check box beside each list heading: ticked when every shown row is selected, empty when none is, a dash
    /// (null) when some are. Ticking it selects every shown row; clearing it unselects them.
    /// </summary>
    private static async Task HeadingCheckBoxes(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        var spy = new PlanSpy();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        TestPage.NothingTicked(r);
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        t.True("heading box: empty when nothing is selected", page.AlbumsAllSelected == false && page.ArtistsAllSelected == false
            && page.GenresAllSelected == false && page.Albums.Count > 2);

        page.Albums[0].IsTicked = true;
        await page.WhenIdleAsync();
        t.True("heading box: a dash when some rows are selected", page.AlbumsAllSelected is null && page.ArtistsAllSelected is null
            && page.GenresAllSelected == false);

        var (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        page.AlbumsAllSelected = true;
        await page.WhenIdleAsync();
        t.True("heading box: ticking it selects every album, in one save and one re-plan", AllTicked(page.Albums) && page.AlbumsAllSelected == true
            && page.ArtistsAllSelected == true && access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1,
            $"{access.SaveChoicesCalls - saves} saves, {spy.Calls - plans} plans");

        page.AlbumsAllSelected = false;
        await page.WhenIdleAsync();
        t.True("heading box: clearing it unselects every album", NoneTicked(page.Albums) && page.AlbumsAllSelected == false
            && r.Records.Load(IpodSyncRunnerTests.Identity)!.Selection.AlbumKeys.Count == 0);

        page.ArtistsAllSelected = true;
        await page.WhenIdleAsync();
        t.True("heading box: every artist is every album too, and no genre", AllTicked(page.Artists) && page.ArtistsAllSelected == true && AllTicked(page.Albums)
            && NoneTicked(page.Genres));

        page.PickerSearch = "no list has this name";
        await page.WhenIdleAsync();
        t.True("heading box: empty when the list shows nothing", page.Albums.Count == 0 && page.AlbumsAllSelected == false);
        page.PickerSearch = "";
        await page.WhenIdleAsync();
    }

    private static async Task TickAllWhileSyncing(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("setup: Tick all is on before the sync", page.TickAllCommand.CanExecute(IpodPickerList.Artists));
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        t.True("tick all: both buttons are off while a sync runs", page.IsSyncing
            && !page.TickAllCommand.CanExecute(IpodPickerList.Artists) && !page.UntickAllCommand.CanExecute(IpodPickerList.Artists));
        page.TickAllCommand.Execute(IpodPickerList.Artists);
        t.True("tick all: does nothing while a sync runs", NoneTicked(page.Artists));
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("tick all: on again after the sync", page.TickAllCommand.CanExecute(IpodPickerList.Artists));
    }

    /// <summary>A big made-up library: ticking every album must not hold up the screen.</summary>
    private static async Task TickAllIsFast(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1], 0, withPlayCounts: false);
        r.Library.AddOrUpdateFromScan(Enumerable.Range(0, 3000).Select(i => new Wheelhouse.Core.Models.Track
        {
            Path = Path.Combine(r.Work, "big", $"song{i}.mp3"), Title = $"Song {i}", Artist = $"Artist {i % 900}",
            Album = $"Album {i % 1500}", Genre = $"Genre {i % 40}", FileSize = 1000, DurationMs = 1000,
        }).ToList());
        var spy = new PlanSpy();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        var (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        page.TickAllCommand.Execute(IpodPickerList.Albums);
        watch.Stop();
        await page.WhenIdleAsync();
        t.True("tick all on 1,500 albums ticks them all", page.Albums.Count >= 1500 && AllTicked(page.Albums));
        t.Timed("tick all on 1,500 albums is quick on the screen's thread", watch.ElapsedMilliseconds, 100);
        t.True("tick all on 1,500 albums: still one save and one re-plan", access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1);
    }

    private static IReadOnlyList<IpodPickerRowViewModel>[] Shown(IpodPageViewModel page) => [page.Playlists, page.Artists, page.Genres, page.Albums];

    private static bool Same(IReadOnlyList<IpodPickerRow> expected, IReadOnlyList<IpodPickerRowViewModel> actual) =>
        expected.Select(x => (x.Key, x.Label, x.Tick.Tick, IpodPageText.RowCount(x.Songs, x.Bytes)))
            .SequenceEqual(actual.Select(x => (x.Key, x.Label, x.State, x.CountText)));

    private static void Lists(Check t, IpodSyncRunnerTests.Rig r, IpodPageViewModel page)
    {
        var rows = IpodSyncSelection.PickerRows(r.Library, new IpodSelection());
        t.True("picker: the four lists hold the same rows as PickerRows", Same(rows.Playlists, page.Playlists) && Same(rows.Artists, page.Artists)
            && Same(rows.Genres, page.Genres) && Same(rows.Albums, page.Albums) && page.Artists.Count > 1 && page.Albums.Count > 1);
        t.True("picker: the smart playlist is marked smart", page.Playlists.Single(p => p.Label == "Pop songs").IsSmart
            && !page.Playlists.Single(p => p.Label == "Road trip").IsSmart);
        t.True("picker: the headers count selected rows", page.PlaylistsHeader == $"Playlists (0 of {rows.Playlists.Count} selected)"
            && page.ArtistsHeader == $"Artists (0 of {rows.Artists.Count} selected)", page.PlaylistsHeader);
    }

    private static async Task Search(Check t, IpodPageViewModel page)
    {
        var full = Shown(page);
        page.PickerSearch = "qqzz";
        await page.WhenIdleAsync();
        t.True("picker: a search matching nothing empties all four lists", Shown(page).All(l => l.Count == 0));

        page.PickerSearch = "zeta";
        await page.WhenIdleAsync();
        var shown = Shown(page);
        var expected = full.Select(l => l.Where(x => x.Label.Contains("zeta", StringComparison.OrdinalIgnoreCase)).ToList()).ToArray();
        t.True("picker: a search by part of an artist keeps that artist and every row whose label contains it",
            page.Artists.Any(a => a.Label == "The Zeta") && page.Albums.Count > 0
            && Enumerable.Range(0, 4).All(i => shown[i].SequenceEqual(expected[i])));
        t.True("picker: filtered rows are the same objects (ticks survive)", ReferenceEquals(page.Artists[0], full[1].First(a => a.Label == page.Artists[0].Label)));

        page.PickerSearch = "";
        await page.WhenIdleAsync();
        t.True("picker: clearing the search restores the full lists", Enumerable.Range(0, 4).All(i => Shown(page)[i].SequenceEqual(full[i])));

        var zeta = page.Artists.Single(a => a.Label == "The Zeta");
        zeta.IsTicked = true;
        page.ShowSelectedOnly = true;
        await page.WhenIdleAsync();
        t.True("picker: Show selected only shows only ticked rows", page.Artists.SequenceEqual([zeta]) && page.Playlists.Count == 0
            && page.Genres.Count == 0 && page.Albums.Count > 0 && page.Albums.All(a => a.IsTicked));
        page.PickerSearch = "bee";
        await page.WhenIdleAsync();
        t.True("picker: Show selected only with a search that misses the ticked row shows nothing", Shown(page).All(l => l.Count == 0));
        page.PickerSearch = "ZET";
        await page.WhenIdleAsync();
        t.True("picker: Show selected only with a matching search shows the ticked row", page.Artists.SequenceEqual([zeta]));
        page.ShowSelectedOnly = false;
        page.PickerSearch = "";
        zeta.IsTicked = false;
        await page.WhenIdleAsync();
    }

    private static async Task Ticks(Check t, IpodSyncRunnerTests.Rig r, IpodPageViewModel page, PlanSpy spy)
    {
        var artist = page.Artists.Single(a => a.Label == "The Zeta");
        artist.IsTicked = true;
        var album = page.Albums.First(a => !a.IsTicked);   // one by somebody else
        album.IsTicked = true;
        await page.WhenIdleAsync();
        var selection = new IpodSelection { Artists = ["The Zeta"], AlbumKeys = [album.Key] };
        var chosen = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, selection);
        var (songs, bytes) = IpodSyncSelection.Totals(r.Library, chosen);
        var artistSongs = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, new IpodSelection { Artists = ["The Zeta"] }).Count;
        var albumSongs = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, new IpodSelection { AlbumKeys = [album.Key] }).Count;
        t.True("picker: the total adds a ticked artist and an album by somebody else",
            page.PickerTotalText == IpodPageText.PickerTotal(songs, bytes, page.PickerFits) && songs == artistSongs + albumSongs && page.PickerFits,
            page.PickerTotalText);
        t.True("picker: the header says how many are ticked", page.ArtistsHeader.StartsWith("Artists (2 of ") && page.AlbumsHeader.StartsWith("Albums (2 of "),
            $"{page.ArtistsHeader} {page.AlbumsHeader}");
        var saved = r.Records.Load(Identity)?.Selection;
        t.True("picker: the ticks are saved in the record", saved is not null && saved.Artists.SequenceEqual(["The Zeta"]) && saved.AlbumKeys.SequenceEqual([album.Key]));
        t.True("picker: in Entire library mode the plan still syncs everything", spy.LastInput.Mode == IpodSyncMode.EntireLibrary
            && spy.LastInput.Chosen.Count == r.Library.Count);

        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        t.True("picker: in Selected mode the plan gets the ticked songs", spy.LastInput.Mode == IpodSyncMode.Selected
            && spy.LastInput.Chosen.SetEquals(chosen) && spy.LastInput.Selection?.Artists.SequenceEqual(["The Zeta"]) == true);

        var trip = page.Playlists.Single(p => p.Label == "Road trip");
        trip.IsTicked = true;
        await page.WhenIdleAsync();
        t.True("picker: a ticked playlist is synced as a playlist", spy.LastInput.Playlists.Any(p => p.Name == "Road trip")
            && r.Records.Load(Identity)!.Selection.PlaylistIds.SequenceEqual([long.Parse(trip.Key)]));
        trip.IsTicked = false;
        await page.WhenIdleAsync();
        t.True("picker: unticking takes it out again", spy.LastInput.Playlists.Count == 0 && r.Records.Load(Identity)!.Selection.PlaylistIds.Count == 0
            && page.PlaylistsHeader.StartsWith("Playlists (0 of "));
    }

    /// <summary>The filter for "a" is held until the one for "alp" has been shown; then "a" finishes and must not be shown.</summary>
    private static async Task LatestFilter(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var gate = new ManualResetEventSlim(false);
        var held = new ManualResetEventSlim(false);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy(), beforeFilter: search =>
        {
            if (search != "a") return;
            held.Set();
            gate.Wait(TimeSpan.FromSeconds(30));
        });
        await TestPage.LoadAsync(page);
        var shownArtists = new List<IReadOnlyList<IpodPickerRowViewModel>>();
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IpodPageViewModel.Artists)) lock (shownArtists) shownArtists.Add(page.Artists);
        };
        page.PickerSearch = "a";
        t.True("setup: the first filter is held", held.Wait(5000));
        page.PickerSearch = "alp";
        SpinWait.SpinUntil(() => { lock (shownArtists) return shownArtists.Count == 1; }, 5000);
        gate.Set();
        await page.WhenIdleAsync();
        var ok = Shown(page).All(l => l.All(x => x.Label.Contains("alp", StringComparison.CurrentCultureIgnoreCase)));
        t.True("picker: the latest search wins", ok && page.Albums.Count > 0 && page.Artists.Count == 0 && shownArtists.Count == 1);
    }

    private static async Task LibraryChange(Check t, IpodSyncRunnerTests.Rig r, IpodPageViewModel page)
    {
        var song = r.Scenario.File(300);
        song.Artist = "Brand New Artist";
        r.Library.AddOrUpdateFromScan([song]);
        await page.WhenIdleAsync();
        t.True("picker: a library change adds the new artist", page.Artists.Any(a => a.Label == "Brand New Artist"));
        t.True("picker: …and keeps the ticks on other rows", page.Artists.Single(a => a.Label == "The Zeta").IsTicked
            && page.Albums.Count(a => a.IsTicked) == 2 && page.ArtistsHeader.StartsWith("Artists (2 of "));
    }
}
