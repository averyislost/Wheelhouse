using Wheelhouse.Core.Util;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page view model: load, header, notices, Sync music mode, "Eject when done" and saving choices (fake iPod).</summary>
public static class IpodPageLoadTests
{
    private const string Identity = IpodSyncRunnerTests.Identity;

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: load and header (fake iPod):");
        await Header(t, dir);
        await Unreadable(t, dir);
        await ChoicesSaved(t, dir);
        await FromBackup(t, dir);
        await Damaged(t, dir);
        await RecoveryAndBlocker(t, dir);
        await NoIdentity(t, dir);
        await BusyThenGood(t, dir);
        await UnexpectedLookError(t, dir);
        await FlushWaitsForRunningSave(t, dir);
        await Models(t, dir);
        await AlbumsAdded(t, dir);
        await AlbumsAddedDuringSync(t, dir);
    }

    private static int Ticks(IpodDeviceRecord? record, string album) => record!.Selection.AlbumKeys.Count(k => k == album);

    /// <summary>A CD import ticks its album ("Add to iPod on next sync") while this iPod's page is open: the page takes it
    /// in, so saving the page's own choices doesn't lose it.</summary>
    private static async Task AlbumsAdded(Check t, string dir)
    {
        using (var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false))
        {
            var album = r.Songs[1].AlbumKey;
            var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
            access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection { Artists = ["Nobody"] }, false);
            var spy = new PlanSpy();
            var ui = new FakeUi();
            using var page = TestPage.For(r, access, spy, ui: ui);
            await TestPage.LoadAsync(page);
            t.True("album added: not ticked before", page.Albums.Any(x => x.Key == album && !x.IsTicked));
            var count = access.AddAlbums([album]);
            await page.WhenIdleAsync();
            t.True("album added: ticked on the open page and in its preview", count == 1 && page.Albums.Single(x => x.Key == album).IsTicked
                && spy.LastInput.Selection!.AlbumKeys.SequenceEqual([album]) && spy.LastInput.Chosen.Contains(r.Songs[1].Id));
            page.EjectWhenDone = true;
            await page.WhenIdleAsync();
            var saved = r.Records.Load(Identity)!;
            t.True("album added: saving the page's choices keeps it", saved.EjectWhenDone && Ticks(saved, album) == 1 && saved.Selection.Artists.SequenceEqual(["Nobody"]));
            t.True("album added: again = nothing to do", access.AddAlbums([album]) == 0);
            await page.WhenIdleAsync();
            t.Equal("album added: never twice", 1, Ticks(r.Records.Load(Identity), album));

            // The page saves before its UI thread got to the added album.
            var other = r.Library.Snapshot().First(x => x.AlbumKey != album).AlbumKey;
            ui.QueuePosts = true;
            access.AddAlbums([other]);
            page.EjectWhenDone = false;
            SpinWait.SpinUntil(() => r.Records.Load(Identity) is { EjectWhenDone: false }, 10000);
            saved = r.Records.Load(Identity)!;
            t.True("album added: a save that comes before the page has taken it in keeps it too", !saved.EjectWhenDone && Ticks(saved, other) == 1 && Ticks(saved, album) == 1);
            ui.QueuePosts = false;
            ui.RunQueuedPosts();
            await page.WhenIdleAsync();

            page.IsEntireLibrary = true;
            await page.WhenIdleAsync();
            var third = "nobody\u001fnothing";
            var saves = access.SaveChoicesCalls;
            t.True("album added: an iPod that gets the entire library needs nothing", access.AddAlbums([third]) == 0);
            await page.WhenIdleAsync();
            t.True("album added: … nothing is saved", access.SaveChoicesCalls == saves && Ticks(r.Records.Load(Identity), third) == 0);
        }

        using (var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 0, withPlayCounts: false))
        {
            var album = r.Songs[1].AlbumKey;
            var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
            access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection(), false);
            access.BusyLoads = 1;
            using var page = TestPage.For(r, access, new PlanSpy());
            await TestPage.LoadAsync(page);
            access.AddAlbums([album]);
            await page.WhenIdleAsync();
            t.True("album added while the choices couldn't be read: in the record, the page changes nothing", Ticks(r.Records.Load(Identity), album) == 1 && !page.IsSelectedMode);
            await TestPage.LoadAsync(page);
            t.True("album added while the choices couldn't be read: ticked once they are", page.IsSelectedMode && page.Albums.Single(x => x.Key == album).IsTicked
                && Ticks(r.Records.Load(Identity), album) == 1);
        }

        using (var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false))
        {
            var album = r.Songs[1].AlbumKey;
            var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
            SyncedWithBackup(r, access);
            access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection(), false);
            access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection(), false);   // the backup copy is in Selected mode too
            File.WriteAllText(r.Records.PathFor(Identity), "not json {{{");
            using var page = TestPage.For(r, access, new PlanSpy());
            await TestPage.LoadAsync(page);
            var before = IpodSyncRunnerTests.TreeHash(r.RecordFolder);
            access.AddAlbums([album]);
            await page.WhenIdleAsync();
            t.True("album added, record from a backup: ticked on screen for the next sync, no file changed", page.IsSelectedMode
                && page.Albums.Single(x => x.Key == album).IsTicked && IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before, page.IsSelectedMode.ToString());
        }
    }

    private static async Task AlbumsAddedDuringSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 2, withPlayCounts: false);
        var album = r.Songs[1].AlbumKey;
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        // The scripted runner holds the sync on its gate, then does the real sync.
        runner.Next.Enqueue((input, progress, ct) => r.Runner.Run(r.Root, runner.Plans[^1], input, progress, ct, runner.Calls[^1].StartFresh));
        var access = TestAccess.For(r, runner, []);
        var everyone = r.Library.Snapshot().Where(x => x.AlbumKey != album).Select(x => x.AlbumKey).Distinct().ToList();
        access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection { AlbumKeys = everyone }, false);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        var sync = page.SyncAsync();
        t.True("album added during a sync: the sync is running", SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000), page.SyncOffReason);
        var add = Task.Run(() => access.AddAlbums([album]));
        t.True("album added during a sync: the import doesn't wait for it", add.Wait(TimeSpan.FromSeconds(30)) && add.Result == 1 && page.IsSyncing);
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        var saved = r.Records.Load(Identity)!;
        t.True("album added during a sync: in the record afterwards, with what the sync wrote", saved.LastSyncedUtc is not null && Ticks(saved, album) == 1
            && saved.Selection.AlbumKeys.Count == everyone.Count + 1, page.ResultText);
        t.True("album added during a sync: ticked on the page, and in the next preview", page.Albums.Single(x => x.Key == album).IsTicked
            && spy.LastInput.Selection!.AlbumKeys.Contains(album) && spy.LastInput.Chosen.Contains(r.Songs[1].Id));
    }

    /// <summary>The model line, and Sync kept off (with its reason) for a model Wheelhouse can't write yet.</summary>
    private static async Task Models(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 1);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, [])) { ChangeLook = l => l with { Model = TestModels.Unsupported } };
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        await page.WhenIdleAsync();
        t.Equal("page: the model line for an iPod 2nd generation", "iPod 10 GB (2nd generation), White", page.ModelLine);
        t.Equal("page: the picture for an iPod 2nd generation", IpodPicture.ShapeFor(TestModels.Unsupported), page.PictureShape);
        const string reason = "Wheelhouse can't sync an iPod (2nd generation): it can't play Apple Lossless songs and connects only by FireWire.";
        t.True("page: Sync is off for an unsupported model, with the reason", !page.CanSync && !page.SyncCommand.CanExecute(null)
            && page.SyncOffReason == reason, page.SyncOffReason);
        t.True("page: …the reason is also a notice, and the preview is still shown", page.Notices.Contains(reason) && page.Plan is not null,
            string.Join(" | ", page.Notices));

        access.ChangeLook = l => l with { Model = Wheelhouse.IPod.Models.IpodIdentifier.Identify(new("MB903", null, null)) };
        await TestPage.LoadAsync(page);
        await page.WhenIdleAsync();
        t.True("page: an iPod nano (4th generation) may sync, with a note that it's untried", page.CanSync && page.SyncOffReason is null
            && page.Notices.Any(n => n.StartsWith("Wheelhouse hasn't been tried on a real iPod nano (4th generation) yet.")), string.Join(" | ", page.Notices));

        access.ChangeLook = l => l with { Model = null };
        await TestPage.LoadAsync(page);
        await page.WhenIdleAsync();
        t.True("page: an unrecognised iPod has no model line and Sync stays off", page.ModelLine == "" && !page.CanSync
            && page.SyncOffReason == "Wheelhouse doesn't recognise this iPod, so it won't change anything on it.", page.SyncOffReason);
        t.Equal("page: an unrecognised iPod gets the generic picture", IpodPictureShape.Generic, page.PictureShape);
        t.True("page: an unrecognised iPod keeps the usual greys", page.PictureColors is null);

        access.ChangeLook = null;
        await TestPage.LoadAsync(page);
        await page.WhenIdleAsync();
        t.True("page: an iPod classic may sync", page.CanSync && page.SyncOffReason is null && page.Notices.All(n => n.StartsWith("First time with"))
            && page.ModelLine.StartsWith("iPod classic"), page.SyncOffReason);
        t.Equal("page: an iPod classic gets the classic picture", IpodPictureShape.Classic, page.PictureShape);
        t.True("page: an iPod classic is painted in its own colour", page.PictureColors is not null);
    }

    /// <summary>A record that is busy at first never gets its saved choices overwritten, and isn't shown as a new iPod.</summary>
    private static async Task BusyThenGood(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 1);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection { Artists = ["The Zeta"] }, true);
        var saves = access.SaveChoicesCalls;
        var before = IpodSyncRunnerTests.TreeHash(r.RecordFolder);
        access.BusyLoads = 1;

        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("page: a busy record is explained and Sync stays off", page.RecordBusy && !page.CanSync
            && page.Notices.Any(n => n.Contains("couldn't read its saved notes")), string.Join(" | ", page.Notices));
        t.True("page: a busy record doesn't call the iPod new", page.SyncedTag == IpodPageText.RecordBusyTag && !page.IsSyncedBefore
            && page.Plan is null && page.OverviewLines.Count == 0 && page.PreviewSummary == IpodPageText.PreviewWaitingForRecord, page.SyncedTag);
        page.IsEntireLibrary = true;
        page.EjectWhenDone = false;
        await page.WhenIdleAsync();
        t.True("page: while the record is busy nothing is saved", access.SaveChoicesCalls == saves && IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before);

        await TestPage.LoadAsync(page);
        var saved = r.Records.Load(Identity)!;
        t.True("page: the next good load shows the saved choices", !page.RecordBusy && page.IsSelectedMode && page.EjectWhenDone
            && page.Plan is not null && page.CanSync && page.SyncedTag == "Not synced with Wheelhouse yet");
        t.True("page: the saved choices were never overwritten", saved.Mode == IpodSyncMode.Selected && saved.EjectWhenDone
            && saved.Selection.Artists.SequenceEqual(["The Zeta"]) && IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before);
    }

    private static async Task UnexpectedLookError(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1], 0);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, [])) { ChangeLook = _ => throw new InvalidOperationException("something odd") };
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("page: an unexpected error while reading still ends loading with a plain message", !page.IsLoading
            && page.LoadProblem == IpodPageText.ReadFailed("something odd") && !page.CanSync, page.LoadProblem);
    }

    private static async Task FlushWaitsForRunningSave(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2], 0);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        access.SaveGate = new ManualResetEventSlim(false);
        page.EjectWhenDone = true;
        t.True("setup: a choices save is running", access.SaveStarted.Wait(5000));
        var flush = page.FlushChoicesAsync();
        t.True("page: flushing waits for the save that is already running", !flush.Wait(300));
        access.SaveGate.Set();
        await flush;
        t.True("page: …and the save is written when the flush ends", r.Records.Load(Identity)?.EjectWhenDone == true);
        await page.WhenIdleAsync();
    }

    private static async Task Header(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 1);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        t.True("page: the name is \"iPod\" until loaded", page.Name == "iPod");
        await TestPage.LoadAsync(page);
        var capacity = IpodSnapshot.Read(r.Root).CapacityBytes;
        t.True("page: the name is the iPod's (master playlist) name", page.Name == "Fixture iPod", page.Name);
        t.True("page: the model line names the model", page.ModelLine == TestModels.Classic.DisplayName
            && page.ModelLine.StartsWith("iPod classic"), page.ModelLine);
        t.True("page: the detail line shows the capacity", page.DetailLine.Contains(TimeFormat.Size(capacity)), page.DetailLine);
        t.True("page: a new iPod is not synced yet", page.SyncedTag == "Not synced with Wheelhouse yet" && !page.IsSyncedBefore, page.SyncedTag);
        t.True("page: loading is finished and nothing went wrong", !page.IsLoading && page.LoadProblem is null
            && page.Notices is ["First time with this iPod. 3 of its 12 songs match your library. 9 aren't in your library and will be kept unless you choose otherwise in Review."],
            string.Join(" | ", page.Notices));

        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        t.True("setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        await TestPage.LoadAsync(page);
        t.True("page: after a sync, loading again shows when it was synced", page.SyncedTag.StartsWith("Synced ") && page.IsSyncedBefore, page.SyncedTag);
    }

    private static async Task Unreadable(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1], 0);
        Directory.Delete(r.Root, true);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        var threw = false;
        try { await TestPage.LoadAsync(page); }
        catch (Exception) { threw = true; }
        t.True("page: an iPod that can't be read shows a plain problem, not an error", !threw && page.LoadProblem is { } p
            && p.StartsWith("Wheelhouse couldn't read this iPod") && page.Name == "iPod" && !page.IsLoading, page.LoadProblem);
    }

    private static async Task ChoicesSaved(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 1);
        var access = TestAccess.For(r, r.Runner, []);
        using (var page = TestPage.For(r, access, new PlanSpy()))
        {
            await TestPage.LoadAsync(page);
            t.True("page: a new iPod starts with Entire library and no eject", page.IsEntireLibrary && !page.IsSelectedMode && !page.EjectWhenDone);
            page.IsSelectedMode = true;
            page.EjectWhenDone = true;
            await page.WhenIdleAsync();
            t.True("page: the radio buttons follow the mode", page.IsSelectedMode && !page.IsEntireLibrary);
            var saved = r.Records.Load(Identity);
            t.True("page: the mode and Eject when done are saved for this iPod", saved is { Mode: IpodSyncMode.Selected, EjectWhenDone: true });

            r.Records.FailSave = true;
            page.EjectWhenDone = false;
            await page.WhenIdleAsync();
            t.True("page: a choices save that fails says so plainly", page.Notices.Any(n =>
                n == "Wheelhouse couldn't save your sync choices (the disk is full). They'll be saved with the next sync."), string.Join(" | ", page.Notices));
            r.Records.FailSave = false;
            page.EjectWhenDone = true;
            await page.WhenIdleAsync();
            t.True("page: the next save that works clears that notice", page.Notices.All(n => n.StartsWith("First time with")) && r.Records.Load(Identity)!.EjectWhenDone);
        }
        using var again = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(again);
        t.True("page: a new page over the same iPod starts with the saved choices", again.IsSelectedMode && again.EjectWhenDone);
    }

    /// <summary>Syncs the rig once and saves once more, so the record has a good backup copy.</summary>
    private static void SyncedWithBackup(IpodSyncRunnerTests.Rig r, IIpodAccess access)
    {
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        access.SaveChoices(Identity, IpodSyncMode.EntireLibrary, new IpodSelection(), false);
    }

    private static async Task FromBackup(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        SyncedWithBackup(r, access);
        File.WriteAllText(r.Records.PathFor(Identity), "not json {{{");
        var saves = access.SaveChoicesCalls;

        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("page: a record from a backup copy is explained", page.Notices.Contains(IpodPageText.LoadedFromBackup), string.Join(" | ", page.Notices));
        var before = IpodSyncRunnerTests.TreeHash(r.RecordFolder);
        page.IsSelectedMode = true;
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        t.True("page: with a record from a backup, changing choices changes no file", IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before
            && access.SaveChoicesCalls == saves);
        t.True("page: …but the choices do change on screen", page.IsSelectedMode && page.EjectWhenDone);
        await TestPage.LoadAsync(page);
        t.True("page: loading again keeps the unsaved choices on screen", page.IsSelectedMode && page.EjectWhenDone
            && IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before);
        t.True("page: a record from a backup doesn't need start fresh", !page.CanStartFresh && !page.RecordDamaged);
    }

    private static async Task Damaged(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var access = TestAccess.For(r, r.Runner, []);
        SyncedWithBackup(r, access);
        foreach (var f in Directory.GetFiles(r.RecordFolder)) File.WriteAllText(f, "not json {{{");
        string? storeMessage = null;
        try { r.Records.Load(Identity); }
        catch (InvalidDataException e) { storeMessage = e.Message; }

        var spy = new PlanSpy();
        using var page = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(page);
        t.True("page: a damaged record offers start fresh, with the store's message", page.CanStartFresh && page.RecordDamaged
            && page.StartFreshCommand.CanExecute(null) && storeMessage is not null && page.Notices.Contains(storeMessage), string.Join(" | ", page.Notices));
        var before = IpodSyncRunnerTests.TreeHash(r.RecordFolder);
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        t.True("page: a damaged record isn't overwritten by a choices save", IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before);

        var calls = spy.Calls;
        page.StartFreshCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("page: start fresh clears the offer and the notice", !page.CanStartFresh && !page.RecordDamaged
            && !page.StartFreshCommand.CanExecute(null) && !page.Notices.Contains(storeMessage!));
        t.True("page: start fresh plans again without the old record", spy.Calls == calls + 1 && spy.LastInput.Record is null);
        t.True("page: start fresh still changes no file", IpodSyncRunnerTests.TreeHash(r.RecordFolder) == before);
    }

    private static async Task RecoveryAndBlocker(Check t, string dir)
    {
        using (var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2], 0))
        {
            var recovery = Directory.CreateDirectory(Path.Combine(r.Root, IpodTransaction.RecoveryFolder)).FullName;
            File.WriteAllText(Path.Combine(recovery, "journal"), "x");
            using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
            await TestPage.LoadAsync(page);
            t.True("page: an interrupted earlier sync is explained", page.Notices.Contains(IpodPageText.NeedsRecovery), string.Join(" | ", page.Notices));
        }
        using (var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2], 0))
        {
            File.WriteAllText(Path.Combine(r.Root, "iPod_Control", "iTunes", "OTGPlaylistInfo"), "x");
            var blocker = IpodSnapshot.Read(r.Root).Blocker;
            using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
            await TestPage.LoadAsync(page);
            t.True("page: a file Wheelhouse can't merge is explained", blocker is not null && page.Notices.Contains(blocker), string.Join(" | ", page.Notices));
        }
    }

    private static async Task NoIdentity(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 1);
        var access = new WrappedAccess(new IpodAccess(r.Records, r.Runner, _ => null, _ => TestModels.Classic, _ => null));
        var problem = access.Look(r.Root).IdentityProblem;
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("page: an iPod without an ID is explained", problem is not null && page.Notices.Contains(problem), string.Join(" | ", page.Notices));
        page.IsSelectedMode = true;
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        t.True("page: without an ID the choices are never saved", access.SaveChoicesCalls == 0 && !Directory.EnumerateFileSystemEntries(r.RecordFolder).Any());
        t.True("page: without an ID the preview is still planned", page.Plan is not null);
    }
}
