using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>CD ripping, Tasks 8 and 9: the CD page and its sidebar entry. Everything is fake (drive, look-ups,
/// converter, watcher) or in a temp folder; no network, no real drive, library or settings.</summary>
internal static class CdPageTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // ---- fakes -----------------------------------------------------------------------------------------------

    internal sealed class FakeReleases : IReleaseLookup
    {
        public ReleaseLookupResult Result = ReleaseLookupResult.NotFound;
        public TaskCompletionSource<ReleaseLookupResult>? Pending;
        public Exception? Throw;
        public int Asked;
        public ManualResetEventSlim? Block;                          // holds up the calling thread
        public async Task<ReleaseLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            Block?.Wait(Patience, ct);
            if (Throw is { } e) throw e;
            return Pending is { } p ? await p.Task.WaitAsync(ct) : Result;
        }
    }

    internal sealed class FakeCovers : ICoverLookup
    {
        public readonly Dictionary<string, byte[]> Covers = new();
        public readonly Dictionary<string, TaskCompletionSource<byte[]?>> Pending = new();
        public readonly List<string> Asked = new();
        /// <summary>The album each was an edition of.</summary>
        public readonly List<string?> Groups = new();
        public async Task<byte[]?> FrontCoverAsync(string releaseId, CancellationToken ct, string? releaseGroupId = null)
        {
            lock (Asked) { Asked.Add(releaseId); Groups.Add(releaseGroupId); }
            // A slow answer to a question that was given up anyway: the page must ignore it.
            return Pending.TryGetValue(releaseId, out var p) ? await p.Task : Covers.GetValueOrDefault(releaseId);
        }
    }

    internal sealed class FakeCoverSearch : ICoverSearch
    {
        public readonly List<CoverQuestion> Asked = new();
        public List<CoverFound> Found = [new([1], "One"), new([2], "Two")];
        public bool Complete = true;
        public Exception? Throw;
        /// <summary>Held up after the covers until this is done (it ignores being given up).</summary>
        public TaskCompletionSource? Pending;
        public Action<CoverFound>? Late;
        public async Task<bool> SearchAsync(CoverQuestion question, Action<CoverFound> found, CancellationToken ct)
        {
            lock (Asked) Asked.Add(question);
            foreach (var cover in Found) found(cover);
            Late = found;
            if (Pending is { } p) await p.Task;
            if (Throw is { } e) throw e;
            return Complete;
        }
    }

    internal sealed class FakeCdWatcher : ICdWatcher
    {
        private IReadOnlyList<CdSeen> _current = [];
        public int LookedAgain, Disposed;
        public IReadOnlyList<CdSeen> Current => _current;
        public event EventHandler? Changed;
        public void Start() { }
        public void LookAgainSoon() { LookedAgain++; }
        public void Set(params CdSeen[] discs) { _current = discs; Changed?.Invoke(this, EventArgs.Empty); }
        public void Dispose() => Disposed++;
    }

    /// <summary>The drive as the page opens it: it counts being closed.</summary>
    private sealed class OpenDrive(ICdDrive inner, Action closed) : ICdDrive, IDisposable
    {
        public DriveIdentity Identity => inner.Identity;
        public CdToc ReadToc() => inner.ReadToc();
        public CdText? ReadCdText() => inner.ReadCdText();
        public void ReadSectors(int lba, int count, Span<byte> into) => inner.ReadSectors(lba, count, into);
        public void Eject() => inner.Eject();
        public void Dispose() => closed();
    }

    /// <summary>One page over the ripper tests' fake disc (3 short songs unless told otherwise).</summary>
    private sealed class PageRig : IDisposable
    {
        public readonly CdRipperTests.Rig Cd;
        public readonly FakeReleases Releases = new();
        public readonly FakeCovers Covers = new();
        public readonly FakeCoverSearch CoverSearch = new();
        public readonly FakeUi Ui = new();
        public readonly AppSettings Settings = new();
        public readonly CdImportServices Services;
        public readonly CdPageViewModel Page;
        public readonly List<string> Log = new();
        public int Saves, Opened, Closed;
        public Func<ICdDrive>? Open;

        public PageRig(int driveOffset = 0, int[]? sectors = null, bool converter = true, Action<PageRig>? setup = null)
        {
            Cd = new CdRipperTests.Rig(driveOffset, sectors) { DriveOffset = driveOffset };
            Settings.RipFolder = Cd.Music;
            Settings.RipFormat = RipCodec.Mp3;
            Settings.RipAccuracy = RipAccuracy.FastChecked;
            Settings.DriveOffsets = new() { ["FAKE|RIPPER|1.0"] = driveOffset };
            Services = new CdImportServices
            {
                Releases = Releases,
                Covers = Covers,
                CoverSearch = CoverSearch,
                Ripper = new CdRipper(Cd.Library, Cd.Database, converter ? Cd.Encoder : null, Cd.Access, Cd.Temp),
                OpenDrive = _ =>
                {
                    Interlocked.Increment(ref Opened);
                    return new OpenDrive(Open?.Invoke() ?? Cd.Drive, () => Interlocked.Increment(ref Closed));
                },
                Settings = Settings,
                SaveSettings = () => Interlocked.Increment(ref Saves),
                WatchFolders = () => Cd.Library.WatchFolders,
                Ui = Ui,
                OnError = (what, e) => { lock (Log) Log.Add($"{what}: {e.Message}"); },
            };
            setup?.Invoke(this);
            Page = new CdPageViewModel(new CdSeen("D:\\", Cd.Drive.Toc), Services);
        }

        public async Task<PageRig> LoadedAsync()
        {
            _ = Page.LoadAsync();
            await IdleAsync();
            (Opened, Closed) = (0, 0);   // it was opened for the names on the CD; the checks count from here
            return this;
        }

        public Task IdleAsync() => Page.WhenIdleAsync().WaitAsync(Patience);

        public async Task ImportAsync()
        {
            Page.ImportCommand.Execute(null);
            await IdleAsync();
        }

        public string Statuses => string.Join(" | ", Page.Songs.Select(s => $"{s.Number}: {s.StatusText}"));

        public void Dispose()
        {
            Page.Dispose();
            Cd.Dispose();
        }
    }

    internal static ReleaseChoice Release(string id, string album, int songs, int year = 1999, string artist = "The Band") =>
        new(id, album, artist, year, "Rock", 1, 1, Enumerable.Range(1, songs).Select(n => new ReleaseTrack(n, $"{album} {n}", n == 2 ? "Guest" : artist)).ToList(), false, Country: "GB");

    private static bool Until(Func<bool> done) => SpinWait.SpinUntil(done, Patience);

    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("CD page (fake drive, look-ups and converter):");
        await Names(t);
        await NamesOnTheCd(t);
        await LookUpCover(t);
        await SeveralReleases(t);
        await LookupTrouble(t);
        await TypingDuringTheLookup(t);
        await SettingsAreKept(t);
        await Example(t);
        await Importing(t);
        await AlreadyInTheFolder(t);
        ExistingSongsQuestions(t);
        await ImportOff(t);
        await DriveTrouble(t);
        await Crash(t);
        await Offsets(t);
        await WaitingSongs(t);
        await StopAndFinishing(t);
        await EjectFromPage(t);
        await SharedIpodAccess(t);
        OneHandler(t);
        Console.WriteLine("CDs under DEVICES (fake watcher):");
        await Sidebar(t);
        await MusicFoldersChange(t);
        await SidebarDuringImport(t);
        await StatusLine(t);
        await Closing(t);
        await Taskbar(t);
        Console.WriteLine("Practice CD:");
        await Practice(t);
    }

    /// <summary>The practice mode's CD, over the fake converter (the media check uses the real one).</summary>
    private static async Task Practice(Check t)
    {
        using var rig = new CdRipperTests.Rig(0);
        var ui = new FakeUi { PickFolderAnswer = Path.Combine(rig.Root, "chosen") };
        var settings = new AppSettings { RipFolder = Path.Combine(rig.Root, "real"), RipFormat = RipCodec.Mp3, RipAccuracy = RipAccuracy.FastChecked, RipEjectWhenDone = true, RipAddToIpod = true, RipFolderLayout = RipFolderLayout.Album };
        var cd = new PracticeCd(TimeSpan.Zero, TimeSpan.Zero);
        using var services = cd.Services(rig.Library, null, rig.Encoder, settings, () => { }, ui, rig.Music, rig.Temp);
        t.True("practice: starts from the usual settings, in its own folder", settings is { RipFormat: null, RipAccuracy: null, RipFolderLayout: null, RipEjectWhenDone: null, RipAddToIpod: null } && settings.RipFolder == rig.Music);
        using var page = new CdPageViewModel(cd.Watcher.Current[0], services);
        _ = page.LoadAsync();
        await page.WhenIdleAsync().WaitAsync(Patience);
        t.True("practice: five songs, several releases and a cover", page.Songs.Count == 5 && page.Releases.Count >= 2 && page.Cover is not null);
        page.ChangeFolderCommand.Execute(null);
        t.Equal("practice: a real folder can't be chosen", rig.Music, settings.RipFolder);
        page.EjectCommand.Execute(null);
        await page.WhenIdleAsync().WaitAsync(Patience);
        t.True("practice: Eject takes the CD away", Until(() => cd.Watcher.Current.Count == 0));

        var named = new PracticeCd(TimeSpan.Zero, TimeSpan.Zero, cdText: true);
        using var namedServices = named.Services(rig.Library, null, rig.Encoder, settings, () => { }, ui, rig.Music, rig.Temp);
        using var second = new CdPageViewModel(named.Watcher.Current[0], namedServices);
        _ = second.LoadAsync();
        await second.WhenIdleAsync().WaitAsync(Patience);
        t.True("practice: with names on the CD, and the cover and year of the release that fits", second is { Album: "Five Quiet Tones", YearText: "1998", LookupNote: CdPageViewModel.CdNote, SelectedRelease.FromCd: true } && second.Cover is not null, second.LookupNote);
    }

    // ---- the names on the CD itself ------------------------------------------------------------------------------

    private static PageRig Named(CdText text, Action<PageRig>? setup = null) => new(setup: r =>
    {
        r.Cd.Drive.Text = text;
        setup?.Invoke(r);
    });

    private static CdText OnCd => CdTextTests.Text("It's Been Awful", "The Band", ("Alpha", ""), ("Beta", "Guest"), ("Gamma", ""));
    private const string CdTitles = "Alpha/The Band, Beta/Guest, Gamma/The Band";
    private static string Titles(CdPageViewModel p) => string.Join(", ", p.Songs.Select(s => s.Title + "/" + s.Artist));

    /// <summary>"Look Up Cover…" on the cover, and its window.</summary>
    private static async Task LookUpCover(Check t)
    {
        var match = Release("b", "It's Been Awful", 3, 2026) with { ReleaseGroupId = "g" };
        using var r = Named(OnCd, x => x.Releases.Result = new ReleaseLookupResult([match, Release("c", "Other", 3) with { ReleaseGroupId = "h" }], false));
        var p = r.Page;
        r.Covers.Pending["b"] = new();
        _ = p.LoadAsync();
        t.True("look up cover: not while the CD's own look-up runs", Until(() => r.Covers.Asked.Count == 1) && !p.LookUpCoverCommand.CanExecute(null));
        r.Covers.Pending["b"].SetResult(null);
        await r.IdleAsync();
        t.True("cover: the album is asked for along with the edition", r.Covers.Groups.SequenceEqual(["g"]));
        t.True("look up cover: possible once that has ended", p.Cover is null && p.LookUpCoverCommand.CanExecute(null));

        r.Ui.OnCoverLookup = _ => { Until(() => r.CoverSearch.Asked.Count == 1); return false; };   // closing gives up a search that hasn't begun
        p.LookUpCoverCommand.Execute(null);
        t.True("look up cover: Cancel changes nothing", p.Cover is null);
        t.True("look up cover: asks for the page's artist and album, and the album already found", Until(() => r.CoverSearch.Asked.Count == 1) && r.CoverSearch.Asked[0] == new CoverQuestion("The Band", "It's Been Awful", "g"));

        CoverLookupViewModel? window = null;
        r.Ui.OnCoverLookup = w =>
        {
            window = w;
            t.True("look up cover: the covers found are listed", Until(() => !w.IsSearching) && w.Covers.Select(c => c.Label).SequenceEqual(["One", "Two"]) && w.Status == "2 covers found." && !w.CanUse, w.Status);
            w.Selected = w.Covers[1];
            return w.CanUse;
        };
        p.LookUpCoverCommand.Execute(null);
        t.True("look up cover: the chosen one is the page's", p.Cover is [2]);
        p.SelectedRelease = p.Releases[2];
        await r.IdleAsync();
        t.True("look up cover: … and stays when another release is chosen", p is { Album: "Other", CanImport: true } && p.Cover is [2] && r.Covers.Asked.Count == 1);
        r.CoverSearch.Late!(new CoverFound([3], "Late"));
        t.Equal("look up cover: a closed window takes nothing more in", 2, window!.Covers.Count);
        p.Album = "Typed";
        p.AlbumArtist = CdPageViewModel.UnknownArtist;
        r.Ui.OnCoverLookup = w => { Until(() => !w.IsSearching); return false; };
        p.LookUpCoverCommand.Execute(null);
        t.True("look up cover: a typed album is asked for by its name only, and \"Unknown Artist\" isn't a name", r.CoverSearch.Asked[^1] == new CoverQuestion("", "Typed"), r.CoverSearch.Asked[^1].ToString());
        await r.ImportAsync();
        t.True("look up cover: the songs get the chosen cover", r.Cd.Encoder.Tags.Count > 0 && r.Page.Cover is [2]);

        // The window by itself.
        var search = new FakeCoverSearch();
        var ui = new FakeUi();
        using (var w = new CoverLookupViewModel(search, ui, new CoverQuestion("", "")))
        {
            await w.SearchAsync();
            t.True("look up cover window: without an album it asks for one", search.Asked.Count == 0 && w.Status == CoverLookupViewModel.AskForNames && !w.SearchCommand.CanExecute(null));
            w.Album = " X ";
            t.True("look up cover window: … then it can search", w.SearchCommand.CanExecute(null));
            search.Pending = new();
            var first = w.SearchAsync();
            t.True("look up cover window: covers show while it still searches", Until(() => w.Covers.Count == 2) && w is { IsSearching: true, Status: CoverLookupViewModel.Searching } && search.Asked[0].Album == "X");
            var (late, hold) = (search.Late!, search.Pending);
            w.Selected = w.Covers[0];
            (search.Pending, search.Found, search.Complete) = (null, [new([9], "Nine")], false);
            await w.SearchAsync();
            late(new CoverFound([3], "Late"));
            hold.SetResult();
            await first;
            t.True("look up cover window: a new search replaces the old one's covers, even late ones", w is { IsSearching: false, CanUse: false } && w.Covers.Single().Label == "Nine" && w.Status == "1 cover found." + CoverLookupViewModel.SomeMissing, w.Status);
            (search.Found, search.Complete) = ([], true);
            await w.SearchAsync();
            t.Equal("look up cover window: nothing found", CoverLookupViewModel.NoneFound, w.Status);
            search.Complete = false;
            await w.SearchAsync();
            t.Equal("look up cover window: no answer", CoverLookupViewModel.NoAnswer, w.Status);
            search.Throw = new InvalidOperationException("odd");
            await w.SearchAsync();
            t.True("look up cover window: something unforeseen ends the search", w is { IsSearching: false, Status: CoverLookupViewModel.NoAnswer });
        }
    }

    private static async Task NamesOnTheCd(Check t)
    {
        using var r = Named(OnCd);
        var p = r.Page;
        r.Releases.Pending = new();
        r.Covers.Covers["b"] = [7];
        _ = p.LoadAsync();
        t.True("cd names: they are there before MusicBrainz has answered", Until(() => !p.IsLookingUp) && p is { Album: "It's Been Awful", AlbumArtist: "The Band", Name: "It's Been Awful", LookupNote: CdPageViewModel.CdNote, ShowReleases: false } && Titles(p) == CdTitles, Titles(p));
        t.True("cd names: the drive is closed again", Until(() => r.Closed == 1) && r.Opened == 1);
        t.True("cd names: Import waits for the cover and year", p.ImportOffReason == CdPageViewModel.GettingCover);
        p.Songs[0].Title = "Alpha!";
        var order = new List<string>();
        p.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(p.Releases) or nameof(p.SelectedRelease)) order.Add($"{e.PropertyName} {p.SelectedRelease is not null}"); };
        r.Releases.Pending.SetResult(new ReleaseLookupResult([Release("a", "Another Album", 3, 1970), Release("b", "IT’S BEEN AWFUL", 3, 2026)], false));
        await r.IdleAsync();
        t.True("cd names: MusicBrainz adds the year, genre and cover of the album that fits", p is { YearText: "2026", Genre: "Rock", CanImport: true, LookupNote: CdPageViewModel.CdNote } && p.Cover is [7], $"{p.YearText} {p.LookupNote}");
        t.Equal("cd names: nothing is chosen while the list of releases changes (the drop-down would show a blank)", "SelectedRelease False, Releases False, SelectedRelease True", string.Join(", ", order));
        t.True("cd names: … and changes no name, typed ones included", p.Album == "It's Been Awful" && Titles(p) == CdTitles.Replace("Alpha", "Alpha!"), Titles(p));
        t.True("cd names: MusicBrainz's releases can be chosen instead", p.ShowReleases && p.Releases.Select(x => x.Description).SequenceEqual(["Names on the CD: It's Been Awful", "Another Album (1970, GB)", "IT’S BEEN AWFUL (2026, GB)"]), string.Join(" | ", p.Releases.Select(x => x.Description)));
        p.SelectedRelease = p.Releases[2];
        await r.IdleAsync();
        t.True("cd names: … the note says whose names they are, so the list stays in view", p is { Album: "IT’S BEEN AWFUL", LookupNote: CdPageViewModel.OtherNamesNote });
        p.SelectedRelease = p.Releases[0];
        await r.IdleAsync();
        t.True("cd names: … and back", p is { Album: "It's Been Awful", YearText: "2026", LookupNote: CdPageViewModel.CdNote } && p.Cover is [7] && Titles(p) == CdTitles);
        await r.ImportAsync();
        t.True("cd names: the songs are imported with them", r.Cd.Encoder.Tags[2] is { Title: "Beta", Artist: "Guest", Album: "It's Been Awful", Year: 2026, MusicBrainzReleaseId: "b" });

        // MusicBrainz is busy or offline: the names are there all the same.
        using var busy = Named(OnCd, x => x.Releases.Result = ReleaseLookupResult.Unavailable);
        await busy.LoadedAsync();
        p = busy.Page;
        t.True("cd names, MusicBrainz busy: the names are used and it can be tried again", p is { Album: "It's Been Awful", CanImport: true, CanLookUpAgain: true, ShowReleases: false, LookupNote: CdPageViewModel.CdNote + CdPageViewModel.CdOfflineNote } && Titles(p) == CdTitles && busy.Covers.Asked.Count == 0, p.LookupNote);
        p.Songs[2].Title = "Gamma!";
        p.Genre = "Rap";
        busy.Releases.Result = new ReleaseLookupResult([Release("b", "It's Been Awful", 3, 2026)], false);
        busy.Covers.Covers["b"] = [8];
        p.LookUpAgainCommand.Execute(null);
        t.True("cd names: \"Try again\" keeps them meanwhile", p is { IsLookingUp: false, CanImport: false, Name: "It's Been Awful" });
        await busy.IdleAsync();
        t.True("cd names: … and brings the year and cover, not over what was typed", p is { YearText: "2026", Genre: "Rap", CanLookUpAgain: false, LookupNote: CdPageViewModel.CdNote } && p.Cover is [8] && p.Songs[2].Title == "Gamma!", $"{p.YearText} {p.Genre}");
        t.Equal("cd names: … without reading the CD's names again", 1, busy.Cd.Drive.TextReads);

        // MusicBrainz doesn't have it.
        using var only = await Named(OnCd).LoadedAsync();
        t.True("cd names, not in MusicBrainz: the names are used, and the note says why there is no cover", only.Page is { Album: "It's Been Awful", YearText: "", CanLookUpAgain: false, CanImport: true, LookupNote: CdPageViewModel.CdNote + CdPageViewModel.CdOnlyNote } && only.Page.Cover is null && only.Covers.Asked.Count == 0, only.Page.LookupNote);
        await only.ImportAsync();
        t.True("cd names, not in MusicBrainz: no made-up ids, year or disc number in the files", only.Cd.Encoder.Tags[1] is { Title: "Alpha", Album: "It's Been Awful", Year: 0, DiscNumber: 0, MusicBrainzReleaseId: null });

        // Only other albums of the same length.
        using var wrong = Named(OnCd, x => x.Releases.Result = new ReleaseLookupResult([Release("a", "Another Album", 3, 1970)], false));
        await wrong.LoadedAsync();
        t.True("cd names, MusicBrainz has another album: the CD is believed; the other one is only offered", wrong.Page is { Album: "It's Been Awful", YearText: "", ShowReleases: true } && wrong.Covers.Asked.Count == 0);

        // Typed before the CD's names came.
        using var typed = Named(OnCd, x => x.Releases.Result = new ReleaseLookupResult([Release("b", "It's Been Awful", 3, 2026)], false));
        typed.Releases.Pending = null;
        using var opening = new ManualResetEventSlim();
        typed.Open = () => { opening.Wait(Patience); return typed.Cd.Drive; };
        _ = typed.Page.LoadAsync();
        typed.Page.Album = "Mine";
        opening.Set();
        await typed.IdleAsync();
        t.True("cd names: what was typed first is kept; they are offered", typed.Page is { Album: "Mine", SelectedRelease: null, ShowReleases: true, LookupNote: CdPageViewModel.CdOfferNote, CanImport: true }, typed.Page.LookupNote);
        typed.Page.SelectedRelease = typed.Page.Releases[0];
        await typed.IdleAsync();
        t.True("cd names: … and choosing them uses them", typed.Page is { Album: "It's Been Awful", YearText: "2026", LookupNote: CdPageViewModel.CdNote } && Titles(typed.Page) == CdTitles);

        // Only some names.
        var part = CdTextTests.Text("Half an Album", "The Band", ("Alpha", ""), ("", ""), ("Gamma", ""));
        using var known = Named(part, x => x.Releases.Result = new ReleaseLookupResult([Release("a", "Theirs", 3)], false));
        await known.LoadedAsync();
        t.True("cd names with gaps: MusicBrainz's are used when it has them", known.Page is { Album: "Theirs", LookupNote: null, ShowReleases: false });
        using var gaps = Named(part);
        await gaps.LoadedAsync();
        t.True("cd names with gaps: used when MusicBrainz has none", gaps.Page is { Album: "Half an Album", IsLookingUp: false, CanImport: true } && Titles(gaps.Page) == "Alpha/The Band, Track 02/The Band, Gamma/The Band"
            && gaps.Page.LookupNote == CdPageViewModel.CdPartNote + CdPageViewModel.CdOnlyNote, gaps.Page.LookupNote);

        // The drive can't help.
        using var other = Named(OnCd, x => x.Cd.Drive.OnToc = _ => x.Cd.Drive.Toc = new CdToc([new CdTrack(1, 0, true)], 900));
        await other.LoadedAsync();
        t.True("cd names: another disc's aren't read", other.Page.Album == CdPageViewModel.UnknownAlbum && other.Cd.Drive.TextReads == 0);
        using var shut = Named(OnCd, x => x.Open = () => throw new CdReadException(-1, "no", CdReadErrorKind.DriveGone));
        await shut.LoadedAsync();
        using var strange = Named(OnCd, x => x.Open = () => throw new InvalidOperationException("surprise"));
        await strange.LoadedAsync();
        t.True("cd names: a drive that can't be opened leaves it to MusicBrainz; only the unforeseen is logged",
            shut.Page is { LookupNote: CdPageViewModel.NotFoundNote, CanImport: true } && strange.Page is { LookupNote: CdPageViewModel.NotFoundNote, CanImport: true } && shut.Log.Count == 0 && strange.Log.Count == 1);
    }

    // ---- names -----------------------------------------------------------------------------------------------

    private static async Task Names(Check t)
    {
        using var r = new PageRig(sectors: [4500, 9000 + 37, 20]);
        var p = r.Page;
        t.True("page: a song per audio track, all ticked, with its length", p.Songs.Select(s => $"{s.Number} {s.Time} {s.IsTicked}").SequenceEqual(["1 1:00 True", "2 2:00 True", "3 0:00 True"]),
            string.Join(", ", p.Songs.Select(s => $"{s.Number} {s.Time}")));
        t.True("page: the header line counts songs and minutes", p.DetailLine == "3 songs, 3 minutes · Drive D:", p.DetailLine);
        r.Releases.Pending = new();
        r.Releases.Block = new ManualResetEventSlim();
        r.Covers.Covers["a"] = [1, 2, 3];
        var work = p.LoadAsync();
        t.True("look-up: the page doesn't wait for it", !work.IsCompleted && p is { IsLookingUp: true, CanImport: false, ImportOffReason: CdPageViewModel.LookingUp });
        t.True("look-up: until then it is an \"Audio CD\" with numbered songs", p is { Name: "Audio CD", Album: "Unknown Album", AlbumArtist: "Unknown Artist" } && p.Songs[0].Title == "Track 01" && p.Songs[0].Artist == "Unknown Artist");
        t.True("look-up: runs off the UI thread (it is stuck in there while this one carries on)", Until(() => r.Releases.Asked == 1) && !r.Releases.Block.IsSet);
        r.Releases.Block.Set();
        r.Releases.Pending.SetResult(new ReleaseLookupResult([Release("a", "First Album", 3)], false));
        await r.IdleAsync();
        t.True("look-up: fills the header", p is { Album: "First Album", AlbumArtist: "The Band", YearText: "1999", Genre: "Rock", Compilation: false, IsLookingUp: false, IsGettingCover: false });
        t.True("look-up: … and the songs, each with its artist", p.Songs.Select(s => s.Title + "/" + s.Artist).SequenceEqual(["First Album 1/The Band", "First Album 2/Guest", "First Album 3/The Band"]));
        t.True("look-up: the cover comes with it", p.Cover is [1, 2, 3]);
        t.True("look-up: the sidebar's name is the album", p.Name == "First Album");
        t.True("look-up: one match = nothing to choose and nothing to say", !p.ShowReleases && p.LookupNote is null && p.CanImport);

        p.AlbumArtist = "The Band!";
        t.True("names: songs that had the album's artist follow it, others don't", p.Songs.Select(s => s.Artist).SequenceEqual(["The Band!", "Guest", "The Band!"]));
        p.Album = "  ";
        t.Equal("names: a blank album is an \"Audio CD\" in the sidebar", "Audio CD", p.Name);
        p.AllTicked = false;
        t.True("ticks: the heading's box unticks all", p.Songs.All(s => !s.IsTicked) && p.AllTicked == false && p.ImportOffReason == "No songs are ticked.");
        p.Songs[1].IsTicked = true;
        t.True("ticks: … shows a mix", p.AllTicked is null && p.CanImport);
        p.AllTicked = true;
        t.True("ticks: … and ticks all", p.AllTicked == true);
    }

    private static async Task SeveralReleases(Check t)
    {
        using var r = new PageRig();
        r.Releases.Result = new ReleaseLookupResult([Release("a", "First", 3, 1999), Release("b", "Second", 3, 2009)], false);
        r.Covers.Pending["a"] = new();
        r.Covers.Covers["b"] = [2];
        var p = r.Page;
        _ = p.LoadAsync();
        Until(() => p.IsGettingCover && !p.IsLookingUp);   // the look-up's answer is applied on its own thread here; this comes last
        t.True("releases: several = the first is used and a list to choose from", p is { ShowReleases: true, Album: "First", LookupNote: CdPageViewModel.SeveralNote } && p.Releases.Count == 2);
        t.True("releases: each line tells them apart", p.Releases.Select(x => x.Description).Distinct().Count() == 2);
        t.True("releases: Import waits for the cover", p.ImportOffReason == CdPageViewModel.GettingCover);
        p.Songs[0].Title = "Typed";
        p.SelectedRelease = p.Releases[1];
        Until(() => !p.IsGettingCover);
        t.True("releases: picking one refills the names", p is { Album: "Second", YearText: "2009" } && p.Songs[0].Title == "Second 1");
        r.Covers.Pending["a"].SetResult([1]);
        await r.IdleAsync();
        t.True("releases: a late cover of the other one is ignored", p.Cover is [2]);
        t.True("releases: a release without a cover shows none", await NoCover());
        async Task<bool> NoCover()
        {
            r.Covers.Pending.Clear();
            p.SelectedRelease = p.Releases[0];
            await r.IdleAsync();
            return p.Cover is null && p.CanImport;
        }
    }

    private static async Task LookupTrouble(Check t)
    {
        using var r = new PageRig();
        r.Releases.Result = ReleaseLookupResult.Unavailable;
        await r.LoadedAsync();
        var p = r.Page;
        t.True("look-up offline: says so, can be tried again, and importing is still possible", p is { LookupNote: CdPageViewModel.OfflineNote, CanLookUpAgain: true, CanImport: true, Name: "Audio CD" });
        r.Releases.Result = new ReleaseLookupResult([Release("a", "Now", 3)], false);
        p.LookUpAgainCommand.Execute(null);
        await r.IdleAsync();
        t.True("look-up again: fills the names", p is { Album: "Now", LookupNote: null, CanLookUpAgain: false });

        using var none = await new PageRig().LoadedAsync();
        t.True("look-up: an unknown CD says so", none.Page is { LookupNote: CdPageViewModel.NotFoundNote, CanLookUpAgain: false, CanImport: true });
        using var broken = new PageRig(setup: x => x.Releases.Throw = new InvalidOperationException("surprise"));
        await broken.LoadedAsync();
        t.True("look-up: anything unforeseen is logged and doesn't block the page", broken.Page is { IsLookingUp: false, CanImport: true } && broken.Log.Count == 1);

        using var closed = new PageRig();
        closed.Releases.Pending = new();
        var work = closed.Page.LoadAsync();
        closed.Page.Dispose();
        closed.Releases.Pending.TrySetResult(new ReleaseLookupResult([Release("a", "Late", 3)], false));
        await work.WaitAsync(Patience);
        t.True("look-up: an answer after the page has gone changes nothing", closed.Page.Album != "Late");
    }

    private static async Task TypingDuringTheLookup(Check t)
    {
        using var r = new PageRig();
        r.Releases.Pending = new();
        var work = r.Page.LoadAsync();
        r.Page.Album = "Mine";
        r.Releases.Pending.SetResult(new ReleaseLookupResult([Release("a", "Theirs", 3)], false));
        await r.IdleAsync();
        t.True("look-up: what was typed meanwhile isn't overwritten; the release is offered", r.Page is { Album: "Mine", ShowReleases: true, SelectedRelease: null } && r.Page.LookupNote is not null);
        r.Page.SelectedRelease = r.Page.Releases[0];
        await r.IdleAsync();
        t.True("look-up: … and choosing it uses its names", r.Page is { Album: "Theirs", ShowReleases: false, LookupNote: null });
    }

    // ---- settings ----------------------------------------------------------------------------------------------

    private static async Task SettingsAreKept(Check t)
    {
        using var r = new PageRig(setup: x => (x.Settings.RipFormat, x.Settings.RipAccuracy, x.Settings.RipFolder) = (null, null, null));
        await r.LoadedAsync();
        var p = r.Page;
        t.True("settings: the defaults are FLAC, Careful + checked, both switches off", p.SelectedFormat!.Format.Codec == RipCodec.Flac && p.SelectedAccuracy!.Accuracy == RipAccuracy.CarefulChecked && !p.EjectWhenDone && !p.AddToIpod);
        t.True("settings: without any music folder, Import asks for one", !p.CanImport && p.Folder is null && p.ImportProblem is not null);
        t.True("settings: 10 formats and 3 accuracies to choose from", p.Formats.Count == 10 && p.Accuracies.Count == 3 && p.Formats.Select(f => f.Label).Distinct().Count() == 10);
        t.Equal("settings: FLAC comes first, then ALAC", "FLAC (lossless), ALAC (lossless), AAC 320 kbps", string.Join(", ", p.Formats.Take(3).Select(f => f.Label)));
        t.Equal("settings: the folder layouts, Artist \\ Album first and chosen", @"Artist \ Album | Artist - Album | Artist \ Year - Album | Album; Artist \ Album",
            string.Join(" | ", p.FolderLayouts.Select(l => l.Label)) + "; " + p.SelectedFolderLayout?.Label);
        t.True("settings: the Album layout's description warns about albums of the same name", p.FolderLayouts[3].Description.Contains("share a folder", StringComparison.Ordinal) && p.FolderLayouts.All(l => l.Description.Length > 0));
        r.Cd.Library.AddWatchFolder(r.Cd.Music);
        p.RefreshSettings();
        t.True("settings: the first music folder is used", p.Folder == r.Cd.Library.WatchFolders[0] && p.CanImport && p.ImportProblem is null);
        p.SelectedFormat = p.Formats.First(f => f.Label == "MP3 192 kbps");
        p.SelectedAccuracy = p.Accuracies[2];
        p.EjectWhenDone = true;
        p.AddToIpod = true;
        r.Ui.PickFolderAnswer = r.Cd.Root;
        p.ChangeFolderCommand.Execute(null);
        t.True("settings: every choice is saved at once", r.Saves == 5 && r.Settings is { RipFormat: RipCodec.Mp3, RipBitrate: 192, RipAccuracy: RipAccuracy.Fast, RipEjectWhenDone: true, RipAddToIpod: true } && r.Settings.RipFolder == r.Cd.Root, $"{r.Saves}");
        t.True("settings: … and shown", p.SelectedFormat.Label == "MP3 192 kbps" && p.FolderText == r.Cd.Root);
        p.SelectedFormat = p.SelectedFormat;
        p.SelectedAccuracy = null;
        r.Ui.PickFolderAnswer = null;
        p.ChangeFolderCommand.Execute(null);
        t.Equal("settings: choosing the same, nothing or Cancel saves nothing", 5, r.Saves);
        using var second = new CdPageViewModel(new CdSeen("F:\\", r.Cd.Drive.Toc), r.Services);
        t.True("settings: the next CD starts with them", second.SelectedFormat!.Label == "MP3 192 kbps" && second is { EjectWhenDone: true, AddToIpod: true });
        p.SelectedFormat = p.Formats.First(f => f.Label == "FLAC (lossless)");
        p.SelectedFolderLayout = p.FolderLayouts[1];
        t.True("settings: FLAC is saved and keeps the MP3 bit rate; the folders are saved too", r.Saves == 7 && r.Settings is { RipFormat: RipCodec.Flac, RipBitrate: 192, RipFolderLayout: RipFolderLayout.ArtistDashAlbum }
            && p.SelectedFormat.Label == "FLAC (lossless)" && p.SelectedFolderLayout.Label == "Artist - Album");
        p.SelectedFolderLayout = null;
        p.SelectedFolderLayout = p.FolderLayouts[1];
        t.Equal("settings: choosing the same folders or nothing saves nothing", 7, r.Saves);
        t.True("settings: another CD's page shows them once it comes into view", Raised(second, second.RefreshSettings).IsSupersetOf([nameof(p.SelectedFolderLayout), nameof(p.ExamplePath), nameof(p.SelectedFormat)])
            && second.SelectedFolderLayout!.Layout == RipFolderLayout.ArtistDashAlbum);
    }

    /// <summary>The properties that a change reports.</summary>
    private static HashSet<string> Raised(CdPageViewModel page, Action change)
    {
        var names = new HashSet<string>();
        void On(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => names.Add(e.PropertyName ?? "");
        page.PropertyChanged += On;
        change();
        page.PropertyChanged -= On;
        return names;
    }

    /// <summary>The example line under the folder says where the import really puts the song.</summary>
    private static async Task Example(Check t)
    {
        using var r = new PageRig();
        var p = r.Page;
        r.Releases.Result = new ReleaseLookupResult([Release("a", "First", 3, 1996), Release("b", "Second", 3) with { DiscNumber = 2, DiscCount = 2, Year = 0 }], false);
        t.Equal("example: names that aren't known yet", @"Unknown Artist\Unknown Album\01 Track 01.mp3", p.ExamplePath);
        await r.LoadedAsync();
        t.Equal("example: the release's names", @"The Band\First\01 First 1.mp3", p.ExamplePath);
        void Changes(string what, Action change, string expected)
        {
            var raised = Raised(p, change).Contains(nameof(p.ExamplePath));
            t.True($"example: {what}", raised && p.ExamplePath == expected, $"{raised} {p.ExamplePath}");
        }
        Changes("another layout", () => p.SelectedFolderLayout = p.FolderLayouts[1], @"The Band - First\01 First 1.mp3");
        Changes("another format", () => p.SelectedFormat = p.Formats[0], @"The Band - First\01 First 1.flac");
        Changes("an edited song name", () => p.Songs[0].Title = "Brooklyn: Sky Port", @"The Band - First\01 Brooklyn_ Sky Port.flac");
        Changes("an edited album", () => p.Album = "Space ", @"The Band - Space\01 Brooklyn_ Sky Port.flac");
        Changes("an edited artist", () => p.AlbumArtist = "Visit Venus", @"Visit Venus - Space\01 Brooklyn_ Sky Port.flac");
        Changes("the year in front", () => p.SelectedFolderLayout = p.FolderLayouts[2], @"Visit Venus\1996 - Space\01 Brooklyn_ Sky Port.flac");
        Changes("an edited year", () => p.YearText = "1997", @"Visit Venus\1997 - Space\01 Brooklyn_ Sky Port.flac");
        Changes("something that isn't a year", () => p.YearText = "97", @"Visit Venus\Space\01 Brooklyn_ Sky Port.flac");
        Changes("a compilation", () => p.Compilation = true, @"Compilations\Space\01 Brooklyn_ Sky Port.flac");
        Changes("the first song unticked: the first that is ticked", () => p.Songs[0].IsTicked = false, @"Compilations\Space\02 First 2.flac");
        Changes("no song ticked: the first", () => p.AllTicked = false, @"Compilations\Space\01 Brooklyn_ Sky Port.flac");
        Changes("another release, on two discs", () => p.SelectedRelease = p.Releases[1], @"The Band\Second\2-01 Second 1.flac");
        r.Ui.PickFolderAnswer = @"C:\" + new string('r', 235);
        Changes("a folder that is too deep: no example", () => p.ChangeFolderCommand.Execute(null), null!);
        r.Ui.PickFolderAnswer = r.Cd.Music;
        Changes("a good folder again", () => p.ChangeFolderCommand.Execute(null), @"The Band\Second\2-01 Second 1.flac");
        await r.IdleAsync();

        // The real import, in every layout; a layout chosen meanwhile doesn't count for it.
        p.SelectedFormat = p.Formats.First(f => f.Label == "MP3 320 kbps");
        foreach (var layout in p.FolderLayouts)
        {
            p.SelectedFolderLayout = layout;
            p.YearText = "1999";
            p.AllTicked = false;
            p.Songs[0].IsTicked = true;
            var expected = p.ExamplePath!;
            r.Cd.Encoder.OnEncode = (_, _) => r.Settings.RipFolderLayout = layout.Layout == RipFolderLayout.ArtistAlbum ? RipFolderLayout.Album : RipFolderLayout.ArtistAlbum;
            await r.ImportAsync();
            t.True($"example: the import puts the song there ({layout.Label})", File.Exists(Path.Combine(r.Cd.Music, expected)), $"{expected} / {string.Join(", ", r.Cd.Files)}");
        }
        t.Equal("example: … and nowhere else", 4, r.Cd.Files.Count);
    }

    // ---- importing ---------------------------------------------------------------------------------------------

    private static async Task Importing(Check t)
    {
        using var r = new PageRig();
        r.Releases.Result = new ReleaseLookupResult([Release("11111111-1111-1111-1111-111111111111", "Album", 3) with { DiscNumber = 2, DiscCount = 2 }], false);
        r.Covers.Covers["11111111-1111-1111-1111-111111111111"] = [0xFF, 0xD8, 0xFF, 0xE0, 1];
        await r.LoadedAsync();
        var p = r.Page;
        (p.Album, p.AlbumArtist, p.YearText, p.Genre, p.Compilation) = ("My Album", "Me", " 2001 ", "Jazz", true);
        (p.Songs[0].Title, p.Songs[0].Artist) = ("My Song", "My Artist");
        p.Songs[1].IsTicked = false;
        var during = new List<string>();
        using var pressed = new ManualResetEventSlim();
        var offUi = false;
        r.Cd.Encoder.OnEncode = (_, _) =>
        {
            offUi = pressed.Wait(Patience);   // on the UI thread this would wait for itself
            lock (during) during.Add($"{p.IsImporting} {p.IsEditable} {p.ImportCommand.CanExecute(null)} {p.StopCommand.CanExecute(null)} {p.EjectCommand.CanExecute(null)} {p.ChangeFolderCommand.CanExecute(null)}");
        };
        p.ImportCommand.Execute(null);
        p.ImportCommand.Execute(null);
        pressed.Set();
        await r.IdleAsync();
        t.True("import: editing, Import, Eject and Change… are off meanwhile; Stop is on", during.Count == 2 && during.All(d => d == "True False False True False False"), string.Join(" / ", during));
        t.True("import: a second press starts nothing (one import per drive)", r.Opened == 1);
        t.True("import: the drive is closed afterwards", r.Closed == 1);
        t.True("import: runs off the UI thread", offUi);
        var tags = r.Cd.Encoder.Tags;
        t.True("import: only the ticked songs", tags.Keys.Order().SequenceEqual([1, 3]));
        t.True("import: the edited names are used", tags[1] is { Title: "My Song", Artist: "My Artist", Album: "My Album", AlbumArtist: "Me", Year: 2001, Genre: "Jazz", Compilation: true });
        t.True("import: … and the release's ids, disc number and cover", tags[3] is { MusicBrainzReleaseId: "11111111-1111-1111-1111-111111111111", DiscNumber: 2, DiscCount: 2 } && tags[3].Cover is { Length: 5 });
        t.True("import: each song says how it went; one that wasn't ticked says nothing", r.Statuses == "1: Accurate (confidence 7) | 2:  | 3: Accurate (confidence 7)", r.Statuses);
        t.True("import: an accurate song is green", p.Songs[0].Tone == CdRowTone.Good);
        t.True("import: the result says so", p.ResultText == "2 songs imported." && !p.ResultIsProblem && p is { IsImporting: false, IsEditable: true, HasResults: true }, p.ResultText);
        t.True("import: imported songs lose their tick, so Import doesn't take them twice", p.Songs.All(s => !s.IsTicked));
        p.Songs[1].IsTicked = true;
        await r.ImportAsync();
        t.True("import: the rest can be imported after that", r.Cd.Library.Count == 3 && p.Songs[1].Tone == CdRowTone.Good && p.ResultText == "1 song imported.");

        // A mix: one can't be read cleanly, one can't be converted.
        using var mixed = new PageRig();
        await mixed.LoadedAsync();
        mixed.Cd.Database.Result = mixed.Cd.Known((i, crc) => i == 0 ? crc ^ 1 : crc);
        mixed.Cd.Encoder.Fail = n => n == 2 ? new RipEncodeException("the disk is full") : null;
        await mixed.ImportAsync();
        t.True("import: rows show trouble in colour", mixed.Page.Songs.Select(s => s.Tone).SequenceEqual([CdRowTone.Warning, CdRowTone.Bad, CdRowTone.Good]), mixed.Statuses);
        t.True("import: the result counts them", mixed.Page is { ResultIsProblem: true, ResultText: "2 of 3 songs imported. 1 song couldn't be imported (see Status). 1 song couldn't be read cleanly (see Status)." }, mixed.Page.ResultText);
        t.True("import: the song that failed keeps its tick", mixed.Page.Songs.Select(s => s.IsTicked).SequenceEqual([false, true, false]));
        foreach (var (typed, year) in new[] { ("99", 0), ("", 0), ("-2001", 0), ("1987", 1987) })
        {
            mixed.Cd.Encoder.Fail = null;
            mixed.Page.AllTicked = false;
            mixed.Page.Songs[0].IsTicked = true;
            mixed.Page.YearText = typed;
            await mixed.ImportAsync();
            t.Equal($"import: the year \"{typed}\"", year, mixed.Cd.Encoder.Tags[1].Year);
        }
    }

    /// <summary>Importing songs again. (The fake converter always makes 128 kbps MP3s.)</summary>
    private static async Task AlreadyInTheFolder(Check t)
    {
        using var r = new PageRig(setup: x => x.Settings.RipBitrate = 128);
        r.Releases.Result = new ReleaseLookupResult([Release("a", "Album", 3)], false);
        await r.LoadedAsync();
        var (p, ui, lib) = (r.Page, r.Ui, r.Cd.Library);
        p.Songs[2].IsTicked = false;
        await r.ImportAsync();
        t.True("again: nothing is asked when the songs aren't there yet", ui.ExistingSongs.Count == 0 && r.Cd.Files.Count == 2);
        var files = r.Cd.Files;
        string Full(int i) => Path.Combine(r.Cd.Music, files[i]);
        var ids = files.Select((_, i) => lib.GetByPath(Full(i))!.Id).ToList();
        lib.SetRating([ids[0]], 4);
        var statuses = r.Statuses;

        // Cancel.
        ui.OnExistingSongs = () => ExistingSongsAnswer.Cancel;
        p.AllTicked = true;
        r.Opened = 0;
        await r.ImportAsync();
        t.True("again: the question says how many, in which format", ui.ExistingSongs.Count == 1 && ui.ExistingSongs[0].Message.StartsWith("2 of the 3 ticked songs are already in the folder as MP3 128.", StringComparison.Ordinal)
            && ui.ExistingSongs[0] is { Primary: "Overwrite", Others: "Import Only the Others", Files.Count: 2 }, ui.ExistingSongs.LastOrDefault()?.Message);
        t.True("again, Cancel: nothing happens, and the page is as it was", r.Opened == 0 && r.Cd.Files.SequenceEqual(files) && p is { IsImporting: false, IsEditable: true, CanImport: true } && p.Songs.All(s => s.IsTicked) && r.Statuses == statuses, r.Statuses);

        // Only the others.
        ui.OnExistingSongs = () => ExistingSongsAnswer.OnlyTheOthers;
        var before = File.GetLastWriteTimeUtc(Full(0));
        await r.ImportAsync();
        t.True("again, only the others: the songs already there are left alone", r.Cd.Files.Count == 3 && File.GetLastWriteTimeUtc(Full(0)) == before && p.ResultText == "1 song imported." && lib.Count == 3, $"{string.Join(", ", r.Cd.Files)} {p.ResultText}");

        // Overwrite, with a change in the tags.
        ui.OnExistingSongs = () => ExistingSongsAnswer.Import;
        files = r.Cd.Files;
        p.AllTicked = true;
        p.Genre = "Polka";
        await r.ImportAsync();
        t.True("again, overwrite: no copies, and the new songs are in their place", r.Cd.Files.SequenceEqual(files) && lib.Count == 3 && Core.Tags.TagReader.Read(Full(0)).Genre == "Polka" && p.ResultText == "3 songs imported.", $"{string.Join(", ", r.Cd.Files)} {p.ResultText}");
        t.True("again, overwrite: the library keeps the song (its rating, its playlists)", lib.GetByPath(Full(0)) is { Rating: 80, Genre: "Polka" } kept && kept.Id == ids[0]);
        t.True("again: all of them are there, so \"only the others\" isn't offered", ui.ExistingSongs[^1] is { Others: null } q && q.Message.StartsWith("All 3 ticked songs are", StringComparison.Ordinal), ui.ExistingSongs[^1].Message);

        // A copy that can't be read cleanly doesn't replace a file; a file in use stays.
        r.Cd.Database.Result = r.Cd.Known((i, crc) => i == 0 ? crc ^ 1 : crc);
        p.Genre = "Worse";
        p.AllTicked = true;
        using (new FileStream(Full(1), FileMode.Open, FileAccess.Read, FileShare.Read)) await r.ImportAsync();
        t.True("again, overwrite: a copy that couldn't be read cleanly doesn't replace the file", Core.Tags.TagReader.Read(Full(0)).Genre == "Polka" && p.Songs[0].StatusText.Contains(CdRipper.KeptExisting), r.Statuses);
        t.True("again, overwrite: a file in use stays, and the song says why", Core.Tags.TagReader.Read(Full(1)).Genre == "Polka" && p.Songs[1].StatusText.Contains(CdRipper.CouldNotReplace), r.Statuses);
        t.True("again, overwrite: … the rest is replaced and nothing is left lying about", Core.Tags.TagReader.Read(Full(2)).Genre == "Worse" && r.Cd.Files.SequenceEqual(files) && r.Cd.TempIsEmpty, string.Join(", ", r.Cd.Files));
        r.Cd.Database.Result = r.Cd.Known();

        // Another quality: added next to them.
        r.Settings.RipBitrate = 320;
        ui.OnExistingSongs = () => ExistingSongsAnswer.Cancel;
        p.AllTicked = true;
        await r.ImportAsync();
        t.True("another format: it says which one they are in", ui.ExistingSongs[^1] is { Primary: "Import as MP3 320", Others: null } d && d.Message.StartsWith("All 3 ticked songs are already in the folder in a different format: MP3 128.", StringComparison.Ordinal), ui.ExistingSongs[^1].Message);
        t.True("another format, Cancel: nothing is added", r.Cd.Files.SequenceEqual(files));
        ui.OnExistingSongs = () => ExistingSongsAnswer.Import;
        p.Genre = "Added";
        await r.ImportAsync();
        t.True("another format, go on: the new files are added and the old ones stay", r.Cd.Files.Count == 6 && files.All(f => r.Cd.Files.Contains(f)) && Core.Tags.TagReader.Read(Full(0)).Genre == "Polka", string.Join(", ", r.Cd.Files));

        // Stop while it is asking or looking: nothing starts.
        r.Opened = 0;
        ui.OnExistingSongs = () => { p.StopCommand.Execute(null); return ExistingSongsAnswer.Import; };
        p.AllTicked = true;
        await r.ImportAsync();
        t.True("again, Stop before it began: nothing is read", r.Opened == 0 && p is { IsImporting: false, IsStopping: false, IsFinishing: false });
    }

    /// <summary>Which files count as the same song, and the wording.</summary>
    private static void ExistingSongsQuestions(Check t)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-existing-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "The Band", "Album")).FullName;
            void Make(string name, int seconds) => IpodTestAlbumTests.WriteSilentMp3(Path.Combine(folder, name), (int)(seconds * 44100L / 1152), "", "", 0);
            Make("01 One (2).mp3", 20);
            Make("01 One.mp3", 20);
            Make("01 One More.mp3", 20);
            Make("02 Two.mp3", 60);
            File.WriteAllText(Path.Combine(folder, "03 Three.mp3"), "not music");
            File.WriteAllText(Path.Combine(folder, "01 One.jpg"), "a picture");
            SongToFind Song(int n, string title, int seconds) => new(n, new RipTrackInfo("The Band", "Album", title, n), seconds * 1000);
            IReadOnlyList<ExistingSong> Find(RipFormat f, string album = "Album") => ExistingSongs.Find(root,
                new[] { Song(1, "One", 21), Song(2, "Two", 20), Song(3, "Three", 20) }.Select(s => s with { Info = s.Info with { Album = album } }).ToList(), f, RipFolderLayout.ArtistAlbum, CancellationToken.None);
            var found = Find(new RipFormat(RipCodec.Mp3, 128));
            t.Equal("existing: by name and length; \"(2)\" counts, another length, a damaged file and a picture don't", "01 One.mp3 True, 01 One (2).mp3 True",
                string.Join(", ", found.Select(f => $"{Path.GetFileName(f.Path)} {f.IsSame}")));
            t.Equal("existing: the one without a number is overwritten", "01 One.mp3", Path.GetFileName(ExistingSongs.ToOverwrite(found)[1]));
            t.True("existing: the same songs in another format aren't \"the same\"", Find(new RipFormat(RipCodec.Flac)).All(f => !f.IsSame && f.Quality == "MP3 128"));
            t.Equal("existing: no such folder", 0, Find(new RipFormat(RipCodec.Flac), "Elsewhere").Count);
        }
        finally { Directory.Delete(root, true); }

        static string Of(Core.Models.AudioFormat f, int rate) => ExistingSongs.Quality(new Core.Models.Track { Format = f, Bitrate = rate });
        t.Equal("existing: the bit rate a file states is its average, so a little off", "AAC 320, AAC 256, MP3 256, MP3 225, FLAC, ALAC",
            string.Join(", ", Of(Core.Models.AudioFormat.Aac, 316), Of(Core.Models.AudioFormat.Aac, 253), Of(Core.Models.AudioFormat.Mp3, 245), Of(Core.Models.AudioFormat.Mp3, 225), Of(Core.Models.AudioFormat.Flac, 900), Of(Core.Models.AudioFormat.Alac, 900)));

        var flac = new RipFormat(RipCodec.Flac);
        static ExistingSong At(int n, string quality, bool same = false) => new(n, $"{n:00} Song", quality, same);
        t.True("existing: nothing there, nothing to ask", ExistingSongs.Ask([], 3, flac) is null);
        t.Equal("existing: a single song", "This song is already in the folder as FLAC.\n\nOverwrite the existing file? It is replaced for good.", ExistingSongs.Ask([At(1, "FLAC", true)], 1, flac)!.Message);
        t.Equal("existing: some the same, some in other formats",
            "1 of the 5 ticked songs is already in the folder as FLAC.\n\n3 more are there in a different format: 2 as MP3 320, 1 as AAC 256 and MP3 128. Those files stay, and new FLAC files are added to the folder."
            + "\n\nOverwrite the existing file? It is replaced for good.",
            ExistingSongs.Ask([At(1, "FLAC", true), At(1, "MP3 320"), At(2, "MP3 320"), At(3, "MP3 320"), At(4, "AAC 256"), At(4, "MP3 128")], 5, flac)!.Message);
        t.Equal("existing: one song in another format", "This song is already in the folder in a different format: MP3 320.\n\nImport it as FLAC anyway? The existing files stay, and the new ones are added to the folder.",
            ExistingSongs.Ask([At(1, "MP3 320")], 1, flac)!.Message);
    }

    private static async Task ImportOff(Check t)
    {
        using var r = await new PageRig(converter: false).LoadedAsync();
        t.True("import without ffmpeg: greyed, with the reason", !r.Page.ImportCommand.CanExecute(null) && r.Page.ImportOffReason == CdRipper.ConverterMissing && r.Page.ImportProblem == CdRipper.ConverterMissing);
        r.Page.ImportCommand.Execute(null);
        t.True("import without ffmpeg: pressing it anyway does nothing", r.Opened == 0 && !r.Page.IsImporting);
    }

    private static async Task DriveTrouble(Check t)
    {
        using var r = await new PageRig().LoadedAsync();
        // CdReadErrorKind.DriveGone is the kind Windows' "access denied" comes with, too.
        r.Open = () => throw new CdReadException(-1, "The CD drive D: couldn't be opened (Windows error 5)", CdReadErrorKind.DriveGone);
        await r.ImportAsync();
        t.True("drive: when it can't be opened, the exception's own words are shown", r.Page is { ResultText: "The CD drive D: couldn't be opened (Windows error 5).", ResultIsProblem: true, IsImporting: false }, r.Page.ResultText);
        t.True("drive: … nothing was imported and the songs stay ticked", r.Statuses == "1: Not imported | 2: Not imported | 3: Not imported" && r.Page.Songs.All(s => s.IsTicked) && r.Page.CanImport, r.Statuses);
        r.Page.EjectCommand.Execute(null);
        await r.IdleAsync();
        t.True("drive: the same for Eject", r.Page.ResultText == "The CD drive D: couldn't be opened (Windows error 5).");

        using var gone = await new PageRig().LoadedAsync();
        gone.Cd.Drive.Before = lba => { if (lba >= gone.Cd.Drive.FirstSectorOf(2)) throw new CdReadException(lba, "gone", CdReadErrorKind.NoDisc); };
        await gone.ImportAsync();
        t.True("drive: the disc taken out mid-song stops with a message, finished songs stay", gone.Page.ResultIsProblem && gone.Page.ResultText!.StartsWith(CdRipper.DiscRemoved) && gone.Closed == 1
            && gone.Cd.Library.Count <= 1 && gone.Page.Songs[2].StatusText == "Not imported", gone.Page.ResultText + " " + gone.Statuses);
    }

    private static async Task Crash(Check t)
    {
        using var r = await new PageRig().LoadedAsync();
        // Reading the songs' names for the request can't fail, but the progress callback and the drive might.
        r.Open = () => new BrokenIdentity(r.Cd.Drive);
        await r.ImportAsync();
        t.True("crash: logged, with a message, and the page can be used again", r.Page is { ResultText: CdPageViewModel.Crashed, ResultIsProblem: true, IsImporting: false, CanImport: true } && r.Log.Single().StartsWith("Importing a CD failed"), r.Page.ResultText);
        t.True("crash: the drive is closed", r.Opened == 1 && r.Closed == 1);
        r.Open = null;
        await r.ImportAsync();
        t.True("crash: importing works afterwards", r.Cd.Library.Count == 3);

        using var late = await new PageRig().LoadedAsync();
        // One song is in; then the library throws on the UI's side of the import.
        late.Cd.Database.Throw = null;
        late.Cd.Encoder.OnEncode = (n, _) => { if (n == 2) throw new OutOfMemoryException("made up"); };
        await late.ImportAsync();
        t.True("crash halfway: what was imported stays, in the library and in the list", late.Cd.Library.Count == 1 && late.Page.Songs[0].Tone == CdRowTone.Good
            && late.Page is { IsImporting: false, ResultIsProblem: true } && late.Closed == 1, late.Page.ResultText + " " + late.Statuses);
    }

    private sealed class BrokenIdentity(ICdDrive inner) : ICdDrive
    {
        public DriveIdentity Identity => throw new InvalidOperationException("surprise");
        public CdToc ReadToc() => inner.ReadToc();
        public CdText? ReadCdText() => inner.ReadCdText();
        public void ReadSectors(int lba, int count, Span<byte> into) => inner.ReadSectors(lba, count, into);
        public void Eject() => inner.Eject();
    }

    private static async Task Offsets(Check t)
    {
        const string key = "FAKE|RIPPER|1.0";
        using var first = new PageRig(driveOffset: 30, setup: r => r.Settings.DriveOffsets = null);
        await first.LoadedAsync();
        await first.ImportAsync();
        t.True("offset: found with nothing saved = saved for the drive, and said", first.Settings.DriveOffsets?[key] == 30 && first.Saves == 1 && first.Page.ResultText!.Contains("read offset: +30"), first.Page.ResultText);

        // The saved one is 6, the drive's is really 30: one disc isn't enough to replace it, a second one is.
        using var a = new PageRig(driveOffset: 30, setup: r => r.Settings.DriveOffsets![key] = 6);
        await a.LoadedAsync();
        await a.ImportAsync();
        t.True("offset: one disc against the saved one is used for that disc only", a.Settings.DriveOffsets![key] == 6 && a.Page.Songs.All(s => s.Tone == CdRowTone.Good)
            && a.Settings.DriveOffsetDoubts?[key].Offset == 30, a.Statuses);
        a.Page.AllTicked = true;
        await a.ImportAsync();
        t.Equal("offset: … also when the same disc says it twice", 6, a.Settings.DriveOffsets[key]);
        using var b = new PageRig(driveOffset: 30, sectors: [22, 24, 21], setup: r => (r.Settings.DriveOffsets, r.Settings.DriveOffsetDoubts) = (a.Settings.DriveOffsets, a.Settings.DriveOffsetDoubts));
        await b.LoadedAsync();
        await b.ImportAsync();
        t.True("offset: a second disc that agrees replaces it", b.Settings.DriveOffsets![key] == 30 && b.Settings.DriveOffsetDoubts!.Count == 0);

        using var right = new PageRig(driveOffset: 30, setup: r => r.Settings.DriveOffsetDoubts = new() { [key] = new DoubtedOffset(6, "another disc") });
        await right.LoadedAsync();
        await right.ImportAsync();
        t.True("offset: a disc that fits the saved one clears the doubt", right.Settings.DriveOffsets![key] == 30 && right.Settings.DriveOffsetDoubts!.Count == 0 && right.Saves == 1);

        // It is found on a background thread; the settings belong to the UI thread.
        using var queued = new PageRig(driveOffset: 30, setup: r => r.Settings.DriveOffsets = null);
        await queued.LoadedAsync();
        queued.Open = () => { queued.Ui.QueuePosts = true; return queued.Cd.Drive; };   // from when the import has begun
        queued.Page.ImportCommand.Execute(null);
        Until(() => queued.Closed == 1);
        t.True("offset: and progress wait for the UI thread", queued.Settings.DriveOffsets is null && queued.Page.Songs.All(s => s.StatusText == "Waiting…"), queued.Statuses);
        queued.Ui.RunQueuedPosts();
        await queued.IdleAsync();
        t.True("offset: … and are applied there, in order", queued.Settings.DriveOffsets?[key] == 30 && queued.Page.Songs.All(s => s.Tone == CdRowTone.Good), queued.Statuses);
    }

    private static async Task WaitingSongs(Check t)
    {
        using var r = new PageRig(driveOffset: 30, setup: x => x.Settings.DriveOffsets = null);
        await r.LoadedAsync();
        var first = r.Page.Songs[0];
        var seen = new List<string>();
        first.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(first.StatusText)) lock (seen) seen.Add(first.StatusText); };
        await r.ImportAsync();
        var waiting = seen.IndexOf("Not checked: " + RipStatus.OffsetNotKnownYet);
        t.True("rows: a song that waits for the offset says so, then gets its result", waiting >= 0 && seen[^1] == "Accurate (confidence 7)" && waiting < seen.Count - 1, string.Join(" > ", seen));

        var row = new CdSongRowViewModel(4, 4500);
        row.Apply(new RipUpdate(4, RipSteps.Reading, 0.1, null, 0.25));
        t.True("rows: reading shows progress", row is { IsReading: true, Progress: 0.25, StatusText: "Reading… 25%" });
        row.Apply(new RipUpdate(4, RipSteps.Converting, 0.2));
        t.True("rows: converting has none", row is { IsReading: false, StatusText: "Converting…" });
        row.Apply(new RipUpdate(4, RipSteps.Done, 0.3, new RipTrackResult(4, null, RipStatus.Fixed, 9)));
        row.Apply(new RipUpdate(4, RipSteps.Reading, 0.3, null, 0.5));
        t.True("rows: a late report doesn't hide the result", row is { StatusText: "Fixed (re-read)", Tone: CdRowTone.Plain, IsReading: false });
    }

    private static async Task StopAndFinishing(Check t)
    {
        using var r = await new PageRig().LoadedAsync();
        var p = r.Page;
        using var inFirst = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        r.Cd.Encoder.OnEncode = (n, _) => { if (n == 1) { inFirst.Set(); go.Wait(Patience); } };
        p.ImportCommand.Execute(null);
        inFirst.Wait(Patience);
        // Everything has been read while the first song is still being converted.
        t.True("finishing: shown once the last song has been read", Until(() => p is { IsFinishing: true, ProgressStep: "Finishing…" }) && p is { IsImporting: true, IsStopping: false } && p.StopCommand.CanExecute(null));
        p.StopCommand.Execute(null);
        t.True("stop: shows \"Finishing…\" and can't be pressed twice", p is { IsStopping: true, IsFinishing: true, IsImporting: true, ProgressStep: "Finishing…" } && !p.StopCommand.CanExecute(null));
        go.Set();
        await r.IdleAsync();
        t.True("stop: the result says so; songs without a result aren't imported", p is { IsImporting: false, IsStopping: false, IsFinishing: false } && p.ResultText!.StartsWith("Stopped. ") && !p.ResultIsProblem
            && p.Songs.Count(s => s.StatusText == "Not imported") == 3 - r.Cd.Library.Count, p.ResultText + " " + r.Statuses);
        t.True("stop: the drive is closed", r.Closed == 1);
        r.Cd.Encoder.OnEncode = null;
        await r.ImportAsync();
        t.True("stop: Import carries on with the rest", r.Cd.Library.Count == 3 && p.Songs.All(s => s.Tone == CdRowTone.Good));
    }

    private static async Task EjectFromPage(Check t)
    {
        using var r = await new PageRig().LoadedAsync();
        var ejected = 0;
        r.Page.Ejected += (_, _) => ejected++;
        r.Page.EjectCommand.Execute(null);
        await r.IdleAsync();
        t.True("eject: ejects, closes the drive and says it happened", r.Cd.Drive.Ejects == 1 && ejected == 1 && r.Closed == 1 && r.Page.CanEject);
        r.Page.EjectWhenDone = true;
        await r.ImportAsync();
        t.True("eject when done: after the import, and the page says so", r.Cd.Drive.Ejects == 2 && ejected == 2 && r.Page.ResultText == "3 songs imported. You can take the CD out.", r.Page.ResultText);
    }

    /// <summary>Item 5: the importer gets the same access to the iPods' notes as the iPod pages.</summary>
    private static async Task SharedIpodAccess(Check t)
    {
        using var r = await new PageRig().LoadedAsync();
        r.Cd.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected });
        r.Page.AddToIpod = true;
        await r.ImportAsync();
        t.True("add to iPod: the album is ticked for the next sync, and the page says so", r.Cd.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count == 1
            && r.Page.ResultText == "3 songs imported. The album goes to your iPod on the next sync.", r.Page.ResultText);

        using var http = new CdLookupTests.FakeHttp();
        using var services = CdImportServices.Online(r.Cd.Library, r.Cd.Access, r.Cd.Encoder, _ => r.Cd.Drive, new AppSettings(), () => { }, new FakeUi(), handler: http);
        t.True("services: the app's importer uses the iPod pages' own access", ReferenceEquals(services.Ripper.Ipods, r.Cd.Access) && services.Ripper.CanConvert);
    }

    /// <summary>Item 8: one connection handler, without cookies, and one client of each kind.</summary>
    private static void OneHandler(Check t)
    {
        using (var real = CdImportServices.NewHandler()) t.True("services: the connection keeps no cookies", !real.UseCookies);
        using var library = new MusicLibrary(null);
        using var rig = new CdRipperTests.Rig();
        var http = new CdLookupTests.FakeHttp();
        var services = CdImportServices.Online(library, rig.Access, null, _ => rig.Drive, new AppSettings(), () => { }, new FakeUi(), handler: http);
        t.True("services: without ffmpeg there is no importing", !services.Ripper.CanConvert);
        var id = "11111111-1111-1111-1111-111111111111";
        services.Covers.FrontCoverAsync(id, CancellationToken.None).GetAwaiter().GetResult();
        services.Releases.LookupAsync(rig.Drive.Toc, CancellationToken.None).GetAwaiter().GetResult();
        var agents = http.Requests.Select(x => x.UserAgent).Distinct().ToList();
        t.True("services: every look-up goes through the one handler, with the generic User-Agent", http.Requests.Any(x => x.Url.Contains("coverartarchive")) && http.Requests.Any(x => x.Url.Contains("musicbrainz"))
            && agents.Count == 1 && agents[0].EndsWith("(https://github.com/averyislost/Wheelhouse)") && http.Requests.All(x => !x.HasCookie), string.Join(", ", agents));
        services.Dispose();
        services.Dispose();
    }

    // ---- the sidebar -------------------------------------------------------------------------------------------

    private sealed class Window : IDisposable
    {
        public readonly string Work = Path.Combine(Path.GetTempPath(), "wheelhouse-cds-" + Guid.NewGuid().ToString("N")[..8]);
        public readonly FakeUi Ui = new();
        public readonly FakeCdWatcher Watcher = new();
        public readonly FakeIpodWatcher Ipods = new();
        public MusicLibrary Library => Cd.Library;                   // the one the songs are imported into
        public readonly MainViewModel Vm;
        public readonly List<CdPageViewModel> Made = new();
        public readonly CdRipperTests.Rig Cd;
        public readonly FakeReleases Releases = new();

        public Window()
        {
            Cd = new CdRipperTests.Rig();
            var store = new SettingsStore(Work);
            Vm = new MainViewModel(Library, new LibraryScanner(Library), new TagEditor(Library), new FakePlayer(), Ui, store.Load(), store);
            Vm.Settings.RipFolder = Cd.Music;
            Vm.Settings.RipFormat = RipCodec.Mp3;                    // what the fake converter makes
            Vm.Settings.DriveOffsets = new() { ["FAKE|RIPPER|1.0"] = 0 };
            var services = new CdImportServices
            {
                Releases = Releases, Covers = new FakeCovers(), CoverSearch = new FakeCoverSearch(), Ripper = Cd.Ripper(), OpenDrive = _ => Cd.Drive, Settings = Vm.Settings,
                SaveSettings = () => { }, WatchFolders = () => Library.WatchFolders, Ui = Ui,
            };
            Vm.AttachCds(Watcher, disc =>
            {
                var page = new CdPageViewModel(disc, services);
                Made.Add(page);
                return page;
            });
        }

        public CdSeen Seen(string drive = "D:\\") => new(drive, Cd.Drive.Toc);
        public SourceItem Item(int i = 0) => Vm.DeviceSources[i];
        public Task IdleAsync() => Task.WhenAll(Made.Select(p => p.WhenIdleAsync())).WaitAsync(Patience);

        public void Dispose()
        {
            Vm.Dispose();
            Cd.Dispose();
            try { Directory.Delete(Work, true); } catch (IOException) { }
        }
    }

    private static async Task Sidebar(Check t)
    {
        using var w = new Window();
        var vm = w.Vm;
        w.Releases.Pending = new();
        t.True("devices: no CD, no entry", !vm.HasDevices && vm.CurrentCdPage is null);
        w.Watcher.Set(w.Seen());
        t.True("devices: a CD shows under DEVICES as \"Audio CD\"", vm.DeviceSources.Count == 1 && w.Item() is { IsCd: true, IsIpod: false, IsDevice: true, Group: "Devices", Name: "Audio CD", DeviceRoot: "D:\\" });
        t.True("devices: it just shows up: nothing is asked, selected or imported", w.Ui.Confirms.Count == 0 && vm.IsMusicSource && !vm.IsImportingAnyCd);
        w.Releases.Pending.SetResult(new ReleaseLookupResult([Release("a", "The Album", 3)], false));
        await w.IdleAsync();
        t.Equal("devices: then it is called after the album", "The Album", w.Item().Name);
        w.Watcher.Set(w.Seen());
        t.True("devices: the same disc reported twice is one entry and one look-up", vm.DeviceSources.Count == 1 && w.Made.Count == 1 && w.Releases.Asked == 1);

        vm.SelectedSource = w.Item();
        t.True("devices: selecting it shows its page in place of the songs", vm.IsCdSource && ReferenceEquals(vm.CurrentCdPage, w.Made[0]) && !vm.ShowSongList && !vm.ShowCoverFlow && !vm.ShowBrowser && !vm.IsIpodSource && vm.CurrentIpodPage is null);
        t.True("devices: songs can't be dropped on it", MainViewModel.DropActionFor(new SongDrag(SongDragOrigin.SongList, [1]), w.Item()) == DropAction.None);
        vm.SelectedSource = vm.MusicSource;
        t.True("devices: … and back", vm.ShowSongList && vm.CurrentCdPage is null && !vm.IsCdSource);

        w.Releases.Pending = null;
        w.Watcher.Set(w.Seen(), w.Seen("F:\\"));
        await w.IdleAsync();
        t.True("devices: two drives show two entries", vm.DeviceSources.Select(d => d.DeviceRoot).SequenceEqual(["D:\\", "F:\\"]));
        vm.SelectedSource = w.Item(1);
        w.Watcher.Set(w.Seen("F:\\"));
        t.True("devices: a disc taken out leaves, the other stays selected", vm.DeviceSources.Count == 1 && ReferenceEquals(vm.SelectedSource, w.Item()) && vm.IsCdSource);

        w.Watcher.Set(new CdSeen("F:\\", CdWatcherTests.Disc([4500, 4600])));
        await w.IdleAsync();
        t.True("devices: a swapped disc gets a new page, still selected", vm.DeviceSources.Count == 1 && ReferenceEquals(vm.CurrentCdPage, w.Made[^1]) && vm.CurrentCdPage!.Songs.Count == 2);
        w.Watcher.Set();
        t.True("devices: taking out the selected one goes back to Music and says so", vm.DeviceSources.Count == 0 && vm.IsMusicSource && vm.CurrentCdPage is null && vm.Activity == CdPageViewModel.DiscOut);

        // An iPod and a CD together.
        w.Watcher.Set(w.Seen());
        t.True("devices: a CD doesn't count as an iPod", !vm.IsSyncingAnyIpod && vm.DeviceSources.Single().IsCd);
        vm.Dispose();
        t.True("devices: closing disposes the watcher", w.Watcher.Disposed == 1);
        w.Watcher.Set();
        t.True("devices: … and nothing is listened to after that", vm.DeviceSources.Count == 1);
    }

    /// <summary>File > Music Folders changes the watched folders while a CD's page is open.</summary>
    private static async Task MusicFoldersChange(Check t)
    {
        using var w = new Window();
        w.Vm.Settings.RipFolder = null;                              // the first watched folder is used
        foreach (var f in w.Library.WatchFolders.ToList()) w.Library.RemoveWatchFolder(f);
        var (one, two) = (Path.Combine(w.Work, "one"), Path.Combine(w.Work, new string('d', 60), "two"));
        Directory.CreateDirectory(one);
        w.Watcher.Set(w.Seen());
        await w.IdleAsync();
        w.Vm.SelectedSource = w.Item();
        var page = w.Made[0];
        // What the page shows: a value is only read again when its change is announced, as WPF does.
        var shown = new Dictionary<string, object?>();
        var read = new Dictionary<string, Func<object?>>
        {
            [nameof(page.FolderText)] = () => page.FolderText, [nameof(page.ImportProblem)] = () => page.ImportProblem,
            [nameof(page.CanImport)] = () => page.CanImport, [nameof(page.ExamplePath)] = () => page.ExamplePath,
        };
        foreach (var (name, get) in read) shown[name] = get();
        page.PropertyChanged += (_, e) => { if (e.PropertyName is { } n && read.TryGetValue(n, out var get)) shown[n] = get(); };
        var importOn = page.ImportCommand.CanExecute(null);
        page.ImportCommand.CanExecuteChanged += (_, _) => importOn = page.ImportCommand.CanExecute(null);
        string Shown() => string.Join(" | ", shown.Select(x => $"{x.Key}: {x.Value}"));
        bool Shows(string? folder) => (string?)shown[nameof(page.FolderText)] == (folder ?? "no folder chosen yet") && (shown[nameof(page.ImportProblem)] is null) == (folder is not null)
            && (bool)shown[nameof(page.CanImport)]! == (folder is not null) && importOn == (folder is not null) && (string?)shown[nameof(page.ExamplePath)] == page.ExamplePath;

        t.True("music folders: none yet, so the page asks for one", Shows(null), Shown());
        w.Library.AddWatchFolder(one);
        t.True("music folders: adding the first one shows on the open page, and Import comes on", Shows(one), Shown());
        w.Library.AddWatchFolder(two);
        t.True("music folders: a second one changes nothing", Shows(one), Shown());
        page.Album = new string('a', 200);
        var example = (string?)shown[nameof(page.ExamplePath)];
        w.Library.RemoveWatchFolder(one);
        t.True("music folders: removing the first one shows the second", Shows(two), Shown());
        t.True("music folders: … in the example too (a deeper folder leaves less room)", example is not null && (string?)shown[nameof(page.ExamplePath)] != example);
        w.Library.RemoveWatchFolder(two);
        t.True("music folders: removing the last one greys Import and says why", Shows(null), Shown());

        // A running import keeps its folder, and the page goes on showing that one until it has ended.
        w.Library.AddWatchFolder(one);
        w.Library.AddWatchFolder(two);
        page.Album = "Album";
        using var inside = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        w.Cd.Encoder.OnEncode = (n, _) => { if (n == 1) { inside.Set(); go.Wait(Patience); } };
        page.ImportCommand.Execute(null);
        inside.Wait(Patience);
        w.Library.RemoveWatchFolder(one);
        t.True("music folders: an import that is running goes on, and the page shows the folder it uses", page.IsImporting && !page.IsStopping && (string?)shown[nameof(page.FolderText)] == one && page.FolderText == one, Shown());
        w.Vm.SelectedSource = w.Vm.MusicSource;
        w.Vm.SelectedSource = w.Item();
        t.Equal("music folders: … also after looking at something else", one, (string?)shown[nameof(page.FolderText)]);
        go.Set();
        await w.IdleAsync();
        t.True("music folders: … all its songs are in that folder", w.Library.Count == 3 && w.Library.Snapshot().All(x => x.Path.StartsWith(one, StringComparison.OrdinalIgnoreCase)) && page is { HasResults: true, ResultIsProblem: false }, page.ResultText);
        t.Equal("music folders: … and then the page shows the new one", two, (string?)shown[nameof(page.FolderText)]);
    }

    private static async Task SidebarDuringImport(Check t)
    {
        using var w = new Window();
        w.Watcher.Set(w.Seen());
        await w.IdleAsync();
        var page = w.Made[0];
        w.Vm.SelectedSource = w.Item();
        using var inside = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        w.Cd.Encoder.OnEncode = (n, _) => { if (n == 1) { inside.Set(); go.Wait(Patience); } };
        page.ImportCommand.Execute(null);
        inside.Wait(Patience);
        w.Watcher.Set(new CdSeen("D:\\", CdWatcherTests.Disc([4500, 4600])));
        t.True("importing: the page stays while its import runs, even if another disc is seen (one import per drive)", w.Made.Count == 1 && w.Vm.DeviceSources.Count == 1 && w.Vm.IsImportingAnyCd && ReferenceEquals(w.Vm.CurrentCdPage, page));
        w.Watcher.Set();
        go.Set();
        await w.IdleAsync();
        t.True("importing: with the disc out, the results stay until something else is selected", w.Vm.DeviceSources.Count == 1 && page is { IsDiscOut: true, HasResults: true, CanImport: false, CanEject: false } && ReferenceEquals(w.Vm.CurrentCdPage, page), page.ResultText);
        t.True("importing: … the watcher was asked to look again", w.Watcher.LookedAgain > 0);
        w.Vm.SelectedSource = w.Vm.MusicSource;
        t.True("importing: … and then it goes", w.Vm.DeviceSources.Count == 0);

        w.Cd.Encoder.OnEncode = null;
        w.Watcher.Set(w.Seen());
        await w.IdleAsync();
        page = w.Made[^1];
        page.ImportCommand.Execute(null);
        await w.IdleAsync();
        t.True("importing: when another page is showing, the result goes on the status line", w.Vm.Activity == "Audio CD: " + page.ResultText && page.ResultText is not null, w.Vm.Activity);
        w.Vm.SelectedSource = w.Item();
        w.Watcher.Set(new CdSeen("D:\\", CdWatcherTests.Disc([4500, 4600])));
        await w.IdleAsync();
        t.True("importing: the next CD of a pile takes its place, selected", w.Made[^1].Songs.Count == 2 && ReferenceEquals(w.Vm.CurrentCdPage, w.Made[^1]) && w.Vm.DeviceSources.Count == 1);
    }

    private static async Task Closing(Check t)
    {
        using var w = new Window();
        w.Watcher.Set(w.Seen());
        await w.IdleAsync();
        t.True("closing: nothing running = nothing asked", await w.Vm.StopSyncsForCloseAsync() && w.Ui.Confirms.Count == 0);
        using var inside = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        w.Cd.Encoder.OnEncode = (n, _) => { if (n == 1) { inside.Set(); go.Wait(Patience); } };
        var page = w.Made[0];
        page.ImportCommand.Execute(null);
        inside.Wait(Patience);
        t.True("closing: an import counts as busy", w.Vm.IsBusyWithDevices && !w.Vm.IsSyncingAnyIpod);
        w.Ui.ConfirmAnswer = false;
        t.True("closing: asks \"Stop the import?\"; on no it carries on", !await w.Vm.StopSyncsForCloseAsync() && w.Ui.Confirms.Single().Title == "Stop the import?" && page is { IsImporting: true, IsStopping: false });
        w.Ui.ConfirmAnswer = true;
        var closing = w.Vm.StopSyncsForCloseAsync();
        t.True("closing: on yes it stops, and waits for the songs that are finishing", page.IsStopping && !closing.IsCompleted);
        var again = w.Vm.StopSyncsForCloseAsync();
        t.True("closing: an import that is already stopping isn't asked about again", w.Ui.Confirms.Count == 2 && !again.IsCompleted);
        go.Set();
        t.True("closing: then the window may close", await closing.WaitAsync(Patience) && await again.WaitAsync(Patience) && !w.Vm.IsBusyWithDevices);
        t.True("closing: nothing half-made is left", w.Cd.TempIsEmpty && w.Cd.Files.Count == w.Cd.Library.Count, string.Join(", ", w.Cd.Files));

        await StartedWhileClosing(t, stopIt: false);
        await StartedWhileClosing(t, stopIt: true);
    }

    /// <summary>After "yes", while the first CD's last song is finishing, a second CD's import is started: it gets its own
    /// question, so it is never cut off without one.</summary>
    private static async Task StartedWhileClosing(Check t, bool stopIt)
    {
        using var w = new Window();
        w.Watcher.Set(w.Seen(), w.Seen("F:\\"));
        await w.IdleAsync();
        ManualResetEventSlim[] inside = [new(), new()], go = [new(), new()];
        w.Cd.Encoder.OnEncode = (n, _) => { if (n <= 2) { inside[n - 1].Set(); go[n - 1].Wait(Patience); } };
        var (first, second) = (w.Made[0], w.Made[1]);
        first.ImportCommand.Execute(null);
        inside[0].Wait(Patience);
        var closing = w.Vm.StopSyncsForCloseAsync();
        second.ImportCommand.Execute(null);
        inside[1].Wait(Patience);
        t.True("closing: an import started while the first one finishes is running", first.IsStopping && second.IsImporting && !closing.IsCompleted && w.Ui.Confirms.Count == 1);
        w.Ui.ConfirmAnswer = stopIt;
        go[0].Set();
        if (stopIt)
        {
            t.True("closing: … it is asked about too; on yes it is stopped and waited for", Until(() => second.IsStopping) && w.Ui.Confirms.Count == 2 && !first.IsImporting && !closing.IsCompleted);
            go[1].Set();
            t.True("closing: … then the window may close, with no more questions", await closing.WaitAsync(Patience) && !w.Vm.IsBusyWithDevices && w.Ui.Confirms.Count == 2);
        }
        else
        {
            t.True("closing: … it is asked about too; on no the window stays open and it carries on", !await closing.WaitAsync(Patience) && w.Ui.Confirms.Count == 2
                && w.Ui.Confirms[1].Title == "Stop the import?" && second is { IsImporting: true, IsStopping: false } && !first.IsImporting);
            go[1].Set();
            await w.IdleAsync();
            t.True("closing: … to its end, and the window can be closed later", second.HasResults && await w.Vm.StopSyncsForCloseAsync() && w.Ui.Confirms.Count == 2, second.ResultText);
        }
    }

    /// <summary>The status line keeps counting the library while a CD's or iPod's page is showing.</summary>
    private static async Task StatusLine(Check t)
    {
        using var w = new Window();
        w.Vm.Refresh();
        await w.Vm.WhenRefreshed.WaitAsync(Patience);
        t.True("status line: an empty library says so", w.Vm.StatusText.StartsWith("Your library is empty"), w.Vm.StatusText);
        w.Watcher.Set(w.Seen());
        await w.IdleAsync();
        w.Vm.SelectedSource = w.Item();
        await w.Vm.WhenRefreshed.WaitAsync(Patience);
        t.True("status line: … on the CD's page too", w.Vm.StatusText.StartsWith("Your library is empty"), w.Vm.StatusText);
        var told = 0;
        w.Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.IsLibraryEmpty)) Interlocked.Increment(ref told); };
        // What the Now Playing panel shows: it reads the line again only when told that it changed.
        var panel = w.Vm.NowSubtitle;
        t.Equal("now playing panel: an empty library asks for music", "Add your music to get started", panel);
        w.Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.NowSubtitle)) Volatile.Write(ref panel, w.Vm.NowSubtitle); };
        w.Made[0].ImportCommand.Execute(null);
        await w.IdleAsync();
        t.True("status line: (the import went well)", w.Library.Count == 3, w.Made[0].ResultText);
        t.True("status line: the first CD's songs are counted while its page is showing", Until(() => w.Vm.StatusText.StartsWith("3 songs, ")) && w.Vm.IsCdSource && told > 0 && !w.Vm.IsLibraryEmpty, w.Vm.StatusText);
        t.True("now playing panel: … and stops asking once the first CD is in", Until(() => Volatile.Read(ref panel) == "Double-click a song to play it"), panel);
        t.True("status line: … without loading the song list that isn't showing", w.Vm.Tracks.Count == 0);
        w.Vm.Activity = "A message";
        t.Equal("status line: a message still goes first", "A message", w.Vm.StatusText);
        w.Vm.Activity = null;
        t.True("status line: … and the totals come back after it", w.Vm.StatusText.StartsWith("3 songs, "), w.Vm.StatusText);
        w.Vm.SelectedSource = w.Vm.MusicSource;
        await w.Vm.WhenRefreshed.WaitAsync(Patience);
        t.True("status line: back in Music the songs are there", w.Vm.Tracks.Count == 3 && w.Vm.StatusText.Contains("3 songs"),$"{w.Vm.Tracks.Count}: {w.Vm.StatusText}");
    }

    private static async Task Taskbar(Check t)
    {
        var now = DateTime.UtcNow;
        t.True("taskbar: an import shows its progress", TaskbarStatus.Compute(false, 0, false, false, 0, 0, null, now, true, 0.4) == new TaskbarState(TaskbarProgressKind.Normal, 0.4));
        t.True("taskbar: … moving until it has any", TaskbarStatus.Compute(false, 0, false, false, 0, 0, null, now, true, 0, true).Kind == TaskbarProgressKind.Indeterminate);
        t.True("taskbar: a sync goes before an import, an import before a scan", TaskbarStatus.Compute(true, 0.7, false, true, 500, 100, null, now, true, 0.4).Value == 0.7
            && TaskbarStatus.Compute(false, 0, false, true, 500, 100, null, now, true, 0.4).Value == 0.4);
        t.True("taskbar: a failed sync's red shows during an import", TaskbarStatus.Compute(false, 0, false, false, 0, 0, now, now, true, 0.4).Kind == TaskbarProgressKind.Error);

        using var w = new Window();
        w.Watcher.Set(w.Seen());
        await w.IdleAsync();
        var seen = new List<TaskbarState>();
        w.Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Taskbar)) lock (seen) seen.Add(w.Vm.Taskbar); };
        w.Made[0].ImportCommand.Execute(null);
        await w.IdleAsync();
        var values = seen.Where(s => s.Kind == TaskbarProgressKind.Normal).Select(s => s.Value).ToList();
        t.True("taskbar: follows the whole disc up to the end, then goes away", values.Count > 3 && values.SequenceEqual(values.Order()) && values[^1] == 1 && w.Vm.Taskbar == TaskbarState.Off,
            string.Join(" ", values.Select(v => v.ToString("0.00"))));
    }
}
