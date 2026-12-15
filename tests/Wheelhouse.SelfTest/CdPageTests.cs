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
        public async Task<byte[]?> FrontCoverAsync(string releaseId, CancellationToken ct)
        {
            lock (Asked) Asked.Add(releaseId);
            // A slow answer to a question that was given up anyway: the page must ignore it.
            return Pending.TryGetValue(releaseId, out var p) ? await p.Task : Covers.GetValueOrDefault(releaseId);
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
                Ripper = new CdRipper(Cd.Library, Cd.AccurateRip, converter ? Cd.Encoder : null, Cd.Access, Cd.Temp),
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
        await SeveralReleases(t);
        await LookupTrouble(t);
        await TypingDuringTheLookup(t);
        await SettingsAreKept(t);
        await Importing(t);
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
        var settings = new AppSettings { RipFolder = Path.Combine(rig.Root, "real"), RipFormat = RipCodec.Mp3, RipAccuracy = RipAccuracy.FastChecked, RipEjectWhenDone = true, RipAddToIpod = true };
        var cd = new PracticeCd(TimeSpan.Zero, TimeSpan.Zero);
        using var services = cd.Services(rig.Library, null, rig.Encoder, settings, () => { }, ui, rig.Music, rig.Temp);
        t.True("practice: starts from the usual settings, in its own folder", settings is { RipFormat: null, RipAccuracy: null, RipEjectWhenDone: null, RipAddToIpod: null } && settings.RipFolder == rig.Music);
        using var page = new CdPageViewModel(cd.Watcher.Current[0], services);
        _ = page.LoadAsync();
        await page.WhenIdleAsync().WaitAsync(Patience);
        t.True("practice: five songs, several releases and a cover", page.Songs.Count == 5 && page.Releases.Count >= 2 && page.Cover is not null);
        page.ChangeFolderCommand.Execute(null);
        t.Equal("practice: a real folder can't be chosen", rig.Music, settings.RipFolder);
        page.EjectCommand.Execute(null);
        await page.WhenIdleAsync().WaitAsync(Patience);
        t.True("practice: Eject takes the CD away", Until(() => cd.Watcher.Current.Count == 0));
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
        t.True("settings: the defaults are ALAC, Careful + checked, both switches off", p.SelectedFormat!.Format.Codec == RipCodec.Alac && p.SelectedAccuracy!.Accuracy == RipAccuracy.CarefulChecked && !p.EjectWhenDone && !p.AddToIpod);
        t.True("settings: without any music folder, Import asks for one", !p.CanImport && p.Folder is null && p.ImportProblem is not null);
        t.True("settings: 9 formats and 3 accuracies to choose from", p.Formats.Count == 9 && p.Accuracies.Count == 3 && p.Formats.Select(f => f.Label).Distinct().Count() == 9);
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
        mixed.Cd.AccurateRip.Result = mixed.Cd.Dbar((i, crc) => i == 0 ? crc ^ 1 : crc);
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
        late.Cd.AccurateRip.Throw = null;
        late.Cd.Encoder.OnEncode = (n, _) => { if (n == 2) throw new OutOfMemoryException("made up"); };
        await late.ImportAsync();
        t.True("crash halfway: what was imported stays, in the library and in the list", late.Cd.Library.Count == 1 && late.Page.Songs[0].Tone == CdRowTone.Good
            && late.Page is { IsImporting: false, ResultIsProblem: true } && late.Closed == 1, late.Page.ResultText + " " + late.Statuses);
    }

    private sealed class BrokenIdentity(ICdDrive inner) : ICdDrive
    {
        public DriveIdentity Identity => throw new InvalidOperationException("surprise");
        public CdToc ReadToc() => inner.ReadToc();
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
        queued.Ui.QueuePosts = true;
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
            && agents.Count == 1 && agents[0].EndsWith("(personal music player)") && http.Requests.All(x => !x.HasCookie), string.Join(", ", agents));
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
                Releases = Releases, Covers = new FakeCovers(), Ripper = Cd.Ripper(), OpenDrive = _ => Cd.Drive, Settings = Vm.Settings,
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
