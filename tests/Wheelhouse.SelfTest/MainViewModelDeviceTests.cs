using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The sidebar's DEVICES list: iPods arriving and leaving, selecting one, unplugging during a sync (fake watcher
/// and fake iPods in temp folders; nothing real is touched).</summary>
public static class MainViewModelDeviceTests
{
    /// <summary>A main view model with a fake watcher and a page factory over the given rigs.</summary>
    private sealed class Setup : IDisposable
    {
        public required MainViewModel Vm { get; init; }
        public required FakeIpodWatcher Watcher { get; init; }
        public required FakeUi Ui { get; init; }
        public required ScriptedRunner Runner { get; init; }
        public required string Work { get; init; }
        public Dictionary<string, IpodPageViewModel> Pages { get; } = [];

        public void Dispose()
        {
            Vm.Dispose();
            try { Directory.Delete(Work, true); } catch (IOException) { }
        }
    }

    private static Setup Make(params IpodSyncRunnerTests.Rig[] rigs)
    {
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-devices-" + Guid.NewGuid().ToString("N")[..8]);
        var library = new MusicLibrary(null);
        var ui = new FakeUi();
        var settingsStore = new SettingsStore(work);
        var vm = new MainViewModel(library, new LibraryScanner(library), new TagEditor(library), new FakePlayer(), ui, settingsStore.Load(), settingsStore);
        var watcher = new FakeIpodWatcher();
        var runner = new ScriptedRunner();
        var setup = new Setup { Vm = vm, Watcher = watcher, Ui = ui, Runner = runner, Work = work };
        vm.AttachIpods(watcher, root =>
        {
            var rig = rigs.First(r => r.Root == root);
            var page = TestPage.For(rig, TestAccess.For(rig, runner, []), new PlanSpy(), active: false, ui: ui);
            setup.Pages[root] = page;
            return page;
        });
        return setup;
    }

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("main view model: DEVICES (fake watcher, fake iPods):");
        Groups(t);
        await Arrives(t, dir);
        await Selecting(t, dir);
        await Unplugged(t, dir);
        await UnpluggedDuringSync(t, dir);
        await LabelChanged(t, dir);
        await TwoIpods(t, dir);
        await StopAll(t, dir);
        await CloseDuringImport(t, dir);
        await Ejected(t, dir);
        await DisposeIsSafe(t, dir);
    }

    private static void Groups(Check t)
    {
        t.Equal("source: Music is in the Library list", "Library", new SourceItem(SourceKind.Music, "Music").Group);
        t.Equal("source: an iPod is in the Devices list", "Devices", new SourceItem(SourceKind.Ipod, "iPod", deviceRoot: "E:\\").Group);
        t.Equal("source: a playlist is in the Playlists list", "Playlists", new SourceItem(SourceKind.Playlist, "Mix", 3).Group);
        t.Equal("source: a smart playlist is in the Playlists list", "Playlists", new SourceItem(SourceKind.SmartPlaylist, "Smart", 4).Group);
        var ipod = new SourceItem(SourceKind.Ipod, "iPod", deviceRoot: "F:\\");
        t.True("source: an iPod item knows its drive", ipod.IsIpod && ipod.DeviceRoot == "F:\\" && !ipod.IsPlaylist);
    }

    private static async Task Arrives(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        t.True("devices: none to begin with", s.Vm.DeviceSources.Count == 0 && !s.Vm.HasDevices && s.Vm.CurrentIpodPage is null);
        s.Watcher.Set(a.Root);
        t.True("devices: a plugged-in iPod appears", s.Vm.DeviceSources.Count == 1 && s.Vm.HasDevices
            && s.Vm.DeviceSources[0].IsIpod && s.Vm.DeviceSources[0].DeviceRoot == a.Root);
        t.Equal("devices: it is called \"iPod\" until its page has loaded", "iPod", s.Vm.DeviceSources[0].Name);
        await s.Pages[a.Root].WhenIdleAsync();
        t.Equal("devices: then it takes the iPod's own name", "Fixture iPod", s.Vm.DeviceSources[0].Name);
        s.Watcher.Set(a.Root);
        t.True("devices: the same iPod reported again isn't added twice", s.Vm.DeviceSources.Count == 1 && s.Pages.Count == 1);
    }

    private static async Task Selecting(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        s.Watcher.Set(a.Root);
        await s.Pages[a.Root].WhenIdleAsync();
        var page = s.Pages[a.Root];
        t.True("devices: a page that isn't selected isn't active", !page.IsActive);
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        t.True("devices: selecting an iPod shows its page", s.Vm.IsIpodSource && s.Vm.CurrentIpodPage?.Root == a.Root && page.IsActive);
        t.True("devices: the song list, Cover Flow and the browser are hidden", !s.Vm.ShowSongList && !s.Vm.ShowCoverFlow && !s.Vm.ShowBrowser);
        await page.WhenIdleAsync();
        t.True("devices: its preview is planned once it is showing", page.Plan is not null);
        s.Vm.SelectedSource = s.Vm.MusicSource;
        t.True("devices: selecting Music again deactivates the page", !page.IsActive && !s.Vm.IsIpodSource
            && s.Vm.CurrentIpodPage is null && s.Vm.ShowSongList);
    }

    private static async Task Unplugged(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        s.Watcher.Set(a.Root);
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        await s.Pages[a.Root].WhenIdleAsync();
        s.Watcher.Set();
        t.True("devices: an unplugged iPod leaves the list", s.Vm.DeviceSources.Count == 0 && !s.Vm.HasDevices);
        t.True("devices: the selection goes back to Music", ReferenceEquals(s.Vm.SelectedSource, s.Vm.MusicSource) && s.Vm.CurrentIpodPage is null);
        t.Equal("devices: the status line says it was disconnected", IpodPageText.Disconnected, s.Vm.Activity);

        // An iPod that wasn't selected leaves quietly.
        s.Vm.Activity = null;
        s.Watcher.Set(a.Root);
        s.Watcher.Set();
        t.True("devices: an unselected iPod leaves without a message", s.Vm.DeviceSources.Count == 0 && s.Vm.Activity is null);
    }

    private static async Task UnpluggedDuringSync(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        s.Runner.Gate = new ManualResetEventSlim(false);
        s.Watcher.Set(a.Root);
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        var page = s.Pages[a.Root];
        await page.WhenIdleAsync();
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => s.Runner.Calls.Count == 1, 5000);
        t.True("devices: the vm knows a sync is running", s.Vm.IsSyncingAnyIpod);
        s.Watcher.Set();
        t.True("devices: an iPod unplugged during its sync stays in the list", s.Vm.DeviceSources.Count == 1 && page.IsUnplugged
            && ReferenceEquals(s.Vm.CurrentIpodPage, page));
        s.Runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("devices: it is removed once the sync has finished", s.Vm.DeviceSources.Count == 0 && ReferenceEquals(s.Vm.SelectedSource, s.Vm.MusicSource));
        t.True("devices: the sync's result stays in the status line", !string.IsNullOrWhiteSpace(page.ResultText) && s.Vm.Activity == page.ResultText, s.Vm.Activity);
        t.True("devices: nothing is syncing any more", !s.Vm.IsSyncingAnyIpod);
    }

    /// <summary>A new volume label on the same drive letter may be a different iPod: its page is made again (not mid-sync).</summary>
    private static async Task LabelChanged(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        s.Watcher.SetSeen(new IpodDriveSeen(a.Root, "One"));
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        var first = s.Pages[a.Root];
        await first.WhenIdleAsync();
        s.Watcher.SetSeen(new IpodDriveSeen(a.Root, "One"));
        t.True("devices: the same label keeps the same page", ReferenceEquals(s.Pages[a.Root], first) && s.Vm.DeviceSources.Count == 1);
        s.Watcher.SetSeen(new IpodDriveSeen(a.Root, "Two"));
        var second = s.Pages[a.Root];
        t.True("devices: a new label on the same drive makes a new page, still selected", !ReferenceEquals(second, first)
            && s.Vm.DeviceSources.Count == 1 && ReferenceEquals(s.Vm.CurrentIpodPage, second) && second.IsActive && !first.IsActive);
        await second.WhenIdleAsync();

        s.Runner.Gate = new ManualResetEventSlim(false);
        var sync = second.SyncAsync();
        SpinWait.SpinUntil(() => s.Runner.Calls.Count == 1, 5000);
        s.Watcher.SetSeen(new IpodDriveSeen(a.Root, "Three"));
        t.True("devices: a label change during a sync keeps the syncing page", ReferenceEquals(s.Pages[a.Root], second)
            && s.Vm.DeviceSources.Count == 1 && second.IsSyncing);
        s.Runner.Gate.Set();
        await sync;
        await second.WhenIdleAsync();
        t.True("devices: …and the page is made again once the sync has ended", !ReferenceEquals(s.Pages[a.Root], second)
            && s.Vm.DeviceSources.Count == 1);
        await s.Pages[a.Root].WhenIdleAsync();
    }

    private static async Task TwoIpods(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var b = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a, b);
        s.Watcher.Set(a.Root, b.Root);
        t.True("devices: two iPods give two items, each with its own page", s.Vm.DeviceSources.Count == 2 && s.Pages.Count == 2
            && !ReferenceEquals(s.Pages[a.Root], s.Pages[b.Root]));
        s.Vm.SelectedSource = s.Vm.DeviceSources.Single(d => d.DeviceRoot == b.Root);
        t.True("devices: selecting the second shows the second page only", s.Vm.CurrentIpodPage?.Root == b.Root
            && s.Pages[b.Root].IsActive && !s.Pages[a.Root].IsActive);
        await s.Pages[a.Root].WhenIdleAsync();
        await s.Pages[b.Root].WhenIdleAsync();
        s.Watcher.Set(a.Root);
        t.True("devices: one leaving keeps the other", s.Vm.DeviceSources.Count == 1 && s.Vm.DeviceSources[0].DeviceRoot == a.Root
            && ReferenceEquals(s.Vm.SelectedSource, s.Vm.MusicSource));
    }

    private static async Task StopAll(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        s.Runner.Gate = new ManualResetEventSlim(false);
        s.Watcher.Set(a.Root);
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        var page = s.Pages[a.Root];
        await page.WhenIdleAsync();
        await s.Vm.StopAllSyncsAsync();   // nothing running: returns at once
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => s.Runner.Calls.Count == 1, 5000);
        var stop = s.Vm.StopAllSyncsAsync();
        await stop;
        t.True("stop all: the sync's token was cancelled and the runner has returned", s.Runner.Cancelled.Count == 1 && s.Runner.Cancelled[0]
            && !page.IsSyncing && !s.Vm.IsSyncingAnyIpod);
        await sync;

        // Closing the window while a sync runs: the person is asked, and on yes the sync is stopped first.
        t.True("close: with no sync running the window may close at once", await s.Vm.StopSyncsForCloseAsync());
        s.Runner.Gate = new ManualResetEventSlim(false);
        await page.WhenIdleAsync();
        var second = page.SyncAsync();
        SpinWait.SpinUntil(() => s.Runner.Calls.Count == 2, 5000);
        // "No": the window stays open and the sync carries on, untouched.
        s.Ui.ConfirmAnswer = false;
        t.True("close: answering no keeps the window open", !await s.Vm.StopSyncsForCloseAsync());
        t.True("close: answering no leaves the sync running and not stopping", page.IsSyncing && !page.IsStopping && s.Runner.Cancelled.Count == 1);
        t.True("close: the question is plain and says what yes does", s.Ui.Confirms.Count == 1 && s.Ui.Confirms[0].Title == "Stop the sync?"
            && s.Ui.Confirms[0].Message == "Wheelhouse is syncing your iPod. Stop at the next safe point and close Wheelhouse? Nothing half-written is left on the iPod.");
        s.Ui.ConfirmAnswer = true;
        var mayClose = await s.Vm.StopSyncsForCloseAsync();
        t.True("close: answering yes stops the running sync before the window closes", mayClose && s.Runner.Cancelled.Count == 2
            && s.Runner.Cancelled[1] && !s.Vm.IsSyncingAnyIpod);
        await second;
    }

    /// <summary>Closing the window while an import runs asks about the import.</summary>
    private static async Task CloseDuringImport(Check t, string dir)
    {
        using var a = IpodImportTests.RealRig(dir, [5]);
        using var s = Make(a);
        s.Watcher.Set(a.Root);
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        var page = s.Pages[a.Root];
        page.ShowsContents = true;
        page.Options.Settings.IpodImportFolder = Path.Combine(a.Work, "imported");
        await page.WhenIdleAsync();
        using var gate = new ManualResetEventSlim(false);
        a.Library.Changed += (_, _) => gate.Wait(TimeSpan.FromSeconds(10));   // holds the import where it adds its songs
        page.Contents.AllSongsTicked = true;
        var import = page.Contents.ImportAsync();
        s.Ui.ConfirmAnswer = false;
        t.True("close: an import is asked about in its own words", page.IsSyncing && !await s.Vm.StopSyncsForCloseAsync() && s.Ui.Confirms.Single().Title == "Stop the import?");
        gate.Set();
        await import;
        await page.WhenIdleAsync();
        t.True("close: answering no lets it finish", a.Library.Snapshot().Count == 12, page.ResultText);
    }

    private static async Task Ejected(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        using var s = Make(a);
        s.Watcher.Set(a.Root);
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        var page = s.Pages[a.Root];
        await page.WhenIdleAsync();
        await page.EjectAsync();
        t.Equal("eject: the status line says it was ejected", IpodPageText.Ejected, s.Vm.Activity);
        t.True("eject: the ejected iPod leaves the list at once (Music is shown) and the watcher is asked to look again",
            s.Vm.DeviceSources.Count == 0 && ReferenceEquals(s.Vm.SelectedSource, s.Vm.MusicSource) && s.Vm.CurrentIpodPage is null
            && s.Watcher.LookAgainCalls == 1, $"{s.Vm.DeviceSources.Count} devices, {s.Watcher.LookAgainCalls} looks");
        s.Watcher.Set(a.Root);   // the iPod stays on USB after Eject, so Windows may still report the drive
        t.True("eject: a drive still reported after Eject stays hidden and the status keeps saying it was ejected",
            s.Vm.DeviceSources.Count == 0 && s.Vm.Activity == IpodPageText.Ejected, s.Vm.Activity);
        s.Watcher.Set();         // unplugged
        t.Equal("eject: after unplugging, the status line still says it was ejected", IpodPageText.Ejected, s.Vm.Activity);
        s.Watcher.Set(a.Root);   // and plugged in again
        t.True("eject: once it has gone, plugging it in again shows it again", s.Vm.DeviceSources.Count == 1
            && s.Vm.DeviceSources[0].DeviceRoot == a.Root);
        t.True("eject: plugging it in again clears \"It's safe to unplug it\"", s.Vm.Activity is null, s.Vm.Activity);
        await s.Pages[a.Root].WhenIdleAsync();

        // A newer message shown after the eject is left alone when the iPod comes back.
        s.Vm.SelectedSource = s.Vm.DeviceSources[0];
        var again = s.Pages[a.Root];
        await again.WhenIdleAsync();
        await again.EjectAsync();
        t.Equal("eject: ejecting again shows the message again", IpodPageText.Ejected, s.Vm.Activity);
        s.Vm.Activity = "Added 3 songs to your library.";
        s.Watcher.Set();
        s.Watcher.Set(a.Root);
        t.True("eject: a message shown after the eject stays when the iPod is plugged in again",
            s.Vm.DeviceSources.Count == 1 && s.Vm.Activity == "Added 3 songs to your library.", s.Vm.Activity);
        await s.Pages[a.Root].WhenIdleAsync();
    }

    private static async Task DisposeIsSafe(Check t, string dir)
    {
        using var a = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var s = Make(a);
        s.Watcher.Set(a.Root);
        await s.Pages[a.Root].WhenIdleAsync();
        s.Vm.Dispose();
        s.Vm.Dispose();
        t.True("dispose: the watcher is disposed once, twice is harmless", s.Watcher.Disposed);
        s.Watcher.Set(a.Root);
        t.True("dispose: a late notice after Dispose does nothing", s.Pages.Count == 1);
        try { Directory.Delete(s.Work, true); } catch (IOException) { }
    }
}
