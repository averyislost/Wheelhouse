using System.Diagnostics;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod Review dialog's view model, and the page's Review button (fake iPod).</summary>
public static class IpodReviewTests
{
    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: Review dialog (fake iPod):");
        await Rows(t, dir);
        await PageIntegration(t, dir);
        await Big(t);
    }

    /// <summary>Songs 1–6 in the library, 7–12 not; two library songs look exactly like iPod song 7 (ambiguous).</summary>
    private static (IpodSyncRunnerTests.Rig Rig, IpodSyncPlan Plan, Track[] Twins) Setup(string dir)
    {
        var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var a = r.Scenario.Like(7, 300);
        var b = r.Scenario.Like(7, 301);
        r.Library.AddOrUpdateFromScan([a, b]);
        var twins = r.Library.Snapshot().Where(x => x.Path == a.Path || x.Path == b.Path).ToArray();
        var plan = IpodSyncPlanner.Plan(IpodSyncRunnerTests.Input(r, noRecord: true));
        return (r, plan, twins);
    }

    private static async Task Rows(Check t, string dir)
    {
        var (r, plan, twins) = Setup(dir);
        using var rig = r;
        var ambiguousPid = IpodSyncScenario.Pid(7);
        t.True("setup: the plan has an ambiguous review item", plan.Review.Any(x => x.OnIpod.DbTrackId == ambiguousPid && x.Candidates.Count == 2),
            string.Join(",", plan.Review.Select(x => x.Candidates.Count)));

        var vm = await IpodReviewViewModel.CreateAsync(plan.Review, new Dictionary<ulong, ReviewChoice>(), new Dictionary<ulong, long>(), r.Library);
        t.True("review: rows follow the plan's order and default to Keep", vm.Rows.Select(x => x.PersistentId).SequenceEqual(plan.Review.Select(x => x.OnIpod.DbTrackId))
            && vm.Rows.All(x => x.IsKeep && !x.IsRemove && !x.IsPaired));
        t.True("review: the summary counts the songs", vm.Summary == $"{plan.Review.Count} songs on your iPod aren't in your library. Keep them, remove them, or pair each with a library song.", vm.Summary);
        var ambiguous = vm.Rows.Single(x => x.PersistentId == ambiguousPid);
        var other = vm.Rows.First(x => x.PersistentId != ambiguousPid);
        t.True("review: reasons are plain", ambiguous.Reason == "2 possible matches in your library" && other.Reason == "Not in your library", ambiguous.Reason);
        t.True("review: a row shows the iPod song's tags", ambiguous.Title.Length > 0 && ambiguous.LengthText.Contains(':'));
        vm.SelectedRow = ambiguous;
        t.True("review: possible matches come first", vm.PairResults.Count == 2 && vm.PairResults.All(c => c.IsPossibleMatch && !c.IsTaken)
            && vm.PairResults.Select(c => c.Song.Id).Order().SequenceEqual(twins.Select(x => x.Id).Order()));

        vm.PairSearch = "nothing matches this at all";
        vm.PairSearch = "Someone";
        await vm.WhenSearchDoneAsync();
        t.True("review: search finds library songs, latest search wins", vm.PairResults.Count > 2 && vm.PairResults.Count <= 102
            && vm.PairResults.Skip(2).All(c => !c.IsPossibleMatch && c.Song.Artist == "Someone"), $"{vm.PairResults.Count} results");

        var x = vm.PairResults[0];
        vm.PairCommand.Execute(x);
        t.True("review: pairing sets the choice and the pair", vm.Choices[ambiguousPid] == ReviewChoice.PairWith && vm.Pairs[ambiguousPid] == x.Song.Id
            && ambiguous.IsPaired && !ambiguous.IsKeep && ambiguous.PairedLabel == "Paired with: " + IpodSyncPlanner.Label(x.Song), ambiguous.PairedLabel);
        vm.SelectedRow = other;
        vm.PairSearch = x.Song.Title;
        await vm.WhenSearchDoneAsync();
        var taken = vm.PairResults.FirstOrDefault(c => c.Song.Id == x.Song.Id);
        t.True("review: a song paired with another row is taken", taken is { IsTaken: true } && !vm.PairCommand.CanExecute(taken)
            && !vm.PairCommand.CanExecute(x with { IsTaken = false }));

        vm.SelectedRow = ambiguous;
        vm.ClearPairCommand.Execute(null);
        t.True("review: Unpair goes back to Keep", ambiguous.IsKeep && !ambiguous.IsPaired && !vm.Pairs.ContainsKey(ambiguousPid));
        vm.PairCommand.Execute(vm.PairResults.First(c => c.IsPossibleMatch));
        vm.RemoveAllCommand.Execute(null);
        t.True("review: Remove all", vm.Choices.Count == vm.Rows.Count && vm.Choices.Values.All(c => c == ReviewChoice.Remove) && vm.Pairs.Count == 0);
        vm.SelectedRow = ambiguous;
        vm.PairCommand.Execute(vm.PairResults.First(c => c.IsPossibleMatch));
        vm.KeepAllCommand.Execute(null);
        t.True("review: Keep all clears the pairs", vm.Choices.Values.All(c => c == ReviewChoice.Keep) && vm.Pairs.Count == 0 && vm.Rows.All(x => x.IsKeep));

        var choices = new Dictionary<ulong, ReviewChoice> { [other.PersistentId] = ReviewChoice.Remove, [ambiguousPid] = ReviewChoice.PairWith };
        var pairs = new Dictionary<ulong, long> { [ambiguousPid] = twins[1].Id };
        var again = await IpodReviewViewModel.CreateAsync(plan.Review, choices, pairs, r.Library);
        var a2 = again.Rows.Single(x => x.PersistentId == ambiguousPid);
        t.True("review: earlier choices and pairs are restored", again.Rows.Single(x => x.PersistentId == other.PersistentId).IsRemove
            && a2.IsPaired && again.Pairs[ambiguousPid] == twins[1].Id && a2.PairedLabel == "Paired with: " + IpodSyncPlanner.Label(twins[1]));

        // An iPod song paired earlier drops out of Review, but its library song is still taken.
        var earlier = new Dictionary<ulong, ReviewChoice> { [0xBEEF] = ReviewChoice.PairWith };
        var earlierPairs = new Dictionary<ulong, long> { [0xBEEF] = twins[0].Id };
        var third = await IpodReviewViewModel.CreateAsync(plan.Review, earlier, earlierPairs, r.Library);
        third.SelectedRow = third.Rows.Single(x => x.PersistentId == ambiguousPid);
        var paired = third.PairResults.Single(c => c.Song.Id == twins[0].Id);
        t.True("review: a library song paired before this dialog is taken", paired.IsTaken && !third.PairCommand.CanExecute(paired)
            && !third.PairCommand.CanExecute(paired with { IsTaken = false }));
    }

    private static async Task PageIntegration(Check t, string dir)
    {
        var (r, _, _) = Setup(dir);
        using var rig = r;
        ulong pid = 0;
        var ui = new FakeUi
        {
            OnIpodReview = vm =>
            {
                pid = vm.Rows[0].PersistentId;
                vm.Rows[0].IsRemove = true;
                return false;
            },
        };
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), spy, ui: ui);
        await TestPage.LoadAsync(page);
        t.True("review: the page's Review button is on when there is something to review", page.ReviewCommand.CanExecute(null));
        var calls = spy.Calls;
        await page.ReviewAsync();
        await page.WhenIdleAsync();
        t.True("review: Cancel changes nothing and doesn't plan", spy.Calls == calls && spy.LastInput.ReviewChoices.Count == 0);
        var rows = 0;
        ui.OnIpodReview = vm =>
        {
            rows = vm.Rows.Count;
            vm.Rows[0].IsRemove = true;
            return true;
        };
        await page.ReviewAsync();
        await page.WhenIdleAsync();
        t.True("review: Done plans again with every row's choice", spy.Calls == calls + 1 && spy.LastInput.ReviewChoices.TryGetValue(pid, out var c)
            && c == ReviewChoice.Remove && rows > 1 && spy.LastInput.ReviewChoices.Count == rows
            && spy.LastInput.ReviewChoices.Values.Count(v => v == ReviewChoice.Keep) == rows - 1);
        t.True("review: a song set to Remove is in the Remove section", page.Plan!.Remove.Any(x => x.OnIpod.DbTrackId == pid)
            && page.Sections.Single(s => s.Kind == IpodPreviewKind.Remove).Lines.Any(l => l.Key == IpodSyncPlanner.RemoveKey(pid)));
    }

    private static async Task Big(Check t)
    {
        var items = Enumerable.Range(1, 4000).Select(i => new IpodReviewItem(new IpodTrack
        {
            DbTrackId = (ulong)i, LengthMs = 180_000,
            Strings = new Dictionary<int, string> { [MhodType.Title] = $"Song {i}", [MhodType.Artist] = "Made Up", [MhodType.Album] = "Album" },
        }, [])).ToList();
        using var library = new Wheelhouse.Core.Library.MusicLibrary(null);
        // Start from a dedicated (non-pool) thread: a pool thread could be reused for the background work,
        // which would make "built off the calling thread" fail by chance.
        var caller = 0;
        long returnedAt = 0;
        Task<IpodReviewViewModel> create = null!;
        var sw = Stopwatch.StartNew();
        var starter = new Thread(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            create = IpodReviewViewModel.CreateAsync(items, new Dictionary<ulong, ReviewChoice>(), new Dictionary<ulong, long>(), library);
            returnedAt = sw.ElapsedMilliseconds;
        });
        starter.Start();
        starter.Join();
        var vm = await create;
        t.Timed("review: 4,000 rows are built", sw.ElapsedMilliseconds, 1000);
        t.True("review: the rows were built off the calling thread", vm.Rows.Count == 4000 && vm.BuiltOnThread != caller, $"returned after {returnedAt} ms");
    }
}
