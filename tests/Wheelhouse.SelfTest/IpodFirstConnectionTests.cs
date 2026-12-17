using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>An iPod Wheelhouse has no choices for yet: its songs are matched with the library before anything is chosen.</summary>
public static class IpodFirstConnectionTests
{
    private const string Identity = IpodSyncRunnerTests.Identity;

    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: first connection (fake iPod):");
        Matching(t, dir);
        Wording(t);
        await OpensMatched(t, dir);
        await UntickRemoves(t, dir);
        await EntireFirst(t, dir);
        await LibraryChanges(t, dir);
        await EmptyLibrary(t, dir);
        await StartFreshMatches(t, dir);
    }

    private static void Matching(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 11).ToList(), 2, withPlayCounts: false);
        var library = r.Library.Snapshot().ToList();
        var ipod = r.Scenario.Database.Tracks;
        var tree = new IpodSelectionTree(library);
        var found = IpodFirstMatch.Match(library, ipod, [], new IpodSelection());
        var songs = tree.Songs(found.Selection);
        t.True("first match: the songs on the iPod are chosen, nothing else", found.Matched == 11 && found.SongsOnIpod == 12 && found.NotInLibrary == 1
            && songs.SetEquals(r.Songs.Where(s => s.Key <= 11).Select(s => s.Value.Id)), $"{found.Matched} matched, {songs.Count} chosen");
        t.True("first match: no artist, playlist or genre is ticked", found.Selection is { Artists.Count: 0, PlaylistIds.Count: 0, Genres.Count: 0, FollowIpod: true, ArtistsLinked: true }
            && found.Selection.FoundOnIpod.Count == 11);

        // One more song on an album that is fully on the iPod: the album becomes a dash.
        var full = tree.Ticks(found.Selection);
        var key = found.Selection.AlbumKeys.First();
        var album = tree.Album(key)!;
        var like = library.First(s => s.AlbumKey == key);
        var extra = new Track { Id = 99999, Path = @"C:\fake\extra.mp3", Title = "Not on the iPod", Artist = like.Artist, Album = like.Album,
            AlbumArtist = like.AlbumArtist, Compilation = like.Compilation, DurationMs = 100_000 };
        var bigger = IpodFirstMatch.Match([.. library, extra], ipod, [], new IpodSelection());
        var tick = new IpodSelectionTree([.. library, extra]).Ticks(bigger.Selection).Album(key);
        t.Equal("first match: an album partly on the iPod is a dash", new IpodTickInfo(IpodTick.Some, album.Songs.Count, album.Songs.Count + 1), tick);
        t.Equal("first match: an album fully on it is ticked", IpodTick.All, full.Album(key).Tick);

        // Two library songs that fit one iPod song: unsure, neither ticked.
        var one = r.Songs[1];
        var copy = new Track { Id = 99998, Path = @"C:\fake\copy.mp3", Title = one.Title, Artist = one.Artist, Album = one.Album, AlbumArtist = one.AlbumArtist,
            Compilation = one.Compilation, DurationMs = one.DurationMs, TrackNumber = one.TrackNumber, DiscNumber = one.DiscNumber };
        var unsure = IpodFirstMatch.Match([.. library, copy], ipod, [], new IpodSelection());
        var chosen = new IpodSelectionTree([.. library, copy]).Songs(unsure.Selection);
        t.True("first match: an unsure song isn't ticked", unsure.Unsure == 1 && !chosen.Contains(one.Id) && !chosen.Contains(copy.Id), $"{unsure.Unsure}");

        // A song linked by an earlier sync counts, whatever its tags say now; a CD added before stays ticked.
        var pid = IpodSyncScenario.Pid(2);
        var linked = IpodFirstMatch.Match(library, ipod, [new IpodSongLink { IpodPersistentId = pid, LibraryTrackId = library.First(s => !songs.Contains(s.Id)).Id }],
            new IpodSelection { AlbumKeys = ["cd\u001falbum"] });
        t.True("first match: links of earlier syncs count, and albums added before stay", linked.Selection.AlbumKeys.Contains("cd\u001falbum")
            && tree.Songs(linked.Selection).Contains(library.First(s => !songs.Contains(s.Id)).Id) && !linked.Selection.FoundOnIpod.Contains(pid));
    }

    private static void Wording(Check t)
    {
        static IpodFirstMatchResult Found(int songs, int matched, int missing, int unsure = 0) => new(new IpodSelection(), songs, matched, missing, unsure);
        var big = 3401.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        var all = 3512.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        t.Equal("first connection line: entire library",
            $"First time with this iPod. {big} of its {all} songs match your library. 111 aren't in your library and will be kept unless you choose otherwise in Review.",
            IpodPageText.FirstTime(Found(3512, 3401, 111), selected: false, startedFresh: false));
        t.Equal("first connection line: selected", "First time with this iPod. All its 12 songs match your library and are ticked below.",
            IpodPageText.FirstTime(Found(12, 12, 0), selected: true, startedFresh: false));
        t.Equal("first connection line: an empty iPod", "This iPod has no music yet. Choose what to sync.",
            IpodPageText.FirstTime(Found(0, 0, 0), selected: true, startedFresh: false));
        t.True("first connection line: after Start fresh it isn't the first time", !IpodPageText.FirstTime(Found(12, 12, 0), true, startedFresh: true).Contains("First"));
    }

    private static async Task OpensMatched(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 11).ToList(), 2, withPlayCounts: false);
        var access = TestAccess.For(r, r.Runner, []);
        var texts = new List<string>();
        var spy = new PlanSpy();
        using (var page = TestPage.For(r, access, spy))
        {
            page.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(page.LoadingText)) lock (texts) texts.Add(page.LoadingText); };
            await TestPage.LoadAsync(page);
            t.True("first connection: says it is matching", texts.Contains(IpodPageText.Matching), string.Join(" | ", texts));
            t.True("first connection: opens on Entire library, which would add the 2 new songs", page.IsEntireLibrary && page.Plan!.Add.Count == 2 && page.Plan.Remove.Count == 0);
            t.True("first connection: one line sums it up", page.Notices.Count == 1 && page.Notices[0].StartsWith("First time with this iPod. 11 of its 12 songs match your library. 1 isn't"),
                string.Join(" | ", page.Notices));
            t.Equal("first connection: opening it writes nothing to the record", null, r.Records.Load(Identity));

            page.IsSelectedMode = true;
            await page.WhenIdleAsync();
            t.True("first connection: Selected shows what is on the iPod", page.Albums.Any(a => a.IsTicked) && page.Artists.Any(a => a.State == IpodTick.Some)
                && page.Artists.All(a => !a.IsTicked) && page.Playlists.All(p => !p.IsChosen));
            t.True("first connection: switching to Selected adds and removes nothing", page.Plan is { Add.Count: 0, Remove.Count: 0 } && page.Plan.NewLinks.Count == 11,
                $"{page.Plan!.Add.Count} added, {page.Plan.Remove.Count} removed");
            t.True("first connection: the line says they are ticked", page.Notices[0].Contains("match your library and are ticked below."), page.Notices[0]);
        }
        var saved = r.Records.Load(Identity)!;
        t.True("first connection: until the first click only that it follows the iPod is saved", saved.Selection is { FollowIpod: true, AlbumKeys.Count: 0, SongIds.Count: 0 }
            && saved.Mode == IpodSyncMode.Selected);

        using var again = TestPage.For(r, access, spy);
        await TestPage.LoadAsync(again);
        t.True("unplugged before the first sync: it is matched again", again.IsSelectedMode && again.Albums.Any(a => a.IsTicked) && again.Plan is { Add.Count: 0, Remove.Count: 0 }
            && again.Notices.Any(n => n.StartsWith("First time")));
        await again.SyncAsync();
        await again.WhenIdleAsync();
        saved = r.Records.Load(Identity)!;
        t.True("synced as it was: nothing added or removed, and the ticks are kept as choices", saved.LastSyncedUtc is not null && saved.Songs.Count == 11
            && saved.Selection is { FollowIpod: false, FoundOnIpod.Count: 0, AlbumKeys.Count: > 0 } && again.Plan is { Add.Count: 0, Remove.Count: 0 }
            && IpodSnapshotCount(r) == 12, again.ResultText);
        t.True("…and the first-connection line is gone", again.Notices.All(n => !n.StartsWith("First time")));
    }

    private static int IpodSnapshotCount(IpodSyncRunnerTests.Rig r) => IpodSnapshot.Read(r.Root).Database.Tracks.Count;

    private static async Task UntickRemoves(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 11).ToList(), 1, withPlayCounts: false);
        var access = TestAccess.For(r, r.Runner, []);
        int songs;
        using (var page = TestPage.For(r, access, new PlanSpy()))
        {
            await TestPage.LoadAsync(page);
            page.IsSelectedMode = true;
            await page.WhenIdleAsync();
            var album = page.Albums.First(a => a.IsTicked);
            songs = r.Library.Snapshot().Count(s => s.AlbumKey == album.Key);
            album.IsTicked = false;
            await page.WhenIdleAsync();
            t.True("unticking an album found on the iPod lists its songs under Remove", page.Plan!.Remove.Count == songs && page.Plan.Add.Count == 0,
                $"{page.Plan.Remove.Count} of {songs}");
            t.True("…and from then on the ticks are the person's own", r.Records.Load(Identity)!.Selection is { FollowIpod: false, FoundOnIpod.Count: 11 }
                && page.Notices.All(n => !n.StartsWith("First time")));
        }
        using var again = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(again);
        t.Equal("unplugged and back before syncing: the same songs are still removed", songs, again.Plan!.Remove.Count);
        await again.SyncAsync();
        await again.WhenIdleAsync();
        t.True("the sync removes only those", IpodSnapshotCount(r) == 12 - songs && r.Records.Load(Identity)!.Selection.FoundOnIpod.Count == 0
            && again.Plan is { Add.Count: 0, Remove.Count: 0 }, again.ResultText);
    }

    private static async Task EntireFirst(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 11).ToList(), 2, withPlayCounts: false);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        await page.SyncAsync();
        await page.WhenIdleAsync();
        t.True("entire library synced first: the ticks still follow the iPod", IpodSnapshotCount(r) == 14
            && r.Records.Load(Identity)!.Selection is { FollowIpod: true, SongIds.Count: 0, FoundOnIpod.Count: 0 }, page.ResultText);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        t.True("…so Selected then has everything on it ticked and removes nothing", page.Plan is { Add.Count: 0, Remove.Count: 0 }
            && page.Albums.All(a => a.IsTicked), $"{page.Plan?.Remove.Count} removed");
        page.Albums[0].IsTicked = false;
        await page.WhenIdleAsync();
        t.True("…and unticking an album removes that album", page.Plan!.Remove.Count == r.Library.Snapshot().Count(s => s.AlbumKey == page.Albums[0].Key));
    }

    private static async Task LibraryChanges(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 5).ToList(), 0, withPlayCounts: false);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        var before = page.Plan!.NewLinks.Count;
        r.Library.AddOrUpdateFromScan([r.Scenario.Like(8, 108)]);
        await page.WhenIdleAsync();
        t.True("library still scanning: newly found songs are matched and ticked too", before == 5 && page.Plan!.NewLinks.Count == 6
            && page.Plan.Remove.Count == 0 && page.Notices.Any(n => n.Contains("6 of its 12 songs")), $"{before} → {page.Plan!.NewLinks.Count}; {string.Join(" | ", page.Notices)}");
    }

    private static async Task EmptyLibrary(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [], 0, withPlayCounts: false);
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("empty library: says to add music first, and Sync is off", page.Notices.SequenceEqual([IpodPageText.LibraryEmpty]) && !page.CanSync,
            string.Join(" | ", page.Notices));
        r.Library.AddOrUpdateFromScan([r.Scenario.Like(8, 108)]);
        await page.WhenIdleAsync();
        t.True("…until there is some", page.CanSync && page.Notices.All(n => n != IpodPageText.LibraryEmpty), page.SyncOffReason);
    }

    private static async Task StartFreshMatches(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 11).ToList(), 0, withPlayCounts: false);
        Directory.CreateDirectory(Path.Combine(r.Work, "devices"));
        TestPage.NothingTicked(r);
        foreach (var file in Directory.GetFiles(Path.Combine(r.Work, "devices"), "*", SearchOption.AllDirectories)) File.WriteAllText(file, "not a record");
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy());
        await TestPage.LoadAsync(page);
        t.True("setup: the record is damaged", page.CanStartFresh);
        page.StartFreshCommand.Execute(null);
        await page.WhenIdleAsync();
        page.IsSelectedMode = true;
        await page.WhenIdleAsync();
        t.True("Start fresh: the ticks come from the iPod, and nothing is removed", page.Albums.Any(a => a.IsTicked) && page.Plan is { Remove.Count: 0, NewLinks.Count: 11 }
            && page.Notices.Any(n => n.StartsWith("11 of its 12")), string.Join(" | ", page.Notices));
    }
}
