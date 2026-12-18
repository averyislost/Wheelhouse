using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page's Sync, Stop, progress, result, the "Stage 3 must do" rules and Eject (fake iPod).</summary>
public static class IpodPageSyncTests
{
    /// <summary>As the real runner words it (IpodWriterLock's message plus "Nothing was changed.").</summary>
    private const string LockBusy = "Already syncing this iPod in another Wheelhouse window. Nothing was changed.";

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: sync (fake iPod):");
        await RealFlow(t, dir);
        await DoesNotFit(t, dir);
        await BigRemoval(t, dir);
        await ChangedSincePreview(t, dir);
        await NeedsStartFresh(t, dir);
        await ProblemsAfterSuccess(t, dir);
        await Stop(t, dir);
        await LockBusyAndCatchUp(t, dir);
        await Unplugged(t, dir);
        await Progress(t, dir);
        await EjectWhenDone(t, dir);
        await InputIsPlanInput(t, dir);
        await Throws(t, dir);
        await UpdatedBut(t, dir);
        await EditsDuringSync(t, dir);
        await EjectTurnedOffDuringSync(t, dir);
        await EjectStoppedByNewerLoad(t, dir);
        await EjectChangeDuringSyncKept(t, dir);
        await PreviewChanges(t, dir);
        await DisposedWhileOpen(t, dir);
        await SecondSync(t, dir);
        await DisposeDuringSync(t, dir);
        await FailureAfterChangeReloads(t, dir);
        await SyncOffWhileEjecting(t, dir);
        await ResultIsProblem(t, dir);
    }

    /// <summary>The result line is marked as a problem (shown in the error colour) for failures and "updated, but…",
    /// not for a plain success, and the mark is cleared as soon as a new sync starts.</summary>
    private static async Task ResultIsProblem(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);

        async Task<bool> SyncWith(Func<IpodSyncResult> result)
        {
            runner.Next.Enqueue((_, _, _) => result());
            await page.SyncAsync();
            await page.WhenIdleAsync();
            return page.ResultIsProblem;
        }

        t.True("result: a plain success isn't a problem", !await SyncWith(() => Ok()) && page.ResultText is not null);
        var onSync = page.ShowsResult;
        page.ShowsContents = true;
        t.True("result: a sync's is on both tabs (the Sync button is above them)", onSync && page.ShowsResult);
        page.ShowsContents = false;
        t.True("result: \"updated, but…\" is a problem", await SyncWith(() => new IpodSyncResult(true,
            "Your iPod was updated, but Wheelhouse hit a problem afterwards (made up).", 1, 0, 0, [], null, null)));
        t.True("result: a sync that didn't happen is a problem", await SyncWith(() => new IpodSyncResult(false,
            "The sync was cancelled. Nothing was changed.", 0, 0, 0, [], null, null)));

        var gate = new ManualResetEventSlim(false);
        var seenWhileSyncing = true;
        runner.Next.Enqueue((_, _, _) => { gate.Wait(TimeSpan.FromSeconds(30)); return Ok(); });
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => page.IsSyncing, 5000);
        seenWhileSyncing = page.ResultIsProblem;
        gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("result: a new sync clears the mark, and a success leaves it off", !seenWhileSyncing && !page.ResultIsProblem);

        t.True("result: a runner that throws is a problem", await SyncWith(() => throw new InvalidOperationException("made up")));
        await FailedIsNarrowerThanAProblem(t, SyncWith, page);
        t.True("result: a damaged record is a problem", await SyncWith(() => new IpodSyncResult(false,
            "Wheelhouse's notes about this iPod are damaged. Press Start fresh, then Sync. Nothing was changed.", 0, 0, 0, [], null, null,
            NeedsStartFresh: true)));
        t.True("failed: a damaged record failed", page.LastSyncFailed);
    }

    private static async Task FailedIsNarrowerThanAProblem(Check t, Func<Func<IpodSyncResult>, Task<bool>> SyncWith, IpodPageViewModel page)
    {
        // "Failed" (the taskbar's red) is narrower than "a problem": only a sync that didn't happen, or crashed.
        await SyncWith(() => Ok());
        t.True("failed: a plain success didn't fail", !page.LastSyncFailed);
        await SyncWith(() => new IpodSyncResult(true, "Your iPod was updated, but Wheelhouse hit a problem afterwards (made up).", 1, 0, 0, [], null, null));
        t.True("failed: \"updated, but…\" is a problem but didn't fail", page.ResultIsProblem && !page.LastSyncFailed);
        await SyncWith(() => new IpodSyncResult(false, "The sync was cancelled. Nothing was changed.", 0, 0, 0, [], null, null));
        t.True("failed: a sync that didn't happen failed", page.LastSyncFailed);
        await SyncWith(() => throw new InvalidOperationException("made up"));
        t.True("failed: a runner that throws failed", page.LastSyncFailed);
    }

    /// <summary>Sync stays off while an eject runs, and after one that worked (the drive is going away).</summary>
    private static async Task SyncOffWhileEjecting(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        var gate = new ManualResetEventSlim(false);
        string? answer = null;
        var access = new IpodAccess(r.Records, runner, _ => new Wheelhouse.IPod.Device.IpodGuid(IpodSyncRunnerTests.GuidHex, "test", Wheelhouse.IPod.Device.GuidCheck.Unchecked),
            _ => TestModels.Classic, _ => { gate.Wait(TimeSpan.FromSeconds(30)); return answer; });
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("eject: Sync is on before ejecting", page.CanSync);
        var eject = page.EjectAsync();
        SpinWait.SpinUntil(() => page.IsEjecting, 5000);
        t.True("eject: Sync is off while the eject runs, and says why", !page.CanSync && page.SyncOffReason == IpodPageText.Ejecting);
        await page.SyncAsync();
        t.True("eject: pressing Sync during an eject does nothing", runner.Calls.Count == 0);
        answer = "The iPod is busy.";
        gate.Set();
        await eject;
        t.True("eject: after a failed eject Sync is available again", page.CanSync && !page.IsEjected);

        gate.Reset();
        answer = null;
        var again = page.EjectAsync();
        gate.Set();
        await again;
        t.True("eject: after a good eject Sync stays off", page.IsEjected && !page.CanSync && page.SyncOffReason == IpodPageText.Ejected);
        await page.SyncAsync();
        t.True("eject: pressing Sync after an eject does nothing", runner.Calls.Count == 0);
    }

    private static async Task UpdatedBut(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        const string but = "Your iPod was updated, but Wheelhouse hit a problem afterwards (made up). Its notes about the iPod may be out of date.";
        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(true, but, 1, 0, 0, ["Another problem."], null, null));
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: an \"updated, but…\" message is shown, not hidden by the result line", page.Problems.SequenceEqual([but, "Another problem."])
            && page.ResultText is { } text && text.StartsWith("Last sync: Added 1, updated 0, removed 0. Synced "), string.Join(" | ", page.Problems));
        runner.Next.Enqueue((_, _, _) => Ok());
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: the normal success message isn't repeated as a problem", page.Problems.Count == 0);
    }

    /// <summary>Unticks, "Untick all" and Review are ignored while a sync runs (the sync clears them when it ends).</summary>
    private static async Task EditsDuringSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        var reviews = 0;
        var ui = new FakeUi { OnIpodReview = _ => { reviews++; return true; } };
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), spy, ui: ui);
        await TestPage.LoadAsync(page);
        var add = page.Line(IpodPreviewKind.Add)!;
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        var took = page.TickOverview(add.Leaves().First(), false) || page.TickOverview(add, false);
        await page.ReviewAsync();
        t.True("sync: preview ticks can't change during a sync", !took && add.Ticked == true && reviews == 0
            && !page.ReviewCommand.CanExecute(null));
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("sync: after the sync nothing was unticked", spy.LastInput.Unticked.Count == 0
            && page.SongLines(IpodPreviewKind.Add).All(l => l.Ticked == true));
    }

    private static async Task EjectTurnedOffDuringSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ejects = new List<string>();
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        using var page = TestPage.For(r, TestAccess.For(r, runner, ejects), new PlanSpy());
        await TestPage.LoadAsync(page);
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        page.EjectWhenDone = false;
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("eject: turning Eject when done off during the sync is respected", ejects.Count == 0);
    }

    /// <summary>After Start fresh no choices are saved until the sync; a change made during that sync must still win.</summary>
    private static async Task EjectChangeDuringSyncKept(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ejects = new List<string>();
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        var access = TestAccess.For(r, runner, ejects);
        access.SaveChoices(IpodSyncRunnerTests.Identity, IpodSyncMode.EntireLibrary, new IpodSelection(), false);
        foreach (var f in Directory.GetFiles(r.RecordFolder)) File.WriteAllText(f, "not json {{{");
        // The scripted runner holds the sync on its gate, then does the real sync.
        runner.Next.Enqueue((input, progress, ct) => r.Runner.Run(r.Root, runner.Plans[^1], input, progress, ct, runner.Calls[^1].StartFresh));
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        page.StartFreshCommand.Execute(null);
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        page.EjectWhenDone = false;
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        var saved = r.Records.Load(IpodSyncRunnerTests.Identity);
        t.True("sync: turning Eject when done off during a sync after Start fresh is kept, on screen and in the record",
            ejects.Count == 0 && !page.EjectWhenDone && saved is { EjectWhenDone: false } && saved.LastSyncedUtc is not null,
            $"screen {page.EjectWhenDone}, record {saved?.EjectWhenDone}");
    }

    private static async Task EjectStoppedByNewerLoad(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ejects = new List<string>();
        var runner = new ScriptedRunner();
        var access = new WrappedAccess(TestAccess.For(r, runner, ejects));
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        var first = new ManualResetEventSlim(false);
        var second = new ManualResetEventSlim(false);
        var looks = 0;
        access.ChangeLook = l =>
        {
            var n = Interlocked.Increment(ref looks);
            (n == 1 ? first : second).Wait(TimeSpan.FromSeconds(30));
            return l;
        };
        runner.Next.Enqueue((_, _, _) => Ok());
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => Volatile.Read(ref looks) == 1, 5000);
        _ = page.LoadAsync();                      // a newer load (the iPod changed again, say)
        SpinWait.SpinUntil(() => Volatile.Read(ref looks) == 2, 5000);
        first.Set();
        var done = await Task.WhenAny(sync, Task.Delay(5000)) == sync;
        t.True("eject: an eject stopped by a newer load says so plainly", done && ejects.Count == 0
            && page.ResultText is { } text && text.EndsWith(IpodPageText.EjectSkipped), page.ResultText);
        second.Set();
        await page.WhenIdleAsync();
    }

    private static async Task PreviewChanges(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        t.True("setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        r.Library.Remove(r.Library.Snapshot().Select(x => x.Id).ToList());
        var runner = new ScriptedRunner();
        var ui = new FakeUi();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        page.TickOverview(page.Line(IpodPreviewKind.Remove)!, true);
        await page.WhenIdleAsync();
        ui.OnIpodOverview = overview =>
        {
            overview.SyncNowCommand.Execute(null);
            // A new plan lands between the click and the sync.
            var old = page.Plan;
            page.TickOverview(page.SongLines(IpodPreviewKind.Remove)[0], false);
            SpinWait.SpinUntil(() => !ReferenceEquals(page.Plan, old) && !page.IsPlanning, 5000);
        };
        await page.SyncAsync();
        t.True("sync: a preview that changed after Sync now isn't synced", runner.Calls.Count == 0
            && page.ResultText == IpodPageText.PreviewChanged, page.ResultText);
    }

    /// <summary>An unplug can close the page while the overview is open: the window closes and nothing syncs.</summary>
    private static async Task DisposedWhileOpen(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        t.True("setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        r.Library.Remove(r.Library.Snapshot().Select(x => x.Id).ToList());
        var runner = new ScriptedRunner();
        var ui = new FakeUi();
        var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        page.TickOverview(page.Line(IpodPreviewKind.Remove)!, true);
        await page.WhenIdleAsync();
        var closed = 0;
        ui.OnIpodOverview = overview =>
        {
            overview.Closed += (_, _) => closed++;
            page.Dispose();
            overview.SyncNowCommand.Execute(null);
        };
        await page.SyncAsync();
        await Task.Delay(100);
        t.True("sync: a page closed while the overview was open closes it and doesn't sync", ui.Overviews.Count == 1 && closed == 1
            && runner.Calls.Count == 0 && !page.IsSyncing && !page.CanSync);
    }

    private static async Task SecondSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        var second = page.SyncAsync();
        t.True("sync: a second Sync while one runs does nothing", second.IsCompleted && runner.Calls.Count == 1);
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("sync: …and only one sync ran", runner.Calls.Count == 1);
    }

    private static async Task DisposeDuringSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        var access = new WrappedAccess(TestAccess.For(r, runner, []));
        var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        var finished = 0;
        page.Finished += (_, _) => finished++;
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        page.MarkUnplugged();
        page.Dispose();
        var done = await Task.WhenAny(sync, Task.Delay(5000)) == sync;
        t.True("sync: closing the page during a sync stops it at a safe point", done && runner.Cancelled.SequenceEqual([true]));
        t.True("sync: a closed page doesn't raise Finished", finished == 0);
    }

    /// <summary>A failure that may have changed the iPod reads it again, so the old plan can't be synced twice.</summary>
    private static async Task FailureAfterChangeReloads(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        var access = new WrappedAccess(TestAccess.For(r, runner, []));
        var looks = 0;
        access.ChangeLook = l => { Interlocked.Increment(ref looks); return l; };
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        const string stopped = "The sync stopped: something went wrong part way.";
        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, stopped, 0, 0, 0, [], null, null));
        var before = looks;
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: a failure that may have changed the iPod reads it again", looks == before + 1 && page.ResultText == stopped
            && page.CanSync, $"{looks - before} looks");
        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, LockBusy, 0, 0, 0, [], null, null));
        before = looks;
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: a failure that changed nothing doesn't read it again", looks == before, $"{looks - before} looks");
    }

    private static IpodSyncResult Ok(params string[] problems) => new(true, "Synced: 1 added, 2 updated, 0 removed.", 1, 2, 0, problems, null, null);

    private static async Task RealFlow(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ui = new FakeUi { OnIpodReview = vm => { vm.KeepAllCommand.Execute(null); return true; } };
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, ui: ui);
        await TestPage.LoadAsync(page);
        await page.ReviewAsync();
        await page.WhenIdleAsync();
        var addKey = page.Plan!.Add[0].Item.Key;
        t.True("sync: Review choices reach the plan", spy.LastInput.ReviewChoices.Count == 6 && page.CanSync);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: the real runner syncs and the result line says what happened", page.ResultText is { } text
            && text.StartsWith("Last sync: Added 3, updated ") && text.Contains(", removed 0. Synced "), page.ResultText);
        var record = r.Records.Load(IpodSyncRunnerTests.Identity);
        t.True("sync: the record was written with links", record is { Songs.Count: > 0 } && record.LastSyncedUtc is not null);
        t.True("sync: the header shows the sync", page.SyncedTag.StartsWith("Synced ") && page.IsSyncedBefore, page.SyncedTag);
        t.True("sync: afterwards the next plan has no adds and no unticks", page.Plan is { Add.Count: 0 } && spy.LastInput.Unticked.Count == 0
            && spy.LastInput.ReviewChoices.Count == 0 && !page.IsSyncing && page.CanSync && addKey.Length > 0);
    }

    private static async Task DoesNotFit(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        var access = new WrappedAccess(TestAccess.For(r, runner, [])) { ChangeLook = l => WrappedAccess.WithFree(l, 10L * 1024 * 1024) };
        string? reason = null;
        var ui = new FakeUi { OnIpodOverview = o =>
        {
            reason = o.SyncOffReason;
            o.SyncNowCommand.Execute(null);
        } };
        using var page = TestPage.For(r, access, new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        t.True("sync: a plan that doesn't fit can't be synced", !page.CanSync && page.SyncCommand.CanExecute(null)
            && page.SyncOffReason is { } why && why.StartsWith("Not enough space: this sync needs"), page.SyncOffReason);
        await page.SyncAsync();
        var shown = ui.Overviews.SingleOrDefault();
        t.True("sync: the overview opens anyway, says how much is missing, and Sync now is off", shown is { Accepted: null }
            && reason is { } text && text.StartsWith("Not enough space: this sync needs") && runner.Calls.Count == 0, reason);
    }

    private static async Task BigRemoval(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        t.True("setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        r.Library.Remove(r.Library.Snapshot().Select(x => x.Id).ToList());

        var runner = new ScriptedRunner();
        var ui = new FakeUi { OnIpodOverview = _ => { } };
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        page.TickOverview(page.Line(IpodPreviewKind.Remove)!, true);
        await page.WhenIdleAsync();
        var labels = page.Plan!.Remove.Where(x => !x.Item.Unticked).Select(x => x.Item.Label).ToList();
        t.True("setup: 12 ticked removals make a big removal", page.Plan.IsBigRemoval && labels.Count == 12 && page.CanSync);
        await page.SyncAsync();
        t.True("sync: the overview warns about a big removal", ui.Overviews.Count == 1
            && ui.Overviews[0].Warnings[0] == "This sync removes 12 songs from your iPod. Open the Remove line to check them first.");
        t.True("sync: Cancel doesn't sync and says nothing", runner.Calls.Count == 0 && page.ResultText is null && !page.IsSyncing);
        ui.OnIpodOverview = null;
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: Sync now syncs once", runner.Calls.Count == 1 && ui.Overviews.Count == 2);
    }

    private static async Task ChangedSincePreview(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        var access = new WrappedAccess(TestAccess.For(r, runner, []));
        var looks = 0;
        var lookGate = new ManualResetEventSlim(true);
        access.ChangeLook = l => { Interlocked.Increment(ref looks); lookGate.Wait(TimeSpan.FromSeconds(30)); return l; };
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        var newPlan = page.Plan! with { Add = [.. page.Plan!.Add, page.Plan.Add[0]] };
        const string changed = "Your iPod changed since the preview. Nothing was changed. The preview has been refreshed.";
        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, changed, 0, 0, 0, [], null, newPlan));
        var before = looks;
        lookGate.Reset();
        await page.SyncAsync();
        t.True("sync: a changed iPod shows the runner's message and the new plan straight away", page.ResultText == changed
            && ReferenceEquals(page.Plan, newPlan) && page.SongLines(IpodPreviewKind.Add).Count == 4, page.ResultText);
        t.True("sync: Sync stays off while the iPod is read again", page.IsLoading && !page.CanSync);
        lookGate.Set();
        await page.WhenIdleAsync();
        t.True("sync: afterwards the iPod was read again and Sync is back on", looks == before + 1 && page.CanSync && !ReferenceEquals(page.Plan, newPlan),
            $"{looks - before} looks");
    }

    private static async Task NeedsStartFresh(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        const string damaged = "Wheelhouse's notes about this iPod are damaged. Press Start fresh, then Sync. Nothing was changed.";
        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, damaged, 0, 0, 0, [], null, null, NeedsStartFresh: true));
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), spy);
        await TestPage.LoadAsync(page);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: a damaged record offers Start fresh and turns Sync off", page.ResultText == damaged && page.CanStartFresh
            && page.RecordDamaged && !page.CanSync, page.ResultText);
        page.StartFreshCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("sync: after Start fresh the plan ignores the record", spy.LastInput.Record is null && page.CanSync);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: the sync after Start fresh tells the runner", runner.Calls.Count == 2 && runner.Calls[1].StartFresh);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: the sync after that doesn't", runner.Calls.Count == 3 && !runner.Calls[2].StartFresh);
    }

    private static async Task ProblemsAfterSuccess(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        runner.Next.Enqueue((_, _, _) => Ok("First problem.", "Second problem."));
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: problems are shown even when the sync worked", page.Problems.SequenceEqual(["First problem.", "Second problem."])
            && page.ResultText is { } text && text.StartsWith("Last sync: Added 1, updated 2, removed 0. Synced "), page.ResultText);
    }

    private static async Task Stop(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), spy);
        await TestPage.LoadAsync(page);
        var seen = new List<string>();
        var stopping = false;
        page.PropertyChanged += (_, e) =>
        {
            lock (seen) seen.Add(e.PropertyName!);
            if (e.PropertyName == nameof(IpodPageViewModel.IsStopping) && page.IsStopping) stopping = true;
        };
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        t.True("sync: while syncing, Sync is off and Stop is on", page.IsSyncing && !page.CanSync && page.StopCommand.CanExecute(null)
            && !page.EjectCommand.CanExecute(null));
        var calls = spy.Calls;
        r.Library.Update([r.Songs[1].Id], x => x.Genre = "Changed During Sync");
        t.True("sync: a library change during a sync doesn't plan", spy.Calls == calls);
        page.StopCommand.Execute(null);
        t.True("sync: Stop says it is stopping", page.IsStopping && page.ProgressStep == IpodPageText.Stopping);
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("sync: the runner saw the cancel", runner.Cancelled.SequenceEqual([true]));
        t.True("sync: a sync stopped by the person isn't a failure (no red taskbar)", !page.LastSyncFailed);
        t.True("sync: a cancelled sync says so", page.ResultText == "The sync was cancelled. Nothing was changed." && !page.IsSyncing
            && !page.IsStopping && stopping, page.ResultText);
        t.True("sync: IsSyncing raised its change", seen.Contains(nameof(IpodPageViewModel.IsSyncing)));
        t.True("sync: after a cancelled sync the library change is planned", spy.Calls == calls + 1
            && spy.LastInput.Library.Any(x => x.Genre == "Changed During Sync") && page.CanSync, $"{spy.Calls - calls} plans");
    }

    private static async Task LockBusyAndCatchUp(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner { Gate = new ManualResetEventSlim(false) };
        runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, LockBusy, 0, 0, 0, [], null, null));
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), spy);
        await TestPage.LoadAsync(page);
        var sync = page.SyncAsync();
        SpinWait.SpinUntil(() => runner.Calls.Count == 1, 5000);
        var calls = spy.Calls;
        r.Library.Update([r.Songs[2].Id], x => x.Genre = "Changed During Failed Sync");
        runner.Gate.Set();
        await sync;
        await page.WhenIdleAsync();
        t.True("sync: another window syncing is shown as it is", page.ResultText == LockBusy, page.ResultText);
        t.True("sync: after a failed sync the library change is planned", spy.Calls == calls + 1
            && spy.LastInput.Library.Any(x => x.Genre == "Changed During Failed Sync") && page.CanSync, $"{spy.Calls - calls} plans");
    }

    private static async Task Unplugged(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        runner.Next.Enqueue((_, _, _) =>
        {
            Directory.Delete(r.Root, true);
            page.MarkUnplugged();   // as MainViewModel does when the drive leaves during a sync
            return new IpodSyncResult(false, "The sync stopped: the device is not ready. Nothing was changed.", 0, 0, 0, [], null, null);
        });
        await TestPage.LoadAsync(page);
        var finished = 0;
        page.Finished += (_, _) => finished++;
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: an iPod unplugged during the sync is explained", page.ResultText == IpodPageText.Unplugged, page.ResultText);
        t.True("sync: a sync that ends unplugged raises Finished", page.IsUnplugged && finished == 1);
    }

    private static async Task Progress(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ui = new FakeUi();
        var runner = new ScriptedRunner();
        var posts = -1;
        runner.Next.Enqueue((_, progress, _) =>
        {
            // The UI thread is "busy": posts wait in a queue, so reports pile up behind the first one.
            ui.QueuePosts = true;
            var before = ui.Posts;
            progress!.Report(new IpodSyncProgress("Copying songs", 1, 3, "One"));
            progress.Report(new IpodSyncProgress("Copying songs", 2, 3, "Two"));
            progress.Report(new IpodSyncProgress("Copying songs", 3, 3, "Three"));
            posts = ui.Posts - before;
            ui.RunQueuedPosts();
            return Ok();
        });
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        var songs = new List<string?>();
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IpodPageViewModel.ProgressSong)) lock (songs) songs.Add(page.ProgressSong);
        };
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: progress reaches the page", songs.LastOrDefault() == "Three" && page.ProgressStep == "Copying songs"
            && Math.Abs(page.ProgressValue - 1) < 1e-9 && !page.ProgressIsIndeterminate, string.Join(",", songs));
        t.True("sync: reports made while the UI is busy post only once (the latest wins)", posts == 1, $"{posts} posts");
    }

    private static async Task EjectWhenDone(Check t, string dir)
    {
        using (var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3))
        {
            var ejects = new List<string>();
            var runner = new ScriptedRunner();
            using var page = TestPage.For(r, TestAccess.For(r, runner, ejects), new PlanSpy());
            await TestPage.LoadAsync(page);
            page.EjectWhenDone = true;
            await page.WhenIdleAsync();
            var ejected = new List<string>();
            page.Ejected += (_, m) => ejected.Add(m);
            runner.Next.Enqueue((_, _, _) => new IpodSyncResult(false, LockBusy, 0, 0, 0, [], null, null));
            await page.SyncAsync();
            await page.WhenIdleAsync();
            t.True("eject: a failed sync doesn't eject", ejects.Count == 0 && ejected.Count == 0);
            await page.SyncAsync();
            await page.WhenIdleAsync();
            t.True("eject: Eject when done ejects once after a sync that worked", ejects.SequenceEqual([r.Root])
                && ejected.SequenceEqual([IpodPageText.Ejected]));
        }
        using (var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3))
        {
            var ejects = new List<string>();
            using var page = TestPage.For(r, TestAccess.For(r, new ScriptedRunner(), ejects, "Close it and try again."), new PlanSpy());
            await TestPage.LoadAsync(page);
            t.True("eject: Eject is on when idle", page.EjectCommand.CanExecute(null));
            await page.EjectAsync();
            t.True("eject: a failed eject says what to do", page.ResultText == "Wheelhouse couldn't eject the iPod. Close it and try again."
                && ejects.Count == 1, page.ResultText);
        }
    }

    private static async Task InputIsPlanInput(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        page.TickOverview(page.SongLines(IpodPreviewKind.Add)[0], false);
        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        var input = page.PlanInput!;
        var plan = page.Plan!;
        await page.SyncAsync();
        await page.WhenIdleAsync();
        var call = runner.Calls.Single().Input;
        t.True("sync: the runner gets exactly the plan and input on screen", ReferenceEquals(call, input) && ReferenceEquals(runner.Plans[0], plan)
            && call.Unticked.Count == 1 && call.EjectWhenDone == true && call.Mode == IpodSyncMode.EntireLibrary && call.Selection is not null
            && call.ReviewChoices.Count == 0);
    }

    private static async Task Throws(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        runner.Next.Enqueue((_, _, _) => throw new InvalidOperationException("a made-up runner failure"));
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("sync: a runner that throws is explained", page.ResultText == "The sync stopped: a made-up runner failure" && !page.IsSyncing
            && page.CanSync, page.ResultText);
    }
}
