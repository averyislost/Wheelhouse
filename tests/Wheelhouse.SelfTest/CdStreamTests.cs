using System.Buffers.Binary;
using Wheelhouse.Core.Playback;
using Wheelhouse.Playback;

namespace Wheelhouse.SelfTest;

/// <summary>Songs that aren't files (an audio CD's) in the player's chain, with made-up streams: no CD, no sound device.</summary>
internal static class CdStreamTests
{
    private const int Chunk = 882;   // 10 ms of stereo, as the sound device asks for

    /// <summary>A made-up song: each sample says which song and frame it is. <see cref="Stalled"/> = the CD isn't answering.</summary>
    private sealed class FakeStream(int song, long frames) : IPcmStream
    {
        public long LengthFrames => frames;
        public long PositionFrames { get; set; }
        public bool Stalled { get; set; }
        public Exception? Gone { get; set; }
        public bool IsClosed { get; private set; }

        public static short Left(int song, long frame) => (short)(1000 * song + frame % 997);

        public int Read(Span<byte> buffer)
        {
            if (Gone is not null) throw Gone;
            if (PositionFrames >= frames) return 0;
            if (Stalled)
            {
                buffer.Clear();
                return buffer.Length;
            }
            var n = (int)Math.Min(buffer.Length / 4, frames - PositionFrames);
            for (var f = 0; f < n; f++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(buffer[(f * 4)..], Left(song, PositionFrames + f));
                BinaryPrimitives.WriteInt16LittleEndian(buffer[(f * 4 + 2)..], (short)-Left(song, PositionFrames + f));
            }
            PositionFrames += n;
            return n * 4;
        }

        public void Dispose() => IsClosed = true;
    }

    private static TrackSource Source(FakeStream stream, long id, bool continuous = false) =>
        TrackSource.FromReader(new PcmWaveStream(stream), $@"cd:X:\#{id}", id, 44100, continuous);

    private static float Expected(int song, long frame) => FakeStream.Left(song, frame) / 32768f;

    public static void Run(Check t)
    {
        Joins(t);
        Seeks(t);
        Waits(t);
        Fails(t);
        Opens(t);
    }

    private static void Joins(Check t)
    {
        const int first = 10_000, second = 20_000;   // neither ends at the end of a chunk
        var g = new GaplessSampleProvider(44100) { Options = new(GapMs: 500, FadeInMs: 200, FadeOutMs: 200) };
        var (a, b) = (new FakeStream(1, first), new FakeStream(2, second));
        g.SetCurrent(Source(a, -1, continuous: true));
        g.Current!.FadeInFrames = 0;
        g.SetNext(Source(b, -2, continuous: true));
        long ended = 0;
        g.Ended += s => ended = s.TrackId;
        var all = new float[Chunk * 80];
        for (var at = 0; at < all.Length; at += Chunk) g.Read(all, at, Chunk);
        var wrong = 0;
        for (var f = 0; f < first; f++) if (Math.Abs(all[f * 2] - Expected(1, f)) > 1e-6) wrong++;
        for (var f = 0; f < second - 8820; f++) if (Math.Abs(all[(first + f) * 2] - Expected(2, f)) > 1e-6) wrong++;
        t.Equal("cd stream: two songs of a CD join with no sample missing, added or changed", 0, wrong);
        t.True("cd stream: the right channel is the right channel", Math.Abs(all[1] + Expected(1, 0)) < 1e-6);
        t.Equal("cd stream: ended after the last song", -2L, ended);
        SpinWait.SpinUntil(() => a.IsClosed && b.IsClosed, 5000);
        t.True("cd stream: finished songs are closed", a.IsClosed && b.IsClosed);
    }

    private static void Seeks(Check t)
    {
        var stream = new FakeStream(1, 441_000);
        var g = new GaplessSampleProvider(44100);
        g.SetCurrent(Source(stream, -1));
        t.Equal("cd stream: length", TimeSpan.FromSeconds(10), g.Duration);
        g.Seek(TimeSpan.FromSeconds(4.00001));
        var buffer = new float[Chunk];
        g.Read(buffer, 0, Chunk);
        t.True("cd stream: a seek lands on a whole frame", Enumerable.Range(0, Chunk / 2).All(f => Math.Abs(buffer[f * 2] - Expected(1, 176_400 + f)) < 1e-6));
        t.InRange("cd stream: position after the seek", (long)g.Position.TotalMilliseconds, 4000, 4020);
    }

    /// <summary>Silence while the CD is slow moves neither the position nor the fades.</summary>
    private static void Waits(Check t)
    {
        var stream = new FakeStream(1, 44_100) { Stalled = true };
        var g = new GaplessSampleProvider(44100) { Options = new(FadeInMs: 100) };
        g.SetCurrent(Source(stream, -1));
        var ended = false;
        g.Ended += _ => ended = true;
        var buffer = new float[Chunk];
        for (var i = 0; i < 300; i++) g.Read(buffer, 0, Chunk);
        t.True("cd stream: waiting is silence, not the song's end", !ended && buffer.All(x => x == 0) && g.Current is not null);
        t.Equal("cd stream: waiting doesn't move the position", TimeSpan.Zero, g.Position);
        stream.Stalled = false;
        g.Read(buffer, 0, Chunk);
        t.True("cd stream: the fade-in starts with the sound", Math.Abs(buffer[0]) < 1e-6 && Math.Abs(buffer[Chunk - 2]) < Expected(1, Chunk / 2 - 1) * 0.5f, $"{buffer[Chunk - 2]}");

        // An overlap begins by the song's own clock too.
        var (a, b) = (new FakeStream(1, 44_100), new FakeStream(2, 44_100));
        var o = new GaplessSampleProvider(44100) { Options = new(GapMs: -300) };
        o.SetCurrent(Source(a, -1));
        o.SetNext(Source(b, -2));
        long read = 0, at = -1;
        o.Transitioned += (_, _) => at = read;
        for (var i = 0; i < 300; i++)
        {
            a.Stalled = i is >= 20 and < 60;   // 0.4 s of waiting
            o.Read(buffer, 0, Chunk);
            read += Chunk / 2;
        }
        t.InRange("cd stream: an overlap starts 0.3 s before the song's real end", at, 44_100 - 13_230 + 40 * 441 - 882, 44_100 - 13_230 + 40 * 441 + 882);
    }

    private static void Fails(Check t)
    {
        var (a, b) = (new FakeStream(1, 44_100), new FakeStream(2, 44_100));
        var g = new GaplessSampleProvider(44100);
        g.SetCurrent(Source(a, -1));
        g.SetNext(Source(b, -2));
        var failed = new List<(long Id, string Message)>();
        var (ended, moved) = (false, false);
        g.Failed += (s, e) => failed.Add((s.TrackId, e.Message));
        g.Ended += _ => ended = true;
        g.Transitioned += (_, _) => moved = true;
        var buffer = new float[Chunk];
        g.Read(buffer, 0, Chunk);
        a.Gone = b.Gone = new InvalidOperationException("The CD was taken out.");
        for (var i = 0; i < 5; i++) g.Read(buffer, 0, Chunk);
        t.True("cd stream: a CD that is gone is reported once", failed.Count == 1 && failed[0] == (-1, "The CD was taken out."), string.Join("; ", failed));
        t.True("cd stream: …and the next song isn't tried", !ended && !moved && g.Current is null && g.NextTrackId == 0 && buffer.All(x => x == 0));
        SpinWait.SpinUntil(() => a.IsClosed && b.IsClosed, 5000);
        t.True("cd stream: …and both songs are closed", a.IsClosed && b.IsClosed);
    }

    /// <summary>The player asks for a stream first; null = an ordinary file.</summary>
    private static void Opens(Check t)
    {
        var (files, streams) = (new List<string>(), new List<string>());
        using var player = new NAudioPlayer(
            path => { files.Add(path); throw new IOException("no such file"); },
            path => { streams.Add(path); return path.StartsWith("cd:", StringComparison.Ordinal) ? throw new IOException("This CD is being imported.") : null; });
        var errors = new List<string>();
        player.Error += (_, e) => errors.Add(e.Message);
        player.Play(@"cd:X:\#1", -1);
        player.Play(@"M:\song.mp3", 5);
        t.True("player: a CD song is never opened as a file", files.SequenceEqual([@"M:\song.mp3"]) && streams.Count == 2);
        t.True("player: a CD song that can't be opened is an error like any other", errors.Count == 2 && errors[0].Contains("This CD is being imported."), string.Join("; ", errors));
    }
}
