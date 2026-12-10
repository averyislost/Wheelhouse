using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The drive tracker behind the App's IpodWatcher, and the eject routine behind its DriveEject. Both run here on fakes
/// only: no drive is scanned, opened, locked or ejected, and no Windows notification is involved.
/// </summary>
public static class IpodWatcherTests
{
    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("iPod watcher and eject (fakes only, no real drive):");
        await Tracker(t);
        Ejector(t);
    }

    // ---------- Tracker ----------

    private static async Task Tracker(Check t)
    {
        var seen = new List<IpodDriveSeen> { new("F:\\", "Made up") };
        var scans = 0;
        var errors = new List<string>();
        var delays = new List<TimeSpan>();
        Action? whenWaiting = null;
        bool throwNext = false;
        using var tracker = new IpodDriveTracker(
            scan: () =>
            {
                Interlocked.Increment(ref scans);
                if (throwNext) throw new IOException("a made-up drive error");
                lock (seen) return [.. seen];
            },
            onError: (what, e) => errors.Add(what + ": " + e.Message),
            wait: (delay, _) =>
            {
                lock (delays) delays.Add(delay);
                whenWaiting?.Invoke();
                return Task.CompletedTask;
            });
        var changes = 0;
        tracker.Changed += (_, _) => Interlocked.Increment(ref changes);

        t.True("watcher: before Start nothing is known", tracker.Current.Count == 0 && scans == 0);
        tracker.Start();
        await tracker.WhenIdleAsync();
        t.True("watcher: Start scans once and reports the iPod", scans == 1 && changes == 1
            && tracker.Current.Count == 1 && tracker.Current[0].Root == "F:\\" && tracker.Current[0].VolumeLabel == "Made up");

        await tracker.RescanAsync();
        t.True("watcher: the same iPods again raise nothing", scans == 2 && changes == 1);

        lock (seen) seen.Add(new IpodDriveSeen("G:\\", null));
        await tracker.RescanAsync();
        t.True("watcher: a new iPod raises Changed", changes == 2 && tracker.Current.Select(d => d.Root).SequenceEqual(["F:\\", "G:\\"]));

        lock (seen) seen.Reverse();
        await tracker.RescanAsync();
        t.True("watcher: the same iPods in another order raise nothing", changes == 2 && tracker.Current.Select(d => d.Root).SequenceEqual(["F:\\", "G:\\"]));

        lock (seen) seen[seen.FindIndex(d => d.Root == "G:\\")] = new IpodDriveSeen("g:\\", null);
        await tracker.RescanAsync();
        t.True("watcher: drive letter case doesn't count as a change", changes == 2);

        lock (seen) seen.RemoveAll(d => d.Root.StartsWith('g'));
        await tracker.RescanAsync();
        t.True("watcher: an iPod leaving raises Changed", changes == 3 && tracker.Current.Select(d => d.Root).SequenceEqual(["F:\\"]));

        // A drive can become ready late: the volume event rescans at 0.5 s, 2 s and 5 s.
        var before = scans;
        whenWaiting = () =>
        {
            if (delays.Count == 3) lock (seen) seen.Add(new IpodDriveSeen("H:\\", null));
        };
        await tracker.VolumeEventAsync();
        t.True("watcher: a volume event rescans at 0.5 s, 2 s and 5 s", delays.SequenceEqual(
            [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)]) && scans - before == 3,
            string.Join(", ", delays));
        t.True("watcher: an iPod that is ready late is found by the last rescan, with one Changed", changes == 4
            && tracker.Current.Select(d => d.Root).SequenceEqual(["F:\\", "H:\\"]));

        // A failing scan changes nothing and doesn't throw.
        throwNext = true;
        await tracker.RescanAsync();
        await tracker.VolumeEventAsync();
        t.True("watcher: a failing scan is reported and ignored", errors.Count == 4 && errors[0].Contains("made-up drive error")
            && changes == 4 && tracker.Current.Count == 2, string.Join(" | ", errors));
        throwNext = false;
        lock (seen) seen.Clear();
        await tracker.RescanAsync();
        t.True("watcher: scanning works again afterwards", changes == 5 && tracker.Current.Count == 0);

        // A different iPod on the same drive letter (another label) is a change.
        lock (seen) seen.Add(new IpodDriveSeen("F:\\", "First"));
        await tracker.RescanAsync();
        await tracker.RescanAsync();
        t.True("watcher: the same drive and label again raise nothing", changes == 6);
        lock (seen) seen[0] = new IpodDriveSeen("F:\\", "Second");
        await tracker.RescanAsync();
        t.True("watcher: another iPod on the same drive letter raises Changed", changes == 7 && tracker.Current[0].VolumeLabel == "Second");

        // Nothing is raised after Dispose.
        var late = new IpodDriveTracker(() => [new IpodDriveSeen("Z:\\", null)], wait: (_, _) => Task.CompletedTask);
        var lateChanges = 0;
        late.Changed += (_, _) => lateChanges++;
        late.Dispose();
        await late.RescanAsync();
        await late.VolumeEventAsync();
        t.True("watcher: after Dispose nothing is scanned or raised", lateChanges == 0 && late.Current.Count == 0);
    }

    // ---------- Ejector ----------

    private sealed class FakeVolume(List<string> log) : IEjectVolume
    {
        public Dictionary<string, int> Errors { get; } = [];
        public int LockFailures;
        public bool Disposed;

        private int Step(string name)
        {
            log.Add(name);
            return Errors.TryGetValue(name, out var e) ? e : 0;
        }

        public int Flush() => Step("flush");
        public int Lock()
        {
            log.Add("lock");
            if (LockFailures > 0)
            {
                LockFailures--;
                return 5;
            }
            return 0;
        }
        public int Dismount() => Step("dismount");
        public int AllowRemoval() => Step("allow");
        public int Eject() => Step("eject");
        public void Dispose() { Disposed = true; log.Add("close"); }
    }

    private static void Ejector(Check t)
    {
        var log = new List<string>();
        var opened = new List<string>();
        var sleeps = new List<TimeSpan>();
        FakeVolume? volume = null;
        var openError = 0;
        var ejector = new DriveEjector(path =>
        {
            opened.Add(path);
            if (openError != 0) return (null, openError);
            volume = new FakeVolume(log);
            return (volume, 0);
        }, sleeps.Add, systemDrive: "C:\\");

        void Reset()
        {
            log.Clear();
            opened.Clear();
            sleeps.Clear();
            openError = 0;
        }

        var ok = ejector.Eject("E:\\");
        t.True("eject: the steps run in Windows' order, then the drive is closed", ok is null && opened.SequenceEqual([@"\\.\E:"])
            && log.SequenceEqual(["flush", "lock", "dismount", "allow", "eject", "close"]) && sleeps.Count == 0, string.Join(",", log));

        foreach (var root in new[] { "e:\\", "e:", "E:" })
        {
            Reset();
            t.True($"eject: \"{root}\" is accepted as a drive", ejector.Eject(root) is null && opened.SequenceEqual([@"\\.\E:"]));
        }

        foreach (var root in new[] { "", "   ", "E", "E:\\iPod_Control", "E:\\Music\\", @"\\server\share", @"\\.\E:", "1:\\", "ab:\\", "C:\\", "c:" })
        {
            Reset();
            t.True($"eject: \"{root}\" is refused and nothing is opened", ejector.Eject(root) == DriveEjector.NotADrive && opened.Count == 0 && log.Count == 0);
        }
        t.True("eject: the refusal is plain English", DriveEjector.NotADrive == "That isn't a drive Wheelhouse can eject.");

        // Drives holding Wheelhouse's own data or a music folder are never ejected.
        Reset();
        var guarded = new DriveEjector(path => (volume = new FakeVolume(log), 0), sleeps.Add, systemDrive: "C:\\",
            protectedPaths: () => [@"D:\Users\someone\AppData\Local\Wheelhouse", @"f:\Music", "", @"\\server\share\Music"]);
        t.True("eject: the drive holding Wheelhouse's data is refused", guarded.Eject("D:\\") == DriveEjector.HoldsYourFiles && log.Count == 0);
        t.True("eject: a drive holding a music folder is refused, whatever the letter's case", guarded.Eject("F:") == DriveEjector.HoldsYourFiles && log.Count == 0);
        t.True("eject: other drives still eject", guarded.Eject("E:\\") is null && log.Contains("eject"));
        t.True("eject: the protected-drive refusal is plain", DriveEjector.HoldsYourFiles ==
            "Wheelhouse can't eject this drive because your music library or Wheelhouse's own files are on it.");

        Reset();
        openError = 5;
        t.Equal("eject: a drive that can't be opened gives the plain message", DriveEjector.Failed(5), ejector.Eject("E:\\"));
        t.True("eject: nothing else was tried", log.Count == 0);

        // The volume is busy for a while: retried every 250 ms.
        Reset();
        var busy = new DriveEjector(path => (volume = new FakeVolume(log) { LockFailures = 3 }, 0), sleeps.Add, systemDrive: "C:\\");
        t.True("eject: a busy volume is retried and then ejects", busy.Eject("E:\\") is null
            && log.Count(l => l == "lock") == 4 && sleeps.Count == 3 && sleeps.All(s => s == TimeSpan.FromMilliseconds(250)));

        Reset();
        var stuck = new DriveEjector(path => (volume = new FakeVolume(log) { LockFailures = 100 }, 0), sleeps.Add, systemDrive: "C:\\");
        var stuckAnswer = stuck.Eject("E:\\");
        t.True("eject: a volume that stays busy gives up after 10 tries with advice", stuckAnswer == DriveEjector.InUse
            && log.Count(l => l == "lock") == 10 && sleeps.Count == 9 && !log.Contains("dismount") && log.Last() == "close" && volume!.Disposed, string.Join(",", log));
        t.True("eject: the busy message names Explorer and says what to do", DriveEjector.InUse.Contains("File Explorer") && DriveEjector.InUse.EndsWith("press Eject again."));

        foreach (var (step, expected) in new[]
                 {
                     ("flush", new[] { "flush", "close" }),
                     ("dismount", new[] { "flush", "lock", "dismount", "close" }),
                     ("allow", new[] { "flush", "lock", "dismount", "allow", "close" }),
                     ("eject", new[] { "flush", "lock", "dismount", "allow", "eject", "close" }),
                 })
        {
            Reset();
            var failing = new DriveEjector(path =>
            {
                var v = new FakeVolume(log);
                v.Errors[step] = 31;
                return (v, 0);
            }, sleeps.Add, systemDrive: "C:\\");
            t.True($"eject: a failing \"{step}\" step stops there with a plain message and closes the drive",
                failing.Eject("E:\\") == DriveEjector.Failed(31) && log.SequenceEqual(expected), string.Join(",", log));
        }

        var message = DriveEjector.Failed(31);
        t.True("eject: the failure message names the error and says what to try", message ==
            "Windows wouldn't eject the iPod (error 31). Close any windows showing its files and try again.");
        t.True("eject: no message says iTunes or shows a drive's ID", !new[] { DriveEjector.NotADrive, DriveEjector.InUse, message }
            .Any(m => m.Contains("iTunes", StringComparison.OrdinalIgnoreCase) || m.Contains(IpodSyncRunnerTests.GuidHex)));
    }
}
