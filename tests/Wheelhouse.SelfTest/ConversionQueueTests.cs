using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The conversion queue with a fake converter (no ffmpeg): order, limits, failures, clean-up.</summary>
public static class ConversionQueueTests
{
    /// <summary>Writes a few bytes per song, takes a little time, and remembers how many ran at once.</summary>
    private sealed class FakeConverter(int millis = 20, long failId = -1) : IAudioConverter
    {
        private int _now;
        public int MaxAtOnce;
        public readonly List<long> Started = [];
        public int MaxUnreleased;

        public ConversionResult Convert(Track source, IpodPlan plan, string outputPath, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _now);
            lock (Started)
            {
                Started.Add(source.Id);
                MaxAtOnce = Math.Max(MaxAtOnce, now);
            }
            try
            {
                Task.Delay(millis, ct).Wait(ct);
                if (source.Id == failId) return ConversionResult.Fail("it is broken");
                File.WriteAllBytes(outputPath, new byte[100 + source.Id]);
                return new ConversionResult(new ConvertedAudio(outputPath, AudioFormat.Mp3, 100 + source.Id, 192, 44100, 0, 1000), null);
            }
            finally { Interlocked.Decrement(ref _now); }
        }
    }

    private static (Track, IpodPlan) Song(long id) =>
        (new Track { Id = id, Path = $"song{id}.flac", Format = AudioFormat.Flac, DurationMs = 1000, SampleRate = 44100 },
         new IpodPlan(IpodAction.ToMp3, AudioFormat.Mp3, 192, "MP3 192"));

    public static void Run(Check t)
    {
        Console.WriteLine("Conversion queue (fake converter):");
        var root = Path.Combine(Path.GetTempPath(), "wheelhouse-queue-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            Basics(t, root);
            Failures(t, root);
            Reorder(t, root);
            Cancel(t, root);
            NoRoom(t, root);
            Housekeeping(t, root);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static void Basics(Check t, string root)
    {
        var fake = new FakeConverter();
        var queue = new ConversionQueue(fake, root, parallelism: 2, lookAheadSongs: 3, lookAheadBytes: long.MaxValue, freeSpace: () => long.MaxValue);
        var songs = Enumerable.Range(1, 8).Select(i => Song(i)).ToList();
        queue.SetOrder(songs);
        Thread.Sleep(200);   // let the look-ahead fill up
        var unreleasedEarly = Directory.GetFiles(queue.Folder).Length;
        var allOk = true;
        var filesThere = true;
        var goneAfter = true;
        foreach (var (song, _) in songs)
        {
            var result = queue.Get(song.Id, CancellationToken.None);
            allOk &= result.Ok;
            filesThere &= result.Audio is { } a && File.Exists(a.Path) && Path.GetFileName(a.Path) == song.Id + ".mp3";
            fake.MaxUnreleased = Math.Max(fake.MaxUnreleased, Directory.GetFiles(queue.Folder).Length);
            queue.Release(song.Id);
            goneAfter &= result.Audio is not { } b || !File.Exists(b.Path);
        }
        t.True("queue: every song comes back converted", allOk);
        t.True("queue: each file is there until it is released ({id}.mp3 in the queue's folder)", filesThere);
        t.True("queue: released files are deleted", goneAfter);
        t.True("queue: never more than 2 conversions at once", fake.MaxAtOnce is > 0 and <= 2, fake.MaxAtOnce.ToString());
        t.True("queue: never more than 3 songs converted but not released", unreleasedEarly <= 3 && fake.MaxUnreleased <= 3,
            $"{unreleasedEarly}, {fake.MaxUnreleased}");
        // Two workers may log their starts either way round, so each song starts within one place of its turn.
        t.True("queue: songs start in the order given", fake.Started.Order().SequenceEqual(songs.Select(s => s.Item1.Id))
            && fake.Started.Select((id, i) => Math.Abs(id - (i + 1)) <= 1).All(x => x), string.Join(",", fake.Started));
        var folder = queue.Folder;
        t.True("queue: its folder is named Wheelhouse-convert-*", Path.GetFileName(folder).StartsWith("Wheelhouse-convert-"));
        queue.Dispose();
        t.True("queue: Dispose removes its temp folder", !Directory.Exists(folder));
    }

    private static void Failures(Check t, string root)
    {
        var fake = new FakeConverter(failId: 2);
        using var queue = new ConversionQueue(fake, root, 2, 10, long.MaxValue, () => long.MaxValue);
        queue.SetOrder([Song(1), Song(2), Song(3)]);
        var results = new[] { 1L, 2, 3 }.Select(id => queue.Get(id, CancellationToken.None)).ToList();
        t.True("queue: a failing song returns Ok = false with its reason, the others still convert",
            results[0].Ok && !results[1].Ok && results[1].Error == "it is broken" && results[2].Ok);

        var throwing = new ThrowingConverter();
        using var q2 = new ConversionQueue(throwing, root, 1, 10, long.MaxValue, () => long.MaxValue);
        q2.SetOrder([Song(5)]);
        var r = q2.Get(5, CancellationToken.None);
        t.True("queue: a converter exception becomes a failed result", !r.Ok && r.Error == "boom");
        t.True("queue: a song that was never queued fails plainly", !q2.Get(99, CancellationToken.None).Ok);
    }

    private sealed class ThrowingConverter : IAudioConverter
    {
        public ConversionResult Convert(Track source, IpodPlan plan, string outputPath, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    private static void Reorder(Check t, string root)
    {
        var fake = new FakeConverter(millis: 5);
        using var queue = new ConversionQueue(fake, root, 4, 10, long.MaxValue, () => long.MaxValue);
        queue.SetOrder([Song(1), Song(2), Song(3), Song(4)]);
        foreach (var id in new long[] { 1, 2, 3, 4 }) queue.Get(id, CancellationToken.None);
        t.Equal("queue: four files before the new order", 4, Directory.GetFiles(queue.Folder).Length);
        queue.SetOrder([Song(2), Song(4)]);
        var left = Directory.GetFiles(queue.Folder).Select(Path.GetFileName).Order().ToList();
        t.True("queue: SetOrder with a shorter list deletes the dropped songs' files", left.SequenceEqual(["2.mp3", "4.mp3"]), string.Join(",", left));
        t.True("queue: a kept song's result is still there", queue.Get(4, CancellationToken.None).Ok);
    }

    private static void Cancel(Check t, string root)
    {
        var fake = new FakeConverter(millis: 5000);
        var queue = new ConversionQueue(fake, root, 1, 10, long.MaxValue, () => long.MaxValue);
        queue.SetOrder([Song(1)]);
        using var cts = new CancellationTokenSource(100);
        var threw = false;
        try { queue.Get(1, cts.Token); }
        catch (OperationCanceledException) { threw = true; }
        t.True("queue: Get with a cancelled token throws OperationCanceledException", threw);
        var folder = queue.Folder;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        queue.Dispose();
        t.True("queue: Dispose stops a running conversion and removes the folder", !Directory.Exists(folder) && watch.ElapsedMilliseconds < 4000,
            watch.ElapsedMilliseconds + " ms");
    }

    private static void NoRoom(Check t, string root)
    {
        var fake = new FakeConverter();
        using var queue = new ConversionQueue(fake, root, 1, 10, long.MaxValue, () => ConversionQueue.SpareBytes);
        queue.SetOrder([Song(1)]);
        var r = queue.Get(1, CancellationToken.None);
        t.True("queue: no room on the temp drive fails the song without converting",
            !r.Ok && r.Error == ConversionQueue.NoRoom && fake.Started.Count == 0, r.Error);

        // Room for one conversion at a time: parallel workers can't all pass the check at once; the others wait.
        var (song, plan) = Song(1);
        var estimate = FormatInfo.EstimateIpodBytes(song, plan);
        var one = new FakeConverter(millis: 50);
        using var tight = new ConversionQueue(one, root, 4, 10, long.MaxValue, () => ConversionQueue.SpareBytes + estimate * 3);
        tight.SetOrder([Song(1), Song(2), Song(3)]);
        var all = new long[] { 1, 2, 3 }.Select(id => tight.Get(id, CancellationToken.None)).ToList();
        t.True("queue: with room for one at a time, they convert one after another and all succeed",
            all.All(x => x.Ok) && one.MaxAtOnce == 1, $"{one.MaxAtOnce} at once; " + string.Join(",", all.Select(x => x.Error)));

        // The drive fills as converted files wait to be copied: a look-ahead song waits (doesn't fail) until one is released.
        ConversionQueue? held = null;
        long Free() => ConversionQueue.SpareBytes + estimate * 2 - estimate * (held is null ? 0 : Directory.GetFiles(held.Folder).Length);
        var waits = new FakeConverter(millis: 5);
        using (held = new ConversionQueue(waits, root, 1, 10, long.MaxValue, Free))
        {
            held.SetOrder([Song(1), Song(2)]);
            var r1 = held.Get(1, CancellationToken.None);
            Thread.Sleep(200);
            bool started2;
            lock (waits.Started) started2 = waits.Started.Contains(2);
            held.Release(1);
            var r2 = held.Get(2, CancellationToken.None);
            t.True("queue: a look-ahead song waits for room while files are held, then converts after a Release",
                r1.Ok && !started2 && r2.Ok, r2.Error);
        }
    }

    private static void Housekeeping(Check t, string root)
    {
        // A failed song doesn't hold look-ahead room: with room for one, song 2 starts without song 1 being released.
        var failing = new FakeConverter(millis: 5, failId: 1);
        using (var queue = new ConversionQueue(failing, root, 1, 1, long.MaxValue, () => long.MaxValue))
        {
            queue.SetOrder([Song(1), Song(2)]);
            var first = queue.Get(1, CancellationToken.None);
            var started = SpinWait.SpinUntil(() => { lock (failing.Started) return failing.Started.Contains(2); }, 2000);
            t.True("queue: a failed song frees its look-ahead room at once", !first.Ok && started);
        }

        // A song whose plan changes is converted again, the old file deleted.
        var fake = new FakeConverter(millis: 5);
        using (var queue = new ConversionQueue(fake, root, 1, 10, long.MaxValue, () => long.MaxValue))
        {
            queue.SetOrder([Song(1)]);
            var mp3 = queue.Get(1, CancellationToken.None).Audio!.Path;
            var (song, _) = Song(1);
            queue.SetOrder([(song, new IpodPlan(IpodAction.ToAac, AudioFormat.Aac, 256, "AAC 256"))]);
            var again = queue.Get(1, CancellationToken.None);
            t.True("queue: a changed plan converts the song again and deletes the old file",
                again.Ok && again.Audio!.Path != mp3 && !File.Exists(mp3) && File.Exists(again.Audio.Path) && fake.Started.Count(x => x == 1) == 2,
                again.Audio?.Path);
        }

        // Leftover folders of ours older than a day are swept; newer ones and other folders stay.
        var temp = Directory.CreateDirectory(Path.Combine(root, "sweep")).FullName;
        var stale = Directory.CreateDirectory(Path.Combine(temp, ConversionQueue.FolderPrefix + "old")).FullName;
        File.WriteAllText(Path.Combine(stale, "1.mp3"), "x");
        var fresh = Directory.CreateDirectory(Path.Combine(temp, ConversionQueue.FolderPrefix + "new")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(temp, "Something-else")).FullName;
        Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
        Directory.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-2));
        using (var queue = new ConversionQueue(fake, temp, 1, 10, long.MaxValue, () => long.MaxValue))
            t.True("queue: starting sweeps its own leftover folders older than a day, nothing else",
                !Directory.Exists(stale) && Directory.Exists(fresh) && Directory.Exists(other) && Directory.Exists(queue.Folder));
    }
}
