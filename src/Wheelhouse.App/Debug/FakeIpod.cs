#if DEBUG
using System.IO;
using Wheelhouse.App.Services;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;
using Wheelhouse.Presentation.Sync;

// Not "Wheelhouse.App.Debug": that would hide System.Diagnostics.Debug in the rest of the App.
namespace Wheelhouse.App.Practice;

/// <summary>
/// Debug builds only (WHEELHOUSE_DEBUG_OPEN=ipod…): a practice iPod for screenshots and layout checks. It is a folder in
/// %TEMP% made from the self-test's synthetic fixtures (made-up songs, made-up GUID 0123456789abcdef). The page reads
/// the real library only to show the preview; Sync is scripted and writes nothing anywhere, Eject does nothing, and no
/// real drive is ever looked at.
/// </summary>
public static class FakeIpod
{
    public const string Guid = "0123456789abcdef";
    public const string Label = "Practice iPod";

    /// <summary>The WHEELHOUSE_DEBUG_OPEN values that run the practice mode (App and MainWindow both match through
    /// <see cref="ModeFor"/>). "music" runs it the same way (temp library copy and settings, no scan, no real iPod
    /// watcher, the practice iPod under DEVICES) but stays on the Music view, for screenshots of the main window;
    /// "recent" does the same but opens the Recently Added page, and "artists", "albums" and "genres" open those pages.
    /// With WHEELHOUSE_DEBUG_LIBRARY=<n> (say 50000) the library is n made-up songs instead of a copy of the real one.
    /// "ipod-overview" opens the Sync Overview, "ipod-overview-open" with its first line and album open; "ipod-sync" goes through it and starts the scripted sync.
    /// "ipod-unsupported" shows the practice iPod as an iPod (2nd generation), so Sync is off with its reason.
    /// "ipod-contents" opens the On This iPod tab; removing and importing there really happen, on the temp iPod and into the temp folder.
    /// "ipod-backups" opens the Backups tab with made-up backups (deleting and restoring really happen, in the temp folder), "ipod-restore" also its Restore window.
    /// "cd" adds a practice CD (<c>PracticeCd</c> in Presentation) and shows the page that plays it; "cd-play" also plays
    /// it, muted; "cd-import" imports it, into the temp folder; "cd-cover" opens its Look Up Cover window (made-up covers).
    /// "about" is "music" with About Wheelhouse open; "get-info" is "music" with Get Info open on the first three songs of
    /// the library copy, two of them given different equalizer presets (so that field shows "Mixed"); "equalizer" is
    /// "music" with the Equalizer window open (its changes go to the run's temp settings only); "mini" is "music" with a
    /// song of the library copy playing muted (only read, never written) and the mini player shown instead of the window.
    /// "porthole" plays a song muted like "mini", with the big porthole open and the small one in Now Playing.
    /// "porthole-full" is that over the whole screen, and writes to the log how smoothly it runs.
    /// "checkup" opens the Library Checkup on the library copy, "checkup-made-up" on a few made-up songs with something wrong (<see cref="CheckupSongs"/>).
    /// Every practice mode starts in the full window, whatever the real settings say (the switch is saved to the temp ones only).</summary>
    public static readonly string[] Modes = ["ipod", "ipod-review", "ipod-sync", "ipod-selected", "ipod-overview", "ipod-overview-open", "ipod-unsupported", "ipod-contents", "ipod-backups", "ipod-restore", "music", "recent", "artists", "albums", "genres", "audiobooks", "podcasts", "cd", "cd-play", "cd-import", "cd-cover", "about", "get-info", "equalizer", "mini", "checkup", "checkup-made-up", "porthole", "porthole-full"];

    /// <summary>The practice CD's converter: the usual one, else the copy in the project's tools\ffmpeg (build.cmd puts
    /// it beside the app, a Debug build doesn't). Null when neither is there: Import is then off with its reason.</summary>
    public static Presentation.Cd.IRipEncoder? RipEncoder()
    {
        if (Presentation.Cd.FfmpegRipEncoder.TryCreate() is { } usual) return usual;
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var ffmpeg = Path.Combine(folder.FullName, "tools", "ffmpeg", "ffmpeg.exe");
            if (File.Exists(ffmpeg)) return new Presentation.Cd.FfmpegRipEncoder(ffmpeg);
        }
        return null;
    }

    /// <summary>The model the practice iPod pretends to be (from a model number only; no serial number involved):
    /// WHEELHOUSE_DEBUG_IPOD_MODEL (e.g. "MA107") when it names a model in the catalog, else an iPod (2nd
    /// generation) in "ipod-unsupported" and an iPod classic 160 GB (7th generation) in the other modes.</summary>
    public static IpodModelResult ModelFor(string? mode) => ModelFor(mode, Environment.GetEnvironmentVariable("WHEELHOUSE_DEBUG_IPOD_MODEL"));

    internal static IpodModelResult ModelFor(string? mode, string? modelNumber)
    {
        var chosen = modelNumber?.Trim();
        if (string.IsNullOrEmpty(chosen) || IpodModelCatalog.ByModelNumber(chosen) is null)
            chosen = mode == "ipod-unsupported" ? "M8737" : "MC297";
        return IpodIdentifier.Identify(new IpodEvidence(chosen, null, null));
    }

    /// <summary>The practice mode named by a WHEELHOUSE_DEBUG_OPEN value (exact, ignoring case and spaces), else null.</summary>
    public static string? ModeFor(string? value) =>
        Modes.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The temp folder holding the practice iPod (<see cref="Root"/>) and its record store (<see cref="DevicesFolder"/>).</summary>
    public static string? Folder { get; private set; }
    public static string Root => Path.Combine(Folder ?? throw new InvalidOperationException("Call Create first."), "ipod") + Path.DirectorySeparatorChar;
    public static string DevicesFolder => Path.Combine(Folder ?? throw new InvalidOperationException("Call Create first."), "devices");

    /// <summary>Fills <paramref name="folder"/> (%TEMP%\wheelhouse-practice-ipod-&lt;8 hex&gt;\, made by the App) with an
    /// iPod layout in "ipod\" and an empty "devices\".</summary>
    public static string Create(string folder)
    {
        Folder = folder;
        var control = Path.Combine(Root, "iPod_Control");
        var itunes = Directory.CreateDirectory(Path.Combine(control, "iTunes")).FullName;
        var artwork = Directory.CreateDirectory(Path.Combine(control, "Artwork")).FullName;
        var device = Directory.CreateDirectory(Path.Combine(control, "Device")).FullName;
        for (var i = 0; i < 50; i++) Directory.CreateDirectory(Path.Combine(control, "Music", $"F{i:00}"));
        Copy("FakeIpod.iTunesDB", Path.Combine(itunes, "iTunesDB"));
        Copy("FakeIpod.PlayCounts", Path.Combine(itunes, PlayCountsFile.FileName));
        Copy("FakeIpod.ArtworkDB", Path.Combine(artwork, "ArtworkDB"));
        File.WriteAllText(Path.Combine(device, "SysInfo"), "FirewireGuid: 0x" + Guid + "\n");
        Directory.CreateDirectory(DevicesFolder);
        // Silent one-second songs without tags, so importing from the practice iPod has something to copy.
        foreach (var song in ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(itunes, "iTunesDB"))).Tracks)
        {
            if (string.IsNullOrEmpty(song.Location)) continue;
            var file = IpodDevice.LocationToPath(Root, song.Location);
            if (file.StartsWith(Root, StringComparison.OrdinalIgnoreCase) && file.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) WriteSilence(file);
        }
        return Root;
    }

    /// <summary>Made-up backups of the practice iPod in <paramref name="folder"/>: a dozen of its own (the oldest with a few songs fewer and two podcast episodes) and one from who knows where.</summary>
    internal static void MakeBackups(string folder, IpodModelResult model)
    {
        var guid = Convert.FromHexString(Guid);
        var identity = IpodIdentity.For(Guid, null)!;
        for (var i = 1; i <= 14; i++)
        {
            var made = DateTime.Today.AddDays(-i * 3).AddHours(9 + i % 9).AddMinutes(i * 7 % 60);
            var backup = IpodBackup.Create(IpodDevice.TryOpen(Root)!, folder, made);
            var list = IpodSongList.PathOn(backup);
            if (i == 14)
            {
                var document = ITunesDbDocument.Load(File.ReadAllBytes(list));
                // Two podcast episodes; the first one's file is gone from the iPod.
                document.UpdateTracks([new IpodTrackUpdate(4) { Kind = IpodMediaKind.Podcast }, new IpodTrackUpdate(5) { Kind = IpodMediaKind.Podcast }]);
                File.Delete(IpodDevice.LocationToPath(Root, ITunesDbReader.Read(File.ReadAllBytes(list)).Tracks.Single(x => x.TrackId == 4).Location!));
                document.RemoveTracks([1u, 2u, 3u]);
                File.WriteAllBytes(list, document.Write(guid));
            }
            if (i == 9) File.WriteAllBytes(list, ITunesDbDocument.Load(File.ReadAllBytes(list)).Write(new byte[8]));    // signed for no known iPod
            else IpodBackupStore.LabelNew(backup, identity, model.DisplayName, i % 5 == 0 ? IpodBackupReason.Manual : i % 4 == 0 ? IpodBackupReason.Removal : IpodBackupReason.Sync);
        }
    }

    private static void WriteSilence(string path)
    {
        var frame = new byte[417];   // MPEG-1 Layer III, 128 kbps, 44.1 kHz
        (frame[0], frame[1], frame[2], frame[3]) = (0xFF, 0xFB, 0x90, 0xC4);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        for (var i = 0; i < 39; i++) file.Write(frame);
    }

    private static void Copy(string resource, string to)
    {
        using var from = typeof(FakeIpod).Assembly.GetManifestResourceStream(resource)
                         ?? throw new InvalidOperationException("The practice iPod's " + resource + " is missing from this build.");
        using var file = File.Create(to);
        from.CopyTo(file);
    }

    /// <summary>Removes this run's debug temp folder (best effort; called on exit). Only ever a folder the App made in %TEMP%.</summary>
    public static void Delete(string? folder)
    {
        if (folder is null || !Path.GetFileName(folder).StartsWith("wheelhouse-", StringComparison.Ordinal)
            || !folder.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("Removing the debug temp folder", e); }
    }
}

/// <summary>
/// Debug practice mode only: for its first minutes, writes to the log whenever the UI thread couldn't answer for
/// more than 300 ms (the window looks frozen then), with how long. Read-only; no names or IDs.
/// </summary>
public static class UiStallWatch
{
    public static void Start(System.Windows.Threading.Dispatcher dispatcher, TimeSpan duration)
    {
        var thread = new Thread(() =>
        {
            var total = System.Diagnostics.Stopwatch.StartNew();
            while (total.Elapsed < duration && !dispatcher.HasShutdownStarted)
            {
                var ping = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var answered = dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input).Task;
                    if (!answered.Wait(TimeSpan.FromSeconds(60))) Log.Info("UI thread: no answer for 60 s");
                }
                catch (Exception) { return; } // the app is closing: the ping was aborted
                if (ping.ElapsedMilliseconds > 300)
                    Log.Info($"UI thread: busy for {ping.ElapsedMilliseconds} ms (at {total.Elapsed.TotalSeconds:0.0} s after start)");
                Thread.Sleep(100);
            }
        }) { IsBackground = true, Name = "UI stall watch" };
        thread.Start();
    }
}

/// <summary>Reports only the practice iPod (never the real drives, so a plugged-in iPod doesn't show up).</summary>
public sealed class FakeIpodWatcher : IIpodWatcher
{
    public FakeIpodWatcher(string root) => Current = [new IpodDriveSeen(root, FakeIpod.Label)];

    public IReadOnlyList<IpodDriveSeen> Current { get; }
    public event EventHandler? Changed { add { } remove { } }
    public void Start() { }
    public void LookAgainSoon() { }
    public void Dispose() { }
}

/// <summary>
/// The practice iPod's access: reading and the device record go through a real <see cref="IpodAccess"/> over a store in
/// the temp folder (made-up GUID, no USB lookups). Sync is scripted and Eject only explains.
/// </summary>
public sealed class PracticeIpodAccess : IIpodAccess
{
    private const long Capacity = 160_041_885_696;
    private const long OtherBytes = 1_500_000_000;

    private readonly IpodAccess _inner;

    /// <param name="model">The model the page is told this is (<see cref="FakeIpod.ModelFor"/>).</param>
    public PracticeIpodAccess(Wheelhouse.Core.Library.MusicLibrary library, string devicesFolder, IpodModelResult model)
    {
        var backups = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(devicesFolder))!, "backups");
        if (App.PracticeOpen is "ipod-backups" or "ipod-restore") FakeIpod.MakeBackups(backups, model);
        IpodGuid Guid(string _) => new(FakeIpod.Guid, "practice", GuidCheck.Unchecked);
        var records = new IpodDeviceRecordStore(devicesFolder);
        _inner = new IpodAccess(records, new NoRunner(),
            Guid,
            _ => model,
            _ => Ejected,
            new IpodPlaylistRemover(records, Guid, _ => model, backups), new IpodBackups(library, records, Guid, _ => model, backups));
    }

    public const string Ejected = "This is a practice iPod for screenshots, so there's nothing to eject.";
    public const string Written = "Practice iPod: nothing was written.";

    /// <summary>The real look, made to report a 160 GB FAT32 iPod (the temp folder's drive says otherwise).</summary>
    public IpodLook Look(string root)
    {
        var look = _inner.Look(root);
        var s = look.Snapshot;
        return look with
        {
            Format = "FAT32",
            Snapshot = new IpodSnapshot
            {
                Root = s.Root, Database = s.Database, Fingerprint = s.Fingerprint, NeedsRecovery = s.NeedsRecovery,
                HasPendingPlayCounts = s.HasPendingPlayCounts, HeaderTimeZoneOffset = s.HeaderTimeZoneOffset,
                CapacityBytes = Capacity, FreeBytes = Capacity - look.MusicBytes - OtherBytes, Blocker = s.Blocker,
            },
        };
    }

    public IpodDeviceRecord? LoadRecord(string identity) => _inner.LoadRecord(identity);

    public void SaveChoices(string identity, IpodSyncMode mode, IpodSelection selection, bool ejectWhenDone, IpodFormatSettings? format = null) =>
        _inner.SaveChoices(identity, mode, selection, ejectWhenDone, format);

    public int AddAlbums(IReadOnlyList<string> albumKeys) => _inner.AddAlbums(albumKeys);

    public event EventHandler<IReadOnlyList<string>>? AlbumsAdded { add => _inner.AlbumsAdded += value; remove => _inner.AlbumsAdded -= value; }

    /// <summary>Scripted: a backup step, then 20 made-up copies 400 ms apart. Never calls the runner, never writes.</summary>
    public IpodSyncResult Sync(string root, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct, bool startFresh)
    {
        const string cancelled = "The sync was cancelled. Nothing was changed.";
        progress?.Report(new IpodSyncProgress("Backing up your iPod's song list", 0, 0, null));
        if (ct.WaitHandle.WaitOne(400)) return Result(cancelled);
        for (var i = 1; i <= 20; i++)
        {
            progress?.Report(new IpodSyncProgress("Copying to your iPod", i, 20, $"Practice song {i:00}.m4a"));
            if (ct.WaitHandle.WaitOne(400)) return Result(cancelled);
        }
        return Result(Written);
    }

    private static IpodSyncResult Result(string message) => new(false, message, 0, 0, 0, [], null, null);

    public IpodWorkResult RemoveFromIpod(string root, string identity, IReadOnlyList<IpodPlaylistToRemove> playlists, IReadOnlyList<IpodSongToRemove> songs,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct) => _inner.RemoveFromIpod(root, identity, playlists, songs, progress, ct);
    public IIpodBackups? Backups => _inner.Backups;
    public bool AllowPlaylist(string identity, long libraryPlaylistId) => _inner.AllowPlaylist(identity, libraryPlaylistId);
    public bool SaveImported(string identity, IpodImportNotes notes) => _inner.SaveImported(identity, notes);

    public string? Eject(string root) => Ejected;

    public string? CoverHash(Track track) => _inner.CoverHash(track);

    public bool IsPresent(string root) => _inner.IsPresent(root);

    /// <summary>The practice access never syncs for real.</summary>
    private sealed class NoRunner : IIpodSyncRunner
    {
        public IpodSyncResult Run(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input,
            IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, bool startFresh = false) =>
            throw new InvalidOperationException("The practice iPod never syncs for real.");
    }
}

/// <summary>
/// Practice mode (WHEELHOUSE_DEBUG_OPEN=artists…): stands in for the online photo search, and makes no request of any kind.
/// It draws seven photos, on the dispatcher, 300 ms apart: plain colours with the artist's initials, by turns 990 x 360 and
/// 400 x 600 (to see them cropped from the middle). One artist in three has none.
/// </summary>
public sealed class DrawnPhotos(System.Windows.Threading.Dispatcher dispatcher) : Wheelhouse.Presentation.ArtistPhotos.IArtistPhotoSearch
{
    public async Task<bool> SearchAsync(Wheelhouse.Presentation.ArtistPhotos.ArtistPhotoQuestion question, Action<Wheelhouse.Presentation.ArtistPhotos.ArtistPhoto> found, CancellationToken ct)
    {
        var hash = question.Artist.Sum(c => c);   // the same artist always gets the same answer
        for (var i = 0; i < 7; i++)
        {
            await Task.Delay(300, ct);
            if (hash % 3 == 2) continue;
            var (wide, n) = (i % 2 == 0, hash + i * 11);
            var bytes = await dispatcher.InvokeAsync(() => Draw(question.Artist, wide ? 990 : 400, wide ? 360 : 600, n));
            found(new Wheelhouse.Presentation.ArtistPhotos.ArtistPhoto(bytes, "Practice", "Made up", "practice://made-up", $"Made-up photo {i + 1}"));   // not a Commons address: "Open File Page" does nothing
        }
        return true;
    }

    internal static byte[] Draw(string artist, int width, int height, int hash)
    {
        var colour = System.Windows.Media.Color.FromRgb((byte)(60 + hash * 37 % 140), (byte)(60 + hash * 71 % 140), (byte)(60 + hash * 113 % 140));
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(colour), null, new System.Windows.Rect(0, 0, width, height));
            // A white frame a tenth in from the edge, so cropping from the middle can be seen.
            dc.DrawRectangle(null, new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 6), new System.Windows.Rect(width * 0.1, height * 0.1, width * 0.8, height * 0.8));
            var text = new System.Windows.Media.FormattedText(Wheelhouse.Presentation.ViewModels.TileText.Initials(artist), System.Globalization.CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI"), height * 0.4, System.Windows.Media.Brushes.White, 1.0);
            dc.DrawText(text, new System.Windows.Point((width - text.Width) / 2, (height - text.Height) / 2));
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
#endif
