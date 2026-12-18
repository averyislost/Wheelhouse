using NAudio.Wave;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Playback;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The equalizer: filter maths, the audio stage, presets, settings, the per-song rule, the window's view model and the
/// Get Info field. Synthetic sound and fakes only; no sound device.
/// </summary>
public static class EqualizerTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("Equalizer:");
        Maths(t);
        Presets(t);
        Stage(t);
        SongPreset(t);
    }

    private static void SongPreset(Check t)
    {
        var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan([
            new Track { Path = @"C:\none\a.mp3", Title = "a" },
            new Track { Path = @"C:\none\b.mp3", Title = "b" },
        ]);
        var ids = library.Snapshot().Select(s => s.Id).ToList();
        var writes = 0;
        var editor = new TagEditor(library, _ => writes++, _ => writes++, (_, _) => { writes++; return []; });
        var result = editor.Apply(ids, new TagEdit { EqPreset = "Classical" });
        t.True("a preset is set on every chosen song", ids.All(id => library.Get(id)!.EqPreset == "Classical"));
        t.Equal("no music file is written for a preset", 0, writes);
        t.Equal("the edit counts as done", ids.Count, result.Succeeded);
        t.Equal("its undo is called Equalizer Preset", "Equalizer Preset", editor.UndoDescription);
        editor.Apply([ids[0]], new TagEdit { EqPreset = "" });
        t.True("an empty name clears it (None)", library.Get(ids[0])!.EqPreset is null);
        editor.Undo();
        t.Equal("undo brings it back", "Classical", library.Get(ids[0])!.EqPreset);
        editor.Undo();
        t.True("undo again: no preset", ids.All(id => library.Get(id)!.EqPreset is null));
        t.Equal("undo writes no files either", 0, writes);
        editor.Apply([ids[0]], new TagEdit { EqPreset = "Jazz" });
        library.Update([ids[0]], x => x.Rating = 80);
        editor.Undo();
        t.True("undoing a preset keeps a rating set since", library.Get(ids[0])!.EqPreset is null && library.Get(ids[0])!.Rating == 80);
        t.True("a preset alone is not empty", !new TagEdit { EqPreset = "Rock" }.IsEmpty);
        t.True("a preset alone changes no tags", !new TagEdit { EqPreset = "Rock" }.ChangesTags);
        t.True("a preset alone writes no files", !new TagEdit { EqPreset = "Rock" }.WritesFiles);

        // A tag edit made before a preset change doesn't bring an old preset back when it is undone later.
        editor.Apply([ids[1]], new TagEdit { Title = "b2" });
        t.Equal("a tag edit still writes its file", 1, writes);
        library.Update([ids[1]], x => x.EqPreset = "Rock");
        editor.Undo();
        t.True("undoing a tag edit leaves the preset alone", library.Get(ids[1])!.Title == "b" && library.Get(ids[1])!.EqPreset == "Rock");

        editor.Apply([ids[1]], new TagEdit { EqPreset = "Classical" });
        var copy = library.Get(ids[1])!.Clone();
        t.Equal("Clone keeps the preset", "Classical", copy.EqPreset);
    }

    /// <summary>A stereo float sine (both channels the same) at 44.1 kHz.</summary>
    private sealed class Sine(double frequency, float amplitude) : ISampleProvider
    {
        private long _frame;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            for (var i = 0; i < count / 2; i++, _frame++)
            {
                var v = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * _frame / 44100));
                buffer[offset + 2 * i] = v;
                buffer[offset + 2 * i + 1] = v;
            }
            return count;
        }
    }

    /// <summary>A stereo float signal at 44.1 kHz made by <paramref name="sample"/> (frame number → value).</summary>
    private sealed class Signal(Func<long, float> sample) : ISampleProvider
    {
        /// <summary>How many frames have been read so far.</summary>
        public long FramesRead { get; private set; }
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            for (var i = 0; i < count / 2; i++, FramesRead++)
            {
                var v = sample(FramesRead);
                buffer[offset + 2 * i] = v;
                buffer[offset + 2 * i + 1] = v;
            }
            return count;
        }
    }

    private static float SineAt(long frame, float amplitude = 0.25f) => (float)(amplitude * Math.Sin(2 * Math.PI * 1000 * frame / 44100));

    /// <summary>Reads <paramref name="ms"/> of sound in 10 ms buffers (as the output does) and returns the left channel.</summary>
    private static float[] Pull(ISampleProvider p, int ms)
    {
        var frames = 44100 * ms / 1000;
        var left = new float[frames];
        var buffer = new float[882];
        for (var done = 0; done < frames;)
        {
            p.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < 441 && done < frames; i++) left[done++] = buffer[2 * i];
        }
        return left;
    }

    private static double Peak(float[] s, int from, int to) { double m = 0; for (var i = from; i < to; i++) m = Math.Max(m, Math.Abs(s[i])); return m; }

    private static void Stage(Check t)
    {
        var boost1k = new EqualizerSettings(0, [0, 0, 0, 0, 0, 6, 0, 0, 0, 0]);

        // Off and all-zero settings leave every sample exactly as it was.
        var reference = Pull(new Sine(1000, 0.95f), 200);
        var off = new EqualizerSampleProvider(new Sine(1000, 0.95f), () => 1) { Plan = EqualizerPlan.Off };
        t.True("Off: samples untouched", Pull(off, 200).SequenceEqual(reference));
        var zero = new EqualizerSampleProvider(new Sine(1000, 0.95f), () => 1) { Plan = new EqualizerPlan(EqualizerSettings.Flat) };
        t.True("On with all zeros: samples untouched (no limiter either)", Pull(zero, 200).SequenceEqual(reference));

        // +6 dB at 1 kHz doubles a 1 kHz sine (from the first buffer: nothing has played yet, so no glide).
        var on = new EqualizerSampleProvider(new Sine(1000, 0.25f), () => 1) { Plan = new EqualizerPlan(boost1k) };
        var boosted = Pull(on, 300);
        t.True("+6 dB at 1 kHz: a 1 kHz sine comes out about twice as loud", Math.Abs(Peak(boosted, 8820, 13230) / 0.25 - 2.0) < 0.07,
            $"{Peak(boosted, 8820, 13230) / 0.25:0.000}×");

        // A change while playing glides over 50 ms (35 blocks of 64 frames = 2240 frames): the level rises in dB in a
        // straight line, so after 10 ms (~7 blocks) it is about +1.2 dB (0.25 → ~0.29), after 40 ms about +4.7 dB
        // (~0.43), and from ~51 ms on it is the full +6 dB (0.5).
        var glide = new EqualizerSampleProvider(new Sine(1000, 0.25f), () => 1) { Plan = new EqualizerPlan(EqualizerSettings.Flat) };
        Pull(glide, 100);
        glide.Plan = new EqualizerPlan(boost1k);
        var after = Pull(glide, 200);
        var early = Peak(after, 0, 441);
        t.True("a change glides: after 10 ms it is part-way (about +1.2 dB)", early is > 0.27 and < 0.33, $"{early:0.000}");
        var at40 = Peak(after, 1764, 1808);
        t.True("a change glides: after 40 ms it isn't there yet", at40 is > 0.38 and < 0.47, $"{at40:0.000}");
        var at50 = Peak(after, 2290, 2646);
        t.True("a change glides: from about 52 ms it is there (50 ms glide)", Math.Abs(at50 - 0.5) < 0.02, $"{at50:0.000}");

        // The limiter keeps a boosted full-scale sine under 1 and leaves quiet sound alone.
        var loud = new EqualizerSampleProvider(new Sine(1000, 1f), () => 1) { Plan = new EqualizerPlan(new EqualizerSettings(0, [0, 0, 0, 0, 0, 12, 0, 0, 0, 0])) };
        t.True("limiter: a +12 dB boost of a full-scale sine stays under 1.0", Peak(Pull(loud, 300), 0, 13230) < 1.0);
        t.Equal("limiter: −6 dBFS passes unchanged", 0.5f, SoftLimiter.Apply(0.5f));
        t.Equal("limiter: −1 dBFS passes unchanged", -0.89f, SoftLimiter.Apply(-0.89f));
        t.True("limiter: over full scale is rounded off under 1", SoftLimiter.Apply(3f) < 1f && SoftLimiter.Apply(3f) > 0.95f && SoftLimiter.Apply(-3f) > -1f);
        t.True("limiter: it only grows (no folding back)", SoftLimiter.Apply(1.2f) > SoftLimiter.Apply(1.1f));

        // Songs with their own setting: the stage follows the current song id. A reference sine is pulled in step with
        // the stage, so "untouched" can be checked sample for sample.
        long current = 1;
        var plan = new EqualizerPlan(EqualizerSettings.Flat, new Dictionary<long, EqualizerSettings> { [2] = boost1k });
        var songs = new EqualizerSampleProvider(new Sine(1000, 0.25f), () => current) { Plan = plan };
        var inStep = new Sine(1000, 0.25f);
        var first = Pull(songs, 100);
        t.True("song without its own preset: main setting (flat, untouched)", first.SequenceEqual(Pull(inStep, 100)));
        // The song change glides over 20 ms (14 blocks = 896 frames): in the first 5 ms it has barely begun, from
        // 25 ms (1100 frames, after the glide and the filter settling) it is the full +6 dB.
        current = 2;
        var second = Pull(songs, 100);
        Pull(inStep, 100);
        var start = Peak(second, 0, 220);
        t.True("next song with its own preset: the switch glides (first 5 ms still near the old level)", start < 0.35, $"{start:0.000}");
        var settled = Peak(second, 1100, 1550);
        t.True("next song with its own preset: there after the 20 ms glide", Math.Abs(settled - 0.5) < 0.02, $"{settled:0.000}");
        current = 3;
        Pull(songs, 50);
        Pull(inStep, 50);
        t.True("back to a song without one: exactly untouched again after the glide", Pull(songs, 50).SequenceEqual(Pull(inStep, 50)));

        // The per-song switch lands within one block of where the new song starts, even mid-buffer: the join is at
        // frame 300, inside the block of frames 256–319 (the stage asks after reading each block, then processes it), so
        // frames 0–255 are untouched and the glide begins with that block, at most 63 frames (1.4 ms) before the join.
        // Before, the whole 10 ms buffer was asked about at once and the switch came up to a buffer early.
        var joinSource = new Signal(f => SineAt(f));
        var join = new EqualizerSampleProvider(joinSource, () => joinSource.FramesRead > 300 ? 2 : 1) { Plan = plan };
        var joined = Pull(join, 50);
        var reference2 = Pull(new Sine(1000, 0.25f), 50);
        t.True("a song's own setting doesn't start before the join's block", joined.Take(256).SequenceEqual(reference2.Take(256)),
            $"first difference at frame {Enumerable.Range(0, 256).FirstOrDefault(i => joined[i] != reference2[i], -1)}");
        t.True("a song's own setting starts with the join's block", !joined.Skip(256).Take(64).SequenceEqual(reference2.Skip(256).Take(64)));
        t.True("a song's own setting is there 20 ms after the join", Math.Abs(Peak(joined, 1400, 1850) - 0.5) < 0.02, $"{Peak(joined, 1400, 1850):0.000}");

        Hygiene(t, boost1k);
    }

    /// <summary>Bad input samples and long silences don't break the filters.</summary>
    private static void Hygiene(Check t, EqualizerSettings boost1k)
    {
        // One not-a-number sample, then a sine: the output is finite from then on (the bad sample counts as 0).
        var poisoned = new Signal(f => f == 1000 ? float.NaN : SineAt(f));
        var stage = new EqualizerSampleProvider(poisoned, () => 1) { Plan = new EqualizerPlan(boost1k) };
        var outp = Pull(stage, 200);
        t.True("a not-a-number input sample: every output sample is finite", outp.All(float.IsFinite));
        t.True("a not-a-number input sample: the sound carries on boosted", Math.Abs(Peak(outp, 4410, 8820) - 0.5) < 0.02,
            $"{Peak(outp, 4410, 8820):0.000}");
        var inf = new Signal(f => f == 1000 ? float.PositiveInfinity : SineAt(f));
        t.True("an infinite input sample: every output sample is finite",
            Pull(new EqualizerSampleProvider(inf, () => 1) { Plan = new EqualizerPlan(boost1k) }, 200).All(float.IsFinite));

        // A boosted tone, then silence: the filters' tail dies away to exactly 0 (tiny values are flushed, never
        // denormal numbers ringing on for ever).
        var toneThenSilence = new Signal(f => f < 44100 / 2 ? SineAt(f) : 0f);
        var bass = new EqualizerSettings(0, [12, 12, 0, 0, 0, 6, 0, 0, 0, 0]);
        // (It reaches 0 after about 1.4 s of silence. Without the flush the 32 Hz filter's tail would still be about
        // 1e-35 after 2 s, which is a non-zero float, so this check fails without it.)
        var tail = Pull(new EqualizerSampleProvider(toneThenSilence, () => 1) { Plan = new EqualizerPlan(bass) }, 3000);
        t.True("silence after a boosted tone: exactly 0 after 2 s of silence", tail.Skip(44100 * 5 / 2).All(v => v == 0f),
            $"last non-zero at frame {Array.FindLastIndex(tail, v => v != 0f)}");
    }

    private static void Maths(Check t)
    {
        foreach (var rate in new[] { 44100, 48000, 96000 })
        {
            for (var b = 0; b < EqualizerSettings.BandCount; b++)
            {
                var f = EqualizerSettings.Frequencies[b];
                foreach (var gain in new[] { 12.0, -12.0 })
                {
                    var q = Biquad.Peak(f, gain, EqualizerSettings.Q, rate);
                    t.True($"{f} Hz at {gain:+0;-0} dB, {rate} Hz: centre gain", Math.Abs(q.MagnitudeDb(f, rate) - gain) < 0.2,
                        $"{q.MagnitudeDb(f, rate):0.00} dB");
                    var far = f * 8 < rate * 0.45 ? f * 8 : f / 8;
                    t.True($"{f} Hz at {gain:+0;-0} dB, {rate} Hz: 3 octaves away ≈ 0 dB", Math.Abs(q.MagnitudeDb(far, rate)) < 0.5,
                        $"{q.MagnitudeDb(far, rate):0.00} dB at {far} Hz");
                }
            }
        }
        var flat = Biquad.Peak(1000, 0, EqualizerSettings.Q, 44100);
        t.True("0 dB is the identity filter", flat.B0 == 1 && flat.B1 == flat.A1 && flat.B2 == flat.A2);
        var near = Biquad.Peak(16000, 12, EqualizerSettings.Q, 34000);   // 16 kHz is 0.47 × 34 kHz
        t.True("a band just under half the sample rate is moved down, not broken",
            Math.Abs(near.MagnitudeDb(34000 * 0.45, 34000) - 12) < 0.2, $"{near.MagnitudeDb(34000 * 0.45, 34000):0.00} dB");
        t.True("a band at half the sample rate is no filter", Biquad.Peak(16000, 12, EqualizerSettings.Q, 32000) == Biquad.Identity);

        // At 22.05 kHz output the 16 kHz band can't exist; it must not be moved onto the 8 kHz band and add to it.
        t.True("16 kHz band at 22.05 kHz output is no filter", Biquad.Peak(16000, 12, EqualizerSettings.Q, 22050) == Biquad.Identity);
        var allUp = EqualizerSettings.Frequencies.Sum(f => Biquad.Peak(f, 12, EqualizerSettings.Q, 22050).MagnitudeDb(10000, 22050));
        t.True("all bands +12 at 22.05 kHz: 10 kHz isn't boosted by two bands at once", allUp < 18, $"{allUp:0.00} dB");
    }

    private static void Presets(Check t)
    {
        var all = EqualizerPresets.BuiltIn;
        t.Equal("18 built-in presets", 18, all.Count);
        t.Equal("Flat is first", "Flat", all[0].Name);
        t.True("names are unique", all.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == all.Count);
        t.True("every preset has 10 bands within ±12 dB in 0.5 dB steps", all.All(p => p.Bands.Length == 10
            && p.Bands.All(b => Math.Abs(b) <= 12 && b * 2 == Math.Round(b * 2))));
        t.True("Flat is all zeros", all[0].ToSettings().IsFlat);
        var rock = EqualizerPresets.Find("rock", null)!;
        t.True("find is case-insensitive", rock.Name == "Rock");
        t.Equal("preamp rule: half the biggest boost, down, in 0.5 dB steps", -2.5, rock.Preamp);
        t.Equal("preamp rule: no boost = 0", 0.0, EqualizerPresets.Find("Bass Reducer", null)!.Preamp);
        t.Equal("a setting equal to a preset gets its name", "Rock", EqualizerPresets.NameFor(rock.ToSettings(), null));
        var changed = new EqualizerSettings(rock.Preamp, rock.Bands.Select((b, i) => i == 0 ? b + 0.5 : b).ToArray());
        t.True("a changed setting has no name (Custom)", EqualizerPresets.NameFor(changed, null) is null);
        var mine = new EqualizerPreset { Name = "Live Hall", Preamp = -1, Bands = [1, 1, 1, 1, 1, 1, 1, 1, 1, 2] };
        t.Equal("own presets are found by name", "Live Hall", EqualizerPresets.Find("live hall", [mine])!.Name);
        t.Equal("own presets are named too", "Live Hall", EqualizerPresets.NameFor(mine.ToSettings(), [mine]));
        t.True("built-in names are reserved", EqualizerPresets.IsBuiltIn("Pop") && !EqualizerPresets.IsBuiltIn("Live Hall"));

        var odd = new EqualizerSettings(40, [99, -99, double.NaN, 1.26, 0, 0, 0, 0, 0, 0]);
        t.True("settings are clamped and rounded to 0.5 dB", odd.Preamp == 12 && odd.Bands[0] == 12 && odd.Bands[1] == -12
            && odd.Bands[2] == 0 && odd.Bands[3] == 1.5);
        t.True("a wrong band count gives Flat", new EqualizerSettings(0, [1, 2, 3]).IsFlat);
        t.True("SameAs compares values", new EqualizerSettings(1, rock.Bands).SameAs(new EqualizerSettings(1, rock.Bands.ToArray())));

        var plan = new EqualizerPlan(EqualizerSettings.Flat, new Dictionary<long, EqualizerSettings> { [7] = rock.ToSettings() });
        t.True("plan: a song with its own setting gets it", plan.For(7)!.SameAs(rock.ToSettings()));
        t.True("plan: other songs get the main setting", plan.For(8)!.IsFlat);
        t.True("plan: Off gives nothing for any song", EqualizerPlan.Off.For(7) is null);
    }
}
