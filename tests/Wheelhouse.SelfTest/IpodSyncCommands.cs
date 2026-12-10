using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The two hand-run sync commands: <c>--ipod-sync-plan</c> (read-only preview on a real or fake iPod) and
/// <c>--ipod-sync-fake</c> (the whole stage-2 flow on a copy of an iPod backup, in a temp folder).
/// </summary>
public static class IpodSyncCommands
{
    private const int ShowItems = 20;

    // ---------- --ipod-sync-plan ----------

    /// <summary>Command line: <c>&lt;iPod root&gt; [--library &lt;library.json&gt;] [entire | selected playlist:… artist:… genre:… album:artist/album …]</c>.</summary>
    public static int PlanCommand(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Usage: --ipod-sync-plan <iPod root> [--library <library.json>] [entire | selected playlist:<name> artist:<name> genre:<name> album:<artist>/<album> ...]");
            return 2;
        }
        string? library = null;
        var rest = new List<string>();
        for (var i = 1; i < args.Length; i++)
            if (args[i] == "--library" && i + 1 < args.Length) library = args[++i];
            else rest.Add(args[i]);
        return Plan(args[0], library, rest, Console.Out);
    }

    /// <summary>
    /// Plans a sync and prints it. Reads the library from a temp copy and the iPod and device record read-only; it never
    /// opens a save, recovery, lock, backup or record save. <paramref name="recordsFolder"/> and <paramref name="resolveGuid"/> are for tests.
    /// </summary>
    public static int Plan(string root, string? libraryPath, IReadOnlyList<string> modeArgs, TextWriter o,
        string? recordsFolder = null, Func<string, IpodGuid?>? resolveGuid = null)
    {
        var device = IpodDevice.TryOpen(root);
        if (device is null) { o.WriteLine("No iPod_Control\\iTunes\\iTunesDB there."); return 1; }
        libraryPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse", "library.json");
        if (!File.Exists(libraryPath)) { o.WriteLine($"No library file at {libraryPath}."); return 1; }

        var temp = Directory.CreateTempSubdirectory("wheelhouse-plan-").FullName;
        try
        {
            File.Copy(libraryPath, Path.Combine(temp, "library.json"));
            using var library = new MusicLibrary(new LibraryStore(temp));

            var guid = (resolveGuid ?? (_ => device.ResolveFirewireGuid()))(root);
            string? identity = null;
            try { identity = IpodIdentity.For(guid?.Hex, IpodIdentity.VolumeSerial(root)); }
            catch (InvalidOperationException e) { o.WriteLine(e.Message); }
            o.WriteLine(guid is null ? "iPod ID: not found" : $"iPod ID: found from {guid.Source} ({guid.Hex[..2]}…{guid.Hex[^2..]}), check: {guid.Check}");

            IpodDeviceRecord? record = null;
            recordsFolder ??= IpodDeviceRecordStore.DefaultFolder;
            if (identity is not null && Directory.Exists(recordsFolder))
            {
                try { record = new IpodDeviceRecordStore(recordsFolder).Load(identity); }
                catch (Exception e)
                {
                    o.WriteLine("Saved notes about this iPod couldn't be read (" + e.Message + "); planning as if there were none.");
                }
            }
            o.WriteLine(record is null ? "Saved notes about this iPod: none yet (every song will be matched from scratch)."
                : $"Saved notes about this iPod: {record.Songs.Count} linked songs{(record.LoadedFromBackup ? " (read from a backup copy)" : "")}.");

            var (mode, selection) = ParseMode(modeArgs, library, record, o);
            if (mode is null) return 2;
            IpodSnapshot snapshot;
            try { snapshot = IpodSnapshot.Read(root); }
            catch (Exception e)
            {
                o.WriteLine("Couldn't read the iPod's song list (" + e.Message + "). Nothing was written.");
                return 1;
            }
            var (playlists, members) = IpodSyncPlanner.PlaylistsToSync(library, mode.Value, selection);
            var input = new IpodSyncInput(library.Snapshot(), playlists, IpodSyncSelection.Chosen(library, mode.Value, selection), snapshot,
                record, new HashSet<string>(), new Dictionary<ulong, ReviewChoice>(), IpodSyncRunner.CoverHashOf)
            { Mode = mode.Value, PlaylistMembers = members };
            var plan = IpodSyncPlanner.Plan(input);
            Print(plan, snapshot, library.Count, mode.Value, o);
            if (snapshot.Blocker is { } blocker) o.WriteLine("Warning: " + blocker);
            if (snapshot.NeedsRecovery) o.WriteLine("Warning: an earlier save was interrupted; a real sync would repair it first.");
            o.WriteLine();
            o.WriteLine("Read-only: nothing was written.");
            return 0;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private static (IpodSyncMode? Mode, IpodSelection Selection) ParseMode(IReadOnlyList<string> args, MusicLibrary library, IpodDeviceRecord? record, TextWriter o)
    {
        IpodSyncMode? mode = null;
        var sel = new IpodSelection();
        var any = false;
        foreach (var a in args)
        {
            if (a.Equals("entire", StringComparison.OrdinalIgnoreCase)) { mode = IpodSyncMode.EntireLibrary; continue; }
            if (a.Equals("selected", StringComparison.OrdinalIgnoreCase)) { mode = IpodSyncMode.Selected; continue; }
            var colon = a.IndexOf(':');
            if (colon <= 0) { o.WriteLine($"Don't understand \"{a}\"."); return (null, sel); }
            var kind = a[..colon].ToLowerInvariant();
            var value = a[(colon + 1)..];
            any = true;
            switch (kind)
            {
                case "playlist":
                    var pl = library.Playlists.FirstOrDefault(p => p.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
                    if (pl is null) { o.WriteLine($"No playlist called \"{value}\"."); return (null, sel); }
                    sel.PlaylistIds.Add(pl.Id);
                    break;
                case "artist": sel.Artists.Add(value); break;
                case "genre": sel.Genres.Add(value); break;
                case "album":
                    var slash = value.IndexOf('/');
                    var artist = slash < 0 ? "" : value[..slash];
                    var album = slash < 0 ? value : value[(slash + 1)..];
                    var match = library.Snapshot().FirstOrDefault(t =>
                        t.Album.Equals(album, StringComparison.OrdinalIgnoreCase) && (slash < 0 || t.EffectiveAlbumArtist.Equals(artist, StringComparison.OrdinalIgnoreCase)));
                    if (match is null) { o.WriteLine($"No album \"{value}\" in the library."); return (null, sel); }
                    sel.AlbumKeys.Add(match.AlbumKey);
                    break;
                default: o.WriteLine($"Don't understand \"{a}\"."); return (null, sel);
            }
        }
        if (any && mode is null) mode = IpodSyncMode.Selected;
        if (mode is null && !any && record is not null) { mode = record.Mode; sel = record.Selection; }
        mode ??= IpodSyncMode.EntireLibrary;
        o.WriteLine($"Mode: {(mode == IpodSyncMode.EntireLibrary ? "entire library" : "selected songs only")}");
        return (mode, sel);
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{bytes / 1024.0:0} KB",
    };

    private static void Section<T>(TextWriter o, string title, IReadOnlyList<T> items, Func<T, string> label)
    {
        o.WriteLine();
        o.WriteLine($"{title}: {items.Count}");
        foreach (var item in items.Take(ShowItems)) o.WriteLine("  " + label(item));
        if (items.Count > ShowItems) o.WriteLine($"  … and {items.Count - ShowItems} more");
    }

    private static string Name(Track t) => string.IsNullOrWhiteSpace(t.Artist) ? t.DisplayTitle : $"{t.DisplayTitle} - {t.Artist}";
    private static string Name(IpodTrack t) => (string.IsNullOrWhiteSpace(t.Title) ? "(untitled)" : t.Title) + (string.IsNullOrWhiteSpace(t.Artist) ? "" : $" - {t.Artist}");

    private static void Print(IpodSyncPlan plan, IpodSnapshot snapshot, int librarySongs, IpodSyncMode mode, TextWriter o)
    {
        o.WriteLine();
        o.WriteLine($"iPod: {snapshot.Database.Tracks.Count} songs, {Size(snapshot.FreeBytes)} free of {Size(snapshot.CapacityBytes)}");
        o.WriteLine($"Library: {librarySongs} songs");
        o.WriteLine($"Already matched before: {plan.OnIpod.Count - plan.NewLinks.Count}   matched now: {plan.NewLinks.Count}   need Review: {plan.Review.Count}");
        if (mode == IpodSyncMode.Selected)
        {
            // Selected mode leaves alone iPod songs that match a library song that isn't chosen (and songs kept in Review).
            var placed = plan.OnIpod.Values.Select(p => p.DbTrackId).Concat(plan.Review.Select(r => r.OnIpod.DbTrackId))
                .Concat(plan.Remove.Select(r => r.OnIpod.DbTrackId)).ToHashSet();
            var leftAlone = snapshot.Database.Tracks.Select(p => p.DbTrackId).Distinct().Count(id => !placed.Contains(id));
            o.WriteLine($"Left alone on the iPod (in your library but not chosen, or kept earlier): {leftAlone}");
        }
        o.WriteLine($"Plan: {plan.Add.Count} to add, {plan.Update.Count} to update, {plan.ReplaceAudio.Count} to replace, {plan.Remove.Count} to remove, "
            + $"{plan.Skipped.Count} can't go on yet, {plan.PlaysAndRatings.Count} with plays/ratings to share, {plan.Playlists.Count} playlist changes");
        Section(o, "To add", plan.Add, a => $"{a.Item.Label} ({Size(a.Item.Bytes)})");
        Section(o, "To update (tags/cover)", plan.Update, u => u.Item.Label);
        UpdateBreakdown(o, plan);
        Section(o, "To replace (new audio file)", plan.ReplaceAudio, r => $"{r.Item.Label} ({Size(r.Item.Bytes)})");
        Section(o, "To remove", plan.Remove, r => $"{r.Item.Label} ({Size(r.Item.Bytes)})");
        Section(o, "Review (on the iPod, not matched to one library song)", plan.Review,
            r => $"{Name(r.OnIpod)}  [{(r.Candidates.Count == 0 ? "no match in the library" : r.Candidates.Count + " possible matches")}]");
        Section(o, "Can't go on the iPod yet", plan.Skipped, s => $"{Name(s.Song)}: {s.Reason}");
        Section(o, "Plays and ratings that change", plan.PlaysAndRatings, p => $"{Name(p.Song)}");
        Section(o, "Playlists", plan.Playlists, p => $"{p.Action} \"{p.Name}\" ({p.MemberTrackIds.Count} songs)");
        o.WriteLine();
        o.WriteLine($"Space: {Size(plan.BytesToAdd)} to add, {Size(plan.BytesToRemove)} to free, {Size(plan.FreeAfter)} free afterwards (always keeps {Size(IpodSyncPlan.SpaceReserve)} spare). "
            + (plan.Fits ? "It fits." : "It does NOT fit."));
        if (plan.Warning is not null) o.WriteLine("Warning: " + plan.Warning);
        if (plan.IsBigRemoval) o.WriteLine($"WARNING: this would remove {plan.Remove.Count} songs, which is a lot. A real sync would ask first.");
        else if (mode == IpodSyncMode.EntireLibrary && plan.Remove.Count == 0) o.WriteLine("Nothing would be removed.");
    }

    /// <summary>
    /// Why songs are listed "to update": how many differ in each tag, with up to 3 examples
    /// ("library value" → "iPod value") per tag.
    /// </summary>
    internal static void UpdateBreakdown(TextWriter o, IpodSyncPlan plan)
    {
        if (plan.Update.Count == 0) return;
        var byField = new Dictionary<string, List<(string Song, string Library, string Ipod)>>();
        var other = 0;
        foreach (var (item, song, onIpod) in plan.Update)
        {
            var diffs = IpodSyncPlanner.DifferencesOnIpod(song, onIpod);
            if (diffs.Count == 0) { other++; continue; }
            foreach (var (field, lib, ipod) in diffs)
            {
                if (!byField.TryGetValue(field, out var list)) byField[field] = list = [];
                list.Add((item.Label, lib, ipod));
            }
        }
        o.WriteLine();
        o.WriteLine("What's different in the songs to update (a song can count under several tags):");
        static string Show(string v) => v.Length == 0 ? "(empty)" : $"\"{v}\"";
        foreach (var (field, list) in byField.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            o.WriteLine($"  {field}: {list.Count}");
            foreach (var (songLabel, lib, ipod) in list.Take(3))
                o.WriteLine($"      {songLabel}: library {Show(lib)}, iPod {Show(ipod)}");
        }
        if (other > 0) o.WriteLine($"  cover or other change since the last sync: {other}");
    }

    // ---------- --ipod-sync-fake ----------

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>The whole stage-2 flow on a fake iPod made from a backup folder (<c>iPod_Control\…</c>) and a folder of songs.</summary>
    public static int FakeCommand(string backupFolder, string mediaFolder) => Fake(backupFolder, mediaFolder, Console.Out);

    public static int Fake(string backupFolder, string mediaFolder, TextWriter o)
    {
        if (!File.Exists(Path.Combine(backupFolder, "iPod_Control", "iTunes", "iTunesDB"))) { o.WriteLine("The backup folder has no iPod_Control\\iTunes\\iTunesDB."); return 1; }
        if (!Directory.Exists(mediaFolder)) { o.WriteLine("The media folder doesn't exist."); return 1; }
        var music = Path.Combine(backupFolder, "iPod_Control", "Music");
        if (Path.GetFullPath(backupFolder) == Path.GetPathRoot(Path.GetFullPath(backupFolder))
            || (Directory.Exists(music) && Directory.EnumerateFiles(music, "*", SearchOption.AllDirectories).Any()))
        {
            o.WriteLine("That looks like a real iPod (a drive root, or it holds songs), not a backup copy. Point this at a folder under \"iPod Backups\". Nothing was changed.");
            return 1;
        }
        var sourceBefore = IpodSyncRunnerTests.TreeHash(backupFolder);
        var work = Directory.CreateTempSubdirectory("wheelhouse-fake-sync-").FullName;
        var failed = 0;
        MusicLibrary? library = null;
        try
        {
            var root = Path.Combine(work, "iPod");
            CopyTree(backupFolder, root);
            // The backup holds only the database folders; give every song in it a stand-in file so removals work.
            var db = IpodSnapshot.Read(root).Database;
            foreach (var track in db.Tracks.Where(x => !string.IsNullOrEmpty(x.Location)))
            {
                var path = IpodDevice.LocationToPath(root, track.Location!);
                if (File.Exists(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "stand-in");
            }
            var media = Path.Combine(work, "media");
            CopyTree(mediaFolder, media);
            var libraryFolder = Path.Combine(work, "library");
            var recordFolder = Path.Combine(work, "devices");
            var backupRoot = Path.Combine(work, "backups");
            var guid = new IpodGuid(IpodSyncRunnerTests.GuidHex, "fake", GuidCheck.Unchecked);
            var records = new IpodDeviceRecordStore(recordFolder);
            var identity = IpodSyncRunnerTests.Identity;

            library = new MusicLibrary(new LibraryStore(libraryFolder));
            new LibraryScanner(library).ScanFoldersAsync([media]).GetAwaiter().GetResult();
            o.WriteLine($"Fake iPod made from the backup: {db.Tracks.Count} songs. Library: {library.Count} songs from the media folder (a copy).");
            if (library.Count == 0) { o.WriteLine("The media folder has no songs."); return 1; }

            var mode = IpodSyncMode.EntireLibrary;
            var selection = new IpodSelection();
            IpodSyncRunner Runner() => new(library!, records, new TagEditor(library!), _ => guid, _ => TestModels.Classic, backupRoot);   // the fake stands in for an iPod classic

            IpodSyncResult Sync(IpodSyncRunner runner, bool keepAllReview, CancellationToken ct = default, Action<IpodSyncProgress>? onProgress = null)
            {
                IpodSyncInput Make(IReadOnlyDictionary<ulong, ReviewChoice> review)
                {
                    var (playlists, members) = IpodSyncPlanner.PlaylistsToSync(library!, mode, selection);
                    return new IpodSyncInput(library!.Snapshot(), playlists, IpodSyncSelection.Chosen(library, mode, selection), IpodSnapshot.Read(root),
                        records.Load(identity), new HashSet<string>(), review, IpodSyncRunner.CoverHashOf)
                    { Mode = mode, PlaylistMembers = members };
                }
                var input = Make(new Dictionary<ulong, ReviewChoice>());
                var plan = IpodSyncPlanner.Plan(input);
                if (keepAllReview)
                {
                    input = Make(plan.Review.ToDictionary(r => r.OnIpod.DbTrackId, _ => ReviewChoice.Keep));
                    plan = IpodSyncPlanner.Plan(input);
                }
                o.WriteLine($"  plan: {plan.Add.Count} add, {plan.Update.Count} update, {plan.ReplaceAudio.Count} replace, {plan.Remove.Count} remove, {plan.Review.Count} in Review, {plan.Skipped.Count} skipped");
                return runner.Run(root, plan, input, onProgress is null ? null : new SyncProgress<IpodSyncProgress>(onProgress), ct);
            }

            void Report(string step, IpodSyncResult r, bool expectSynced = true)
            {
                var ok = r.Synced == expectSynced;
                if (!ok) failed++;
                o.WriteLine($"  {(ok ? "ok" : "UNEXPECTED")}: {(r.Synced ? "synced" : "not synced")} - {r.Message}");
                foreach (var p in r.Problems) o.WriteLine("  problem: " + p);
                if (r.Synced) o.WriteLine($"  iPod now holds {IpodSnapshot.Read(root).Database.Tracks.Count} songs");
            }

            o.WriteLine("Step 1: first sync, Review answered \"keep all\", entire library");
            var runner = Runner();
            Report("first", Sync(runner, keepAllReview: true));

            o.WriteLine("Step 2: sync again, nothing changed");
            var second = Sync(runner, false);
            Report("second", second);
            if (second is { Synced: true } && (second.Added, second.Updated, second.Removed) != (0, 0, 0)) { failed++; o.WriteLine("  UNEXPECTED: expected nothing to change"); }

            o.WriteLine("Step 3: selected songs only (the first song's album)");
            var first = library.Snapshot().OrderBy(x => x.Id).First();
            mode = IpodSyncMode.Selected;
            selection = new IpodSelection { AlbumKeys = [first.AlbumKey] };
            Report("selected", Sync(runner, false));

            o.WriteLine("Step 4: a tag edit on the first song (in the media copy)");
            var edit = new TagEditor(library).Apply([first.Id], new TagEdit { Title = "Edited by the rehearsal" });
            if (edit.Failures.Count > 0) o.WriteLine("  (the file itself couldn't be edited: " + edit.Failures[0].error + ")");
            Report("tag edit", Sync(runner, false));

            o.WriteLine("Step 5: unplug and plug in again (new runner, new library object, same saved notes)");
            library.SaveNow();
            library.Dispose();
            library = new MusicLibrary(new LibraryStore(libraryFolder));
            var replug = Sync(Runner(), false);
            Report("re-plug", replug);
            if (replug is { Synced: true } && (replug.Added, replug.Updated, replug.Removed) != (0, 0, 0)) { failed++; o.WriteLine("  UNEXPECTED: expected nothing to change after re-plugging"); }

            o.WriteLine("Step 6: entire library again, cancelled in the middle of copying");
            mode = IpodSyncMode.EntireLibrary;
            selection = new IpodSelection();
            IpodTestAlbumTests.WriteSilentMp3(Path.Combine(media, "rehearsal-extra.mp3"), 400, "Rehearsal Extra", "Rehearsal Extra Album", 1, 1);
            new LibraryScanner(library).ScanFoldersAsync([media]).GetAwaiter().GetResult();
            var treeBefore = IpodSyncRunnerTests.TreeHash(root);
            var recordBefore = File.ReadAllText(records.PathFor(identity));
            using var cts = new CancellationTokenSource();
            var cancelled = Sync(Runner(), false, cts.Token, p => { if (p.Current is not null) cts.Cancel(); });
            Report("cancel", cancelled, expectSynced: false);
            var untouched = IpodSyncRunnerTests.TreeHash(root) == treeBefore && File.ReadAllText(records.PathFor(identity)) == recordBefore;
            o.WriteLine($"  iPod and saved notes unchanged by the cancelled sync: {(untouched ? "yes" : "NO")}");
            if (!untouched) failed++;
        }
        finally
        {
            library?.Dispose();
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
        var sourceSame = IpodSyncRunnerTests.TreeHash(backupFolder) == sourceBefore;
        o.WriteLine($"The source backup is unchanged: {(sourceSame ? "yes" : "NO")}");
        if (!sourceSame) failed++;
        o.WriteLine(failed == 0 ? "Whole-flow rehearsal finished: everything behaved as expected." : $"Whole-flow rehearsal finished with {failed} unexpected result(s).");
        return failed == 0 ? 0 : 1;
    }
}
