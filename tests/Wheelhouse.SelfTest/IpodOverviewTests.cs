using System.Collections.Specialized;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>The Sync Overview: its lines, ticks at every level, following the page, and what is kept as it is.</summary>
internal static class IpodOverviewTests
{
    public static async Task RunAsync(Check t, string dir)
    {
        Console.WriteLine("iPod page: Sync Overview (fake iPod):");
        Summary(t);
        Tree(t);
        Kept(t);
        BelowOwnFormat(t);
        await Window(t, dir);
        await OpensWhilePlanning(t, dir);
        await FormatWarning(t, dir);
        BigList(t);
    }

    private static Track Song(long id, string artist, string album, AudioFormat format = AudioFormat.Mp3, int bitrate = 192) =>
        new() { Id = id, Title = "Song " + id, Artist = artist, Album = album, Format = format, Bitrate = bitrate, FileSize = 1024 * 1024, Path = $"x{id}.mp3" };

    private static (IpodPlanItem, Track) Add(Track s, bool unticked = false) => (new IpodPlanItem("add:" + s.Id, s.Title, 1024 * 1024, unticked), s);

    private static void Summary(Check t)
    {
        var gone = new IpodTrack { DbTrackId = 5, Strings = new Dictionary<int, string> { [MhodType.Title] = "Gone" } };
        var plan = new IpodSyncPlan
        {
            Add = [Add(Song(1, "A", "X")), Add(Song(2, "A", "X"), unticked: true), Add(Song(3, "A", "Y"))],
            Reconvert = [(new IpodPlanItem("reconvert:4", "Four", 1), Song(4, "A", "Y"), gone)],
            Remove = [(new IpodPlanItem("remove:5", "Gone", 1), gone)],
        };
        t.Equal("overview: the page's line counts the ticked songs", "Next sync: add 2, convert 1 again, remove 1", IpodPreview.Summary(plan));
        t.Equal("overview: nothing to do", "Everything is up to date.", IpodPreview.Summary(new IpodSyncPlan()));
        t.Equal("overview: only things to look at", IpodPageText.NothingToSync,
            IpodPreview.Summary(new IpodSyncPlan { Review = [new IpodReviewItem(gone, [])] }));
        t.Equal("overview: free now and after", "20 GB free now, 18 GB free after",
            IpodPageText.FreeNowAndAfter(IpodCapacity.From(100L << 30, 20L << 30, 1L << 30, new IpodSyncPlan { FreeAfter = 18L << 30 })));
    }

    private static void Tree(Check t)
    {
        var plan = new IpodSyncPlan
        {
            Add = [Add(Song(1, "Zed", "Last")), Add(Song(2, "Abe", "Two")), Add(Song(3, "Zed", "Last"), unticked: true), Add(Song(4, "Abe", "One")), Add(Song(5, "Abe", ""))],
        };
        var line = IpodOverviewTree.Make(IpodPreview.Sections(plan)).Single();
        t.True("overview: albums under a line, by artist then album", line.Children.Select(c => c.Title).SequenceEqual(["No album", "One", "Two", "Last"])
            && line.Children[3] is { Detail: "Zed · 2 songs", SizeText: "1 MB" }, string.Join(", ", line.Children.Select(c => $"{c.Title}/{c.Detail}")));
        var named = IpodOverviewTree.Make([new IpodPreviewSection(IpodPreviewKind.Add, "Add", 2, true, [
            new IpodPreviewLine("a", "One - Zed", null, 0, true, new IpodPreviewAlbum("Zed", "Last")),
            new IpodPreviewLine("b", "Two - Zed feat. Abe", null, 0, true, new IpodPreviewAlbum("Zed", "Last"))])]).Single();
        t.True("overview: a song under its album doesn't repeat the album's artist", named.Leaves().Select(l => l.Title).SequenceEqual(["One", "Two - Zed feat. Abe"]),
            string.Join(" | ", named.Leaves().Select(l => l.Title)));
        t.True("overview: partly ticked shows as a dash, up to the top", line.Ticked is null && line.Children[3].Ticked is null && line.Children[0].Ticked == true);
        var keys = line.Children[3].SetTicked(true);
        t.True("overview: ticking an album ticks its songs, and the line follows", keys.SequenceEqual(["add:1", "add:3"]) && line.Ticked == true);
        line.SetTicked(false);
        t.True("overview: unticking a line unticks everything under it", line.Ticked == false && line.Leaves().All(l => l.Ticked == false)
            && line.Children.All(c => c.Ticked == false));
        line.Children[3].Children[0].SetTicked(true);
        t.True("overview: one song of an album makes dashes above it", line.Ticked is null && line.Children[3].Ticked is null && line.Children[2].Ticked == false);
    }

    private static IpodSyncInput Input(IReadOnlyList<Track> songs, IpodFormatRules rules, IpodFormatSettings? settings = null) =>
        new(songs, [], songs.Where(s => s.Id < 100).Select(s => s.Id).ToHashSet(), null!, null, new HashSet<string>(),
            new Dictionary<ulong, ReviewChoice>(), _ => null) { FormatFor = rules.PlanFor, FormatSettings = settings };

    private static void Kept(Check t)
    {
        var none = new Dictionary<long, IReadOnlyList<long>>();
        var rules = new IpodFormatRules(IpodFormatChoice.Aac256, [], none);
        var songs = new List<Track>
        {
            Song(1, "A", "Low", bitrate: 192), Song(2, "A", "Same", bitrate: 256), Song(3, "A", "High", bitrate: 320),
            Song(4, "A", "Same", AudioFormat.Aac, 256), Song(5, "A", "Flac", AudioFormat.Flac, 900), Song(6, "A", "Low", bitrate: 128),
            Song(7, "A", "Old", AudioFormat.Flac, 900), Song(8, "A", "Old", AudioFormat.Flac, 900), Song(100, "B", "Not chosen", bitrate: 128),
        };
        IpodTrack On(string type, uint bitrate) => new() { Bitrate = bitrate, Strings = new Dictionary<int, string> { [MhodType.FileType] = type } };
        var plan = new IpodSyncPlan
        {
            Add = [Add(songs[0]), Add(songs[5], unticked: true)],
            LinksAfter = [new IpodSongLink { LibraryTrackId = 7 }, new IpodSongLink { LibraryTrackId = 8 }],
            OnIpod = new Dictionary<long, IpodTrack> { [7] = On("Apple Lossless audio file", 900), [8] = On("AAC audio file", 256) },
        };
        var input = Input(songs, rules);
        var kept = IpodKeptSongs.Find(input, plan, rules);
        t.True("kept: lower, same quality in the other format, and sent before formats were recorded",
            kept.SequenceEqual([(songs[0], IpodKeptSongs.Lower), (songs[1], IpodKeptSongs.SameQuality), (songs[6], IpodKeptSongs.NotRecorded)]),
            string.Join(" | ", kept.Select(k => $"{k.Song.Id}: {k.Reason}")));
        var line = IpodOverviewTree.Make(IpodPreview.Sections(plan, kept)).Single(l => l.Kind == IpodPreviewKind.Kept);
        t.True("kept: one line, a group per reason, then albums; nothing to tick", line is { Title: "Keep 3 songs as they are", Tickable: 0 }
            && line.Children.Select(c => c.Detail).SequenceEqual([IpodKeptSongs.Lower, IpodKeptSongs.SameQuality, IpodKeptSongs.NotRecorded])
            && line.Children[0].Children.Single().Title == "Low" && line.Children[0].Children[0].Children.Single().Detail == "MP3 192");
        t.True("kept: songs kept as they are don't count as something to sync", IpodPreview.IsEmpty(new IpodSyncPlan()));
        t.Equal("kept: the line under the drop-down counts the chosen MP3 and AAC songs that stay", 4, IpodKeptSongs.StayingUnderMain(input, rules));
    }

    private static void BelowOwnFormat(Check t)
    {
        var songs = new List<Track> { Song(1, "A", "Mix", bitrate: 192), Song(2, "A", "Mix", AudioFormat.Flac, 900), Song(3, "B", "Low", bitrate: 128), Song(4, "C", "Fine", bitrate: 320) };
        IpodFormatOverride Album(Track s, string to) => new() { AlbumKey = s.AlbumKey, ConvertTo = to, Name = $"{s.Artist} – {s.Album}" };
        var to = IpodFormatChoices.Key(IpodFormatChoice.Mp3320);
        var found = IpodKeptSongs.BelowOwnFormat([Album(songs[0], to), Album(songs[2], to), Album(songs[3], to),
            new IpodFormatOverride { PlaylistId = 9, ConvertTo = to, Name = "List" }], songs, _ => [3, 4, 77]);
        t.True("below: only albums and playlists with songs below their format", found.Select(b => (b.Name, b.Below, b.Total))
            .SequenceEqual([("A – Mix", 1, 2), ("B – Low", 1, 1), ("List", 1, 2)]), string.Join(" | ", found));
        t.Equal("below: one partly lower album", "1 of 2 songs in “A – Mix” is already below MP3 320. Converting up would make the files bigger, not better, so the iPod gets the originals.",
            IpodPageText.BelowFormat([found[0]]));
        t.True("below: several are counted and named in a list", IpodPageText.BelowFormat(found).StartsWith("3 albums and playlists have songs below the format chosen for them.")
            && IpodPageText.BelowFormatLine(found[1]) == "B – Low (MP3 320): 1 song");
    }

    private static async Task Window(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        var ui = new FakeUi();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);

        List<string> before = [], opened = [];
        IpodOverviewRowViewModel? add = null;
        var resets = 0;
        bool sameRow = false, stillOpen = false, unticked = false, dash = false;
        string? title = null;
        ui.OnIpodOverview = o =>
        {
            before = o.Rows.Select(x => x.Title).ToList();
            add = o.Rows[0];
            ((INotifyCollectionChanged)o.Rows).CollectionChanged += (_, e) => resets += e.Action == NotifyCollectionChangedAction.Reset ? 1 : 0;
            add.IsExpanded = true;
            o.Rows[1].IsExpanded = true;
            opened = o.Rows.Select(x => $"{x.Depth}").ToList();
            var song = o.Rows[2];
            var plan = page.Plan;
            song.IsTicked = true;   // what the box sends doesn't matter: a ticked line is unticked
            unticked = song.IsTicked == false;
            dash = add.IsTicked is null;
            SpinWait.SpinUntil(() => !ReferenceEquals(page.Plan, plan) && !page.IsPlanning, 5000);
            sameRow = ReferenceEquals(o.Rows[0], add) && ReferenceEquals(o.Rows[2], song);
            stillOpen = add.IsExpanded && song.IsTicked == false;
            title = add.Title;
        };
        await page.SyncAsync();
        t.True("overview: opens with one closed line for each thing that happens", before.Count >= 2 && before[0] == "Add 3 songs"
            && before.Any(x => x.EndsWith("not in your library")), string.Join(" | ", before));
        t.True("overview: a line opens to albums and an album to songs", opened.Take(3).SequenceEqual(["0", "1", "2"]), string.Join(",", opened));
        t.True("overview: unticking a song shows at once, with a dash above", unticked && dash);
        t.True("overview: the new plan keeps the same lines open and in place", sameRow && stillOpen && resets == 0 && title == "Add 2 of 3 songs", title);
        t.True("overview: Cancel starts nothing", runner.Calls.Count == 0 && !page.IsSyncing);
        t.True("overview: but the untick is kept", page.Plan!.Add.Count(a => a.Item.Unticked) == 1);

        IpodSyncPlan? shown = null;
        ui.OnIpodOverview = o =>
        {
            o.Rows[0].IsTicked = null;   // a dash ticks everything
            SpinWait.SpinUntil(() => page.Plan!.Add.All(a => !a.Item.Unticked) && !page.IsPlanning, 5000);
            shown = page.Plan;
            o.SyncNowCommand.Execute(null);
        };
        await page.SyncAsync();
        t.True("overview: Sync now syncs exactly the plan on screen", runner.Calls.Count == 1 && shown!.Add.Count == 3, $"{runner.Calls.Count}");
    }

    private static async Task OpensWhilePlanning(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var runner = new ScriptedRunner();
        var ui = new FakeUi();
        var spy = new PlanSpy();
        using var page = TestPage.For(r, TestAccess.For(r, runner, []), spy, ui: ui);
        await TestPage.LoadAsync(page);
        spy.HoldCall = spy.Calls + 1;
        page.EjectWhenDone = true;
        string? working = null;
        bool off = false, on = false;
        ui.OnIpodOverview = o =>
        {
            (working, off) = (o.Page.PreviewSummary, !o.SyncNowCommand.CanExecute(null) && o.SyncOffReason is null);
            spy.Gate.Set();
            SpinWait.SpinUntil(() => !page.IsPlanning, 5000);
            on = o.SyncNowCommand.CanExecute(null);
        };
        t.True("overview: may open while the preview is worked out", page.IsPlanning && page.SyncCommand.CanExecute(null));
        await page.SyncAsync();
        t.True("overview: says it's working, Sync now is off until the preview is ready", working == IpodPageText.PreviewWorking
            && off && on, $"{working} {off} {on}");
        await page.WhenIdleAsync();
    }

    private static async Task FormatWarning(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 6).ToList(), 3);
        var ui = new FakeUi();
        using var page = TestPage.For(r, TestAccess.For(r, r.Runner, []), new PlanSpy(), ui: ui);
        await TestPage.LoadAsync(page);
        var song = r.Library.Snapshot().First(x => x.Format == AudioFormat.Mp3);
        var target = new IpodFormatTarget(null, song.AlbumKey, "The Album");
        page.SetFormat([target], IpodFormatChoice.Alac);
        await page.WhenIdleAsync();
        t.True("format: choosing an album's own format warns about songs below it, and keeps the format", ui.Messages.Count == 1
            && ui.Messages[0].Message.Contains("“The Album”") && ui.Messages[0].Message.Contains("below ALAC") && page.HasFormatExceptions,
            string.Join(" | ", ui.Messages));
        t.True("format: the overview repeats it", page.BelowOwnFormatText is { } text && text.Contains("“The Album”"), page.BelowOwnFormatText);
        page.SetFormat([target], null);
        await page.WhenIdleAsync();
        t.True("format: back to the default format says nothing", ui.Messages.Count == 1 && page.BelowOwnFormatText is null);
        page.SelectedFormat = page.FormatOptions.Single(o => o.Choice == IpodFormatChoice.Mp3320);
        await page.WhenIdleAsync();
        t.True("format: the main target format doesn't warn; its line counts the songs that stay", ui.Messages.Count == 1
            && page.TargetLineText.StartsWith("Lossless songs and anything in the current Library above 320 kbps are converted. ")
            && page.TargetLineText.EndsWith("stay as they are."), page.TargetLineText);
    }

    /// <summary>50,000 songs in one line: made and ticked quickly.</summary>
    private static void BigList(Check t)
    {
        var plan = new IpodSyncPlan { Add = Enumerable.Range(1, 50_000).Select(i => Add(Song(i, "Artist " + i % 1500, "Album " + i % 4000))).ToList() };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var line = IpodOverviewTree.Make(IpodPreview.Sections(plan)).Single();
        t.Timed("overview: 50,000 songs under their albums", watch.ElapsedMilliseconds, 3000);
        watch.Restart();
        line.SetTicked(false);
        t.Timed("overview: unticking all 50,000 (UI thread)", watch.ElapsedMilliseconds, 100);
    }
}
