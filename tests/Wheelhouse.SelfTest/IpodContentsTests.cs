using Wheelhouse.Cd;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page's On This iPod tab, over a fake iPod with real (silent) songs.</summary>
public static class IpodContentsTests
{
    private const ulong Mix = 0xBBBB;
    private static ulong Pid(int n) => IpodSyncScenario.Pid(n);

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: On This iPod (fake iPod):");
        await Lists(t, dir);
        await Songs(t, dir);
        await Folder(t, dir);
        await ImportsPlaylist(t, dir);
        await Removes(t, dir);
        await Selected(t, dir);
        await StopAndUnplug(t, dir);
        await Throws(t, dir);
        ManySongs(t);
    }

    /// <summary>The lines are made on the UI thread, also for each search: 20,000 songs must not be felt.</summary>
    private static void ManySongs(Check t)
    {
        var songs = Enumerable.Range(0, 20000).Select(n => new IpodOnlySong(new IpodTrack
        {
            DbTrackId = (ulong)n + 1, TrackNumber = (uint)(n % 15), Size = 5000000,
            Strings = new Dictionary<int, string> { [MhodType.Title] = $"Song {n}", [MhodType.Artist] = $"Artist {n % 800}", [MhodType.Album] = $"Album {n % 2000}" },
        }, null, null, 0)).ToList();
        IpodContentsTree.Make(IpodContentsTree.Search(songs, "song 1"), _ => true);   // warm up
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lines = IpodContentsTree.Make(songs, _ => true);
        var make = clock.ElapsedMilliseconds;
        clock.Restart();
        var found = IpodContentsTree.Search(songs, "artist 12 album");
        var search = clock.ElapsedMilliseconds;
        clock.Restart();
        var all = lines.All(l => l.Ticked == true);
        t.True("20,000 songs: the lines, a search and the ticks are quick", all && found.Count > 0 && make + search < 1500, $"lines {make} ms, search {search} ms, ticks {clock.ElapsedMilliseconds} ms");
    }

    private static string Music(Rig r) => Path.Combine(r.Work, "imported");

    private static IpodPageViewModel Page(Rig r, IIpodAccess? access = null, FakeUi? ui = null, AppSettings? settings = null, Action? save = null) =>
        new(r.Root, r.Library, access ?? TestAccess.For(r, r.Runner, []), ui ?? new FakeUi(), new IpodPageOptions
        {
            Debounce = TimeSpan.Zero, SaveDelay = TimeSpan.Zero, Settings = settings ?? new AppSettings { IpodImportFolder = Music(r) }, SaveSettings = save ?? (() => { }),
        })
        { IsActive = true };

    private static async Task<IpodContentsViewModel> Open(IpodPageViewModel page)
    {
        await TestPage.LoadAsync(page);
        page.ShowsContents = true;
        await page.WhenIdleAsync();
        return page.Contents;
    }

    private static async Task Lists(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());   // without songs 1, 11 and 12
        using var page = Page(r);
        await TestPage.LoadAsync(page);
        t.True("tab: Sync is in front, and nothing is compared until the other tab is opened", page.ShowsSync && !page.Contents.IsReady && page.Contents.ImportSongsOffReason is not null);
        var c = await Open(page);
        t.True("tab: the iPod's playlists and the songs only it has", c.IsReady && !c.IsWorking && c.Playlists.Count == 2 && c.HasSongs && c.SongsSummary is null && c.PlaylistsSummary is null, c.SongsHeader);
        t.True("tab: a playlist says where else it is", c.Playlists[0].Detail.Contains("Only on this iPod") && c.Playlists[0].Detail.Contains("not in your library"), c.Playlists[0].Detail);
        t.True("tab: nothing ticked: both playlist buttons are off and say why", !c.ImportPlaylistsCommand.CanExecute(null) && !c.RemovePlaylistsCommand.CanExecute(null)
            && c.ImportPlaylistsOffReason == "Tick the playlists to import." && c.AllPlaylistsTicked == false && c.PlaylistsNote is null);
        c.Playlists[0].IsTicked = true;
        t.True("tab: ticked: the buttons are on, the header box shows some", c.ImportPlaylistsCommand.CanExecute(null) && c.RemovePlaylistsCommand.CanExecute(null) && c.AllPlaylistsTicked is null);
        t.True("tab: it says what will be copied, and where", c.PlaylistsNote is { } note && note.StartsWith("2 songs (") && note.Contains(Music(r)), c.PlaylistsNote);
        c.CopyMissing = false;
        t.True("tab: or what will be left out", c.PlaylistsNote?.StartsWith("2 songs will be left out.") == true && c.PlaylistsNote.Contains("next sync"), c.PlaylistsNote);
        c.AllPlaylistsTicked = true;
        t.True("tab: the header box ticks all, then none", c.Playlists.All(p => p.IsTicked) && c.AllPlaylistsTicked == true);
        c.AllPlaylistsTicked = false;
        t.True("tab: … none", c.Playlists.All(p => !p.IsTicked));

        c.Playlists[1].IsTicked = true;
        r.Library.CreatePlaylist(c.Playlists[0].Name);
        await page.WhenIdleAsync();
        t.True("tab: a change in the library shows at once, and the ticks stay", c.Playlists[0].Detail.Contains("Also in Wheelhouse") && c.Playlists[1].IsTicked, c.Playlists[0].Detail);
        page.IsActive = false;
        r.Library.CreatePlaylist("Empty");
        await page.WhenIdleAsync();
        t.True("tab: a page out of sight waits", c.Playlists[1].Detail.Contains("Only on this iPod"));
        page.IsActive = true;
        await page.WhenIdleAsync();
        t.True("tab: … and catches up when it is shown", c.Playlists[1].Detail.Contains("Also in Wheelhouse"), c.Playlists[1].Detail);

        using var all = IpodImportTests.RealRig(dir, Enumerable.Range(1, 12).ToList());
        using var full = Page(all);
        var f = await Open(full);
        t.True("tab: nothing to copy is said in words", !f.HasSongs && f.SongsSummary is not null && f.ImportSongsOffReason == "Tick the songs to import.", f.SongsHeader);
    }

    private static async Task Songs(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        using var page = Page(r);
        var c = await Open(page);
        var count = page.Contents.Rows.Sum(x => x.Node.Leaves().Count());
        t.True("songs: artists first, closed, all ticked", count == 11 && c.Rows.All(x => x.Depth == 0 && !x.IsExpanded) && c.AllSongsTicked == true, $"{count}, {c.Rows.Count}");
        t.True("songs: the button counts them", c.ImportSongsText.StartsWith("Import 11 songs ("), c.ImportSongsText);
        c.Rows[0].IsExpanded = true;
        t.True("songs: an artist opens to albums", c.Rows[1].Depth == 1 && c.Rows[1].HasChildren);
        c.Rows[1].IsExpanded = true;
        t.True("songs: an album opens to songs", c.Rows[2].Depth == 2 && !c.Rows[2].HasChildren);
        var title = c.Rows[2].Title;
        c.Rows[2].IsTicked = false;
        t.True("songs: one song off: a dash above it, one less in the button", c.Rows[0].IsTicked is null or false && c.AllSongsTicked is null && c.ImportSongsText.StartsWith("Import 10 songs"), c.ImportSongsText);

        c.Search = "zzz nothing";
        t.True("songs: a search without finds", c.NothingFound && c.Rows.Count == 0 && c.ImportSongsText.StartsWith("Import 10 songs") && c.AllSongsTicked == false);
        c.Search = title;
        t.True("songs: a search shows what it finds open, with the same ticks", c.Rows.Any(x => x.Title == title && x.IsTicked == false) && c.Rows[0].IsExpanded, string.Join("|", c.Rows.Select(x => x.Title)));
        c.Search = "";
        t.True("songs: after the search the same lines are open as before", c.Rows[0].IsExpanded && c.Rows[1].IsExpanded && c.Rows[2].Title == title && c.Rows[2].IsTicked == false);
        c.AllSongsTicked = false;
        t.True("songs: the box over the list ticks what isn't ticked yet", c.AllSongsTicked == true && c.ImportSongsText.StartsWith("Import 11 songs"));
        c.AllSongsTicked = true;
        t.True("songs: … then unticks all, and the button says why it is off", c.AllSongsTicked == false && c.ImportSongsText == "Import songs" && !c.ImportSongsCommand.CanExecute(null));

        c.Rows[2].IsTicked = true;
        await c.ImportSongsAsync();
        await page.WhenIdleAsync();
        t.True("import: the one ticked song was copied and is in the library", r.Library.Snapshot().Count == 2 && !page.ResultIsProblem && page.ResultText is not null && !page.IsSyncing, page.ResultText);
        t.True("import: it has left the list; the rest is still unticked", c.Rows.Sum(x => x.Node.Leaves().Count()) == 10 && c.AllSongsTicked == false, c.SongsHeader);
        var told = new List<string?>();
        page.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        var here = page.ShowsResult;
        page.ShowsContents = false;
        t.True("import: its result is on this tab, not on Sync", here && !page.ShowsResult && told.Contains(nameof(page.ShowsResult)));
        page.ShowsContents = true;
        await page.WhenIdleAsync();
        t.True("import: … and still here on coming back", page.ShowsResult);
        t.True("import: it is linked to the iPod's song", r.Records.Load(Identity)!.Songs.Count == 1 && page.ShowsContents);
    }

    private static async Task Folder(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        var settings = new AppSettings();
        var ui = new FakeUi();
        var saves = 0;
        using var page = Page(r, ui: ui, settings: settings, save: () => saves++);
        var c = await Open(page);
        t.True("folder: none yet, and cancelling the question starts nothing", c.FolderText == "no folder chosen yet" && c.ImportSongsAsync().IsCompleted && !page.IsSyncing && r.Library.Snapshot().Count == 1);
        ui.PickFolderAnswer = Music(r);
        c.ChangeFolderCommand.Execute(null);
        t.True("folder: a chosen one is shown and saved", c.FolderText == Music(r) && settings.IpodImportFolder == Music(r) && saves == 1);
        c.SelectedFolderLayout = c.FolderLayouts.First(o => o.Layout == RipFolderLayout.Album);
        t.True("folder: the layout too, with an example", settings.IpodImportLayout == RipFolderLayout.Album && saves == 2 && c.ExamplePath is { } one && one.Count(x => x == '\\') == 1 && one.EndsWith(".mp3"), c.ExamplePath);
        c.SelectedFolderLayout = c.FolderLayouts.First(o => o.Layout == RipFolderLayout.ArtistAlbum);
        t.True("folder: another layout changes the example", c.ExamplePath?.Count(x => x == '\\') == 2, c.ExamplePath);
        await c.ImportSongsAsync();
        await page.WhenIdleAsync();
        t.True("folder: the songs go there", Directory.EnumerateFiles(Music(r), "*.mp3", SearchOption.AllDirectories).Count() == 11 && !c.HasSongs, page.ResultText);
    }

    private static async Task ImportsPlaylist(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());
        using var page = Page(r);
        var c = await Open(page);
        c.Playlists[0].IsTicked = true;
        var run = c.ImportPlaylistsAsync();
        t.True("playlist: the work is an import", page.Work == IpodWork.Import);
        await run;
        await page.WhenIdleAsync();
        t.True("playlist: imported whole", r.Library.Playlists.Single(p => p.Name == c.Playlists[0].Name).TrackIds.Count == 4 && r.Library.Snapshot().Count == 11, page.ResultText);
        t.True("playlist: still ticked, it can be removed but not imported again", c.Playlists[0].IsTicked && c.RemovePlaylistsOffReason is null && c.ImportPlaylistsOffReason == "It is in Wheelhouse already.", c.ImportPlaylistsOffReason);
    }

    private static async Task Removes(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(1, 12).ToList());
        var ui = new FakeUi { ConfirmAnswer = false };
        using var page = Page(r, ui: ui);
        var c = await Open(page);
        var same = r.Library.CreatePlaylist(c.Playlists[0].Name);
        await page.WhenIdleAsync();
        c.Playlists[0].IsTicked = true;
        var before = File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"));
        await c.RemovePlaylistsAsync();
        t.True("remove: asks first; no = nothing happens", ui.Confirms.Count == 1 && ui.Confirms[0].Message.Contains(c.Playlists[0].Name) && ui.Confirms[0].Message.Contains("right away")
            && ui.Confirms[0].Message.Contains("stays in Wheelhouse") && File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB")).SequenceEqual(before));
        ui.ConfirmAnswer = true;
        await c.RemovePlaylistsAsync();
        await page.WhenIdleAsync();
        t.True("remove: it is off the iPod, the songs stay, and the list shows it", c.Playlists.Count == 1 && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 12 && !page.ResultIsProblem, page.ResultText);
        t.True("remove: the library's stays and is kept off this iPod", r.Library.Playlists.Any(p => p.Id == same.Id) && c.KeptOff.Single().Name == same.Name);
        t.True("remove: the Sync tab says so", page.Notices.Any(n => n.StartsWith("Kept off this iPod: " + same.Name)), string.Join("|", page.Notices));
        c.KeptOff[0].AllowCommand.Execute(null);
        SpinWait.SpinUntil(() => r.Records.Load(Identity)!.KeptOffPlaylists.Count == 0, 5000);
        await page.WhenIdleAsync();
        t.True("remove: Allow again takes that back", c.KeptOff.Count == 0 && !page.Notices.Any(n => n.StartsWith("Kept off")) && page.ResultText?.Contains("again") == true, page.ResultText);

        using var u = IpodImportTests.RealRig(dir, [5]);
        using var other = Page(u, new IpodAccess(u.Records, u.Runner, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked),
            _ => TestModels.Nano4, _ => null, TestAccess.Remover(u)));
        var o = await Open(other);
        o.Playlists[0].IsTicked = true;
        t.True("unsupported model: it can be read and imported from, not changed", o.ImportPlaylistsOffReason is null && o.RemovePlaylistsOffReason is not null && o.ImportSongsOffReason is null, o.RemovePlaylistsOffReason);
    }

    /// <summary>"Selected music": what was imported is ticked on the Sync tab at once, also for an iPod that follows what it holds.</summary>
    private static async Task Selected(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());
        r.Records.Save(Identity, new IpodDeviceRecord { Mode = IpodSyncMode.Selected, LastSyncedUtc = DateTime.UtcNow, Selection = new IpodSelection { ArtistsLinked = true, AlbumKeys = [r.Songs[5].AlbumKey] } });
        using var page = Page(r);
        var c = await Open(page);
        c.Playlists[0].IsTicked = true;
        await c.ImportPlaylistsAsync();
        page.ShowsContents = false;
        await page.WhenIdleAsync();
        t.True("selected: the imported playlist is ticked on the page", page.IsSelectedMode && page.Playlists.Any(p => p.IsTicked), string.Join("|", page.Playlists.Select(p => p.Key + p.IsTicked)));
        page.EjectWhenDone = !page.EjectWhenDone;   // any choice saves the page's own selection
        await page.FlushChoicesAsync();
        t.True("selected: and a later save keeps it", r.Records.Load(Identity)!.Selection is { PlaylistIds.Count: 1, SongIds.Count: 2, AlbumKeys.Count: 1 });

        using var n = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());   // never synced: ticks follow the iPod
        using var first = Page(n);
        var f = await Open(first);
        await f.ImportSongsAsync();
        first.IsSelectedMode = true;
        await first.WhenIdleAsync();
        t.True("a new iPod: the next sync in Selected mode would remove nothing that was imported", first.Line(IpodPreviewKind.Remove) is null, string.Join("|", first.OverviewLines.Select(l => l.Title)));
    }

    private static async Task StopAndUnplug(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        using var page = Page(r);
        var c = await Open(page);
        var stopped = false;
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.ProgressSong) && page.ProgressSong is not null && !stopped) { stopped = true; page.StopCommand.Execute(null); }
        };
        await c.ImportSongsAsync();
        await page.WhenIdleAsync();
        t.True("stop: ends early without counting as a failure, and what was copied stays", stopped && !page.LastSyncFailed && r.Library.Snapshot().Count < 12 && !page.IsSyncing, page.ResultText);

        using var u = IpodImportTests.RealRig(dir, [5]);
        IpodPageViewModel? leaving = null;
        var access = new WrappedAccess(TestAccess.For(u, u.Runner, []));
        using var gone = Page(u, access);
        leaving = gone;
        var g = await Open(gone);
        var finished = 0;
        gone.Finished += (_, _) => finished++;
        var busy = "";
        access.BeforeSaveImported = () => { busy = g.ImportSongsOffReason + "|" + gone.SyncCommand.CanExecute(null); leaving.MarkUnplugged(); };
        await g.ImportSongsAsync();
        await gone.WhenIdleAsync();
        t.True("busy: nothing else can start meanwhile", busy == IpodPageText.BusyNow + "|False", busy);
        t.True("unplugged during an import: the page ends as after a sync", finished == 1 && !gone.IsSyncing && u.Library.Snapshot().Count == 12);
        t.True("unplugged: nothing can start", g.ImportSongsOffReason == IpodPageText.Disconnected);
    }

    private static async Task Throws(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, [])) { BeforeSaveImported = () => throw new InvalidOperationException("made up") };
        using var page = Page(r, access);
        var c = await Open(page);
        await c.ImportSongsAsync();
        await page.WhenIdleAsync();
        t.True("a surprise ends the work with a message", page.ResultIsProblem && page.ResultText == IpodPageText.WorkStopped("made up") && !page.IsSyncing, page.ResultText);
    }
}
