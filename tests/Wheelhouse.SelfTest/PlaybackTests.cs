using NAudio.Wave;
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
    }
}
