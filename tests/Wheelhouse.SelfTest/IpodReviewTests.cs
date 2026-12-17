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
        Likely(t);
        await Marked(t, dir);
        await PairAll(t, dir);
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
        t.True("review: the summary counts the songs", vm.Summary == $"{plan.Review.Count} songs on your iPod aren't matched with your library. Keep them, remove them, or pair each with a library song.", vm.Summary);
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

        // The library song is already on the iPod as another song: the row says what pairing will do.
        var onIpod = new Dictionary<long, IpodTrack> { [twins[0].Id] = plan.Review[0].OnIpod };
        var kept = plan.Review.Select(x => x with { KeptBefore = x.OnIpod.DbTrackId == ambiguousPid }).ToList();
        var fourth = await IpodReviewViewModel.CreateAsync(kept, new Dictionary<ulong, ReviewChoice>(), new Dictionary<ulong, long>(), r.Library, onIpod);
        var row = fourth.SelectedRow = fourth.Rows.Single(x => x.PersistentId == ambiguousPid);
        t.True("review: a song kept earlier says so", row.Reason == "2 possible matches in your library · you chose to keep it", row.Reason);
        var there = fourth.PairResults.Single(c => c.Song.Id == twins[0].Id);
        t.True("review: a library song already on the iPod is marked and can be paired", there.IsOnIpod && fourth.PairCommand.CanExecute(there)
            && fourth.PairResults.Single(c => c.Song.Id == twins[1].Id) is { IsOnIpod: false });
        fourth.PairCommand.Execute(there);
        t.True("review: pairing with it says this copy is removed", row.PairedLabel == IpodPageText.ExtraCopyOf(IpodSyncPlanner.Label(twins[0])), row.PairedLabel);
        fourth.PairCommand.Execute(fourth.PairResults.Single(c => c.Song.Id == twins[1].Id));
        t.True("review: pairing with one that isn't there is an ordinary pair", row.PairedLabel == "Paired with: " + IpodSyncPlanner.Label(twins[1]), row.PairedLabel);
    }

    private static IpodTrack OnIpod(ulong pid, string title, string artist, string album, uint length = 200_000, uint size = 5_000_000) => new()
    {
        TrackId = (uint)pid, DbTrackId = pid, LengthMs = length, Size = size,
        Strings = new Dictionary<int, string> { [MhodType.Title] = title, [MhodType.Artist] = artist, [MhodType.Album] = album },
    };

    private static Track InLibrary(long id, string title, string artist, string album, int length = 200_000, long size = 9_000_000) =>
        new() { Id = id, Path = $@"C:\M\{id}.mp3", Title = title, Artist = artist, Album = album, DurationMs = length, FileSize = size };

    /// <summary>The kinds of duplicate found on averyislost's iPod, and songs that only look a little alike.</summary>
    private static void Likely(Check t)
    {
        Track[] library =
        [
            InLibrary(1, "13 13", "Clams Casino", "Instrumental Mixtape"), InLibrary(2, "Weekend", "Mac Miller feat. Miguel", "GO:OD AM"),
            InLibrary(3, "emu", "LIL UGLY MANE", "TRICK DICE", size: 5_000_001), InLibrary(4, "Song", "Band", "Album"),
            InLibrary(5, "Later", "Singer", "Album"), InLibrary(6, "Twice", "Pair", "Album"), InLibrary(7, "Other Name", "Band", "Other Album", size: 5_000_002),
            InLibrary(8, "", "Ja", "Pain", 304_106, 37_891_917), InLibrary(9, "Near", "Ja", "Pain", 250_000, 30_000_000),
        ];
        var linked = new Dictionary<long, IpodTrack> { [1] = OnIpod(901, "13 13", "Clams Casino", "Instrumental Mixtape", size: 4_000_000),
            [2] = OnIpod(902, "Weekend", "Mac Miller", "x", size: 4_100_000), [3] = OnIpod(903, "emu", "x", "x", size: 5_000_001), [4] = OnIpod(904, "Song", "Band", "Album", size: 4_200_000),
            [7] = OnIpod(907, "x", "x", "x", size: 5_000_002), [8] = OnIpod(908, "", "Ja", "Pain", 304_106, 37_989_961), [9] = OnIpod(909, "Near", "Ja", "Pain", 250_000, 30_000_000) };
        IpodLikelyDuplicate Of(IpodTrack song, params IpodTrack[] others) => IpodLikelyDuplicates.Find(
            others.Prepend(song).Select(x => new IpodReviewItem(x, [])).ToList(), library, linked)[song.DbTrackId];
        bool Extra(IpodTrack song, long id) => Of(song) is { Kind: IpodLikeness.ExtraCopy } x && x.Song?.Id == id;

        t.True("likely: a missing album doesn't hide an extra copy", Extra(OnIpod(1, "13 13", "Clams Casino", ""), 1));
        t.True("likely: \"feat.\" in the title or the artist, brackets and capitals don't either", Extra(OnIpod(1, "Weekend (Feat. Miguel)", "Mac Miller", "Go:od Am"), 2)
            && Extra(OnIpod(1, "WEEKEND ft. Miguel", "mac miller", ""), 2));
        t.True("likely: an \"Artist - Title\" title", Extra(OnIpod(1, "LIL UGLY MANE - emu", "LIL UGLY MANE", ""), 3));
        t.True("likely: an equally big file by the same artist under another title", Extra(OnIpod(1, "Track 7", "Band", "", size: 5_000_002), 7));
        t.True("likely: an equally big file with nothing else in common isn't", Of(OnIpod(1, "Track 7", "Nobody", "", size: 5_000_002)).Kind == IpodLikeness.None);
        t.True("likely: another length, version or artist isn't", Of(OnIpod(1, "Song", "Band", "Album", length: 206_000)).Kind == IpodLikeness.None
            && Of(OnIpod(1, "Song (Live)", "Band", "Album")).Kind == IpodLikeness.None && Of(OnIpod(1, "Song (Instrumental)", "Band", "Album")).Kind == IpodLikeness.None
            && Of(OnIpod(1, "Song", "Someone Else", "Album")).Kind == IpodLikeness.None && Of(OnIpod(1, "Song", "", "")).Kind == IpodLikeness.None);
        t.True("likely: 2 to 5 seconds apart only if title, artist and album agree", Extra(OnIpod(1, "Song", "Band", "Album", length: 203_000), 4)
            && Of(OnIpod(1, "Song", "Band", "", length: 203_000)).Kind == IpodLikeness.None);
        t.True("likely: a missing or misspelled title, if the rest is almost the same file", Extra(OnIpod(1, "", "Ja", "Pain", 304_107, 38_011_958), 8)
            && Extra(OnIpod(1, "Neer", "Ja", "Pain", 250_020, 30_000_128), 9));
        t.True("likely: an instrumental is never a copy, however alike the files", Of(OnIpod(1, "Near (Instrumental)", "Ja", "Pain", 250_000, 30_000_000)).Kind == IpodLikeness.None);
        t.True("likely: but not for another album, length or size", Of(OnIpod(1, "Neer", "Ja", "", 250_020, 30_000_128)).Kind == IpodLikeness.None
            && Of(OnIpod(1, "Neer", "Ja", "Pain", 250_500, 30_000_128)).Kind == IpodLikeness.None && Of(OnIpod(1, "Neer", "Ja", "Pain", 250_020, 31_000_000)).Kind == IpodLikeness.None);
        t.True("likely: a library song that isn't on the iPod yet", Of(OnIpod(1, "Later", "Singer", "")) is { Kind: IpodLikeness.InLibrary, Song.Id: 5 });
        t.True("likely: two copies, neither matched", Of(OnIpod(1, "Twice", "Pair", ""), OnIpod(2, "Twice", "Pair", "Album")) is { Kind: IpodLikeness.Twice, Song.Id: 6 }
            && Of(OnIpod(1, "Gone", "Pair", ""), OnIpod(2, "Gone", "Pair", "")) is { Kind: IpodLikeness.Twice, Song: null });
        t.True("likely: untitled songs aren't copies of each other", Of(OnIpod(1, "", "", ""), OnIpod(2, "", "", "")).Kind == IpodLikeness.None);
    }

    /// <summary>The dialog: duplicates first, marked, with the match one click away. Nothing is chosen by itself.</summary>
    private static async Task Marked(Check t, string dir)
    {
        var (r, plan, _) = Setup(dir);
        using var rig = r;
        var lib = r.Library.Snapshot().First(x => x.Title.Length > 0 && x.Artist.Length > 0);
        IpodReviewItem Item(ulong pid, string title, string album) => new(OnIpod(pid, title, lib.Artist, album, (uint)lib.DurationMs), [], KeptBefore: pid == 3);
        var vm = await IpodReviewViewModel.CreateAsync([Item(1, "Nothing like it", ""), Item(2, "Copies", ""), Item(3, lib.Title, ""), Item(4, "Copies", "B")],
            new Dictionary<ulong, ReviewChoice>(), new Dictionary<ulong, long>(), r.Library, new Dictionary<long, IpodTrack> { [lib.Id] = OnIpod(99, lib.Title, lib.Artist, "A", size: 4_000_000) });
        t.True("duplicates: listed first, copies together", vm.Rows.Select(x => x.PersistentId).SequenceEqual(new ulong[] { 3, 2, 4, 1 }), string.Join(",", vm.Rows.Select(x => x.PersistentId)));
        t.True("duplicates: the summary counts them", vm.Summary.EndsWith(" 3 look like duplicates and are listed first."), vm.Summary);
        var row = vm.Rows[0];
        t.True("duplicates: the row says what it looks like", row.ShownLikenessNote == IpodPageText.Likeness(IpodLikeness.ExtraCopy, IpodReviewViewModel.LabelWithAlbum(lib))
            && row.Reason == "You chose to keep it" && vm.Rows[3] is { ShownLikenessNote: null, Reason: "Not in your library" }, row.ShownLikenessNote + " / " + row.Reason);
        t.True("duplicates: nothing is chosen by itself", vm.Rows.All(x => x.IsKeep) && vm.Pairs.Count == 0);
        var match = vm.PairResults.FirstOrDefault();
        t.True("duplicates: the first is selected and its match is ready to pair", ReferenceEquals(vm.SelectedRow, row) && match is { IsOnIpod: true, IsPossibleMatch: true }
            && match.Song.Id == lib.Id && vm.PairCommand.CanExecute(match));
        vm.PairCommand.Execute(match);
        t.True("duplicates: once paired, the line about the pair takes the note's place", row is { ShownLikenessNote: null, ShownReason: "", IsPaired: true } && vm.Pairs[3] == lib.Id);
    }

    /// <summary>"Pair 3 extra copies": all marked extra copies at once, nothing else.</summary>
    private static async Task PairAll(Check t, string dir)
    {
        var (r, _, _) = Setup(dir);
        using var rig = r;
        var lib = r.Library.Snapshot().Where(x => x.Title.Length > 0 && x.Artist.Length > 0).Take(4).ToList();
        static IpodReviewItem Item(ulong pid, string title, Track like) => new(OnIpod(pid, title, like.Artist, "", (uint)like.DurationMs, 1000 + (uint)pid), []);
        // 1, 2, 3 and 5 are extra copies (5 of the same song as 1); 6 and 7 are on the iPod twice; 8 is like nothing.
        IpodReviewItem[] items = [Item(1, lib[0].Title, lib[0]), Item(2, lib[1].Title, lib[1]), Item(3, lib[2].Title, lib[2]), Item(5, lib[0].Title, lib[0]),
            Item(6, "Copies", lib[0]), Item(7, "Copies", lib[0]), Item(8, "Nothing like it", lib[0])];
        var onIpod = lib.ToDictionary(x => x.Id, x => OnIpod((ulong)x.Id + 500, x.Title, x.Artist, "A", (uint)x.DurationMs, 4_000_000));
        Task<IpodReviewViewModel> Open(IReadOnlyDictionary<ulong, ReviewChoice>? c = null, IReadOnlyDictionary<ulong, long>? p = null, int take = 7) =>
            IpodReviewViewModel.CreateAsync(items[^take..], c ?? new Dictionary<ulong, ReviewChoice>(), p ?? new Dictionary<ulong, long>(), r.Library, onIpod);
        var vm = await Open();
        IpodReviewRowViewModel Row(ulong pid) => vm.Rows.Single(x => x.PersistentId == pid);
        t.True("pair all: the button counts the extra copies, one per library song", vm.HasExtraCopies && vm.PairExtraCopiesText == "Pair 3 extra copies"
            && vm.PairExtraCopiesCommand.CanExecute(null), vm.PairExtraCopiesText);
        var told = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.PairExtraCopiesText)) told++; };
        Row(2).IsRemove = true;
        t.True("pair all: a song set to Remove is no longer counted", vm.PairExtraCopiesText == "Pair 2 extra copies" && told == 1, vm.PairExtraCopiesText);
        vm.PairExtraCopiesCommand.Execute(null);
        t.True("pair all: each is paired with the song it looks like; Remove stays", vm.Pairs.Count == 2 && vm.Pairs[1] == lib[0].Id && vm.Pairs[3] == lib[2].Id && Row(2).IsRemove);
        t.True("pair all: a second copy of the same song, doubles and other songs stay on Keep", new ulong[] { 5, 6, 7, 8 }.All(x => Row(x).IsKeep));
        t.True("pair all: worked out once for all rows, and then greyed out", told == 2 && !vm.PairExtraCopiesCommand.CanExecute(null) && vm.PairExtraCopiesText == "Pair extra copies", $"{told}");
        vm.SelectedRow = Row(1);
        vm.ClearPairCommand.Execute(null);
        t.True("pair all: unpairing one offers it again", vm.PairExtraCopiesCommand.CanExecute(null) && vm.PairExtraCopiesText == "Pair 1 extra copy", vm.PairExtraCopiesText);
        vm.PairExtraCopiesCommand.Execute(null);
        vm.KeepAllCommand.Execute(null);
        t.True("pair all: Keep all undoes it", vm.Pairs.Count == 0 && vm.PairExtraCopiesText == "Pair 3 extra copies");
        vm.PairExtraCopiesCommand.Execute(null);
        var again = await Open(vm.Choices, vm.Pairs);
        t.True("pair all: opened again, the pairs are still there", again.Pairs.Count == 3 && !again.PairExtraCopiesCommand.CanExecute(null));
        t.True("pair all: no button without extra copies", !(await Open(take: 3)).HasExtraCopies);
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
            && page.SongLines(IpodPreviewKind.Remove).Any(l => l.Key == IpodSyncPlanner.RemoveKey(pid)));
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
