using System.Diagnostics;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Playback;
using Wheelhouse.Core.Playlists;
using Wheelhouse.Core.Tags;
using Wheelhouse.SelfTest;

// Self-tests for the parts of Wheelhouse that don't need Windows.
// Usage: Wheelhouse.SelfTest <folder with test audio files>

// Quick mode without ffmpeg media: `-- --playback <folder with a.wav, b.wav, c.wav>` runs only the audio engine
// and playback-settings checks.
// `-- --ipod`: iPod database checks only (no media needed). `-- --ipod-db <iTunesDB or iPod root> [GUID]`: print a summary
// (and, with a FireWire GUID, whether the stored HASH58 signature verifies).
// The check runs (`--ipod`, or a media folder) get their own temp folder, so two runs at once don't share the iPod
// writer lock. Commands that work on a real iPod keep the usual temp folder (and so the real lock).
if (args.Length >= 1 && (args[0] is "--ipod" or "--only" or "--cd-media" || !args[0].StartsWith("--", StringComparison.Ordinal))) TestTemp.Isolate();
if (args.Length == 1 && args[0] == "--ipod")
{
    var ipod = new Check();
    IpodTests.Run(ipod);
    return ipod.Summary();
}
// `-- --only <name,name,…>`: only these groups of checks ("IpodImport,IpodContents" = IpodImportTests and IpodContentsTests).
if (args.Length == 2 && args[0] == "--only") return OnlyChecks.Run(args[1]);
// `-- --cd-media <ffmpeg.exe> [full ffmpeg.exe]`: imports a made-up CD of tones with the real converter, in a temp folder,
// and reads the files back. No CD drive, no network. Wheelhouse's own small ffmpeg can't write raw samples, so checking it
// needs a full build as the second path.
if (args.Length is 2 or 3 && args[0] == "--cd-media") return await CdMediaTests.RunAsync(args[1], args.Length == 3 ? args[2] : args[1]);
// `-- --ffmpeg-compare <small.exe> <full.exe> <media folder>`: every conversion with both builds must give the same result.
if (args.Length == 4 && args[0] == "--ffmpeg-compare") return FfmpegCompare.Run(args[1], args[2], args[3]);
// `-- --cd-toc <X:>`: which CD drive that is, the CD's tracks and its disc ids. Read-only, no network, no serial number.
if (args.Length >= 1 && args[0] == "--cd-toc") return CdCommands.Toc(args.Length == 2 ? args[1] : null, Console.Out);
if (args.Length is 2 or 3 && args[0] == "--ipod-db") return IpodTests.Dump(args[1], args.Length == 3 ? args[2] : null);
// `-- --ipod-roundtrip <iTunesDB>`: load and write back unchanged; must be byte-identical.
if (args.Length == 2 && args[0] == "--ipod-roundtrip")
{
    var original = File.ReadAllBytes(args[1]);
    var again = Wheelhouse.IPod.ITunesDb.Chunk.ParseDatabase(original, out var sfx).Serialize();
    var same = original.AsSpan().SequenceEqual([.. again, .. sfx]);
    Console.WriteLine(same ? "round trip: byte-identical" : "round trip: DIFFERENT");
    return same ? 0 : 1;
}
// `-- --ipod-remove <iTunesDB> <out> <id,id,…> [GUID]`: remove tracks (in memory) and write the result to <out>.
if (args.Length is 4 or 5 && args[0] == "--ipod-remove")
{
    var doc = Wheelhouse.IPod.ITunesDb.ITunesDbDocument.Load(File.ReadAllBytes(args[1]));
    var removed = doc.RemoveTracks(args[3].Split(',').Select(uint.Parse).ToArray());
    File.WriteAllBytes(args[2], doc.Write(args.Length == 5 ? Wheelhouse.IPod.ITunesDb.Hash58.ParseGuid(args[4]) : null));
    Console.WriteLine($"removed {removed.Count}: {string.Join(", ", removed)}");
    return 0;
}
// `-- --ipod-add <iTunesDB> <out> <songs.json> [GUID]`: add songs (iop_add.py JSON format) and write the result to <out>.
if (args.Length is 4 or 5 && args[0] == "--ipod-add")
{
    var doc = Wheelhouse.IPod.ITunesDb.ITunesDbDocument.Load(File.ReadAllBytes(args[1]));
    // Optional: WHEELHOUSE_PLAYCOUNTS=<Play Counts file> merges it first (same save).
    if (Environment.GetEnvironmentVariable("WHEELHOUSE_PLAYCOUNTS") is { Length: > 0 } pc) doc.MergePlayCounts(File.ReadAllBytes(pc));
    var added = doc.AddTracks(IpodTests.NewTracksFromJson(File.ReadAllText(args[3])));
    File.WriteAllBytes(args[2], doc.Write(args.Length == 5 ? Wheelhouse.IPod.ITunesDb.Hash58.ParseGuid(args[4]) : null));
    foreach (var a in added) Console.WriteLine($"added track {a.TrackId} ({a.PersistentId:X16}) at {a.Location}");
    return 0;
}
// `-- --ipod-merge <iTunesDB> <Play Counts> <out> [GUID]`: fold a Play Counts file in and write the result to <out>.
if (args.Length is 4 or 5 && args[0] == "--ipod-merge")
{
    var doc = Wheelhouse.IPod.ITunesDb.ITunesDbDocument.Load(File.ReadAllBytes(args[1]));
    var changed = doc.MergePlayCounts(File.ReadAllBytes(args[2]));
    File.WriteAllBytes(args[3], doc.Write(args.Length == 5 ? Wheelhouse.IPod.ITunesDb.Hash58.ParseGuid(args[4]) : null));
    Console.WriteLine($"merged Play Counts: {changed} songs changed");
    return 0;
}
// `-- --ipod-guid [iPod root]`: find the FireWire GUID (masked) and check it against the database signature. Read-only.
if (args.Length is 1 or 2 && args[0] == "--ipod-guid")
{
    var devices = args.Length == 2
        ? [Wheelhouse.IPod.Device.IpodDevice.TryOpen(args[1]) ?? throw new ArgumentException("No iPod_Control\\iTunes\\iTunesDB there.")]
        : Wheelhouse.IPod.Device.IpodDevice.FindAll();
    if (devices.Count == 0) Console.WriteLine("No iPod found.");
    foreach (var d in devices)
    {
        Console.WriteLine($"{d.Root}: {Wheelhouse.IPod.Device.IpodDevice.AppleUsbSerials().Count} iPod(s) connected over USB");
        var guid = d.ResolveFirewireGuid();
        Console.WriteLine(guid is null ? "  no FireWire GUID found" : $"  GUID from {guid.Source}: {guid.Hex[..2]}…{guid.Hex[^2..]}  check: {guid.Check}");
    }
    return 0;
}
// `-- --ipod-model [iPod root]`: which iPod model this is, from the iPod's own description (removable drive roots
// only), SysInfo, SysInfoExtended and the USB id. Read-only; never prints the serial number or GUID.
if (args.Length is 1 or 2 && args[0] == "--ipod-model")
{
    var devices = args.Length == 2
        ? [Wheelhouse.IPod.Device.IpodDevice.TryOpen(args[1]) ?? throw new ArgumentException("No iPod_Control\\iTunes\\iTunesDB there.")]
        : Wheelhouse.IPod.Device.IpodDevice.FindAll();
    if (devices.Count == 0) Console.WriteLine("No iPod found.");
    foreach (var d in devices)
    {
        var r = d.IdentifyModel();
        Console.WriteLine($"{d.Root}: {r.Kind}" + (r.DisplayName is { } n ? $": {n}" : "") + (r.Sources.Length > 0 ? $" (from {r.Sources})" : ""));
        if (r.Capabilities is { } c)
            Console.WriteLine($"  checksum {c.Checksum}, database version 0x{c.DatabaseVersion:X2}, {c.MusicFolders} music folders, "
                + $"covers {string.Join("/", c.CoverFormats.Select(f => f.FormatId))}");
        Console.WriteLine("  sync: " + (Wheelhouse.Presentation.Sync.IpodSyncEligibility.WhyNot(r) ?? "allowed"));
    }
    return 0;
}
// `-- --ipod-art <iPod root or ArtworkDB> [export folder]`: cover summary, byte-identical rewrite check, decode all. Read-only.
if (args.Length is 2 or 3 && args[0] == "--ipod-art") return ArtworkTests.Dump(args[1], args.Length == 3 ? args[2] : null);
// `-- --ipod-test-album add <iPod root> <folder> [--yes]` / `remove <iPod root> "<album>" [--yes]`: Phase C/D on a real
// iPod. The album name must contain "Wheelhouse Test". Without --yes it's a dry run that writes nothing.
if (args.Length is 4 or 5 && args[0] == "--ipod-test-album" && args[1] is "add" or "remove")
{
    var confirm = args.Length == 5 && args[4] == "--yes";
    if (args.Length == 5 && !confirm) { Console.WriteLine("The last argument can only be --yes."); return 2; }
    var backupRoot = Environment.GetEnvironmentVariable("WHEELHOUSE_BACKUP_ROOT") is { Length: > 0 } br ? br : null;   // rehearsals only
    var ok = args[1] == "add"
        ? Wheelhouse.Presentation.Sync.IpodTestAlbum.Add(args[2], args[3], confirm, Console.WriteLine, backupRoot)
        : Wheelhouse.Presentation.Sync.IpodTestAlbum.Remove(args[2], args[3], confirm, Console.WriteLine, backupRoot);
    return ok ? 0 : 1;
}
// `-- --ipod-make-test-album <folder>`: write three short silent MP3s tagged "Wheelhouse Test Album" for the trial,
// plus a cover.png (a white "W" on a teal-to-blue background) that the songs pick up as their album cover.
if (args.Length == 2 && args[0] == "--ipod-make-test-album")
{
    Directory.CreateDirectory(args[1]);
    for (var i = 1; i <= 3; i++)
        IpodTestAlbumTests.WriteSilentMp3(Path.Combine(args[1], $"0{i} Wheelhouse Test {i}.mp3"), 400, $"Wheelhouse Test {i}", "Wheelhouse Test Album", i, 3);
    ArtworkTests.WritePng(Path.Combine(args[1], "cover.png"), IpodTestAlbumTests.TestCover(600));
    Console.WriteLine($"Wrote 3 silent songs (about 10 seconds each) and cover.png to {args[1]}");
    return 0;
}
// `-- --ipod-sync-plan <iPod root> [--library <library.json>] [entire | selected playlist:<name> artist:<name> genre:<name> album:<artist>/<album> ...]`:
// shows what a sync would do. Read-only: nothing is written to the iPod, the library or the saved notes about the iPod.
if (args.Length >= 2 && args[0] == "--ipod-sync-plan") return IpodSyncCommands.PlanCommand(args[1..]);
// `-- --ipod-sync-fake <backup folder> <media folder>`: the whole sync flow on a fake iPod made from a backup copy, in a temp folder.
if (args.Length == 3 && args[0] == "--ipod-sync-fake") return IpodSyncCommands.FakeCommand(args[1], args[2]);
// `-- --ipod-backup <iPod root, e.g. E:\>`: copy its database folders to %LOCALAPPDATA%\Wheelhouse\iPod Backups (read-only on the iPod).
if (args.Length == 2 && args[0] == "--ipod-backup")
{
    var device = Wheelhouse.IPod.Device.IpodDevice.TryOpen(args[1]) ?? throw new ArgumentException("No iPod_Control\\iTunes\\iTunesDB there.");
    Console.WriteLine(Wheelhouse.IPod.Device.IpodBackup.Create(device));
    return 0;
}

if (args.Length == 2 && args[0] == "--playback")
{
    var quick = new Check();
    IpodTests.Run(quick);
    PlaybackTests.Run(quick, args[1]);
    ViewModelTests.PlaybackSettingsTests(quick);
    var quickWork = Path.Combine(Path.GetTempPath(), "wheelhouse-quick-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(quickWork);
    await ViewModelTests.SmartEditorTestsAsync(quick, quickWork);
    return quick.Summary();
}

// `-- --mf <file1> <file2>`: gap/overlap on real files decoded by Media Foundation, offline (no sound device).
if (args.Length == 3 && args[0] == "--mf")
{
    foreach (var opts in new[] { new PlaybackOptions(GapMs: 2000), new PlaybackOptions(GapMs: -3000) })
    {
        var firstSrc = TrackSource.Open(args[1], 1, 0, p => new NAudio.Wave.MediaFoundationReader(p));
        var rate = firstSrc.Samples.WaveFormat.SampleRate;
        var g = new GaplessSampleProvider(rate) { Options = opts };
        g.SetCurrent(firstSrc);
        g.SetNext(TrackSource.Open(args[2], 2, rate, p => new NAudio.Wave.MediaFoundationReader(p)));
        long read = 0, at = -1, silent = 0, longestSilent = 0, lastLoud = 0;
        g.Transitioned += (_, _) => at = read;
        var b = new float[rate / 50 * 2];
        var expectedFirst = firstSrc.TotalFrames;
        while (read < expectedFirst + rate * 8)
        {
            g.Read(b, 0, b.Length);
            for (var i = 0; i < b.Length; i += 2)
            {
                if (Math.Abs(b[i]) > 1e-4) { if (lastLoud > 0) longestSilent = Math.Max(longestSilent, silent); silent = 0; lastLoud = read + i / 2; }
                else silent++;
            }
            read += b.Length / 2;
        }
        Console.WriteLine($"  GapMs={opts.GapMs}: first track {expectedFirst / (double)rate:0.00} s, next started at {at / (double)rate:0.00} s, longest silence {longestSilent / (double)rate:0.00} s");
    }
    return 0;
}

// `-- --device <folder with a.wav>`: muted smoke test against the real sound device (needs Windows audio).
if (args.Length == 2 && args[0] == "--device")
{
    var d = new Check();
    var errors = new List<string>();
    var player = new NAudioPlayer(p => new NAudio.Wave.WaveFileReader(p)) { Volume = 0f };
    player.Error += (_, e) => errors.Add(e.Message);
    var devices = player.GetOutputDevices();
    Console.WriteLine("  devices: " + string.Join(" | ", devices.Select(x => x.Name)));
    d.True("device: at least one output device listed", devices.Count() > 0);
    var toneFile = Path.Combine(args[1], "long.wav"); // 5 s tone
    player.Play(toneFile, 1);
    d.Equal("device: playing", PlayerState.Playing, player.State);
    await Task.Delay(300);
    player.Pause();
    await Task.Delay(500);
    d.Equal("device: paused", PlayerState.Paused, player.State);
    player.Resume();
    await Task.Delay(200);
    player.Seek(TimeSpan.FromSeconds(0.1));
    await Task.Delay(300);
    d.True("device: seek landed near 0.1 s + playback", player.Position.TotalSeconds is > 0.1 and < 0.8, player.Position.ToString());
    if (devices.Count() > 0) player.OutputDeviceId = devices[^1].Id;
    await Task.Delay(300);
    d.Equal("device: still playing after device switch", PlayerState.Playing, player.State);
    player.Stop();
    await Task.Delay(400);
    d.Equal("device: stopped", PlayerState.Stopped, player.State);
    d.True("device: no errors", errors.Count == 0, string.Join("; ", errors));
    player.Dispose();
    return d.Summary();
}

var mediaRoot = args.Length > 0 ? args[0] : throw new ArgumentException("Pass the test media folder.");
var work = Path.Combine(Path.GetTempPath(), "wheelhouse-selftest-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(work);
var music = Path.Combine(work, "Music");
CopyDir(Path.Combine(mediaRoot, "Library"), music);

var t = new Check();

// ---------- Scanning ----------
var store = new LibraryStore(Path.Combine(work, "data"));
var library = new MusicLibrary(store, TimeSpan.FromMilliseconds(50));
t.Equal("default smart playlists created", 5, library.Playlists.Count(p => p.IsSmart));
t.Equal("sort key ignores junk control chars in sort tag", "Critical Mass", LibraryQuery.SortKey("\u0003", "Critical Mass"));
t.Equal("sort key drops leading article", "Beatles", LibraryQuery.SortKey("", "The Beatles"));

var scanner = new LibraryScanner(library);
library.AddWatchFolder(music);
var first = await scanner.ScanFoldersAsync(library.WatchFolders);
t.Equal("found all audio files (txt skipped)", 10, first.FilesFound);
t.Equal("added all audio files", 10, first.Added);
t.Equal("library count", 10, library.Count);

Track ByName(string file) => library.Snapshot().Single(x => Path.GetFileName(x.Path) == file);

var flac = ByName("02 Welcome to the Machine.flac");
t.Equal("flac title", "Welcome to the Machine", flac.Title);
t.Equal("flac album artist", "Pink Floyd", flac.AlbumArtist);
t.Equal("flac year", 1975, flac.Year);
t.Equal("flac track/count", "2/5", $"{flac.TrackNumber}/{flac.TrackCount}");
t.Equal("flac format", AudioFormat.Flac, flac.Format);
t.Equal("flac 16/44.1", "FLAC 16/44.1", FormatInfo.Describe(flac));
t.True("flac embedded art detected", flac.HasEmbeddedArtwork);
t.Equal("flac → ALAC", "ALAC", FormatInfo.PlanForIpod(flac).Label);
t.InRange("flac duration ~6s", flac.DurationMs, 5900, 6100);

var hires = ByName("03 Have a Cigar.flac");
t.Equal("hi-res described", "FLAC 24/96", FormatInfo.Describe(hires));
t.Equal("hi-res → downsampled ALAC", IpodAction.ToAlacDownsampled, FormatInfo.PlanForIpod(hires).Action);
t.Equal("hi-res label", "ALAC 16/48", FormatInfo.PlanForIpod(hires).Label);

var alac = ByName("04 Wish You Were Here.m4a");
t.Equal("m4a ALAC detected by codec", AudioFormat.Alac, alac.Format);
t.Equal("ALAC copied as-is", IpodAction.Copy, FormatInfo.PlanForIpod(alac).Action);

var mp3 = ByName("01 Come Together.mp3");
t.Equal("mp3 format", AudioFormat.Mp3, mp3.Format);
t.InRange("mp3 bitrate", mp3.Bitrate, 310, 330);
t.Equal("mp3 copied as-is", IpodAction.Copy, FormatInfo.PlanForIpod(mp3).Action);
t.Equal("mp3 artist", "The Beatles", mp3.Artist);

var aac = ByName("02 Something.m4a");
t.Equal("m4a AAC detected", AudioFormat.Aac, aac.Format);
t.Equal("AAC copied as-is", IpodAction.Copy, FormatInfo.PlanForIpod(aac).Action);

var ogg = ByName("01 Song One.ogg");
t.Equal("ogg format", AudioFormat.Ogg, ogg.Format);
t.True("ogg compilation flag read", ogg.Compilation);
t.Equal("ogg effective album artist", "Various Artists", ogg.EffectiveAlbumArtist);
t.Equal("ogg → AAC matched bitrate", "AAC 192", FormatInfo.PlanForIpod(ogg).Label);

var opus = ByName("02 Song Two.opus");
t.Equal("opus format", AudioFormat.Opus, opus.Format);
t.InRange("opus bitrate estimated from file size (~212 kbps VBR)", opus.Bitrate, 200, 225);
t.Equal("opus → AAC, never above source", "AAC 192", FormatInfo.PlanForIpod(opus).Label);

var wma = ByName("03 Song Three.wma");
t.Equal("wma format", AudioFormat.Wma, wma.Format);
t.Equal("wma → AAC", IpodAction.ToAac, FormatInfo.PlanForIpod(wma).Action);

var wav = ByName("untagged recording.wav");
t.Equal("untagged falls back to file name", "untagged recording", wav.DisplayTitle);
t.Equal("wav → ALAC", "ALAC", FormatInfo.PlanForIpod(wav).Label);

var broken = ByName("broken.mp3");
t.Equal("broken file kept with file name", "broken", broken.DisplayTitle);

t.Equal("AAC bitrate rounding 252→256", 256, FormatInfo.MatchAacBitrate(252));
t.Equal("AAC bitrate never raised (100→96)", 96, FormatInfo.MatchAacBitrate(100));
t.Equal("AAC bitrate capped at 320", 320, FormatInfo.MatchAacBitrate(500));

// ---------- Incremental rescan ----------
var sw = Stopwatch.StartNew();
var second = await scanner.ScanFoldersAsync(library.WatchFolders);
t.Equal("rescan: nothing re-read", 10, second.Unchanged);
t.Equal("rescan: nothing added", 0, second.Added);

// ---------- Ratings, stats ----------
library.SetRating(new[] { flac.Id }, 5);
library.RecordPlay(flac.Id);
library.RecordPlay(flac.Id);
library.RecordSkip(mp3.Id);
t.Equal("rating stored 0-100", 100, library.Get(flac.Id)!.Rating);
t.Equal("play count", 2, library.Get(flac.Id)!.PlayCount);
t.Equal("skip count", 1, library.Get(mp3.Id)!.SkipCount);

// ---------- Batch tag edit + undo (writes real files) ----------
var editor = new TagEditor(library);
var beatles = library.Snapshot().Where(x => x.Artist == "The Beatles").Select(x => x.Id).ToList();
var result = editor.Apply(beatles, new TagEdit { Genre = "Classic Rock", AlbumArtist = "The Beatles", SortAlbumArtist = "Beatles", Compilation = false });
t.Equal("batch edit wrote both files", 2, result.Succeeded);
t.Equal("batch edit no failures", 0, result.Failures.Count);
var reread = TagReader.Read(mp3.Path);
t.Equal("mp3 genre written to file", "Classic Rock", reread.Genre);
t.Equal("mp3 sort album artist written", "Beatles", reread.SortAlbumArtist);
var rereadAac = TagReader.Read(aac.Path);
t.Equal("m4a genre written to file", "Classic Rock", rereadAac.Genre);
t.Equal("library updated", "Classic Rock", library.Get(mp3.Id)!.Genre);
t.Equal("play stats untouched by edit", 1, library.Get(mp3.Id)!.SkipCount);
t.True("undo available", editor.CanUndo);
editor.Undo();
t.Equal("undo restored file", "Rock", TagReader.Read(mp3.Path).Genre);
t.Equal("undo restored library", "Rock", library.Get(mp3.Id)!.Genre);

// Compilation flag round-trip in each tag format
foreach (var id in new[] { mp3.Id, aac.Id, flac.Id })
{
    editor.Apply(new[] { id }, new TagEdit { Compilation = true });
    t.True($"compilation written ({library.Get(id)!.Format})", TagReader.Read(library.Get(id)!.Path).Compilation);
    editor.Apply(new[] { id }, new TagEdit { Compilation = false });
    t.True($"compilation cleared ({library.Get(id)!.Format})", !TagReader.Read(library.Get(id)!.Path).Compilation);
}

// After our own writes, a rescan should not re-read those files (we refreshed size/mtime).
var third = await scanner.ScanFoldersAsync(library.WatchFolders);
t.Equal("rescan after edits: all unchanged", 10, third.Unchanged);

// ---------- Artwork ----------
var art = ArtworkExtractor.TryGetImageBytes(flac.Path);
t.True("embedded artwork extracted (PNG)", art is { Length: > 8 } && art[1] == (byte)'P' && art[2] == (byte)'N');
t.True("no artwork for mp3", ArtworkExtractor.TryGetImageBytes(mp3.Path) is null);
File.Copy(Path.Combine(mediaRoot, "cover.png"), Path.Combine(Path.GetDirectoryName(mp3.Path)!, "cover.png"));
t.True("folder cover.png found", ArtworkExtractor.TryGetImageBytes(mp3.Path) is { Length: > 0 });

// ---------- Search, browse, albums, sort ----------
var all = library.Snapshot();
t.Equal("search single word", 3, LibraryQuery.Search(all, "pink").Count);
t.Equal("search two words across fields", 1, LibraryQuery.Search(all, "floyd cigar").Count);
t.Equal("search case-insensitive", 2, LibraryQuery.Search(all, "BEATLES").Count);
var cols = LibraryQuery.Browse(all, "Rock", null, null);
t.Equal("browser genres", "Pop,Rock", string.Join(",", cols.Genres));
t.Equal("browser artists (Beatles under B)", "The Beatles,Pink Floyd", string.Join(",", cols.Artists));
var cols2 = LibraryQuery.Browse(all, "Rock", "Pink Floyd", "Wish You Were Here");
t.Equal("browser drill-down tracks", 3, cols2.Tracks.Count);
var albums = LibraryQuery.Albums(all);
t.True("albums grouped", albums.Any(a => a.Title == "Wish You Were Here" && a.TrackCount == 3));
t.Equal("album uses artwork track as cover", flac.Id, albums.First(a => a.Title == "Wish You Were Here").FirstTrack.Id);
var byTitle = LibraryQuery.Sort(all, TrackSortColumn.Title, true);
t.Equal("sort by title ignores 'The'?", "broken", byTitle[0].DisplayTitle);
var albumOrder = LibraryQuery.Sort(all.Where(x => x.Album == "Wish You Were Here"), TrackSortColumn.None, true);
t.Equal("album order by track number", "Welcome to the Machine,Have a Cigar,Wish You Were Here", string.Join(",", albumOrder.Select(x => x.Title)));

// ---------- Smart playlists ----------
var top = library.Playlists.First(p => p.Name == "Top Rated");
t.Equal("Top Rated has the 5-star song", flac.Id, library.GetPlaylistTracks(top.Id).Single().Id);
var notPlayed = library.Playlists.First(p => p.Name == "Not Played in 6 Months");
library.SetRating(new[] { mp3.Id }, 4);
t.Equal("Not Played in 6 Months: rated, never played", mp3.Id, library.GetPlaylistTracks(notPlayed.Id).Single().Id);
var custom = new SmartRules { MatchAll = false, Rules = { new SmartRule(SmartField.Format, SmartOperator.Is, "FLAC"), new SmartRule(SmartField.Genre, SmartOperator.Is, "Pop") } };
t.Equal("match-any rules", 5, SmartPlaylistEvaluator.Evaluate(all, custom, DateTime.UtcNow).Count);
var limited = new SmartRules { Rules = { new SmartRule(SmartField.Duration, SmartOperator.AtLeast, "1") }, Limit = 3, LimitOrder = SmartLimitOrder.Random };
t.Equal("limit applies", 3, SmartPlaylistEvaluator.Evaluate(all, limited, DateTime.UtcNow, new Random(1)).Count);

// Regular playlist
var mix = library.CreatePlaylist("Road Trip");
library.AddToPlaylist(mix.Id, new[] { mp3.Id, flac.Id });
t.Equal("playlist keeps order", $"{mp3.Id},{flac.Id}", string.Join(",", library.GetPlaylistTracks(mix.Id).Select(x => x.Id)));
t.Equal("duplicate names get a number", "Road Trip 2", library.CreatePlaylist("Road Trip").Name);

// ---------- Deleted files, unplugged drives ----------
File.Delete(wav.Path);
var afterDelete = await scanner.ScanFoldersAsync(library.WatchFolders);
t.Equal("deleted file removed on rescan", 1, afterDelete.Removed);
t.Equal("deleted file gone from playlists too", 9, library.Count);
var offline = await scanner.ScanFoldersAsync(new[] { Path.Combine(work, "UnpluggedDrive") });
t.Equal("unreachable folder removes nothing", 0, offline.Removed);
t.Equal("library intact", 9, library.Count);

// ---------- Save, reload, backups ----------
library.SaveNow();
var reloaded = new MusicLibrary(new LibraryStore(Path.Combine(work, "data")));
t.Equal("reload: tracks", 9, reloaded.Count);
t.Equal("reload: rating kept", 100, reloaded.Get(flac.Id)!.Rating);
t.Equal("reload: playlists", library.Playlists.Count, reloaded.Playlists.Count);
t.Equal("reload: smart playlists kept", 5, reloaded.Playlists.Count(p => p.IsSmart));
t.Equal("reload: watch folder", music, reloaded.WatchFolders.Single());
var anyList = library.CreatePlaylist("Any", custom);
library.SaveNow();
t.True("reload: match-any persisted", !new MusicLibrary(new LibraryStore(Path.Combine(work, "data"))).Playlists.First(p => p.Name == "Any").Rules!.MatchAll);
var match = new MusicLibrary(new LibraryStore(Path.Combine(work, "data"))).Playlists.First(p => p.Name == "Top Rated");
t.Equal("reload: rule operator", SmartOperator.AtLeast, match.Rules!.Rules[0].Operator);
reloaded.Dispose();

var dataDir = Path.Combine(work, "data");
t.True("backup written", File.Exists(Path.Combine(dataDir, "library.bak1.json")));
File.WriteAllText(Path.Combine(dataDir, "library.json"), "{ this is not json");
var recovered = new MusicLibrary(new LibraryStore(dataDir));
t.True("damaged library recovered from backup", recovered.RecoveredFrom is not null && recovered.Count > 0);

// ---------- Folder watcher ----------
var watchLib = new MusicLibrary(null);
var watchScanner = new LibraryScanner(watchLib);
var watchDir = Path.Combine(work, "Watched");
Directory.CreateDirectory(watchDir);
watchLib.AddWatchFolder(watchDir);
using (var watcher = new FolderWatcher(watchLib, watchScanner, TimeSpan.FromMilliseconds(400)))
{
    watcher.Start();
    var applied = new TaskCompletionSource<ScanProgress>();
    watcher.Applied += (_, p) => applied.TrySetResult(p);
    var albumDir = Path.Combine(watchDir, "New Album");
    Directory.CreateDirectory(albumDir);
    File.Copy(flac.Path, Path.Combine(albumDir, "song.flac"));
    var done = await Task.WhenAny(applied.Task, Task.Delay(8000));
    t.True("watcher picked up a copied album", done == applied.Task && watchLib.Count == 1);

    applied = new TaskCompletionSource<ScanProgress>();
    Directory.Delete(albumDir, true);
    done = await Task.WhenAny(applied.Task, Task.Delay(8000));
    t.True("watcher noticed the album was deleted", done == applied.Task && watchLib.Count == 0);
}

// ---------- Large library performance ----------
var big = new MusicLibrary(new LibraryStore(Path.Combine(work, "big")), TimeSpan.FromHours(1));
var rnd = new Random(42);
var words = "love night day heart time light fire rain road home dream sky blue gold summer river city song moon star".Split(' ');
var fake = Enumerable.Range(0, 60000).Select(i => new Track
{
    Path = Path.Combine(work, "fake", $"artist{i % 2500}", $"album{i % 6000}", $"{i}.flac"),
    Title = $"{words[rnd.Next(words.Length)]} {words[rnd.Next(words.Length)]} {i}",
    Artist = $"Artist {i % 6000 % 2500}",
    Album = $"Album {i % 6000}",
    Genre = $"Genre {i % 40}",
    Year = 1960 + i % 60,
    TrackNumber = i % 12 + 1,
    DurationMs = 180000 + i % 120000,
    Format = AudioFormat.Flac,
    SampleRate = 44100,
    BitsPerSample = 16,
    Rating = (i % 6) * 20,
    PlayCount = i % 50,
}).ToList();
sw.Restart();
big.AddOrUpdateFromScan(fake);
t.Timed("add 60,000 tracks", sw.ElapsedMilliseconds, 3000);
var snap = big.Snapshot();
sw.Restart(); LibraryQuery.Search(snap, "love"); t.Timed("first search (builds cache)", sw.ElapsedMilliseconds, 1000);
sw.Restart(); var hits = LibraryQuery.Search(snap, "river moon 12"); t.Timed("search 60k tracks", sw.ElapsedMilliseconds, 120);
sw.Restart(); LibraryQuery.Sort(snap, TrackSortColumn.Artist, true); t.Timed("sort 60k by artist", sw.ElapsedMilliseconds, 2500);
sw.Restart(); LibraryQuery.Browse(snap, null, null, null); t.Timed("column browser 60k", sw.ElapsedMilliseconds, 1500);
sw.Restart(); var bigAlbums = LibraryQuery.Albums(snap); t.Timed("group 60k into albums", sw.ElapsedMilliseconds, 2500);
t.Equal("album count", 6000, bigAlbums.Count);
sw.Restart(); big.SaveNow(); t.Timed("save 60k library", sw.ElapsedMilliseconds, 3000);
var size = new FileInfo(Path.Combine(work, "big", "library.json")).Length;
Console.WriteLine($"   library.json for 60k tracks: {size / 1024 / 1024.0:0.0} MB");
sw.Restart(); var bigReload = new MusicLibrary(new LibraryStore(Path.Combine(work, "big"))); t.Timed("load 60k library", sw.ElapsedMilliseconds, 3000);
t.Equal("60k reload count", 60000, bigReload.Count);

// ---------- Playback engine ----------
PlaybackTests.Run(t, Path.Combine(mediaRoot, "pcm"));

// ---------- iPod database ----------
IpodTests.Run(t);

// ---------- Sound Check, lyrics, format rules, ratings in files (ffmpeg media) ----------
SoundCheckTests.RunMedia(t, mediaRoot, work);
GroupMenuTests.RealFiles(t, mediaRoot);
ConversionMediaTests.RunMedia(t, mediaRoot, work);

// ---------- View models (the logic behind the screens) ----------
var vmMusic = Path.Combine(work, "VmMusic");
CopyDir(Path.Combine(mediaRoot, "Library"), vmMusic);
await ViewModelTests.RunAsync(t, vmMusic, work);

library.Dispose();
recovered.Dispose();
try { Directory.Delete(work, true); } catch { }
return t.Summary();

static void CopyDir(string from, string to)
{
    foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(dir.Replace(from, to));
    Directory.CreateDirectory(to);
    foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        File.Copy(file, file.Replace(from, to));
}
