using System.Globalization;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod page's pure helpers: capacity numbers, preview sections and every message. No files, no iPod.</summary>
public static class IpodPageHelpersTests
{
    private const long MB = 1024 * 1024;

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod page helpers (capacity, preview, messages):");
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        try
        {
            Capacity(t, dir);
            Sections(t, dir);
            ReconvertSection(t);
            Texts(t);
            Layout(t);
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    /// <summary>The page at the window's minimum size (~400 px) and maximised (~800 px and up).</summary>
    private static void Layout(Check t)
    {
        t.Equal("layout: a wide page shows the four picker lists side by side", 4, Wheelhouse.Presentation.ViewModels.IpodPageLayout.PickerColumns(808));
        t.Equal("layout: a medium page shows them two by two", 2, Wheelhouse.Presentation.ViewModels.IpodPageLayout.PickerColumns(600));
        t.Equal("layout: the narrowest page shows two, each at least the minimum width", 2, Wheelhouse.Presentation.ViewModels.IpodPageLayout.PickerColumns(392));
        t.Equal("layout: narrower still shows one list per row", 1, Wheelhouse.Presentation.ViewModels.IpodPageLayout.PickerColumns(300));
        t.True("layout: On This iPod has its two lists side by side, except on a narrow page", !Wheelhouse.Presentation.ViewModels.IpodPageLayout.ContentsStacked(1103)
            && !Wheelhouse.Presentation.ViewModels.IpodPageLayout.ContentsStacked(double.NaN) && Wheelhouse.Presentation.ViewModels.IpodPageLayout.ContentsStacked(500));
        t.Equal("layout: before the page is measured, the wide layout", 4, Wheelhouse.Presentation.ViewModels.IpodPageLayout.PickerColumns(double.NaN));
        t.True("layout: header buttons go below the name only on a narrow page",
            Wheelhouse.Presentation.ViewModels.IpodPageLayout.HeaderButtonsBelow(392) && !Wheelhouse.Presentation.ViewModels.IpodPageLayout.HeaderButtonsBelow(808)
            && !Wheelhouse.Presentation.ViewModels.IpodPageLayout.HeaderButtonsBelow(0));
    }

    private static void Capacity(Check t, string dir)
    {
        const long gb = 1_000_000_000;
        var c = IpodCapacity.From(160 * gb, 30 * gb, 120 * gb, new IpodSyncPlan { FreeAfter = 28 * gb });
        t.True("capacity: Other is what is left after Free and Music", c.Other == 10 * gb && c.Music == 120 * gb);
        t.True("capacity: This sync is free now minus free after, and it fits", c.ThisSync == 2 * gb && c.Fits && c.NeedsMore == 0 && c.NeedsMoreLabel is null);

        var tight = IpodCapacity.From(160 * gb, 30 * gb, 120 * gb, new IpodSyncPlan { FreeAfter = 50 * MB });
        t.True("capacity: a plan that leaves under the reserve doesn't fit and needs the difference",
            !tight.Fits && tight.NeedsMore == 50 * MB && tight.NeedsMoreLabel == "Needs 50 MB more", tight.NeedsMoreLabel);

        var frees = IpodCapacity.From(160 * gb, 30 * gb, 120 * gb, new IpodSyncPlan { FreeAfter = 31 * gb });
        t.True("capacity: a sync that frees space says so", frees.ThisSync < 0 && frees.ThisSyncLabel.StartsWith("This sync frees "), frees.ThisSyncLabel);
        var none = IpodCapacity.From(160 * gb, 30 * gb, 120 * gb, null);
        t.True("capacity: no plan means no change and it fits", none.ThisSync == 0 && none.Fits && none.FreeAfter == 30 * gb
            && none.ThisSyncLabel == "This sync: no change");
        t.True("capacity: labels use the app's size format", c.MusicLabel == "Music " + Wheelhouse.Core.Util.TimeFormat.Size(120 * gb)
            && c.FreeLabel == "Free " + Wheelhouse.Core.Util.TimeFormat.Size(28 * gb) && c.OtherLabel.StartsWith("Other "));
        t.True("capacity: Other is never negative", IpodCapacity.From(100, 80, 50, null).Other == 0);

        var shareCases = new[] { c, tight, frees, none, IpodCapacity.From(160 * gb, 1 * gb, 120 * gb, new IpodSyncPlan { FreeAfter = -5 * gb }),
            IpodCapacity.From(0, 0, 0, null), IpodCapacity.From(100, 0, 150, null) };
        var okShares = shareCases.All(x =>
        {
            var (m, o, s, f) = x.Shares();
            return new[] { m, o, s, f }.All(v => v is >= 0 and <= 1) && m + o + s + f <= 1.0000001;
        });
        t.True("capacity: every share is 0..1 and they never add up to more than 1, even when the plan doesn't fit", okShares);
        t.True("capacity: a selection that fits beside Other and the reserve", c.SelectionFits(10 * gb) && !c.SelectionFits(150 * gb));

        var db = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        var doubled = new ITunesDatabase { Header = db.Header, DatasetTypes = db.DatasetTypes, Tracks = db.Tracks.Concat(db.Tracks.Take(1)).ToList(),
            Playlists = db.Playlists, Albums = db.Albums };
        var once = db.Tracks.GroupBy(x => x.DbTrackId).Sum(g => (long)g.First().Size);
        t.True("MusicBytes counts each persistent id once", IpodCapacity.MusicBytes(db) == once && IpodCapacity.MusicBytes(doubled) == once && once > 0);
    }

    private static IpodTrack Ipod(ulong pid, string title, uint size = 0) =>
        new() { DbTrackId = pid, TrackId = (uint)pid, Size = size, Strings = new Dictionary<int, string> { [MhodType.Title] = title } };

    private static Track Song(long id, string title = "Song", long size = 4 * MB) => new() { Id = id, Title = title, Artist = "A", Album = "B", FileSize = size };

    /// <summary>The "Re-convert" section: its title (frees / uses more), tickable lines and its place in the order.</summary>
    private static void ReconvertSection(Check t)
    {
        var aac = new Wheelhouse.Core.Formats.IpodPlan(Wheelhouse.Core.Formats.IpodAction.ToAac, AudioFormat.Aac, 256, "AAC 256");
        var alac = new Wheelhouse.Core.Formats.IpodPlan(Wheelhouse.Core.Formats.IpodAction.ToAlac, AudioFormat.Alac, 0, "ALAC");
        IpodSyncPlan Plan(Wheelhouse.Core.Formats.IpodPlan p2, params (long Id, long Now, long After, bool Unticked)[] songs) => new()
        {
            Reconvert = songs.Select(s => (new IpodPlanItem(IpodSyncPlanner.ReconvertKey(s.Id), "Song " + s.Id, s.After, s.Unticked), Song(s.Id),
                Ipod((ulong)s.Id, "Song " + s.Id, (uint)s.Now))).ToList(),
            Formats = songs.ToDictionary(s => s.Id, s => s.Id == 2 ? p2 : aac),
        };

        var frees = IpodPreview.Sections(Plan(aac, (1, 30 * MB, 10 * MB, false), (2, 30 * MB, 10 * MB, false), (3, 30 * MB, 10 * MB, true)));
        t.True("re-convert: its own section", frees.Count == 1 && frees[0].Kind == IpodPreviewKind.Reconvert && frees[0].CanUntick && frees[0].Count == 3);
        t.Equal("re-convert: title counts the ticked songs and says how much is freed",
            "Convert 2 of 3 songs again | To AAC 256: the target format changed. | frees about 40 MB", All(frees[0]));
        t.True("re-convert: lines are tickable, keyed, with the target and the new size",
            frees[0].Lines.Select(l => l.Key).SequenceEqual(["reconvert:1", "reconvert:2", "reconvert:3"])
            && frees[0].Lines.Select(l => l.Ticked).SequenceEqual([true, true, false])
            && frees[0].Lines.All(l => l.Detail == "→ AAC 256" && l.Bytes == 10 * MB));

        var uses = IpodPreview.Sections(Plan(alac, (1, 5 * MB, 25 * MB, false), (2, 5 * MB, 25 * MB, false)));
        t.Equal("re-convert: bigger files say how much more they use, and mixed targets say \"other formats\"",
            "Convert 2 songs again | To other formats: the target format changed. | about 40 MB more", All(uses[0]));

        var ordered = Plan(aac, (1, 30 * MB, 10 * MB, false)) with
        {
            Add = [(new IpodPlanItem("add:9", "Nine", MB), Song(9))],
            Remove = [(new IpodPlanItem("remove:x", "Gone", MB), Ipod(0x99, "Gone", (uint)MB))],
        };
        t.True("re-convert: the section sits between Add and Remove",
            IpodPreview.Sections(ordered).Select(s => s.Kind).SequenceEqual([IpodPreviewKind.Add, IpodPreviewKind.Reconvert, IpodPreviewKind.Remove]));
    }

    /// <summary>A section's title, reason and size in one text.</summary>
    private static string All(IpodPreviewSection s) => $"{s.Title} | {s.Reason} | {s.SizeText}";

    private static void Sections(Check t, string dir)
    {
        var empty = new IpodSyncPlan();
        t.True("preview: an empty plan has no sections and IsEmpty", IpodPreview.IsEmpty(empty) && IpodPreview.Sections(empty).Count == 0);

        // Titles for many, one, and some unticked.
        IpodSyncPlan Adds(int n, params int[] unticked) => new()
        {
            Add = Enumerable.Range(1, n).Select(i => (new IpodPlanItem($"add:{i}", $"Song {i}", 4 * MB, unticked.Contains(i)), Song(i))).ToList(),
        };
        string AddTitle(IpodSyncPlan p) => All(IpodPreview.Sections(p).Single());
        t.Equal("preview: add title for many songs", "Add 12 songs | Not on the iPod yet. | 48 MB", AddTitle(Adds(12)));
        t.Equal("preview: add title for one song", "Add 1 song | Not on the iPod yet. | 4 MB", AddTitle(Adds(1)));
        t.Equal("preview: add title with some unticked counts only the ticked ones", "Add 10 of 12 songs | Not on the iPod yet. | 40 MB", AddTitle(Adds(12, 3, 4)));
        var addSection = IpodPreview.Sections(Adds(3, 2)).Single();
        t.True("preview: add lines are ticked exactly when the item isn't unticked",
            addSection is { Kind: IpodPreviewKind.Add, CanUntick: true, Count: 3 }
            && addSection.Lines.Select(l => l.Ticked).SequenceEqual([true, false, true])
            && addSection.Lines.All(l => l.Key is not null && l.Bytes == 4 * MB));

        // Conversions: the Add title counts them and names the format; each converted line shows its target.
        var alac = new Wheelhouse.Core.Formats.IpodPlan(Wheelhouse.Core.Formats.IpodAction.ToAlac, AudioFormat.Alac, 0, "ALAC");
        var alac16 = new Wheelhouse.Core.Formats.IpodPlan(Wheelhouse.Core.Formats.IpodAction.ToAlacDownsampled, AudioFormat.Alac, 0, "ALAC 16/48");
        var aac = new Wheelhouse.Core.Formats.IpodPlan(Wheelhouse.Core.Formats.IpodAction.ToAac, AudioFormat.Aac, 256, "AAC 256");
        var copy = new Wheelhouse.Core.Formats.IpodPlan(Wheelhouse.Core.Formats.IpodAction.Copy, AudioFormat.Mp3, 192, "MP3");
        var conv = Adds(4, 4) with { Formats = new Dictionary<long, Wheelhouse.Core.Formats.IpodPlan> { [1] = alac, [2] = alac16, [3] = copy, [4] = alac } };
        var convSection = IpodPreview.Sections(conv).Single();
        t.Equal("preview: add title counts the ticked conversions and names the format", "Add 3 of 4 songs | Not on the iPod yet. 2 are converted to ALAC. | 12 MB", All(convSection));
        t.True("preview: each converted line shows its target, copies show nothing",
            convSection.Lines.Select(l => l.Detail).SequenceEqual(["→ ALAC", "→ ALAC 16/48", null, "→ ALAC"]),
            string.Join(" | ", convSection.Lines.Select(l => l.Detail)));
        var mixed = Adds(2) with { Formats = new Dictionary<long, Wheelhouse.Core.Formats.IpodPlan> { [1] = alac, [2] = aac } };
        t.Equal("preview: mixed conversions say \"other formats\"", "Add 2 songs | Not on the iPod yet. 2 are converted to other formats. | 8 MB", AddTitle(mixed));
        t.Equal("preview: AAC conversions name the bitrate", "Add 1 song | Not on the iPod yet. 1 is converted to AAC 256. | 4 MB",
            AddTitle(Adds(1) with { Formats = new Dictionary<long, Wheelhouse.Core.Formats.IpodPlan> { [1] = aac } }));

        // Update (tags, cover, replaced audio), Remove, Review, Skipped, Plays, Playlists.
        var changed = Song(1, "New title"); var sameTags = Song(2, "Same"); var coverOnly = Song(3, "Cover"); var replaced = Song(4, "Replaced");
        var onIpodChanged = new IpodTrack { DbTrackId = 0x11, Strings = new Dictionary<int, string> { [MhodType.Title] = "Old title", [MhodType.Artist] = "A", [MhodType.Album] = "B" } }; var onIpodSame = new IpodTrack { DbTrackId = 0x12, Strings = new Dictionary<int, string> { [MhodType.Title] = "Same", [MhodType.Artist] = "A", [MhodType.Album] = "B" } };
        var onIpodCover = new IpodTrack { DbTrackId = 0x13, Strings = new Dictionary<int, string> { [MhodType.Title] = "Cover", [MhodType.Artist] = "A", [MhodType.Album] = "B" } };
        var plan = new IpodSyncPlan
        {
            Update =
            [
                (new IpodPlanItem("update:1", "One", 0), changed, onIpodChanged),
                (new IpodPlanItem("update:2", "Two", 0, true), sameTags, onIpodSame),
                (new IpodPlanItem("update:3", "Three", 0), coverOnly, onIpodCover),
            ],
            ReplaceAudio = [(new IpodPlanItem("replace:4", "Four", 4 * MB), replaced, Ipod(0x14, "Replaced"))],
            NewCoverHashes = new Dictionary<long, string?> { [3] = "h" },
            Remove = [(new IpodPlanItem("remove:a", "Gone A", 3 * MB), Ipod(0x21, "A", (uint)(3 * MB))), (new IpodPlanItem("remove:b", "Gone B", 6 * MB, true), Ipod(0x22, "B", (uint)(6 * MB)))],
            Review = [new IpodReviewItem(Ipod(0x31, "Mystery"), [])],
            Skipped = [(Song(5, "Flac"), new Wheelhouse.Core.Formats.IpodPlan(), "needs conversion")],
        };
        var sections = IpodPreview.Sections(plan);
        t.True("preview: sections come in the fixed order", sections.Select(s => s.Kind).SequenceEqual(
            [IpodPreviewKind.Update, IpodPreviewKind.Remove, IpodPreviewKind.Skipped, IpodPreviewKind.Review]));
        var update = sections[0];
        t.Equal("preview: update title counts unticked ones out", "Update 3 of 4 songs", update.Title);
        t.True("preview: update lines say what changed", update.Lines[0].Detail == "title" && update.Lines[1].Detail == "tags"
            && update.Lines[2].Detail == "cover" && update.Lines[3].Detail == "new audio file", string.Join(" | ", update.Lines.Select(l => l.Detail)));
        t.True("preview: update lines tick with their items", update.Lines.Select(l => l.Ticked).SequenceEqual([true, false, true, true]) && update.CanUntick);
        t.Equal("preview: remove title with bytes of the ticked ones", "Remove 1 of 2 songs | Not chosen any more, or no longer in your library. | 3 MB", All(sections[1]));
        t.True("preview: remove lines carry the iPod song's size", sections[1].Lines.Select(l => l.Bytes).SequenceEqual([3 * MB, 6 * MB]) && sections[1].CanUntick);
        t.Equal("preview: review title (one)", "1 iPod song not in your library", sections[3].Title);
        t.True("preview: review line says it isn't in the library, has no key and can't be unticked",
            sections[3].Lines[0] is { Key: null, Detail: "not in your library" } && !sections[3].CanUntick);
        t.Equal("preview: skipped title", "Skip 1 song | Needs conversion | ", All(sections[2]));
        t.True("preview: skipped line keeps its reason", sections[2].Lines[0] is { Key: null, Detail: "needs conversion" });
        t.True("preview: a plan with changes isn't empty", !IpodPreview.IsEmpty(plan));

        var two = new IpodSyncPlan { Review = [new IpodReviewItem(Ipod(0x31, "A"), [Song(1), Song(2)]), new IpodReviewItem(Ipod(0x32, "B"), [])] };
        var review = IpodPreview.Sections(two).Single();
        t.True("preview: review title (many) and the possible matches", review.Title == "2 iPod songs not in your library"
            && review.Lines[0].Detail == "2 possible matches");

        var playsPlan = new IpodSyncPlan
        {
            PlaysAndRatings =
            [
                new IpodPlaysChange(Song(1, "P1"), Ipod(1, "P1"),
                    new PlaysOutcome(new SideValues(80, 3, 0), new SideValues(80, 3, 0), true), new SideValues(80, 3, 0), new SideValues(0, 0, 0)),
                new IpodPlaysChange(Song(2, "P2"), Ipod(2, "P2"),
                    new PlaysOutcome(new SideValues(80, 0, 0), new SideValues(80, 0, 0), false), new SideValues(0, 0, 0), new SideValues(80, 0, 0)),
            ],
            Playlists =
            [
                new IpodPlaylistPlan(IpodPlaylistAction.Create, new Playlist { Id = 1, Name = "Road trip" }, null, "Road trip", Enumerable.Range(1, 24).Select(i => (long)i).ToList()),
                new IpodPlaylistPlan(IpodPlaylistAction.Create, new Playlist { Id = 2, Name = "Two" }, null, "Two", [1L]),
                new IpodPlaylistPlan(IpodPlaylistAction.Update, new Playlist { Id = 3, Name = "Gym" }, 9, "Gym", Enumerable.Range(1, 31).Select(i => (long)i).ToList()),
                new IpodPlaylistPlan(IpodPlaylistAction.Delete, null, 10, "Old mix", []),
            ],
        };
        var both = IpodPreview.Sections(playsPlan);
        t.True("preview: plays then playlists", both.Select(s => s.Kind).SequenceEqual([IpodPreviewKind.Plays, IpodPreviewKind.Playlists]));
        t.Equal("preview: plays title", "Plays and ratings of 2 songs", both[0].Title);
        t.True("preview: plays lines say plays and where the rating came from", both[0].Lines[0].Detail == "+3 plays from iPod, rating from iPod"
            && both[0].Lines[1].Detail == "rating from Wheelhouse" && both[0].Lines.All(l => l.Key is null), string.Join(" | ", both[0].Lines.Select(l => l.Detail)));
        // Where the song was played, not where the plays go (averyislost, Dec 22 2026).
        string PlaysLine(int library, int ipod, int after) => IpodPreview.Sections(new IpodSyncPlan
        {
            PlaysAndRatings = [new IpodPlaysChange(Song(1, "P"), Ipod(1, "P"), new PlaysOutcome(new SideValues(0, after, 0), new SideValues(0, after, 0), false),
                new SideValues(0, ipod, 0), new SideValues(0, library, 0))],
        }).Single().Lines[0].Detail!;
        // Where a book or episode was stopped ("place from iPod" said nothing to averyislost, Dec 22 2026).
        string PlaceLine(long library, long ipod, long after) => IpodPreview.Sections(new IpodSyncPlan
        {
            PlaysAndRatings = [new IpodPlaysChange(Song(1, "P"), Ipod(1, "P"), new PlaysOutcome(new SideValues(0, 0, 0, after), new SideValues(0, 0, 0, after), false),
                new SideValues(0, 0, 0, ipod), new SideValues(0, 0, 0, library))],
        }).Single().Lines[0].Detail!;
        t.Equal("preview: an episode stopped on the iPod says where", "stopped at 0:29 on iPod", PlaceLine(library: 0, ipod: 29_040, after: 29_040));
        t.Equal("preview: one stopped in Wheelhouse too", "stopped at 1:02:45 in Wheelhouse", PlaceLine(library: 3_765_000, ipod: 0, after: 3_765_000));
        t.Equal("preview: finished or started over", "back to the start on iPod", PlaceLine(library: 29_040, ipod: 0, after: 0));
        t.Equal("preview: a play made in Wheelhouse says so", "+1 play from Wheelhouse", PlaysLine(library: 5, ipod: 4, after: 5));
        t.Equal("preview: plays made on both sides are both named", "+2 plays from iPod, +1 play from Wheelhouse", PlaysLine(library: 5, ipod: 6, after: 7));
        t.Equal("preview: playlists title leaves out nothing it needs and counts each kind",
            "Playlists: 2 to add, 1 to update, 1 to remove | Other playlists on the iPod are left alone. | ", All(both[1]));
        t.True("preview: playlist lines", both[1].Lines.Select(l => l.Label).SequenceEqual(
            ["Add “Road trip” (24 songs)", "Add “Two” (1 song)", "Update “Gym” (31 songs)", "Remove “Old mix”"]) && both[1].Lines.All(l => l.Key is null));
        var onlyRemove = IpodPreview.Sections(new IpodSyncPlan { Playlists = [playsPlan.Playlists[3]] }).Single();
        t.True("preview: playlist title leaves out the zero parts",
            onlyRemove.Title == "Playlists: 1 to remove");

        // A full plan from the planner scenario has every kind of line in the documented order.
        var db = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-helpers-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        try
        {
            var s = new IpodSyncScenario { Folder = work, Database = db };
            var full = IpodSyncPlanner.Plan(s.FullInput(IpodSyncScenario.Snapshot(db, 50_000_000_000)));
            var kinds = IpodPreview.Sections(full).Select(x => (int)x.Kind).ToList();
            t.True("preview: a real plan's sections are in order with no repeats", kinds.SequenceEqual(kinds.Order().Distinct()) && kinds.Count >= 5,
                string.Join(",", kinds));
            var adds = IpodPreview.Sections(full).First(x => x.Kind == IpodPreviewKind.Add);
            t.True("preview: a real plan's unticked add shows as unticked", adds.Lines.Single(l => l.Key == "add:202").Ticked == false
                && adds.Lines.Single(l => l.Key == "add:200").Ticked && adds.Title.StartsWith("Add 2 of 3 songs") && adds.Reason!.EndsWith(" 1 is converted to ALAC.")
                && adds.Lines.Single(l => l.Key == "add:201").Detail == "→ ALAC", adds.Title);
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    private static void Texts(Check t)
    {
        var us = new CultureInfo("en-US");
        t.Equal("text: not synced yet", "Not synced with Wheelhouse yet", IpodPageText.SyncedTag(null, TimeZoneInfo.Utc, us));
        var newYork = TimeZoneInfo.CreateCustomTimeZone("test-eastern", TimeSpan.FromHours(-5), "test", "test");
        t.Equal("text: synced tag in the iPod owner's time", "Synced Wednesday, December 9, 2026 at 4:12 PM",
            IpodPageText.SyncedTag(new DateTime(2026, 12, 9, 21, 12, 0, DateTimeKind.Utc), newYork, us));

        var ok = new IpodSyncResult(true, "Synced: 12 added, 3 updated, 0 removed.", 12, 3, 0, [], null, null);
        t.Equal("text: result line", "Last sync: Added 12, updated 3, removed 0. Synced 4:12 PM.", IpodPageText.ResultLine(ok, new DateTime(2026, 12, 9, 16, 12, 0), us));
        var refused = new IpodSyncResult(false, "Something went wrong. Nothing was changed.", 0, 0, 0, [], null, null);
        t.Equal("text: a failed result shows its own message", refused.Message, IpodPageText.ResultLine(refused, DateTime.Now, us));
        t.Equal("text: iPod gone after a failed sync", IpodPageText.Unplugged, IpodPageText.FailureMessage(refused, ipodStillThere: false));
        t.Equal("text: iPod still there keeps the runner's message", refused.Message, IpodPageText.FailureMessage(refused, ipodStillThere: true));
        var halfDone = new IpodSyncResult(false, "The sync stopped: disk error. Wheelhouse first finished an earlier sync.", 0, 0, 0, [], null, null);
        var after = IpodPageText.FailureMessage(halfDone, ipodStillThere: false);
        t.True("text: iPod gone after the runner changed things doesn't promise nothing changed",
            after == IpodPageText.UnpluggedAfterChange && !after.Contains("Nothing was changed"));
        t.True("text: iPod gone with the sentence in the runner's message uses the full unplugged text",
            IpodPageText.FailureMessage(refused, ipodStillThere: false) == IpodPageText.Unplugged);
        t.Equal("text: a synced result keeps its message even if the iPod is gone", ok.Message, IpodPageText.FailureMessage(ok, ipodStillThere: false));

        var stopped = ok with { Message = "Stopped: 120 of 3,069 songs added. Sync again to add the rest.", Incomplete = true };
        t.Equal("text: a sync stopped part way shows its message, not the counts", stopped.Message, IpodPageText.ResultLine(stopped, DateTime.Now, us));
        t.Equal("text: conversion progress", "Converting and copying 120 of 3,069…", IpodSyncRunner.ConvertingStep(120, 3069));

        t.Equal("text: big removal warning", "This sync removes 3,790 songs from your iPod. Open the Remove line to check them first.", IpodPageText.BigRemoval(3790));
        t.Equal("text: not enough space", "Not enough space: this sync needs 50 MB more. Unselect some playlists or artists.", IpodPageText.NotEnoughSpace(50 * MB));
        t.Equal("text: detail line", "149 GB · FAT32", IpodPageText.DetailLine(160_000_000_000, "FAT32"));
        t.Equal("text: detail line without a format", "149 GB", IpodPageText.DetailLine(160_000_000_000, ""));
        t.Equal("text: picker total (fits)", "1,204 songs · 5.1 GB · fits", IpodPageText.PickerTotal(1204, (long)(5.1 * 1024 * 1024 * 1024), true));
        t.Equal("text: picker total (one song, doesn't fit)", "1 song · 4 MB · doesn't fit", IpodPageText.PickerTotal(1, 4 * MB, false));
        t.Equal("text: row count (many)", "12 songs · 48 MB", IpodPageText.RowCount(12, 48 * MB));
        t.Equal("text: row count (one)", "1 song · 4 MB", IpodPageText.RowCount(1, 4 * MB));
        t.Equal("text: read failure", "Wheelhouse couldn't read this iPod (the disk is gone). Unplug it, plug it back in, and try again.",
            IpodPageText.ReadFailed("the disk is gone"));
        t.Equal("text: eject failure", "Wheelhouse couldn't eject the iPod. Close any program using it and try again.",
            IpodPageText.EjectFailed("Close any program using it and try again."));

        var refusals = new[] { IpodPageText.Unplugged, IpodPageText.PreviewChanged };
        t.True("text: refusals that change nothing say so", refusals.All(r => r.Contains("Nothing was changed.")));
        t.True("text: no message shows the iPod's ID", new[] { IpodPageText.LoadedFromBackup, IpodPageText.NeedsRecovery, IpodPageText.StartFreshQuestion,
            IpodPageText.Unplugged, IpodPageText.Ejected, IpodPageText.Disconnected }.All(m => !m.Contains(IpodSyncRunnerTests.GuidHex)));
    }
}
