using NAudio.Wave;
using Wheelhouse.Core.Playback;
using Wheelhouse.Playback;

namespace Wheelhouse.SelfTest;

/// <summary>Tests the gapless engine and visualizer math with WAV files (no audio device needed).</summary>
internal static class PlaybackTests
{
    public static void Run(Check t, string pcmFolder)
    {
        Func<string, WaveStream> open = p => new WaveFileReader(p);
        var a = Path.Combine(pcmFolder, "a.wav"); // 1.0 s, 1 kHz, 44.1 kHz stereo
        var b = Path.Combine(pcmFolder, "b.wav"); // 0.5 s, 300 Hz, 48 kHz mono
        var c = Path.Combine(pcmFolder, "c.wav"); // 0.25 s, 5 kHz, 44.1 kHz 6-channel

        var gapless = new GaplessSampleProvider(44100);
        gapless.SetCurrent(TrackSource.Open(a, 1, 44100, open));
        gapless.SetNext(TrackSource.Open(b, 2, 44100, open));

        var transitions = new List<(long from, long to, long atFrame)>();
        long ended = 0, endedAtFrame = -1;
        long framesRead = 0;
        gapless.Transitioned += (f, s) => transitions.Add((f.TrackId, s.TrackId, framesRead));
        gapless.Ended += f => { ended = f.TrackId; endedAtFrame = framesRead; };

        // Read in device-sized chunks, the way the audio output does, and find where sound stops.
        var buffer = new float[882]; // 10 ms stereo
        long lastNonSilentFrame = 0;
        long firstSilentGapFrames = 0, silentRun = 0;
        bool inAudio = false;
        for (var chunk = 0; chunk < 250; chunk++)
        {
            var n = gapless.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < n; i += 2)
            {
                var frame = framesRead + i / 2;
                var loud = Math.Abs(buffer[i]) > 1e-4 || Math.Abs(buffer[i + 1]) > 1e-4;
                if (loud)
                {
                    if (inAudio && silentRun > firstSilentGapFrames && frame < 44100 + 22050 - 10) firstSilentGapFrames = silentRun;
                    silentRun = 0;
                    inAudio = true;
                    lastNonSilentFrame = frame;
                }
                else if (inAudio) silentRun++;
            }
            framesRead += n / 2;
            if (chunk == 120) gapless.SetNext(TrackSource.Open(c, 3, 44100, open)); // queue a third mid-way
        }

        t.Equal("gapless: one transition a→b", 1, transitions.Count(x => x.from == 1 && x.to == 2));
        t.True("gapless: switch happened inside a buffer, right at 1.0 s", transitions.Count > 0 && Math.Abs(transitions[0].atFrame - 44100) <= 882, $"at frame {(transitions.Count > 0 ? transitions[0].atFrame : -1)}");
        t.True("gapless: no silence between tracks (< 2 ms)", firstSilentGapFrames < 88, $"gap {firstSilentGapFrames} frames");
        t.Equal("gapless: b→c (6-channel, queued later) also chained", 1, transitions.Count(x => x.from == 2 && x.to == 3));
        t.Equal("gapless: ended after last track", 3L, ended);
        var expectedEnd = 44100 + 22050 + 11025; // 1 s + 0.5 s (resampled from 48 kHz) + 0.25 s
        t.True("gapless: total length matches the three files", Math.Abs(lastNonSilentFrame - expectedEnd) < 300, $"last sound at {lastNonSilentFrame}, expected ~{expectedEnd}");
        t.Equal("gapless: keeps returning silence after the end", buffer.Length, gapless.Read(buffer, 0, buffer.Length));

        // Seeking
        var seekable = new GaplessSampleProvider(44100);
        seekable.SetCurrent(TrackSource.Open(a, 1, 44100, open));
        seekable.Seek(TimeSpan.FromSeconds(0.6));
        t.True("seek moves position", Math.Abs(seekable.Position.TotalSeconds - 0.6) < 0.02, seekable.Position.ToString());
        t.True("duration reported", Math.Abs(seekable.Duration.TotalSeconds - 1.0) < 0.01);

        // Visualizer: a 1 kHz tone should light up the band containing 1 kHz (band 7 of 14).
        var tone = new SpectrumAnalyzer(TrackSource.Open(a, 1, 44100, open).Samples);
        var buf = new float[4096];
        tone.Read(buf, 0, buf.Length);
        tone.Read(buf, 0, buf.Length);
        var bands = new float[14];
        tone.GetBands(bands);
        var peak = Array.IndexOf(bands, bands.Max());
        t.Equal("visualizer: 1 kHz tone peaks in band 7", 7, peak);
        t.True("visualizer: peak is strong, far bands quiet", bands[7] > 0.6 && bands[0] < 0.3 && bands[13] < 0.3, string.Join(" ", bands.Select(x => x.ToString("0.00"))));
        tone.Silent = true;
        tone.GetBands(bands);
        t.True("visualizer: flat when paused", bands.All(x => x == 0));

        // ---- Fades, gap, overlap ----
        t.True("fade curve: 0 → 0, 1 → 1, half ≈ 0.707", FadeCurve.In(0) == 0 && FadeCurve.In(1) == 1 && Math.Abs(FadeCurve.In(0.5) - 0.7071) < 0.001);
        t.True("envelope: fades in then out", FadeCurve.Envelope(0, 1000, 100, 100) == 0 && FadeCurve.Envelope(500, 1000, 100, 100) == 1 && FadeCurve.Envelope(999, 1000, 100, 100) < 0.05);

        // Plays a then a again with the given options; returns (transition frame, silence frames between, last sound frame).
        (long transition, long gap, long last) Run2(Wheelhouse.Core.Playback.PlaybackOptions o, bool continuous)
        {
            var g = new GaplessSampleProvider(44100) { Options = o };
            g.SetCurrent(TrackSource.Open(a, 1, 44100, open));
            g.SetNext(TrackSource.Open(a, 2, 44100, open, continuous));
            long read = 0, at = -1, run = 0, longest = 0, last = 0;
            var on = false;
            g.Transitioned += (_, _) => at = read;
            var buf2 = new float[882];
            for (var chunk = 0; chunk < 300; chunk++)
            {
                g.Read(buf2, 0, buf2.Length);
                for (var i = 0; i < buf2.Length; i += 2)
                {
                    var loud = Math.Abs(buf2[i]) > 1e-3;
                    if (loud) { if (on) longest = Math.Max(longest, run); run = 0; on = true; last = read + i / 2; }
                    else if (on) run++;
                }
                read += buf2.Length / 2;
            }
            return (at, longest, last);
        }

        var plain = Run2(new(), false);
        t.True("options off: still gapless", plain.gap < 88 && Math.Abs(plain.transition - 44100) <= 882, $"{plain}");
        var gapped = Run2(new(GapMs: 500), false);
        t.True("gap 500 ms: ~22050 silent frames between songs", Math.Abs(gapped.gap - 22050) < 900, $"{gapped}");
        t.True("gap: next song starts after the silence", Math.Abs(gapped.transition - (44100 + 22050)) <= 882, $"{gapped}");
        var album = Run2(new(GapMs: 500, FadeInMs: 300, FadeOutMs: 300), true);
        t.True("same-album tracks ignore gap and fades", album.gap < 88 && Math.Abs(album.transition - 44100) <= 882, $"{album}");
        var cross = Run2(new(GapMs: -300), false);
        t.True("overlap 300 ms: next song starts 0.3 s early", Math.Abs(cross.transition - (44100 - 13230)) <= 882, $"{cross}");
        t.True("overlap: total length is 2 s − 0.3 s", Math.Abs(cross.last - (88200 - 13230)) < 900, $"{cross}");

        var faded = new GaplessSampleProvider(44100) { Options = new(FadeInMs: 200) };
        faded.SetCurrent(TrackSource.Open(a, 1, 44100, open));
        var head = new float[882];
        faded.Read(head, 0, head.Length);
        t.True("fade in: first 10 ms is very quiet", head.Max(Math.Abs) < 0.15, head.Max(Math.Abs).ToString());

        LevellingGain(t, a, open);
        EqualizerInChain(t, a, open);
    }

    /// <summary>The equalizer over a real gapless provider: Off = the same samples; On = different samples.</summary>
    private static void EqualizerInChain(Check t, string a, Func<string, WaveStream> open)
    {
        GaplessSampleProvider MakeGapless()
        {
            var g = new GaplessSampleProvider(44100);
            g.SetCurrent(TrackSource.Open(a, 1, 44100, open));
            return g;
        }

        // a.wav is 1 s long; the gapless provider gives silence after the end, so read a fixed 1 s in 10 ms buffers.
        static float[] ReadSecond(ISampleProvider p)
        {
            var all = new float[44100 * 2];
            for (var pos = 0; pos < all.Length; pos += 882) p.Read(all, pos, 882);
            return all;
        }

        var plain = ReadSecond(MakeGapless());
        var g1 = MakeGapless();
        var off = ReadSecond(new EqualizerSampleProvider(g1, () => g1.Current?.TrackId ?? 0) { Plan = EqualizerPlan.Off });
        var g2 = MakeGapless();
        var on = ReadSecond(new EqualizerSampleProvider(g2, () => g2.Current?.TrackId ?? 0)
            { Plan = new EqualizerPlan(EqualizerPresets.Find("Bass Booster", null)!.ToSettings()) });
        t.True("equalizer Off in the real chain: same samples", off.SequenceEqual(plain));
        t.True("equalizer On in the real chain: the sound changes", !on.SequenceEqual(plain));
        t.True("equalizer On in the real chain: every sample is finite", on.All(float.IsFinite));
        t.True("equalizer On in the real chain: peaks stay under full scale", on.Max(Math.Abs) < 1f, $"{on.Max(Math.Abs):0.000}");
    }

    /// <summary>Volume levelling: each song's fixed gain is applied in the chain, gapless joins stay seamless and the
    /// gain never changes mid-song.</summary>
    private static void LevellingGain(Check t, string a, Func<string, WaveStream> open)
    {
        // a.wav, then a.wav again at half the level (about -6 dB), joined gaplessly.
        var g = new GaplessSampleProvider(44100);
        g.SetCurrent(TrackSource.Open(a, 1, 44100, open));
        g.SetNext(TrackSource.Open(a, 2, 44100, open, gain: 0.5f));
        t.True("levelling: the queued song keeps its gain", Math.Abs(g.NextGain - 0.5f) < 1e-6);
        var all = new float[88200 * 2 + 882 * 4];
        long transition = -1, read = 0;
        g.Transitioned += (_, _) => transition = read;
        for (var off = 0; off < all.Length; off += 882)
        {
            g.Read(all, off, 882);
            read += 441;
        }
        float Peak(int fromFrame, int toFrame)
        {
            var max = 0f;
            for (var i = fromFrame * 2; i < toFrame * 2; i++) max = Math.Max(max, Math.Abs(all[i]));
            return max;
        }
        var first = Peak(1000, 43000);
        var second = Peak(45200, 87200);
        t.True("levelling: the second song plays at half the level", first > 0.05 && Math.Abs(second / first - 0.5f) < 0.01, $"{first:0.000} → {second:0.000}");
        t.True("levelling: the gain holds for the whole song (no jump mid-song)",
            Math.Abs(Peak(45200, 66000) - Peak(66000, 87200)) < 0.01 && Math.Abs(Peak(1000, 22000) - Peak(22000, 43000)) < 0.01);
        t.True("levelling: still gapless (switch at 1.0 s)", Math.Abs(transition - 44100) <= 882, transition.ToString());
        // Around the join: no sample jumps by more than the tone itself could (no click), allowing for the level step.
        var biggestStep = 0f;
        for (var i = (44100 - 200) * 2; i < (44100 + 200) * 2; i += 2) biggestStep = Math.Max(biggestStep, Math.Abs(all[i + 2] - all[i]));
        var normalStep = 0f;
        for (var i = 2000 * 2; i < 2400 * 2; i += 2) normalStep = Math.Max(normalStep, Math.Abs(all[i + 2] - all[i]));
        t.True("levelling: no click at the join", biggestStep <= normalStep * 1.6f + 1e-4f, $"{biggestStep:0.0000} vs {normalStep:0.0000}");

        // A boost (gain above 1) is applied too, also under a fade-in.
        var boosted = new GaplessSampleProvider(44100) { Options = new(FadeInMs: 100) };
        boosted.SetCurrent(TrackSource.Open(a, 3, 44100, open, gain: 1.5f));
        var plain = new GaplessSampleProvider(44100);
        plain.SetCurrent(TrackSource.Open(a, 4, 44100, open));
        var bBuf = new float[44100];
        var pBuf = new float[44100];
        boosted.Read(bBuf, 0, bBuf.Length);
        plain.Read(pBuf, 0, pBuf.Length);
        var bPeak = bBuf.Skip(20000).Max(Math.Abs);
        var pPeak = pBuf.Skip(20000).Max(Math.Abs);
        t.True("levelling: a boost of 1.5× is applied after the fade-in", Math.Abs(bPeak / pPeak - 1.5f) < 0.01, $"{bPeak:0.000} vs {pPeak:0.000}");
        t.True("levelling: the fade-in still starts from silence", bBuf.Take(40).Max(Math.Abs) < 0.05);
        t.True("levelling: a bad gain value plays unchanged", TrackSource.Open(a, 5, 44100, open, gain: float.NaN).Gain == 1f);

        LevellingRampAtJoin(t, open);
    }

    /// <summary>
    /// A seamless join between songs with different levelling gains glides from one level to the other over
    /// <see cref="GaplessSampleProvider.GainRampMs"/>: joining at a non-zero sample (a steady DC level, the worst case)
    /// must make no step bigger than the glide itself.
    /// </summary>
    private static void LevellingRampAtJoin(Check t, Func<string, WaveStream> open)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-ramp-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var dc = Path.Combine(folder, "dc.wav");
            using (var w = new WaveFileWriter(dc, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)))
            {
                var level = Enumerable.Repeat(0.5f, 2 * 13230).ToArray();   // 0.3 s at a steady 0.5
                w.WriteSamples(level, 0, level.Length);
            }
            var g = new GaplessSampleProvider(44100);
            g.SetCurrent(TrackSource.Open(dc, 1, 44100, open));
            g.SetNext(TrackSource.Open(dc, 2, 44100, open, continuous: true, gain: 0.5f));
            var all = new float[2 * 26460 + 882 * 4];
            long transition = -1, read = 0;
            g.Transitioned += (_, _) => transition = read;
            for (var off = 0; off < all.Length; off += 882)
            {
                g.Read(all, off, 882);
                read += 441;
            }
            var biggestStep = 0f;
            for (var i = (13230 - 2000) * 2; i < (13230 + 2000) * 2; i += 2) biggestStep = Math.Max(biggestStep, Math.Abs(all[i + 2] - all[i]));
            var rampFrames = 44100 * GaplessSampleProvider.GainRampMs / 1000;
            t.True("levelling ramp: still a seamless join", Math.Abs(transition - 13230) <= 441, transition.ToString());
            t.True("levelling ramp: joining at a steady level makes no step (glides instead)",
                biggestStep < 0.25f / rampFrames * 2 + 1e-5f, $"biggest step {biggestStep:0.000000}");
            t.True("levelling ramp: the old level holds up to the join", Math.Abs(all[(13230 - 5) * 2] - 0.5f) < 1e-4);
            t.True("levelling ramp: after the glide the new song plays at its own level",
                Math.Abs(all[(13230 + rampFrames + 50) * 2] - 0.25f) < 1e-4 && Math.Abs(all[(13230 + 5000) * 2 + 1] - 0.25f) < 1e-4,
                $"{all[(13230 + rampFrames + 50) * 2]:0.0000}");

            // Same gain on both sides: no glide at all (the join is untouched).
            var same = new GaplessSampleProvider(44100);
            same.SetCurrent(TrackSource.Open(dc, 3, 44100, open, gain: 0.5f));
            same.SetNext(TrackSource.Open(dc, 4, 44100, open, continuous: true, gain: 0.5f));
            var buf = new float[2 * 26460];
            for (var off = 0; off < buf.Length; off += 882) same.Read(buf, off, 882);
            t.True("levelling ramp: same gain on both sides plays straight through",
                buf.Skip(200).Take(2 * 26000).All(x => Math.Abs(x - 0.25f) < 1e-4));

            // A seek in the middle of the glide: the song plays at its own level straight away.
            var mid = new GaplessSampleProvider(44100);
            mid.SetCurrent(TrackSource.Open(dc, 5, 44100, open));
            mid.SetNext(TrackSource.Open(dc, 6, 44100, open, continuous: true, gain: 0.5f));
            var chunk = new float[882];
            for (var i = 0; i < 31; i++) mid.Read(chunk, 0, chunk.Length);   // 10 ms past the join, inside the 20 ms glide
            var gliding = chunk[^2];
            mid.Seek(TimeSpan.FromSeconds(0.1));
            mid.Read(chunk, 0, chunk.Length);
            t.True("levelling ramp: a seek during the glide ends it (own level at once)",
                gliding > 0.26f && chunk.All(x => Math.Abs(x - 0.25f) < 1e-4), $"{gliding:0.000} then {chunk.Max():0.000}");

            GapStopAfter(t, dc, open);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp */ }
        }
    }

    /// <summary>"Stop after this song" set during the silence gap: the waiting song is dropped and playback ends; a
    /// different song set then replaces it.</summary>
    private static void GapStopAfter(Check t, string dc, Func<string, WaveStream> open)
    {
        (long ended, List<long> started, float loudAfter, long nextInGap) Run(Func<TrackSource?> during)
        {
            var g = new GaplessSampleProvider(44100) { Options = new(GapMs: 500) };
            g.SetCurrent(TrackSource.Open(dc, 1, 44100, open));
            g.SetNext(TrackSource.Open(dc, 2, 44100, open));
            long ended = 0;
            var started = new List<long>();
            g.Ended += f => ended = f.TrackId;
            g.Transitioned += (_, s) => started.Add(s.TrackId);
            var buf = new float[882];
            var loudAfter = 0f;
            long nextInGap = -1;
            for (var chunk = 0; chunk < 150; chunk++)
            {
                g.Read(buf, 0, buf.Length);
                if (chunk == 40)   // 0.41 s: the 0.3 s song is over, 0.1 s into the 0.5 s gap
                {
                    nextInGap = g.NextTrackId;
                    g.SetNext(during());
                }
                if (chunk > 41) loudAfter = Math.Max(loudAfter, buf.Max(Math.Abs));
            }
            return (ended, started, loudAfter, nextInGap);
        }

        var stopped = Run(() => null);
        t.True("gap: the song waiting out the gap counts as next", stopped.nextInGap == 2, stopped.nextInGap.ToString());
        t.True("Stop After during the gap: the waiting song never starts, playback ends",
            stopped.ended == 1 && stopped.started.Count == 0 && stopped.loudAfter == 0f, $"ended {stopped.ended}, started {string.Join(",", stopped.started)}");
        var swapped = Run(() => TrackSource.Open(dc, 3, 44100, open));
        t.True("a different next song set during the gap replaces the waiting one",
            swapped.started.SequenceEqual([3L]) && swapped.loudAfter > 0.4f, string.Join(",", swapped.started));
    }
}
