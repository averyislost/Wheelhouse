using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page's live preview: re-planning (latest wins), sections, unticks and the capacity bar (fake iPod).</summary>
public static class IpodPagePreviewTests
{
    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: live preview (fake iPod):");
        await AfterLoadAndUnticks(t, dir);
        await LatestWins(t, dir);
        await NotFitting(t, dir);
        await MassGone(t, dir);
        await Inactive(t, dir);
        await LibraryBurst(t, dir);
        await PlannerError(t, dir);
    }

    private static async Task PlannerError(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        t.True("preview: a good plan can be synced", page.CanSync && page.PlanInput is not null);

        page.EjectWhenDone = true;
        await page.WhenIdleAsync();
        t.True("preview: Eject when done re-plans so the input carries it", spy.LastInput.EjectWhenDone == true && page.PlanInput?.EjectWhenDone == true);

        var old = page.Plan;
        spy.ThrowOnCall = spy.Calls + 1;
        var line = page.SongLines(IpodPreviewKind.Add)[0];
        page.TickOverview(line, false);
        await page.WhenIdleAsync();
        t.True("preview: a planner error is explained plainly", page.Notices.Contains("Wheelhouse couldn't work out the preview (a made-up planner failure)."),
            string.Join(" | ", page.Notices));
        t.True("preview: after a planner error the old plan stays on screen but can't be synced", ReferenceEquals(page.Plan, old)
            && !page.CanSync && page.PlanInput is null && !page.IsPlanning);
        page.TickOverview(line, true);
        await page.WhenIdleAsync();
        t.True("preview: the next good plan clears the error and can be synced", page.CanSync && page.PlanInput is not null
            && !page.Notices.Any(n => n.StartsWith("Wheelhouse couldn't work out the preview")));
    }

    private static async Task AfterLoadAndUnticks(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        var add = page.Line(IpodPreviewKind.Add);
        var review = page.Line(IpodPreviewKind.Review);
        t.True("preview: after load there is a plan", page.Plan is not null && !page.IsPlanning && spy.Calls == 1, $"{spy.Calls} plans");
        t.True("preview: Add lists the 3 new songs", add is { Tickable: 3, Ticked: true, Title: "Add 3 songs" }
            && add.Leaves().All(l => l is { Ticked: true, Tickable: 1, SizeText.Length: > 0 }), add?.Title);
        t.Equal("preview: the summary says it in one line", "Next sync: add 3, change 5 playlists", page.PreviewSummary);
        t.True("preview: Review lists the 6 iPod songs not in the library", review is { Tickable: 0 } && review.Leaves().Count() == 6);
        var input = spy.LastInput;
        var expected = IpodCapacity.From(input.Ipod.CapacityBytes, input.Ipod.FreeBytes, IpodCapacity.MusicBytes(input.Ipod.Database), page.Plan);
        t.True("preview: the capacity bar matches IpodCapacity.From", page.Capacity == expected && page.MusicLabel == expected.MusicLabel
            && page.OtherLabel == expected.OtherLabel && page.ThisSyncLabel == expected.ThisSyncLabel && page.FreeLabel == expected.FreeLabel
            && page.MusicShare == expected.Shares().Music && !page.DoesNotFit && page.NeedsMoreLabel is null, page.ThisSyncLabel);
        t.True("preview: the plan input carries the page's choices", input.Mode == IpodSyncMode.EntireLibrary && input.Selection is not null
            && input.EjectWhenDone == false && input.Unticked.Count == 0 && input.Ticked.Count == 0);

        var shareBefore = page.ThisSyncShare;
        var song = add!.Leaves().First();
        var key = song.Key!;
        page.TickOverview(song, false);
        t.True("preview: a tick shows at once, also on the lines above, and the summary waits for the new plan", song.Ticked == false
            && add.Ticked is null);
        await page.WhenIdleAsync();
        var newAdd = page.Line(IpodPreviewKind.Add)!;
        t.True("preview: unticking an add leaves it out of the next plan", page.Plan!.Add.Single(a => a.Item.Key == key).Item.Unticked
            && spy.LastInput.Unticked.SetEquals([key]));
        t.True("preview: the Add title counts the ticked songs", newAdd.Title == "Add 2 of 3 songs" && newAdd.Ticked is null && page.PreviewSummary == "Next sync: add 2, change 5 playlists", newAdd.Title);
        t.True("preview: This sync shrinks", page.ThisSyncShare < shareBefore, $"{page.ThisSyncShare} vs {shareBefore}");
        var calls = spy.Calls;
        page.TickOverview(newAdd, false);
        await page.WhenIdleAsync();
        var addKeys = page.Plan!.Add.Select(a => a.Item.Key).ToList();
        t.True("preview: Untick all plans once with every add key unticked", spy.Calls == calls + 1 && addKeys.Count == 3
            && addKeys.All(spy.LastInput.Unticked.Contains) && page.Plan.Add.All(a => a.Item.Unticked), $"{spy.Calls - calls} plans");
        page.TickOverview(page.Line(IpodPreviewKind.Add)!, true);
        await page.WhenIdleAsync();
        t.True("preview: Tick all clears them in one plan", spy.Calls == calls + 2 && !addKeys.Any(spy.LastInput.Unticked.Contains)
            && page.Line(IpodPreviewKind.Add)!.Title == "Add 3 songs");
    }

    private static async Task LatestWins(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        var applied = new List<IpodSyncPlan?>();
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IpodPageViewModel.Plan)) lock (applied) applied.Add(page.Plan);
        };
        var lines = page.SongLines(IpodPreviewKind.Add);
        spy.HoldCall = spy.Calls + 1;
        page.TickOverview(lines[0], false);                                    // plan 2 waits on the gate
        SpinWait.SpinUntil(() => spy.Calls == spy.HoldCall, 5000);
        page.TickOverview(lines[1], false);                                    // plan 3 runs and is shown
        SpinWait.SpinUntil(() => spy.Finished == spy.HoldCall, 5000);
        spy.Gate.Set();
        await page.WhenIdleAsync();
        var held = spy.PlanOf(spy.HoldCall);
        var latest = spy.PlanOf(spy.HoldCall + 1);
        t.True("preview: the held plan finished last", spy.Finished == spy.HoldCall + 1 && spy.Calls == spy.HoldCall + 1, $"{spy.Finished} plans");
        t.True("preview: only the latest plan is shown", ReferenceEquals(page.Plan, latest) && !applied.Any(p => ReferenceEquals(p, held))
            && applied.Count == 1 && page.Plan.Add.Count(a => a.Item.Unticked) == 2);
    }

    private static async Task NotFitting(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, [])) { ChangeLook = l => WrappedAccess.WithFree(l, 10L * 1024 * 1024) };
        using var page = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("preview: a plan that doesn't fit turns the bar red", page.DoesNotFit && page.NeedsMoreLabel is { } n
            && n.StartsWith("Needs ") && n.EndsWith(" more") && page.FreeShare >= 0, page.NeedsMoreLabel);
        var (m, o, s, f) = (page.MusicShare, page.OtherShare, page.ThisSyncShare, page.FreeShare);
        t.True("preview: the bar's shares stay between 0 and 1", new[] { m, o, s, f }.All(x => x is >= 0 and <= 1) && m + o + s + f <= 1.0000001);
    }

    private static async Task MassGone(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        t.True("setup sync succeeds", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        r.Library.Remove(r.Library.Snapshot().Select(x => x.Id).ToList());

        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        var remove = page.Line(IpodPreviewKind.Remove);
        t.True("preview: when most songs left the library the warning is shown", page.Plan?.Warning is { } w && page.Notices.Contains(w));
        t.True("preview: the held-back removals are not ticked", remove is { Tickable: 12, Ticked: false });
        var key = remove!.Leaves().First().Key!;
        page.TickOverview(remove.Leaves().First(), true);
        await page.WhenIdleAsync();
        var line = page.SongLines(IpodPreviewKind.Remove).Single(l => l.Key == key);
        t.True("preview: ticking a held-back removal puts it in Ticked", spy.LastInput.Ticked.SetEquals([key]) && !spy.LastInput.Unticked.Contains(key)
            && line.Ticked == true && !page.Plan!.Remove.Single(x => x.Item.Key == key).Item.Unticked);
        page.TickOverview(line, false);
        await page.WhenIdleAsync();
        t.True("preview: unticking it again moves it back to Unticked", spy.LastInput.Unticked.SetEquals([key]) && spy.LastInput.Ticked.Count == 0
            && page.SongLines(IpodPreviewKind.Remove).Single(l => l.Key == key).Ticked == false);
    }

    private static async Task Inactive(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, active: false);
        await TestPage.LoadAsync(page);
        t.True("preview: an inactive page is read but not planned", spy.Calls == 0 && page.Plan is null && page.Name == "Fixture iPod"
            && page.Artists.Count > 0 && page.Capacity.Capacity > 0);
        page.Artists[0].IsTicked = true;
        page.IsSelectedMode = true;
        r.Library.Update([r.Songs[1].Id], x => x.Genre = "Changed While Hidden");
        await page.WhenIdleAsync();
        t.True("preview: changes while inactive don't plan", spy.Calls == 0);
        page.IsActive = true;
        await page.WhenIdleAsync();
        t.True("preview: becoming active plans exactly once", spy.Calls == 1 && page.Plan is not null && spy.LastInput.Mode == IpodSyncMode.Selected);
        page.IsActive = false;
        page.IsActive = true;
        await page.WhenIdleAsync();
        t.True("preview: becoming active again with nothing changed doesn't plan", spy.Calls == 1);
    }

    private static async Task LibraryBurst(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, debounce: TimeSpan.FromMilliseconds(50));
        await TestPage.LoadAsync(page);
        var calls = spy.Calls;
        var songs = Enumerable.Range(0, 5).Select(i => r.Scenario.File(400 + i)).ToList();
        foreach (var song in songs) r.Library.AddOrUpdateFromScan([song]);
        await page.WhenIdleAsync();
        t.True("preview: a burst of library changes plans once", calls == 1 && spy.Calls == calls + 1 && page.Plan!.Add.Count == 8,
            $"{spy.Calls - calls} plans");
        t.True("preview: new songs are in the Add line", page.Line(IpodPreviewKind.Add) is { Tickable: 8, Title: "Add 8 songs" });
    }
}
