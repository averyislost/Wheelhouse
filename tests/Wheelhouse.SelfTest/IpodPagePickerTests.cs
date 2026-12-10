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
    }

    private static bool AllTicked(IEnumerable<IpodPickerRowViewModel> rows) => rows.All(x => x.IsTicked);
    private static bool NoneTicked(IEnumerable<IpodPickerRowViewModel> rows) => rows.All(x => !x.IsTicked);

    /// <summary>Tick all / Untick all under each list: only that list's shown rows, in one selection change.</summary>
    private static async Task TickAllLists(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        var spy = new PlanSpy();
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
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
        t.True("tick all: every album is ticked and no other list changes", AllTicked(page.Albums) && NoneTicked(page.Artists)
            && NoneTicked(page.Genres) && NoneTicked(page.Playlists));
        t.True("tick all: the record and the plan get every album key", saved.AlbumKeys.ToHashSet().SetEquals(albums.Select(a => a.Key))
            && saved.Artists.Count == 0 && spy.LastInput.Selection!.AlbumKeys.Count == albums.Count);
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
        t.True("tick all: a list with nothing shown has both off", page.Artists.Count == 0
            && !page.TickAllCommand.CanExecute(IpodPickerList.Artists) && !page.UntickAllCommand.CanExecute(IpodPickerList.Artists));
        page.ShowSelectedOnly = false;
        await page.WhenIdleAsync();

        page.TickAllCommand.Execute(IpodPickerList.Artists);
        await page.WhenIdleAsync();
        t.True("tick all on artists leaves the albums as they were", AllTicked(page.Artists) && hidden.IsTicked
            && page.Albums.Count(a => a.IsTicked) == 1 && page.ArtistsHeader == $"Artists ({page.Artists.Count} of {page.Artists.Count} selected)");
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
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        t.True("heading box: empty when nothing is selected", page.AlbumsAllSelected == false && page.ArtistsAllSelected == false
            && page.GenresAllSelected == false && page.Albums.Count > 2);

        page.Albums[0].IsTicked = true;
        await page.WhenIdleAsync();
        t.True("heading box: a dash when some rows are selected", page.AlbumsAllSelected is null && page.ArtistsAllSelected == false);

        var (saves, plans) = (access.SaveChoicesCalls, spy.Calls);
        page.AlbumsAllSelected = true;
        await page.WhenIdleAsync();
        t.True("heading box: ticking it selects every album, in one save and one re-plan", AllTicked(page.Albums) && page.AlbumsAllSelected == true
            && NoneTicked(page.Artists) && access.SaveChoicesCalls == saves + 1 && spy.Calls == plans + 1,
            $"{access.SaveChoicesCalls - saves} saves, {spy.Calls - plans} plans");

        page.AlbumsAllSelected = false;
        await page.WhenIdleAsync();
        t.True("heading box: clearing it unselects every album", NoneTicked(page.Albums) && page.AlbumsAllSelected == false
            && r.Records.Load(IpodSyncRunnerTests.Identity)!.Selection.AlbumKeys.Count == 0);

        page.ArtistsAllSelected = true;
        await page.WhenIdleAsync();
        t.True("heading box: each list has its own", AllTicked(page.Artists) && page.ArtistsAllSelected == true && NoneTicked(page.Albums));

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
        expected.Select(x => (x.Key, x.Label, x.Ticked, IpodPageText.RowCount(x.Songs, x.Bytes)))
            .SequenceEqual(actual.Select(x => (x.Key, x.Label, x.IsTicked, x.CountText)));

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
            && page.Genres.Count == 0 && page.Albums.Count == 0);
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
        var album = page.Albums.First(a => a.Label.StartsWith("Alpha Album"));
        artist.IsTicked = true;
        album.IsTicked = true;
        await page.WhenIdleAsync();
        var selection = new IpodSelection { Artists = ["The Zeta"], AlbumKeys = [album.Key] };
        var chosen = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, selection);
        var (songs, bytes) = IpodSyncSelection.Totals(r.Library, chosen);
        var artistSongs = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, new IpodSelection { Artists = ["The Zeta"] }).Count;
        var albumSongs = IpodSyncSelection.Chosen(r.Library, IpodSyncMode.Selected, new IpodSelection { AlbumKeys = [album.Key] }).Count;
        t.True("picker: the total counts songs shared by a ticked artist and album once",
            page.PickerTotalText == IpodPageText.PickerTotal(songs, bytes, page.PickerFits) && songs < artistSongs + albumSongs && page.PickerFits,
            page.PickerTotalText);
        t.True("picker: the header says how many are ticked", page.ArtistsHeader.StartsWith("Artists (1 of ") && page.AlbumsHeader.StartsWith("Albums (1 of "),
            page.ArtistsHeader);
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
            && page.Albums.Count(a => a.IsTicked) == 1 && page.ArtistsHeader.StartsWith("Artists (1 of "));
    }
}
