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
        var line = Section(page, IpodPreviewKind.Add)!.Lines[0];
        line.IsTicked = false;
        await page.WhenIdleAsync();
        t.True("preview: a planner error is explained plainly", page.Notices.Contains("Wheelhouse couldn't work out the preview (a made-up planner failure)."),
            string.Join(" | ", page.Notices));
        t.True("preview: after a planner error the old plan stays on screen but can't be synced", ReferenceEquals(page.Plan, old)
            && !page.CanSync && page.PlanInput is null && !page.IsPlanning);
        line.IsTicked = true;
        await page.WhenIdleAsync();
        t.True("preview: the next good plan clears the error and can be synced", page.CanSync && page.PlanInput is not null
            && !page.Notices.Any(n => n.StartsWith("Wheelhouse couldn't work out the preview")));
    }

    private static IpodPreviewSectionViewModel? Section(IpodPageViewModel page, IpodPreviewKind kind) =>
        page.Sections.FirstOrDefault(s => s.Kind == kind);

    private static async Task AfterLoadAndUnticks(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy);
        await TestPage.LoadAsync(page);
        var add = Section(page, IpodPreviewKind.Add);
        var review = Section(page, IpodPreviewKind.Review);
        t.True("preview: after load there is a plan", page.Plan is not null && !page.IsPlanning && spy.Calls == 1, $"{spy.Calls} plans");
        t.True("preview: Add lists the 3 new songs", add is { CanUntick: true } && add.Lines.Count == 3 && add.Title.StartsWith("Add 3 songs (")
            && add.Lines.All(l => l.IsTicked && l.CanUntick && l.SizeText.Length > 0), add?.Title);
        t.True("preview: Review lists the 6 iPod songs not in the library", review is { IsReview: true, CanUntick: false } && review.Lines.Count == 6
            && review.Lines.All(l => !l.CanUntick));
        var input = spy.LastInput;
        var expected = IpodCapacity.From(input.Ipod.CapacityBytes, input.Ipod.FreeBytes, IpodCapacity.MusicBytes(input.Ipod.Database), page.Plan);
        t.True("preview: the capacity bar matches IpodCapacity.From", page.Capacity == expected && page.MusicLabel == expected.MusicLabel
            && page.OtherLabel == expected.OtherLabel && page.ThisSyncLabel == expected.ThisSyncLabel && page.FreeLabel == expected.FreeLabel
            && page.MusicShare == expected.Shares().Music && !page.DoesNotFit && page.NeedsMoreLabel is null, page.ThisSyncLabel);
        t.True("preview: the plan input carries the page's choices", input.Mode == IpodSyncMode.EntireLibrary && input.Selection is not null
            && input.EjectWhenDone == false && input.Unticked.Count == 0 && input.Ticked.Count == 0);

        add!.IsExpanded = true;
        var shareBefore = page.ThisSyncShare;
        var key = add.Lines[0].Key!;
        var sectionsBefore = page.Sections.ToList();
        var linesBefore = add.Lines;
        var titleChanged = false;
        add.PropertyChanged += (_, e) => titleChanged |= e.PropertyName == nameof(IpodPreviewSectionViewModel.Title);
        add.Lines[0].IsTicked = false;
        await page.WhenIdleAsync();
        var newAdd = Section(page, IpodPreviewKind.Add)!;
        t.True("preview: unticking an add leaves it out of the next plan", page.Plan!.Add.Single(a => a.Item.Key == key).Item.Unticked
            && spy.LastInput.Unticked.SetEquals([key]));
        t.True("preview: the Add title counts the ticked songs", newAdd.Title.StartsWith("Add 2 of 3 songs (") && titleChanged, newAdd.Title);
        t.True("preview: This sync shrinks", page.ThisSyncShare < shareBefore, $"{page.ThisSyncShare} vs {shareBefore}");
        t.True("preview: an open section stays open after a re-plan", newAdd.IsExpanded && !Section(page, IpodPreviewKind.Review)!.IsExpanded);
        t.True("preview: a tick updates the sections in place (same sections, same lines, so the list doesn't jump)",
            ReferenceEquals(newAdd, add) && ReferenceEquals(newAdd.Lines, linesBefore) && page.Sections.SequenceEqual(sectionsBefore)
            && !newAdd.Lines[0].IsTicked && newAdd.Lines.Skip(1).All(l => l.IsTicked));

        var calls = spy.Calls;
        newAdd.UntickAllCommand.Execute(null);
        await page.WhenIdleAsync();
        var addKeys = page.Plan!.Add.Select(a => a.Item.Key).ToList();
        t.True("preview: Untick all plans once with every add key unticked", spy.Calls == calls + 1 && addKeys.Count == 3
            && addKeys.All(spy.LastInput.Unticked.Contains) && page.Plan.Add.All(a => a.Item.Unticked), $"{spy.Calls - calls} plans");
        Section(page, IpodPreviewKind.Add)!.TickAllCommand.Execute(null);
        await page.WhenIdleAsync();
        t.True("preview: Tick all clears them in one plan", spy.Calls == calls + 2 && !addKeys.Any(spy.LastInput.Unticked.Contains)
            && Section(page, IpodPreviewKind.Add)!.Title.StartsWith("Add 3 songs ("));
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
        var lines = Section(page, IpodPreviewKind.Add)!.Lines;
        spy.HoldCall = spy.Calls + 1;
        lines[0].IsTicked = false;                                    // plan 2 waits on the gate
        SpinWait.SpinUntil(() => spy.Calls == spy.HoldCall, 5000);
        lines[1].IsTicked = false;                                    // plan 3 runs and is shown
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
        var remove = Section(page, IpodPreviewKind.Remove);
        t.True("preview: when most songs left the library the warning is shown", page.Plan?.Warning is { } w && page.Notices.Contains(w));
        t.True("preview: the held-back removals are not ticked", remove is not null && remove.Lines.Count == 12 && remove.Lines.All(l => !l.IsTicked && l.CanUntick));
        var key = remove!.Lines[0].Key!;
        remove.Lines[0].IsTicked = true;
        await page.WhenIdleAsync();
        var line = Section(page, IpodPreviewKind.Remove)!.Lines.Single(l => l.Key == key);
        t.True("preview: ticking a held-back removal puts it in Ticked", spy.LastInput.Ticked.SetEquals([key]) && !spy.LastInput.Unticked.Contains(key)
            && line.IsTicked && !page.Plan!.Remove.Single(x => x.Item.Key == key).Item.Unticked);
        line.IsTicked = false;
        await page.WhenIdleAsync();
        t.True("preview: unticking it again moves it back to Unticked", spy.LastInput.Unticked.SetEquals([key]) && spy.LastInput.Ticked.Count == 0
            && !Section(page, IpodPreviewKind.Remove)!.Lines.Single(l => l.Key == key).IsTicked);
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
        var add = Section(page, IpodPreviewKind.Add)!;
        var oldLines = add.Lines;
        var songs = Enumerable.Range(0, 5).Select(i => r.Scenario.File(400 + i)).ToList();
        foreach (var song in songs) r.Library.AddOrUpdateFromScan([song]);
        await page.WhenIdleAsync();
        t.True("preview: a burst of library changes plans once", calls == 1 && spy.Calls == calls + 1 && page.Plan!.Add.Count == 8,
            $"{spy.Calls - calls} plans");
        var expectedKinds = IpodPreview.Sections(page.Plan!).Select(s => s.Kind).ToList();
        t.True("preview: new songs give the same Add section a new list, in the planner's order",
            ReferenceEquals(Section(page, IpodPreviewKind.Add), add) && !ReferenceEquals(add.Lines, oldLines) && add.Lines.Count == 8
            && page.Sections.Select(s => s.Kind).SequenceEqual(expectedKinds), string.Join(",", page.Sections.Select(s => s.Kind)));
    }
}
