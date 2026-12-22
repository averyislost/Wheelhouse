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
        await ImportsBoth(t, dir);
        await Removes(t, dir);
        await RemovesSongs(t, dir);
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
        t.True("tab: Sync is in front, and nothing is compared until the other tab is opened", page.ShowsSync && !page.Contents.IsReady && page.Contents.ImportOffReason is not null);
        var c = await Open(page);
        t.True("tab: the iPod's playlists and the songs only it has", c.IsReady && !c.IsWorking && c.Playlists.Count == 2 && c.HasSongs && c.SongsSummary is null && c.PlaylistsSummary is null, c.SongsHeader);
        t.True("tab: a playlist says what the library lacks, under a heading that says these aren't in Wheelhouse", c.Playlists[0].Detail.Contains("not in your library") && !c.Playlists[0].Detail.Contains("Wheelhouse") && c.PlaylistsHeader == "Playlists not in Wheelhouse (2)", c.Playlists[0].Detail);
        t.True("tab: nothing ticked (songs start unticked too): both buttons are off and say why", !c.ImportCommand.CanExecute(null) && !c.RemoveCommand.CanExecute(null)
            && c.ImportOffReason == "Tick the playlists or songs to import." && c.RemoveOffReason == "Tick the playlists or songs to remove."
            && c.AllPlaylistsTicked == false && c.AllSongsTicked == false && c.PlaylistsNote is null && c.TickedText is null);
        c.Playlists[0].IsTicked = true;
        t.True("tab: ticked: the buttons are on, the header box shows some", c.ImportCommand.CanExecute(null) && c.RemoveCommand.CanExecute(null) && c.AllPlaylistsTicked is null
            && c.TickedText == "1 playlist ticked", c.TickedText);
        t.True("tab: it says what will be copied, and where", c.PlaylistsNote is { } note && note.StartsWith("2 songs (") && note.Contains(Music(r)), c.PlaylistsNote);
        c.CopyMissing = false;
        t.True("tab: or what will be left out", c.PlaylistsNote?.StartsWith("2 songs will be left out.") == true && c.PlaylistsNote.Contains("next sync"), c.PlaylistsNote);
        c.AllPlaylistsTicked = true;
        t.True("tab: the header box ticks all, then none", c.Playlists.All(p => p.IsTicked) && c.AllPlaylistsTicked == true);
        c.AllPlaylistsTicked = false;
        t.True("tab: … none", c.Playlists.All(p => !p.IsTicked));

        var (firstName, secondName) = (c.Playlists[0].Name, c.Playlists[1].Name);
        c.Playlists[1].IsTicked = true;
        r.Library.CreatePlaylist(firstName);
        await page.WhenIdleAsync();
        t.True("tab: a playlist that is in Wheelhouse too leaves the list at once, and the ticks stay",
            c.Playlists.Count == 1 && c.Playlists[0].Name == secondName && c.Playlists[0].IsTicked && c.PlaylistsHeader == "Playlists not in Wheelhouse (1)", c.PlaylistsHeader);
        page.IsActive = false;
        r.Library.CreatePlaylist(secondName);
        await page.WhenIdleAsync();
        t.True("tab: a page out of sight waits", c.Playlists.Count == 1);
        page.IsActive = true;
        await page.WhenIdleAsync();
        t.True("tab: … and catches up when it is shown, saying why the list is empty",
            c.Playlists.Count == 0 && c.PlaylistsSummary == "Every playlist on this iPod is in Wheelhouse already." && c.AllPlaylistsTicked == false, c.PlaylistsSummary);

        using var all = IpodImportTests.RealRig(dir, Enumerable.Range(1, 12).ToList());
        using var full = Page(all);
        var f = await Open(full);
        t.True("tab: nothing to copy is said in words", !f.HasSongs && f.SongsSummary is not null && f.ImportOffReason == "Tick the playlists or songs to import.", f.SongsHeader);

        // The iPod's own Podcasts list can be neither imported nor removed, so it isn't listed.
        using var pods = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());
        var db = Path.Combine(pods.Root, "iPod_Control", "iTunes", "iTunesDB");
        var doc = ITunesDbDocument.Load(File.ReadAllBytes(db));
        doc.Datasets(3).Single().Children[0].Children.First(row => row.Marker == "mhyp" && row.U64(0x1C) == 0xCCCC).SetU16(0x2A, 1);
        File.WriteAllBytes(db, doc.Write(Hash58.ParseGuid(GuidHex)));
        using var podsPage = Page(pods);
        var p = await Open(podsPage);
        t.True("tab: the iPod's Podcasts list isn't listed", p.Playlists.Count == 1 && p.Playlists[0].Playlist.Kind != IpodPlaylistKind.Podcasts && p.PlaylistsHeader == "Playlists not in Wheelhouse (1)", p.PlaylistsHeader);
        pods.Library.CreatePlaylist(p.Playlists[0].Name);
        await podsPage.WhenIdleAsync();
        t.True("tab: … nor counted: with only it left, every playlist is in Wheelhouse", p.Playlists.Count == 0 && p.PlaylistsSummary == "Every playlist on this iPod is in Wheelhouse already.", p.PlaylistsSummary);
    }

    private static async Task Songs(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        using var page = Page(r);
        var c = await Open(page);
        var count = page.Contents.Rows.Sum(x => x.Node.Leaves().Count());
        t.True("songs: artists first, closed, none ticked", count == 11 && c.Rows.All(x => x.Depth == 0 && !x.IsExpanded) && c.AllSongsTicked == false && c.TickedText is null, $"{count}, {c.Rows.Count}");
        c.AllSongsTicked = true;
        t.True("songs: the box over the list ticks them all, and the line over the buttons counts them", c.AllSongsTicked == true && c.TickedText?.StartsWith("11 songs (") == true, c.TickedText);
        c.Rows[0].IsExpanded = true;
        t.True("songs: an artist opens to albums", c.Rows[1].Depth == 1 && c.Rows[1].HasChildren);
        c.Rows[1].IsExpanded = true;
        t.True("songs: an album opens to songs", c.Rows[2].Depth == 2 && !c.Rows[2].HasChildren);
        var title = c.Rows[2].Title;
        c.Rows[2].IsTicked = false;
        t.True("songs: one song off: a dash above it, one less in the button", c.Rows[0].IsTicked is null or false && c.AllSongsTicked is null && c.TickedText?.StartsWith("10 songs") == true, c.TickedText);

        c.Search = "zzz nothing";
        t.True("songs: a search without finds", c.NothingFound && c.Rows.Count == 0 && c.TickedText?.StartsWith("10 songs") == true && c.AllSongsTicked == false);
        c.Search = title;
        t.True("songs: a search shows what it finds open, with the same ticks", c.Rows.Any(x => x.Title == title && x.IsTicked == false) && c.Rows[0].IsExpanded, string.Join("|", c.Rows.Select(x => x.Title)));
        c.Search = "";
        t.True("songs: after the search the same lines are open as before", c.Rows[0].IsExpanded && c.Rows[1].IsExpanded && c.Rows[2].Title == title && c.Rows[2].IsTicked == false);
        c.AllSongsTicked = false;
        t.True("songs: the box over the list ticks what isn't ticked yet", c.AllSongsTicked == true && c.TickedText?.StartsWith("11 songs") == true);
        c.AllSongsTicked = true;
        t.True("songs: … then unticks all, and the button says why it is off", c.AllSongsTicked == false && c.TickedText is null && !c.ImportCommand.CanExecute(null));

        c.Rows[2].IsTicked = true;
        await c.ImportAsync();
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
        c.AllSongsTicked = true;
        t.True("folder: none yet, and cancelling the question starts nothing", c.FolderText == "no folder chosen yet" && c.ImportAsync().IsCompleted && !page.IsSyncing && r.Library.Snapshot().Count == 1);
        ui.PickFolderAnswer = Music(r);
        c.ChangeFolderCommand.Execute(null);
        t.True("folder: a chosen one is shown and saved", c.FolderText == Music(r) && settings.IpodImportFolder == Music(r) && saves == 1);
        c.SelectedFolderLayout = c.FolderLayouts.First(o => o.Layout == RipFolderLayout.Album);
        t.True("folder: the layout too, with an example", settings.IpodImportLayout == RipFolderLayout.Album && saves == 2 && c.ExamplePath is { } one && one.Count(x => x == '\\') == 1 && one.EndsWith(".mp3"), c.ExamplePath);
        c.SelectedFolderLayout = c.FolderLayouts.First(o => o.Layout == RipFolderLayout.ArtistAlbum);
        t.True("folder: another layout changes the example", c.ExamplePath?.Count(x => x == '\\') == 2, c.ExamplePath);
        await c.ImportAsync();
        await page.WhenIdleAsync();
        t.True("folder: the songs go there", Directory.EnumerateFiles(Music(r), "*.mp3", SearchOption.AllDirectories).Count() == 11 && !c.HasSongs, page.ResultText);
    }

    private static async Task ImportsPlaylist(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());
        using var page = Page(r);
        var c = await Open(page);
        var name = c.Playlists[0].Name;
        c.Playlists[0].IsTicked = true;
        var run = c.ImportAsync();
        t.True("playlist: the work is an import", page.Work == IpodWork.Import);
        await run;
        await page.WhenIdleAsync();
        t.True("playlist: imported whole", r.Library.Playlists.Single(p => p.Name == name).TrackIds.Count == 4 && r.Library.Snapshot().Count == 11, page.ResultText);
        t.True("playlist: now in Wheelhouse, it leaves the list and nothing is left ticked", c.Playlists.All(p => p.Name != name) && c.ImportOffReason == "Tick the playlists or songs to import.", c.ImportOffReason);
    }

    /// <summary>One Import for both lists: a playlist and songs in one go.</summary>
    private static async Task ImportsBoth(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());   // without songs 1, 11 and 12
        var ui = new FakeUi { ConfirmAnswer = false };
        using var page = Page(r, ui: ui);
        var c = await Open(page);
        t.True("header: Sync… only on the Sync tab, Import… and Remove… only on this one", !page.ShowsSyncButton && page.ShowsContentsButtons);
        page.ShowsContents = false;
        t.True("header: … and back on the Sync tab", page.ShowsSyncButton && !page.ShowsContentsButtons);
        page.ShowsContents = true;
        var name = c.Playlists[0].Name;
        c.Playlists[0].IsTicked = true;
        c.AllSongsTicked = true;
        t.True("both: the line by the tabs counts playlists and songs", c.TickedText?.StartsWith("1 playlist and 3 songs (") == true, c.TickedText);
        t.True("both: songs ticked already aren't counted again in the playlist note", c.PlaylistsNote is null, c.PlaylistsNote);
        await c.ImportAsync();
        var shown = ui.ContentsActions.Single();
        t.True("both: Import shows what comes over first; Cancel = nothing happens", !shown.IsRemove && shown.ConfirmText == "Import now"
            && shown.Question.StartsWith("Import 1 playlist and 3 songs (") && shown.Rows.Select(x => x.Title).SequenceEqual(["Playlists (1)", "Songs (3)"])
            && Said(shown).Contains(name) && Said(shown).Contains("Nothing on your iPod changes") && r.Library.Snapshot().Count == 9 && !page.IsSyncing, Said(shown));
        ui.ConfirmAnswer = true;
        await c.ImportAsync();
        await page.WhenIdleAsync();
        t.True("both: the playlist and every ticked song are imported in one go", r.Library.Snapshot().Count == 12
            && r.Library.Playlists.Single(p => p.Name == name).TrackIds.Count == 4 && !c.HasSongs && !page.ResultIsProblem, page.ResultText);
    }

    private static async Task Removes(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(1, 12).ToList());
        var ui = new FakeUi { ConfirmAnswer = false };
        var same = r.Library.CreatePlaylist("Kept off");   // as an earlier removal or a plain-copy import leaves it
        r.Records.Save(Identity, new IpodDeviceRecord { KeptOffPlaylists = [same.Id] });
        using var page = Page(r, ui: ui);
        var c = await Open(page);
        var gone = c.Playlists[0].Name;
        c.Playlists[0].IsTicked = true;
        var before = File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"));
        await c.RemoveAsync();
        var shown = ui.ContentsActions.Single();
        t.True("remove: shows what will go first; Cancel = nothing happens", shown.IsRemove && Said(shown).Contains(gone) && Said(shown).Contains("right away")
            && !Said(shown).Contains("stays in Wheelhouse") && shown.Warnings.Count == 0 && shown.ConfirmText == "Remove now" && shown.IsClosed
            && File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB")).SequenceEqual(before), Said(shown));
        ui.ConfirmAnswer = true;
        await c.RemoveAsync();
        await page.WhenIdleAsync();
        t.True("remove: it is off the iPod, the songs stay, and the list shows it", c.Playlists.Count == 1 && c.Playlists[0].Name != gone && IpodSnapshot.Read(r.Root).Database.Tracks.Count == 12 && !page.ResultIsProblem, page.ResultText);
        t.True("remove: a library playlist kept off this iPod is still listed", r.Library.Playlists.Any(p => p.Id == same.Id) && c.KeptOff.Single().Name == same.Name);
        t.True("remove: the Sync tab says so", page.Notices.Any(n => n.StartsWith("Kept off this iPod: " + same.Name)), string.Join("|", page.Notices));
        c.KeptOff[0].AllowCommand.Execute(null);
        SpinWait.SpinUntil(() => r.Records.Load(Identity)!.KeptOffPlaylists.Count == 0, 5000);
        await page.WhenIdleAsync();
        t.True("remove: Allow again takes that back", c.KeptOff.Count == 0 && !page.Notices.Any(n => n.StartsWith("Kept off")) && page.ResultText?.Contains("again") == true, page.ResultText);

        using var u = IpodImportTests.RealRig(dir, [5]);
        using var other = Page(u, new IpodAccess(u.Records, u.Runner, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked),
            _ => TestModels.Unsupported, _ => null, TestAccess.Remover(u)));
        var o = await Open(other);
        o.Playlists[0].IsTicked = true;
        t.True("unsupported model: it can be read and imported from, not changed", o.ImportOffReason is null && o.RemoveOffReason is not null && o.ImportOffReason is null, o.RemoveOffReason);
    }

    /// <summary>Everything an Import or Remove window says, its lines opened.</summary>
    private static string Said(IpodContentsActionViewModel w)
    {
        static IEnumerable<string> All(IpodOverviewNode n) => n.Children.SelectMany(All).Prepend(n.Title + " " + n.Detail);
        return string.Join(" | ", new[] { w.Title, w.Question }.Concat(w.Notes).Concat(w.Warnings).Concat(w.Rows.SelectMany(x => All(x.Node))));
    }

    private static int MusicFiles(Rig r) => Directory.EnumerateFiles(Path.Combine(r.Root, "iPod_Control", "Music"), "*", SearchOption.AllDirectories).Count();

    /// <summary>One Remove for both lists: songs not in the library go with their files, with a playlist in the same save.</summary>
    private static async Task RemovesSongs(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());   // without songs 1, 11 and 12
        var ui = new FakeUi { ConfirmAnswer = false };
        using var page = Page(r, ui: ui);
        var c = await Open(page);
        var (tracks, lists, files) = (IpodSnapshot.Read(r.Root).Database.Tracks.Count, c.Playlists.Count, MusicFiles(r));
        c.Rows[0].IsExpanded = true;
        c.Rows[1].IsExpanded = true;
        var title = c.Rows[2].Title;
        c.Rows[2].IsTicked = true;
        t.True("remove songs: one ticked song is enough for Remove", c.RemoveOffReason is null && c.TickedText?.StartsWith("1 song (") == true, c.RemoveOffReason);
        var name = c.Playlists[0].Name;
        c.Playlists[0].IsTicked = true;
        var before = File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"));
        await c.RemoveAsync();
        var asked = ui.ContentsActions.Single();
        t.True("remove songs: one window names both and warns that the songs will be gone", asked.Question == "Remove 1 playlist and 1 song from your iPod?"
            && asked.Rows.Select(x => x.Title).SequenceEqual(["Playlists (1)", "Songs (1)"]) && Said(asked).Contains(name) && Said(asked).Contains(title)
            && asked.Warnings.Single().Contains("gone for good") && ui.Confirms.Count == 0
            && File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB")).SequenceEqual(before), Said(asked));
        ui.ConfirmAnswer = true;
        var run = c.RemoveAsync();
        t.True("remove songs: the work is a removal", page.Work == IpodWork.Remove);
        await run;
        await page.WhenIdleAsync();
        var after = IpodSnapshot.Read(r.Root).Database;
        t.True("remove songs: the song and its file are gone, the playlist too, in one save", after.Tracks.Count == tracks - 1 && MusicFiles(r) == files - 1
            && c.Playlists.Count == lists - 1 && !page.ResultIsProblem && page.ResultText == $"Removed \"{name}\" and 1 song from your iPod.", page.ResultText);
        t.True("remove songs: it has left the list, the others stay unticked", c.Rows.Where(x => x.Depth == 0).Sum(x => x.Node.Leaves().Count()) == 2 && c.TickedText is null && r.Library.Snapshot().Count == 9);
    }

    /// <summary>"Selected music": what was imported is ticked on the Sync tab at once, also for an iPod that follows what it holds.</summary>
    private static async Task Selected(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());
        r.Records.Save(Identity, new IpodDeviceRecord { Mode = IpodSyncMode.Selected, LastSyncedUtc = DateTime.UtcNow, Selection = new IpodSelection { ArtistsLinked = true, AlbumKeys = [r.Songs[5].AlbumKey] } });
        using var page = Page(r);
        var c = await Open(page);
        c.Playlists[0].IsTicked = true;
        await c.ImportAsync();
        page.ShowsContents = false;
        await page.WhenIdleAsync();
        t.True("selected: the imported playlist is ticked on the page", page.IsSelectedMode && page.Playlists.Any(p => p.IsTicked), string.Join("|", page.Playlists.Select(p => p.Key + p.IsTicked)));
        page.EjectWhenDone = !page.EjectWhenDone;   // any choice saves the page's own selection
        await page.FlushChoicesAsync();
        t.True("selected: and a later save keeps it", r.Records.Load(Identity)!.Selection is { PlaylistIds.Count: 1, SongIds.Count: 2, AlbumKeys.Count: 1 });

        using var n = IpodImportTests.RealRig(dir, Enumerable.Range(2, 9).ToList());   // never synced: ticks follow the iPod
        using var first = Page(n);
        var f = await Open(first);
        f.AllSongsTicked = true;
        await f.ImportAsync();
        first.IsSelectedMode = true;
        await first.WhenIdleAsync();
        t.True("a new iPod: the next sync in Selected mode would remove nothing that was imported", first.Line(IpodPreviewKind.Remove) is null, string.Join("|", first.OverviewLines.Select(l => l.Title)));
    }

    private static async Task StopAndUnplug(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        using var page = Page(r);
        var c = await Open(page);
        c.AllSongsTicked = true;
        var stopped = false;
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.ProgressSong) && page.ProgressSong is not null && !stopped) { stopped = true; page.StopCommand.Execute(null); }
        };
        await c.ImportAsync();
        await page.WhenIdleAsync();
        t.True("stop: ends early without counting as a failure, and what was copied stays", stopped && !page.LastSyncFailed && r.Library.Snapshot().Count < 12 && !page.IsSyncing, page.ResultText);

        using var u = IpodImportTests.RealRig(dir, [5]);
        IpodPageViewModel? leaving = null;
        var access = new WrappedAccess(TestAccess.For(u, u.Runner, []));
        using var gone = Page(u, access);
        leaving = gone;
        var g = await Open(gone);
        g.AllSongsTicked = true;
        var finished = 0;
        gone.Finished += (_, _) => finished++;
        var busy = "";
        access.BeforeSaveImported = () => { busy = g.ImportOffReason + "|" + gone.SyncCommand.CanExecute(null); leaving.MarkUnplugged(); };
        await g.ImportAsync();
        await gone.WhenIdleAsync();
        t.True("busy: nothing else can start meanwhile", busy == IpodPageText.BusyNow + "|False", busy);
        t.True("unplugged during an import: the page ends as after a sync", finished == 1 && !gone.IsSyncing && u.Library.Snapshot().Count == 12);
        t.True("unplugged: nothing can start", g.ImportOffReason == IpodPageText.Disconnected);
    }

    private static async Task Throws(Check t, string dir)
    {
        using var r = IpodImportTests.RealRig(dir, [5]);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, [])) { BeforeSaveImported = () => throw new InvalidOperationException("made up") };
        using var page = Page(r, access);
        var c = await Open(page);
        c.AllSongsTicked = true;
        await c.ImportAsync();
        await page.WhenIdleAsync();
        t.True("a surprise ends the work with a message", page.ResultIsProblem && page.ResultText == IpodPageText.WorkStopped("made up") && !page.IsSyncing, page.ResultText);
    }
}
