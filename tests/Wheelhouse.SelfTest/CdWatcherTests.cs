using Wheelhouse.Cd;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.SelfTest;

/// <summary>CD ripping, Task 8: which audio CDs are in the drives (<see cref="CdDriveTracker"/>, the logic behind the
/// App's CdWatcher). Fakes only: no drive is listed or opened, and no Windows notice is involved.</summary>
internal static class CdWatcherTests
{
    /// <summary>A disc whose songs have these lengths (in sectors); <paramref name="data"/> = those tracks aren't songs.</summary>
    internal static CdToc Disc(int[] sectors, params int[] data) =>
        new(sectors.Select((_, i) => new CdTrack(i + 1, sectors.Take(i).Sum(), !data.Contains(i + 1))).ToList(), sectors.Sum());

    private static CdReadException Error(CdReadErrorKind kind) => new(-1, "made up", kind);

    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("CD watcher (fakes only, no real drive):");
        var album = Disc([4500, 9000]);
        var other = Disc([4500, 9001]);
        var drives = new Dictionary<string, Func<CdToc>> { ["D:\\"] = () => throw Error(CdReadErrorKind.NoDisc) };
        var reads = new List<string>();
        var errors = new List<string>();
        var delays = new List<TimeSpan>();
        var listing = false;
        using var tracker = new CdDriveTracker(
            () =>
            {
                if (listing) throw new IOException("no list");
                lock (drives) return [.. drives.Keys];
            },
            drive =>
            {
                lock (reads) reads.Add(drive);
                Func<CdToc> read;
                lock (drives) read = drives[drive];
                return read();
            },
            (what, e) => errors.Add(what + ": " + e.Message),
            wait: (d, _) => { lock (delays) delays.Add(d); return Task.CompletedTask; });
        var changes = 0;
        tracker.Changed += (_, _) => Interlocked.Increment(ref changes);
        void Put(string drive, Func<CdToc> disc) { lock (drives) drives[drive] = disc; }
        string Now() => string.Join(", ", tracker.Current.Select(c => $"{c.Drive}{c.Toc.AudioTracks.Count}"));

        var gate = new ManualResetEventSlim(false);
        Put("D:\\", () => { gate.Wait(5000); return album; });
        tracker.Start();
        t.True("cd watcher: Start doesn't wait for the drive (the disc is read in the background)", tracker.Current.Count == 0 && !gate.IsSet);
        gate.Set();
        await tracker.WhenIdleAsync();
        t.True("cd watcher: a disc that is in at the start is found", changes == 1 && Now() == "D:\\2", Now());

        Put("D:\\", () => Disc([4500, 9000]));
        await tracker.RescanAsync();
        t.True("cd watcher: the same disc reported again changes nothing", changes == 1);
        Put("D:\\", () => other);
        await tracker.RescanAsync();
        t.True("cd watcher: a swapped disc is a change", changes == 2 && tracker.Current.Single().Toc.IsSameDisc(other));

        Put("D:\\", () => Disc([4500], 1));
        await tracker.RescanAsync();
        t.True("cd watcher: a disc without songs is ignored", changes == 3 && tracker.Current.Count == 0);
        Put("D:\\", () => Disc([4500, 9000], 1));
        await tracker.RescanAsync();
        t.True("cd watcher: a disc with data and songs isn't", changes == 4 && Now() == "D:\\1", Now());

        Put("F:\\", () => album);
        lock (reads) reads.Clear();
        lock (delays) delays.Clear();
        await tracker.VolumeEventAsync(1u << ('E' - 'A'));
        t.True("cd watcher: a notice about another drive (an iPod) doesn't wake the CD drive", reads.Count(r => r == "D:\\") == 0 && changes == 4);
        t.True("cd watcher: a notice looks again after 0.5, 2, 5 and 10 s", delays.Select(d => d.TotalSeconds).Order().SequenceEqual([0.5, 2, 5, 10]));
        await tracker.VolumeEventAsync(1u << ('F' - 'A'));
        t.True("cd watcher: two drives show two discs", changes == 5 && Now() == "D:\\1, F:\\2", Now());
        t.True("cd watcher: … and only the drive the notice names was read", reads.All(r => r == "F:\\") && reads.Count == 4, string.Join(",", reads));

        Put("F:\\", () => throw Error(CdReadErrorKind.NoDisc));
        tracker.LookAgainSoon();
        await tracker.WhenIdleAsync();
        t.True("cd watcher: a disc taken out leaves (looked for after Eject)", changes == 6 && Now() == "D:\\1", Now());
        lock (drives) drives.Remove("F:\\");
        lock (drives) drives.Remove("D:\\");
        await tracker.VolumeEventAsync(1u << 25);
        t.True("cd watcher: a drive that was unplugged takes its disc along", changes == 7 && tracker.Current.Count == 0);

        var tries = 0;
        Put("D:\\", () => ++tries == 1 ? throw Error(CdReadErrorKind.SectorError) : album);
        await tracker.RescanAsync();
        t.True("cd watcher: a disc that can't be read at first is tried once more", tries == 2 && changes == 8);
        Put("D:\\", () => throw Error(CdReadErrorKind.SectorError));
        await tracker.RescanAsync();
        t.True("cd watcher: … but not for ever", changes == 9 && tracker.Current.Count == 0 && errors.Count == 0);
        Put("D:\\", () => throw Error(CdReadErrorKind.DriveGone));
        await tracker.RescanAsync();
        t.True("cd watcher: an empty or missing drive isn't an error to log", errors.Count == 0);
        Put("D:\\", () => throw new InvalidOperationException("surprise"));
        await tracker.RescanAsync();
        t.True("cd watcher: anything unforeseen is logged and shows no disc", errors.SequenceEqual(["Looking at the CD failed: surprise"]) && tracker.Current.Count == 0);
        Put("D:\\", () => album);
        await tracker.RescanAsync();
        listing = true;
        await tracker.RescanAsync();
        t.True("cd watcher: if the drives can't be listed, what was known stays", errors.Count == 2 && Now() == "D:\\2");
        listing = false;

        tracker.Dispose();
        Put("D:\\", () => other);
        await tracker.RescanAsync();
        await tracker.VolumeEventAsync(uint.MaxValue);
        t.True("cd watcher: nothing happens after Dispose", tracker.Current.Single().Toc.IsSameDisc(album));

        // Wheelhouse starts while the CD is still spinning up: Windows sends no notice for a disc that was already in.
        var looks = 0;
        var spunUp = new TaskCompletionSource();
        using var late = new CdDriveTracker(() => ["D:\\"],
            _ =>
            {
                Interlocked.Increment(ref looks);
                return spunUp.Task.IsCompleted ? album : throw Error(CdReadErrorKind.NoDisc);
            },
            wait: (d, ct) => d.TotalSeconds < 5 ? Task.CompletedTask : spunUp.Task.WaitAsync(ct));
        late.Start();
        t.True("cd watcher: a drive that isn't ready at the start shows no disc", SpinWait.SpinUntil(() => Volatile.Read(ref looks) >= 3, 5000) && late.Current.Count == 0);
        spunUp.SetResult();
        await late.WhenIdleAsync();
        t.True("cd watcher: … but is found by a later look, without any notice", late.Current.Count == 1, $"{looks} looks");
    }
}
