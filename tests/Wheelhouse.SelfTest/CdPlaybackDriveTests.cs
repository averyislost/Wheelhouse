using System.Diagnostics;
using Wheelhouse.Cd;
using Wheelhouse.Core.Playback;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Playing CDs, Task 1: <see cref="CdPlaybackDrive"/> on a fake drive that can be held still at any call, so "never waits
/// for the drive" is checked while the drive really hangs. Nothing sleeps for a fixed time: the checks wait until something
/// has happened. No drive, sound device or network.
/// </summary>
internal static class CdPlaybackDriveTests
{
    private const int Sector = CdAudio.SectorBytes, Frames = CdAudio.SamplesPerSector, Block = SecureReader.BlockSectors;
    private const int FullBlocks = 750 / Block;      // a full buffer, in whole blocks
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    public static void Run(Check t)
    {
        Console.WriteLine("Playing CDs (a fake drive):");
        var started = Stopwatch.StartNew();
        var hung = DisposeWhileHung();               // takes 2 s, so it runs beside the others
        Bytes(t);
        Seeking(t);
        NeverWaits(t);
        Silence(t);
        Order(t);
        BadSectors(t);
        GivingUp(t);
        Gone(t);
        Opening(t);
        Closing(t);
        Speed(t);
        Disposed(t);
        ManyThreads(t);
        var (ms, still) = hung.GetAwaiter().GetResult();
        t.True("cd play: disposing it all waits about 2 s at most for a drive that hangs", still && ms is >= 1500 and < 10_000, $"{ms} ms, still held: {still}");
        t.Equal("cd play: everything these checks waited for happened", 0, _gaveUp);
        Console.WriteLine($"  ({started.ElapsedMilliseconds} ms)");
    }

    // ---- fakes -------------------------------------------------------------------------------------------------

    /// <summary>Songs 1 (20 s), 2 (a little under 7 s) and 3 (40 sectors), then a data track: an enhanced CD that starts at sector 33.</summary>
    private static CdToc Disc(int lead = 40_000) =>
        new([new(1, 33, true), new(2, 1533, true), new(3, 2033, true), new(4, 2073 + CdAudio.SessionGapSectors, false)], lead);

    private static readonly byte[] Pattern = Enumerable.Range(0, 256 * Sector).Select(i => CdTests.FakeCdDrive.Good(i / Sector, i % Sector)).ToArray();

    /// <summary>The disc's own bytes from this frame of a song on.</summary>
    private static byte[] True(CdToc toc, int song, long frame, int frames)
    {
        var from = toc.Track(song).StartLba * (long)Sector + frame * 4;
        var bytes = new byte[frames * 4];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = Pattern[(from + i) % Pattern.Length];
        return bytes;
    }

    /// <summary>The player over a fake CD drive. <see cref="Hold"/> makes the drive hang at the next call that fits.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly object _lock = new();
        private readonly List<string> _log = new();
        private readonly Dictionary<int, int> _tries = new();
        private Gate? _gate;
        private int _open;

        /// <summary>One hold: a new one each time, so a call that is just being let go isn't caught by the next.</summary>
        private sealed class Gate(Func<string, bool> at)
        {
            public readonly Func<string, bool> At = at;
            public readonly ManualResetEventSlim Go = new();
            public volatile bool Held;
        }

        public readonly CdToc Toc = Disc();
        public readonly CdPlaybackDrive Cd;
        public readonly List<int> Told = new();
        public readonly List<Thread> Threads = new();
        public bool Held { get { lock (_lock) return _gate is { Held: true }; } }
        public CdToc InDrive = Disc();
        public Func<int, int, bool> Bad = (_, _) => false;   // sector, which try (1 = the first) → a sector error
        public Func<string, Exception?> Fails = _ => null;   // the call as in the log → what it throws
        public bool TakesSpeed = true;
        public int MostOpen, OffSong;

        public Rig()
        {
            Cd = new CdPlaybackDrive(Toc, () =>
            {
                lock (_lock) Threads.Add(Thread.CurrentThread);
                Call("open");
                lock (_lock) MostOpen = Math.Max(MostOpen, ++_open);
                return new Drive(this);
            });
            Cd.PartUnreadable += n => { lock (_lock) Told.Add(n); };
        }

        public string[] Log { get { lock (_lock) return _log.ToArray(); } }
        public (int Lba, int Count)[] Reads => Log.Where(l => l.StartsWith("read ")).Select(l => l.Split(' ')).Select(p => (int.Parse(p[1]), int.Parse(p[2]))).ToArray();
        public int Count(string call) => Log.Count(l => l == call);
        public int OpenDrives { get { lock (_lock) return _open; } }
        public int ToldCount { get { lock (_lock) return Told.Count; } }
        public int Tries(int lba) { lock (_lock) return _tries.GetValueOrDefault(lba); }

        public void Hold(string at) { lock (_lock) _gate = new Gate(c => c == at); }
        public void Release()
        {
            lock (_lock)
            {
                _gate?.Go.Set();
                _gate = null;
            }
        }
        public bool UntilHeld() => Until(() => Held);
        /// <summary>Every thread so far has ended by itself, and no drive is open.</summary>
        public bool UntilFree() => Until(() => { lock (_lock) return _open == 0 && Threads.All(x => !x.IsAlive); });

        private void Call(string what)
        {
            Gate? gate;
            lock (_lock)
            {
                _log.Add(what);
                gate = _gate is { Held: false } g && g.At(what) ? g : null;
                if (gate is not null) gate.Held = true;
            }
            gate?.Go.Wait();
            if (Fails(what) is { } e) throw e;
        }

        private sealed class Drive(Rig rig) : ICdDrive, IDisposable
        {
            public DriveIdentity Identity => DriveIdentity.Unknown;
            public CdToc ReadToc() { rig.Call("toc"); return rig.InDrive; }
            public CdText? ReadCdText() => throw new NotSupportedException();
            public void Eject() => throw new NotSupportedException();
            public bool TrySetSpeed(int? times) { rig.Call($"speed {times?.ToString() ?? "full"}"); return rig.TakesSpeed; }

            public void ReadSectors(int lba, int count, Span<byte> into)
            {
                rig.Call($"read {lba} {count}");
                if (count is < 1 or > Block || lba < 33 || lba + count > 2073) Interlocked.Increment(ref rig.OffSong);
                var bad = -1;
                lock (rig._lock)
                    for (var s = lba; s < lba + count; s++)
                    {
                        var n = rig._tries[s] = rig._tries.GetValueOrDefault(s) + 1;
                        if (bad < 0 && rig.Bad(s, n)) bad = s;
                    }
                into[..(count * Sector)].Fill(0xEE);   // a failed read can leave anything behind
                if (bad >= 0) throw new CdReadException(bad, "can't read");
                for (var i = 0; i < count; i++) Pattern.AsSpan((lba + i) % 256 * Sector, Sector).CopyTo(into[(i * Sector)..]);
            }

            public void Dispose()
            {
                rig.Call("close");
                lock (rig._lock) rig._open--;
            }
        }

        public void Dispose() { Release(); Cd.Dispose(); }
    }

    private static int _gaveUp;   // waits for something that never happened

    private static bool Until(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed > Long)
            {
                Interlocked.Increment(ref _gaveUp);
                return false;
            }
            Thread.Sleep(1);
        }
        return true;
    }

    /// <summary>Runs it on another thread; false if it is still busy after a long while (so a wait for the drive fails a check
    /// instead of hanging them all).</summary>
    private static bool Returns(Action run) => Task.Run(run).Wait(Long);

    /// <summary>Takes this many frames of real sound (fewer at the song's end), leaving the silence out, in buffers of changing
    /// sizes.</summary>
    private static byte[] Take(IPcmStream song, long frames)
    {
        var all = new MemoryStream();
        var buffer = new byte[20_000 * 4];
        var clock = Stopwatch.StartNew();
        for (var turn = 0; frames > 0 && clock.Elapsed < Long; turn++)
        {
            var before = song.PositionFrames;
            var got = song.Read(buffer.AsSpan(0, (int)Math.Min(frames, 1 + turn * 7919 % 20_000) * 4));
            if (got == 0) break;
            var real = (int)(song.PositionFrames - before);
            all.Write(buffer, 0, real * 4);
            frames -= real;
            if (real == 0) Thread.Sleep(1);
        }
        return all.ToArray();
    }

    private static CdReadException? Failure(IPcmStream song)
    {
        try { song.Read(new byte[400]); return null; }
        catch (CdReadException e) { return e; }
    }

    private static bool Fails(IPcmStream song) => Until(() => Failure(song) is not null);
    private static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);
    private static bool Silent(ReadOnlySpan<byte> bytes) => !bytes.ContainsAnyExcept((byte)0);
    private static string Text(Exception? e) => e is CdReadException c ? $"{c.Kind}: {c.Message}" : e?.ToString() ?? "nothing";

    // ---- what is heard -----------------------------------------------------------------------------------------

    private static void Bytes(Check t)
    {
        using var rig = new Rig();
        var songs = new[] { 1, 2, 3 }.Select(rig.Cd.OpenSong).ToArray();
        t.True("cd play: each song is as long as the disc says", songs.Select(s => s.LengthFrames).SequenceEqual([1500L * Frames, 500L * Frames, 40L * Frames]),
            string.Join(" ", songs.Select(s => s.LengthFrames)));
        var all = new MemoryStream();
        foreach (var (song, i) in songs.Select((s, i) => (s, i)))
        {
            var bytes = Take(song, long.MaxValue);
            all.Write(bytes);
            t.True($"cd play: song {i + 1} gives the disc's own bytes", Same(bytes, True(rig.Toc, i + 1, 0, (int)song.LengthFrames)), $"{bytes.Length} bytes");
            t.True($"cd play: song {i + 1} then ends, and stays at its end", song.Read(new byte[400]) == 0 && song.Read(new byte[400]) == 0 && song.PositionFrames == song.LengthFrames);
        }
        t.True("cd play: songs one after another are the disc's bytes with nothing missing or added", Same(all.ToArray(), True(rig.Toc, 1, 0, 2040 * Frames)));
        t.True("cd play: nothing outside the songs is read, each sector once and at most 26 at a time",
            rig.OffSong == 0 && rig.Reads.Sum(r => r.Count) == 2040 && Enumerable.Range(33, 2040).All(s => rig.Tries(s) == 1));
        t.True("cd play: only the last read of a song is a small one", rig.Reads.All(r => r.Count == Block || r.Lba + r.Count is 1533 or 2033 or 2073), string.Join(" ", rig.Reads.Where(r => r.Count != Block)));

        var last = rig.Cd.OpenSong(3);
        Take(last, 40 * Frames - 100);
        var buffer = new byte[4000];
        Array.Fill(buffer, (byte)0xEE);
        t.True("cd play: the last read of a song is as short as what is left", last.Read(buffer) == 400 && Same(buffer[..400], True(rig.Toc, 3, 40 * Frames - 100, 100)) && buffer[400] == 0xEE);
        last.PositionFrames = 0;
        Until(() => { last.PositionFrames = 0; return last.Read(buffer.AsSpan(0, 4)) == 4 && last.PositionFrames == 1; });
        var whole = last.Read(buffer.AsSpan(0, 11));
        t.True("cd play: a buffer that isn't whole frames is rounded down", whole == 8 && last.PositionFrames == 3 && last.Read(buffer.AsSpan(0, 3)) == 0 && last.PositionFrames == 3, $"{whole}, {last.PositionFrames}");
    }

    private static void Seeking(Check t)
    {
        using var rig = new Rig();
        var song = rig.Cd.OpenSong(1);
        Until(() => rig.Reads.Length == FullBlocks);
        bool Right(long at, int frames = 3000) => Same(Take(song, frames), True(rig.Toc, 1, at, (int)Math.Min(frames, song.LengthFrames - at)));
        void Seek(string what, long to)
        {
            song.PositionFrames = to;
            t.True($"cd play: seeking {what} is exact", song.PositionFrames == to && Right(to), $"{to}");
        }

        t.True("cd play: the start of the song is right", Right(0));
        var reads = rig.Reads.Length;
        Seek("a little forward, into the middle of a sector", 5 * Frames + 123);
        t.True("cd play: … and keeps what was read ahead", rig.Reads.Length == reads, $"{rig.Reads.Length - reads} more reads");
        Seek("forward to a sector's start", 20 * Frames);
        Seek("back", 2 * Frames + 1);
        Seek("far forward", 1200 * Frames + 587);
        Seek("back to the start", 0);
        Seek("to the last frame", 1500L * Frames - 1);
        t.Equal("cd play: … after which the song ends", 0, song.Read(new byte[400]));
        song.PositionFrames = long.MaxValue;
        t.True("cd play: seeking past the end stops at the end", song.PositionFrames == song.LengthFrames && song.Read(new byte[400]) == 0);
        song.PositionFrames = -5;
        t.True("cd play: seeking before the start stops at the start", song.PositionFrames == 0 && Right(0));
        Seek("from the end back into the song", 700 * Frames + 300);

        var random = new Random(7);
        var right = 0;
        for (var i = 0; i < 40; i++)
        {
            var to = random.NextInt64(song.LengthFrames);
            if (i % 2 == 1) to = Math.Min(song.PositionFrames + random.Next(60 * Frames), song.LengthFrames);
            song.PositionFrames = to;
            if (Right(to, random.Next(1, 40_000))) right++;
        }
        t.Equal("cd play: forty seeks here and there are all exact", 40, right);

        // A jump while a block is being read: that block is for the old place.
        rig.Hold("read 553 26");
        song.PositionFrames = 520L * Frames + 10;
        rig.UntilHeld();
        song.PositionFrames = 1000L * Frames + 77;
        var before = rig.Reads.Length;
        rig.Release();
        var exact = Right(1000L * Frames + 77);
        t.True("cd play: a seek while a block is read drops that block and goes on from the new place", exact && rig.Reads[before] == (1033, Block), $"{rig.Reads[before]}");
    }

    // ---- never waiting -----------------------------------------------------------------------------------------

    private static void NeverWaits(Check t)
    {
        foreach (var at in new[] { "open", "toc", "speed 8", "read 33 26" })
        {
            using var rig = new Rig();
            rig.Hold(at);
            IPcmStream? first = null, second = null;
            t.True($"cd play: the drive hangs at \"{at}\": opening a song returns at once", Returns(() => first = rig.Cd.OpenSong(1)) && rig.UntilHeld());
            t.True("cd play: … opening another, reading, seeking and asking the position too", Returns(() =>
            {
                second = rig.Cd.OpenSong(2);
                foreach (var song in new[] { first!, second })
                {
                    song.Read(new byte[4000]);
                    song.PositionFrames = 400 * Frames;
                    song.Read(new byte[4000]);
                    _ = song.PositionFrames + song.LengthFrames;
                    song.PositionFrames = 0;
                }
            }) && rig.Held);
            Task? closed = null;
            t.True("cd play: … and closing one song, then everything", Returns(() =>
            {
                second!.Dispose();
                closed = rig.Cd.CloseAsync();
                first!.Dispose();
            }) && rig.Held && closed is { IsCompleted: false });
            rig.Release();
            t.True("cd play: … the drive is let go of once it answers", closed!.Wait(Long) && rig.OpenDrives == 0 && rig.UntilFree() && rig.Count("close") == 1);
        }

        // The same while the drive is slow to close, and while someone listens to PartUnreadable.
        using var slow = new Rig();
        slow.Hold("close");
        var song = slow.Cd.OpenSong(3);
        Until(() => slow.Reads.Length == 2);
        t.True("cd play: closing the last song returns at once though the drive hangs while closing", Returns(song.Dispose) && slow.UntilHeld());
        var task = slow.Cd.CloseAsync();
        IPcmStream? next = null;
        t.True("cd play: … the next song opens at once and is silent, the drive isn't opened twice", Returns(() => next = slow.Cd.OpenSong(2)) && next!.Read(new byte[400]) == 400
            && next.PositionFrames == 0 && slow.Count("open") == 1 && !task.IsCompleted);
        slow.Release();
        t.True("cd play: … and plays once the drive is free", Same(Take(next!, 1000), True(slow.Toc, 2, 0, 1000)) && task.IsCompleted && slow.MostOpen == 1);

        using var listening = new Rig { Bad = (s, _) => s == 33 };
        using var go = new ManualResetEventSlim();
        var inside = false;
        listening.Cd.PartUnreadable += _ => { Volatile.Write(ref inside, true); go.Wait(); };
        var bad = listening.Cd.OpenSong(1);
        Until(() => Volatile.Read(ref inside));
        t.True("cd play: nothing waits for whoever listens to PartUnreadable either", Returns(() =>
        {
            bad.Read(new byte[400]);
            bad.PositionFrames = 99;
            listening.Cd.OpenSong(2).Dispose();
            listening.Cd.CloseAsync();
        }));
        go.Set();
    }

    private static async Task<(long Ms, bool StillHeld)> DisposeWhileHung() => await Task.Factory.StartNew(() =>
    {
        using var rig = new Rig();
        rig.Hold("read 33 26");
        rig.Cd.OpenSong(1);
        rig.UntilHeld();
        var clock = Stopwatch.StartNew();
        rig.Cd.Dispose();
        return (clock.ElapsedMilliseconds, rig.Held);
    }, TaskCreationOptions.LongRunning);

    private static void Silence(Check t)
    {
        using var rig = new Rig();
        rig.Hold("read 59 26");                      // the second block
        var song = rig.Cd.OpenSong(1);
        rig.UntilHeld();
        var buffer = new byte[30 * Sector];
        Array.Fill(buffer, (byte)0xEE);
        var got = song.Read(buffer);
        t.True("cd play: running dry gives the sound there is, then silence, and the whole buffer",
            got == buffer.Length && Same(buffer[..(Block * Sector)], True(rig.Toc, 1, 0, Block * Frames)) && Silent(buffer.AsSpan(Block * Sector)));
        t.Equal("cd play: … the silence doesn't move the position", (long)Block * Frames, song.PositionFrames);
        Array.Fill(buffer, (byte)0xEE);
        t.True("cd play: … still dry = all silence, not the song's end", song.Read(buffer) == buffer.Length && Silent(buffer) && song.PositionFrames == Block * Frames);
        song.PositionFrames = 1499 * Frames + 88;
        t.True("cd play: … near the end the silence is no longer than the song", song.Read(buffer) == 500 * 4 && song.PositionFrames == 1499 * Frames + 88);
        song.PositionFrames = Block * Frames;
        rig.Release();
        t.True("cd play: … and it goes on where it stopped", Same(Take(song, 50_000), True(rig.Toc, 1, Block * Frames, 50_000)));

        Until(() => rig.Reads.Length > 0 && song.PositionFrames is var p && SoundInHand(rig, 1, p) > 100 * Frames);
        song.Read(buffer);
        var small = new byte[400];
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) song.Read(small);
        t.Equal("cd play: reading makes no work for the garbage collector", 0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>At most this much has been read ahead from here on (the last block may still be on its way).</summary>
    private static long SoundInHand(Rig rig, int song, long position) =>
        (rig.Reads.Max(r => r.Lba) - rig.Toc.Track(song).StartLba) * (long)Frames - position;

    // ---- what is read when -------------------------------------------------------------------------------------

    private static void Order(Check t)
    {
        using var rig = new Rig();
        rig.Hold("open");
        var heard = rig.Cd.OpenSong(1);
        var next = rig.Cd.OpenSong(2);
        var after = rig.Cd.OpenSong(3);
        heard.Read(new byte[400]);
        rig.Release();
        // 2 s = 150 sectors = 6 blocks of the heard song; the others' starts (song 2 has 500 sectors, song 3 has 40); the rest.
        int Of(int lba) => lba < 1533 ? 1 : lba < 2033 ? 2 : 3;
        var total = FullBlocks + 20 + 2;
        Until(() => rig.Reads.Length >= total);
        var order = string.Join(" ", rig.Reads.Select(r => Of(r.Lba)).Aggregate(new List<(int Song, int Blocks)>(), (l, s) =>
        {
            if (l.Count > 0 && l[^1].Song == s) l[^1] = (s, l[^1].Blocks + 1); else l.Add((s, 1));
            return l;
        }).Select(x => $"{x.Song}x{x.Blocks}"));
        t.Equal("cd play: the heard song up to 2 s, then the others' starts, then the heard song up to 10 s", $"1x6 2x20 3x2 1x{FullBlocks - 6}", order);

        // The buffer is full: 22 sectors are spare. Room for a whole block comes with the 4th sector played.
        Take(heard, 4 * Frames - 1);
        rig.Hold("read 761 26");
        var early = rig.Reads.Length;
        Take(heard, 1);
        t.True("cd play: a full buffer waits for room for a whole block", early == total && rig.UntilHeld() && rig.Reads[^1] == (33 + FullBlocks * Block, Block), $"{early} {rig.Reads[^1]}");
        rig.Release();

        // Another song becomes the heard one: it goes first. Song 1 is moved, so that both want something.
        rig.Hold("read 1033 26");
        next.PositionFrames = 499 * Frames;
        heard.PositionFrames = 1000 * Frames;
        rig.UntilHeld();
        next.Read(new byte[4]);
        next.PositionFrames = 100 * Frames;
        var at = rig.Reads.Length;
        rig.Release();
        Until(() => rig.Reads.Length >= at + 8);
        t.True("cd play: the song read last is the heard one", rig.Reads[at..(at + 6)].All(r => Of(r.Lba) == 2) && Of(rig.Reads[at + 6].Lba) == 1, string.Join(" ", rig.Reads[at..]));
        after.Dispose();

        // The heard song runs low while the next one's start is read.
        using var low = new Rig();
        low.Hold("read 1533 26");
        var a = low.Cd.OpenSong(1);
        a.Read(new byte[4]);
        var b = low.Cd.OpenSong(2);
        low.UntilHeld();
        Take(a, 100 * Frames);
        at = low.Reads.Length;
        low.Release();
        Until(() => low.Reads.Length > at);
        t.Equal("cd play: the heard song goes first again when it runs low", 1, Of(low.Reads[at].Lba));
        a.Dispose();
        b.Dispose();
    }

    // ---- bad sectors -------------------------------------------------------------------------------------------

    private static void BadSectors(Check t)
    {
        using var rig = new Rig { Bad = (s, n) => s is 40 or 44 or 90 || s == 70 && n <= 2 || s == 73 && n <= 1 };
        var song = rig.Cd.OpenSong(1);
        var bytes = Take(song, 100 * Frames);
        var expected = True(rig.Toc, 1, 0, 100 * Frames);
        foreach (var s in new[] { 40, 44, 90 }) expected.AsSpan((s - 33) * Sector, Sector).Clear();
        t.True("cd play: sectors that can't be read are silence, their neighbours are right", Same(bytes, expected));
        t.True("cd play: … tried with their block, then twice alone", rig.Tries(40) == 3 && rig.Tries(44) == 3 && rig.Tries(41) == 2, $"{rig.Tries(40)} {rig.Tries(44)} {rig.Tries(41)}");
        t.True("cd play: a sector that can be read on a later try is right", rig.Tries(70) == 3 && rig.Tries(73) == 2, $"{rig.Tries(70)} {rig.Tries(73)}");
        t.True("cd play: … and the note comes once for the song", rig.ToldCount == 1 && rig.Told[0] == 1, string.Join(" ", rig.Told));
        t.Equal("cd play: … nobody asks whether the disc is there when part of a block could be read", 1, rig.Count("toc"));
        song.PositionFrames = 0;
        Take(song, 20 * Frames);
        t.Equal("cd play: … not again when the same place is played again", 1, rig.ToldCount);
        Take(rig.Cd.OpenSong(2), 20 * Frames);
        t.Equal("cd play: a good song has no note", 1, rig.ToldCount);
        var again = rig.Cd.OpenSong(1);
        Take(again, 20 * Frames);
        t.True("cd play: the song opened again has a note of its own", Until(() => rig.ToldCount == 2));

        // A whole block: is the disc still there?
        using var block = new Rig { Bad = (s, _) => s is >= 59 and < 85 };
        song = block.Cd.OpenSong(1);
        expected = True(block.Toc, 1, 0, 80 * Frames);
        expected.AsSpan(26 * Sector, 26 * Sector).Clear();
        t.True("cd play: a whole block that can't be read is silence, and the song goes on", Same(Take(song, 80 * Frames), expected) && block.ToldCount == 1);
        t.Equal("cd play: … after checking once that the disc is still there", 2, block.Count("toc"));

        foreach (var (name, change, kind, text) in new (string, Action<Rig>, CdReadErrorKind?, string)[]
                 {
                     ("the disc has gone", r => r.Fails = c => c == "toc" ? new CdReadException(-1, "x", CdReadErrorKind.NoDisc) : null, CdReadErrorKind.NoDisc, "The CD was taken out."),
                     ("the drive has gone", r => r.Fails = c => c == "toc" ? new CdReadException(-1, "x", CdReadErrorKind.DriveGone) : null, CdReadErrorKind.DriveGone, "The CD drive was unplugged."),
                     ("there is another disc", r => r.InDrive = Disc(41_000), CdReadErrorKind.NoDisc, "The CD was taken out."),
                     ("the drive can't tell", r => r.Fails = c => c == "toc" ? new CdReadException(-1, "x") : null, null, ""),
                 })
        {
            using var r = new Rig { Bad = (s, _) => s is >= 59 and < 85 };
            r.Hold("read 59 26");
            song = r.Cd.OpenSong(1);
            r.UntilHeld();
            change(r);
            r.Release();
            if (kind is null)
                t.True($"cd play: a block can't be read and {name}: it goes on", Take(song, 80 * Frames).Length == 80 * Sector && r.ToldCount == 1);
            else
                t.True($"cd play: a block can't be read and {name}: the song fails, without a note", Fails(song) && Failure(song) is { } e && e.Kind == kind && e.Message == text && r.UntilFree() && r.ToldCount == 0, Text(Failure(song)));
        }

        using var short3 = new Rig { Bad = (s, _) => s == 2072 };
        song = short3.Cd.OpenSong(3);
        expected = True(short3.Toc, 3, 0, 40 * Frames);
        expected.AsSpan(39 * Sector).Clear();
        t.True("cd play: the song's last sector can be a bad one", Same(Take(song, long.MaxValue), expected) && song.Read(new byte[400]) == 0 && Until(() => short3.ToldCount == 1));

        using var rude = new Rig { Bad = (s, _) => s == 40 };
        rude.Cd.PartUnreadable += _ => throw new InvalidOperationException("the listener failed");
        t.True("cd play: a listener that fails doesn't stop the music", Take(rude.Cd.OpenSong(1), 100 * Frames).Length == 100 * Sector);

        // A scratch in the next song doesn't starve the one being heard.
        using var scratch = new Rig { Bad = (s, _) => s is >= 1533 and < 1559 };
        var heard = scratch.Cd.OpenSong(1);
        heard.Read(new byte[4]);
        scratch.Hold("read 1540 1");
        scratch.Cd.OpenSong(2);
        scratch.UntilHeld();
        // The thread may have read more than 2 s of it before song 2 was there: play it down to nothing.
        var left = new byte[Sector];
        while (heard.PositionFrames is var p) { heard.Read(left); if (heard.PositionFrames == p) break; }
        var at = scratch.Reads.Length;
        scratch.Release();
        Until(() => scratch.Reads.Length >= at + 3);
        t.True("cd play: a scratch in the next song waits while the heard one runs low", scratch.Reads[at] == (1540, 1) && scratch.Reads[at + 1].Lba < 1533, string.Join(" ", scratch.Reads[at..(at + 3)]));
    }

    private static void GivingUp(Check t)
    {
        foreach (var (name, hold, tries) in new[] { ("after the first try", "read 40 1", 2), ("after the block", "read 33 26", 1) })
        {
            (Rig, IPcmStream) Start()
            {
                var rig = new Rig { Bad = (s, _) => s == 40 };
                rig.Hold(hold);
                var song = rig.Cd.OpenSong(1);
                rig.UntilHeld();
                return (rig, song);
            }
            var (seeked, one) = Start();
            using (seeked)
            {
                var at = seeked.Reads.Length;
                one.PositionFrames = 900 * Frames;
                seeked.Release();
                t.True($"cd play: a seek gives a bad sector up {name}", Take(one, 100).Length == 400 && seeked.Reads[at].Lba == 933 && seeked.Tries(40) == tries && seeked.ToldCount == 0, $"{seeked.Reads[at]}, {seeked.Tries(40)} tries");
            }
            var (disposed, two) = Start();
            using (disposed)
            {
                two.Dispose();
                disposed.Release();
                t.True($"cd play: closing the song gives a bad sector up {name}", disposed.UntilFree() && disposed.Tries(40) == tries && disposed.ToldCount == 0, $"{disposed.Tries(40)} tries");
            }
            var (closed, _) = Start();
            using (closed)
            {
                var done = closed.Cd.CloseAsync();
                closed.Release();
                t.True($"cd play: letting go of the drive gives a bad sector up {name}", done.Wait(Long) && closed.Tries(40) == tries && closed.ToldCount == 0, $"{closed.Tries(40)} tries");
            }
        }
    }

    // ---- disc or drive gone ------------------------------------------------------------------------------------

    private static void Gone(Check t)
    {
        foreach (var (name, error, kind, text) in new (string, Exception, CdReadErrorKind, string)[]
                 {
                     ("the disc taken out", new CdReadException(59, "not ready", CdReadErrorKind.NoDisc), CdReadErrorKind.NoDisc, "The CD was taken out."),
                     ("the drive unplugged", new CdReadException(59, "not connected", CdReadErrorKind.DriveGone), CdReadErrorKind.DriveGone, "The CD drive was unplugged."),
                     ("an error nobody expected", new InvalidOperationException("odd"), CdReadErrorKind.DriveGone, "odd"),
                 })
        {
            using var rig = new Rig { Fails = c => c == "read 59 26" ? error : null };
            rig.Hold("read 59 26");
            var one = rig.Cd.OpenSong(1);
            var two = rig.Cd.OpenSong(2);
            rig.UntilHeld();
            rig.Release();
            t.True($"cd play: {name} while reading: every open song fails and says why", Fails(one) && Failure(one) is { } a && a.Kind == kind && a.Message == text && a.InnerException == error
                && Failure(two) is { } b && b.Kind == kind && b.Message == text, $"{Text(Failure(one))}; {Text(Failure(two))}");
            t.True("cd play: … the thread ends and the drive is free", rig.UntilFree() && rig.Cd.CloseAsync().IsCompleted && rig.Count("close") == 1);
            rig.Fails = _ => null;
            var later = rig.Cd.OpenSong(1);
            t.True("cd play: … a song opened later tries afresh, the failed ones stay failed", Same(Take(later, 60 * Frames), True(rig.Toc, 1, 0, 60 * Frames)) && Failure(one) is not null && rig.Count("open") == 2);
            one.PositionFrames = 5;
            one.Dispose();
            two.Dispose();
            t.True("cd play: … closing the failed ones does no harm to it", Failure(one) is null && Same(Take(later, 700 * Frames), True(rig.Toc, 1, 60 * Frames, 700 * Frames)));
        }
    }

    private static void Opening(Check t)
    {
        foreach (var (name, at, error, kind, text) in new (string, string, Exception, CdReadErrorKind, string)[]
                 {
                     ("not a CD drive", "open", new ArgumentException("D: isn't a CD drive."), CdReadErrorKind.DriveGone, "D: isn't a CD drive."),
                     ("Windows refuses", "open", new CdReadException(-1, "The CD drive D: couldn't be opened (Windows error 5)", CdReadErrorKind.DriveGone), CdReadErrorKind.DriveGone, "The CD drive D: couldn't be opened (Windows error 5)"),
                     ("another kind of refusal", "open", new CdReadException(-1, "busy"), CdReadErrorKind.SectorError, "busy"),
                     ("no disc in it", "toc", new CdReadException(-1, "not ready", CdReadErrorKind.NoDisc), CdReadErrorKind.NoDisc, "The CD was taken out."),
                     ("an unreadable table of contents", "toc", new CdReadException(-1, "The CD's table of contents couldn't be read"), CdReadErrorKind.SectorError, "The CD's table of contents couldn't be read"),
                 })
        {
            using var rig = new Rig { Fails = c => c == at ? error : null };
            var song = rig.Cd.OpenSong(1);
            t.True($"cd play: opening the drive fails ({name}): the song says so", Fails(song) && Failure(song) is { } e && e.Kind == kind && e.Message == text && e.InnerException == error, Text(Failure(song)));
            t.True("cd play: … the drive is free, and the next song tries again", rig.UntilFree() && rig.Cd.CloseAsync().IsCompleted);
            rig.Fails = _ => null;
            t.True("cd play: … and plays", Take(rig.Cd.OpenSong(1), 1000).Length == 4000 && rig.Count("open") == 2);
        }

        var asked = 0;
        using var sleepy = new Rig { Fails = c => c == "toc" && ++asked == 1 ? new CdReadException(-1, "not ready yet") : null };
        t.True("cd play: a drive that can't read the table of contents at first is asked once more", Take(sleepy.Cd.OpenSong(1), 1000).Length == 4000 && asked == 2 && sleepy.Count("open") == 1);

        using var other = new Rig { InDrive = Disc(41_000) };
        var wrong = other.Cd.OpenSong(1);
        t.True("cd play: another disc in the drive counts as taken out, and isn't read", Fails(wrong) && Failure(wrong) is { Kind: CdReadErrorKind.NoDisc, Message: "The CD was taken out." }
            && other.UntilFree() && string.Join(",", other.Log) == "open,toc,close", string.Join(",", other.Log));

        using var plain = new CdPlaybackDrive(Disc(), () => new CdTests.FakeCdDrive(Disc()));
        t.True("cd play: a drive that can't be disposed or asked for a speed plays too", Same(Take(plain.OpenSong(1), 1000), True(Disc(), 1, 0, 1000)));

        foreach (var number in new[] { 0, 4, 5, -1 })
        {
            var refused = false;
            try { other.Cd.OpenSong(number); } catch (ArgumentOutOfRangeException) { refused = true; }
            t.True($"cd play: track {number} isn't a song: refused", refused);
        }
        t.Equal("cd play: … without opening the drive", 1, other.Count("open"));
    }

    // ---- letting go of the drive -------------------------------------------------------------------------------

    private static void Closing(Check t)
    {
        using (var rig = new Rig())
        {
            t.True("cd play: letting go of a drive that was never opened is done at once", rig.Cd.CloseAsync().IsCompleted && rig.Log.Length == 0);
            var one = rig.Cd.OpenSong(1);
            var two = rig.Cd.OpenSong(3);
            Until(() => rig.Reads.Length == FullBlocks + 2);
            two.Dispose();
            t.True("cd play: closing one of two songs keeps the drive", Take(one, 800 * Frames).Length == 800 * Sector && rig.Count("close") == 0);
            one.Dispose();
            t.True("cd play: closing the last song ends the thread and frees the drive", rig.UntilFree() && rig.Count("close") == 1 && rig.Cd.CloseAsync().IsCompleted);
            t.True("cd play: a song opened after that opens it again", Take(rig.Cd.OpenSong(2), 1000).Length == 4000 && rig.Count("open") == 2 && rig.MostOpen == 1);
        }

        using (var rig = new Rig())
        {
            rig.Hold("read 85 26");                  // the third block
            var song = rig.Cd.OpenSong(1);
            var other = rig.Cd.OpenSong(2);
            rig.UntilHeld();
            song.Read(new byte[400]);
            var closed = rig.Cd.CloseAsync();
            var twice = rig.Cd.CloseAsync();
            bool? onReader = null;
            var after = closed.ContinueWith(_ => { onReader = Thread.CurrentThread.Name == "CD playback"; }, TaskContinuationOptions.ExecuteSynchronously);
            t.True("cd play: letting go while reading: not done before the drive is free", !closed.IsCompleted && !twice.IsCompleted && rig.OpenDrives == 1);
            var buffer = new byte[60 * Sector];
            var got = song.Read(buffer);
            t.True("cd play: … songs still open give what is in hand, then end", got == 52 * Sector - 400 && Same(buffer[..got], True(rig.Toc, 1, 100, 52 * Frames - 100)) && song.Read(buffer) == 0 && other.Read(buffer) == 0, $"{got}");
            t.True("cd play: … and don't move for it", song.PositionFrames == 52 * Frames && other.PositionFrames == 0);
            var early = rig.Cd.OpenSong(2);          // while the old thread still hangs
            t.True("cd play: … a song opened meanwhile waits for the drive in silence", early.Read(buffer) == buffer.Length && Silent(buffer) && rig.Count("open") == 1);
            rig.Release();
            t.True("cd play: … then both calls are done", Task.WaitAll([closed, twice, after], Long));
            t.Equal("cd play: … and what waited for it doesn't run on the reading thread", false, onReader);
            t.True("cd play: … and the new song plays, with one drive open at a time", Same(Take(early, 30_000), True(rig.Toc, 2, 0, 30_000)) && rig.MostOpen == 1 && rig.Count("open") == 2);
            t.True("cd play: … the old songs stay ended", song.Read(buffer) == 0);
            t.True("cd play: the block read while letting go isn't followed by another", rig.Log.TakeWhile(l => l != "close").Count(l => l.StartsWith("read ")) == 3);
            song.Dispose();
            other.Dispose();
            t.True("cd play: closing the old songs leaves the new one alone", Take(early, 30_000).Length == 120_000);
            t.True("cd play: letting go with a full buffer is done too", rig.Cd.CloseAsync().Wait(Long) && rig.OpenDrives == 0 && rig.Cd.CloseAsync().IsCompleted);
        }

        // Clicking through songs while the drive hangs: nothing is opened for the ones that were closed again.
        using (var rig = new Rig())
        {
            rig.Hold("read 33 26");
            var first = rig.Cd.OpenSong(1);
            rig.UntilHeld();
            first.Dispose();
            for (var i = 0; i < 20; i++) rig.Cd.OpenSong(1 + i % 3).Dispose();
            var kept = rig.Cd.OpenSong(2);
            rig.Release();
            t.True("cd play: clicking through songs while the drive hangs opens it once more, for the last one", Same(Take(kept, 1000), True(rig.Toc, 2, 0, 1000)) && rig.Count("open") == 2 && rig.MostOpen == 1, $"{rig.Count("open")}");
        }
        using (var rig = new Rig())
        {
            rig.Hold("read 33 26");
            rig.Cd.OpenSong(1);
            rig.UntilHeld();
            rig.Cd.CloseAsync();
            rig.Cd.OpenSong(2).Dispose();
            rig.Cd.OpenSong(2);
            var closed = rig.Cd.CloseAsync();
            t.True("cd play: letting go again while the next song still waits isn't done before the drive is free", !closed.IsCompleted);
            rig.Release();
            t.True("cd play: … and then doesn't open it again", closed.Wait(Long) && rig.OpenDrives == 0 && rig.Count("open") == 1);
        }
        using (var rig = new Rig())
        {
            rig.Hold("read 33 26");
            var song = rig.Cd.OpenSong(1);
            rig.UntilHeld();
            var closed = rig.Cd.CloseAsync();
            rig.Fails = c => c.StartsWith("read ") || c == "close" ? new CdReadException(33, "x", CdReadErrorKind.NoDisc) : null;
            rig.Release();
            t.True("cd play: an error while letting go isn't the songs' any more", closed.Wait(Long) && Failure(song) is null);
        }
    }

    private static void Speed(Check t)
    {
        foreach (var takes in new[] { true, false })
        {
            using var rig = new Rig { TakesSpeed = takes };
            var song = rig.Cd.OpenSong(3);
            t.True($"cd play: the drive is asked for 8x before the first read ({(takes ? "it agrees" : "it refuses")}) and the song plays",
                Same(Take(song, long.MaxValue), True(rig.Toc, 3, 0, 40 * Frames)) && string.Join(",", rig.Log[..4]) == "open,toc,speed 8,read 2033 26", string.Join(",", rig.Log));
            rig.Cd.CloseAsync().Wait(Long);
            t.True("cd play: … and for full speed again before it is closed", rig.Log[^2] == "speed full" && rig.Log[^1] == "close", string.Join(",", rig.Log));
        }
        using var broken = new Rig { Fails = c => c.StartsWith("speed") ? new InvalidOperationException() : null };
        t.True("cd play: a drive that fails at the speed still plays and is closed", Take(broken.Cd.OpenSong(3), long.MaxValue).Length == 40 * Sector && broken.Cd.CloseAsync().Wait(Long) && broken.Count("close") == 1);
    }

    private static void Disposed(Check t)
    {
        var rig = new Rig();
        var one = rig.Cd.OpenSong(1);
        var two = rig.Cd.OpenSong(2);
        Take(one, 1000);
        one.Dispose();
        one.Dispose();
        one.PositionFrames = 5;
        t.True("cd play: a closed song gives nothing and does no harm", one.Read(new byte[400]) == 0 && one.PositionFrames == 1000 && one.LengthFrames == 1500 * Frames && Take(two, 1000).Length == 4000);
        rig.Cd.Dispose();
        rig.Cd.Dispose();
        t.True("cd play: disposing it all frees the drive", rig.OpenDrives == 0 && rig.UntilFree() && rig.Cd.CloseAsync().IsCompleted);
        two.PositionFrames = 0;
        two.Dispose();
        var refused = false;
        try { rig.Cd.OpenSong(1); } catch (ObjectDisposedException) { refused = true; }
        t.True("cd play: … no song can be opened after that", refused && rig.Count("open") == 1);
    }

    /// <summary>Two songs played and checked, a third moved about, songs opened and closed, all at once.</summary>
    private static void ManyThreads(Check t)
    {
        using var rig = new Rig();
        var one = rig.Cd.OpenSong(1);
        var two = rig.Cd.OpenSong(2);
        var moved = rig.Cd.OpenSong(1);
        var playing = 2;
        Task<bool> Play(IPcmStream song, int number, int seed) => Task.Run(() =>
        {
            var random = new Random(seed);
            var right = true;
            for (var i = 0; i < 60 && right; i++)
            {
                var to = random.NextInt64(song.LengthFrames);
                var frames = (int)Math.Min(random.Next(1, 20_000), song.LengthFrames - to);
                song.PositionFrames = to;
                right = Same(Take(song, frames), True(rig.Toc, number, to, frames));
            }
            Interlocked.Decrement(ref playing);
            return right;
        });
        bool Busy() => Volatile.Read(ref playing) > 0;
        var a = Play(one, 1, 1);
        var b = Play(two, 2, 2);
        var others = new[]
        {
            Task.Run(() => { var r = new Random(3); while (Busy()) moved.PositionFrames = r.NextInt64(moved.LengthFrames); }),
            Task.Run(() => { var buffer = new byte[1764 * 4]; while (Busy()) moved.Read(buffer); }),
            Task.Run(() => { while (Busy()) { using var s = rig.Cd.OpenSong(3); s.Read(new byte[4000]); } }),
        };
        t.True("cd play: many threads at once: every byte is still right", Task.WaitAll([a, b, .. others], Long * 2) && a.Result && b.Result && rig.OffSong == 0);
        t.True("cd play: … on one thread and one open drive", rig.Threads.Count == 1 && rig.MostOpen == 1);
        t.True("cd play: … and the drive is let go of", rig.Cd.CloseAsync().Wait(Long) && rig.OpenDrives == 0);
    }
}
