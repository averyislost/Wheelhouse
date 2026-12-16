using System.Diagnostics;
using System.Runtime.InteropServices;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.SelfTest;

/// <summary>
/// `-- --ffmpeg-compare &lt;small.exe&gt; &lt;full.exe&gt; &lt;media folder&gt;`: converts every test song with Wheelhouse's own small
/// ffmpeg and with a full one (gyan.dev's), in every format the app offers, and checks that the results are the same: the sound, the
/// gapless values, the tags and the cover. The media folder is only read; everything made goes into a temp folder.
/// </summary>
internal static class FfmpegCompare
{
    private const double MaxDifferenceDb = -40;

    public static int Run(string small, string full, string media)
    {
        var t = new Check();
        small = Path.GetFullPath(small);
        full = Path.GetFullPath(full);
        foreach (var exe in new[] { small, full })
            if (!File.Exists(exe)) t.True("ffmpeg compare: ffmpeg found", false, exe);
        if (!Directory.Exists(media)) t.True("ffmpeg compare: media folder found", false, media);
        if (!File.Exists(small) || !File.Exists(full) || !Directory.Exists(media)) return t.Summary();

        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-ffcompare-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var made = MakeExtraSources(t, full, Directory.CreateDirectory(Path.Combine(root, "sources")).FullName);
            var rows = new List<string>();
            var files = Directory.GetFiles(media, "*", SearchOption.AllDirectories)
                .Where(f => TagReader.FormatFromExtension(f) != AudioFormat.Unknown)
                .Order(StringComparer.OrdinalIgnoreCase).Concat(made).ToList();
            var songs = files.Select(TagReader.Read).Where(s => !s.ReadFailed && s.SampleRate > 0).ToList();
            foreach (var format in new[] { AudioFormat.Flac, AudioFormat.Alac, AudioFormat.Mp3, AudioFormat.Aac, AudioFormat.Ogg, AudioFormat.Opus,
                AudioFormat.Wma, AudioFormat.Wav, AudioFormat.Aiff })
                t.True($"ffmpeg compare: there is a {format} source", songs.Any(s => s.Format == format));

            var n = 0;
            foreach (var song in songs)
            {
                // "Shrink larger" is on, so MP3 and AAC sources are converted too. The same plan is only run once.
                var plans = IpodFormatChoices.Offered.Select(c => FormatInfo.PlanForIpod(song, c, shrinkLossy: true))
                    .Where(FormatInfo.NeedsConversion).DistinctBy(p => (p.Action, p.TargetBitrate));
                foreach (var plan in plans)
                {
                    var name = $"{Path.GetFileName(song.Path)} → {plan.Action} {plan.TargetBitrate}";
                    string Output(string build) => Path.Combine(root, $"{n:000}-{build}{FormatInfo.OutputExtension(plan)}");
                    var a = new FfmpegConverter(small).Convert(song, plan, Output("small"), CancellationToken.None);
                    var b = new FfmpegConverter(full).Convert(song, plan, Output("full"), CancellationToken.None);
                    n++;
                    t.True($"{name}: the small build converts it", a.Ok, a.Error);
                    t.True($"{name}: the full build converts it", b.Ok, b.Error);
                    if (a.Audio is not { } x || b.Audio is not { } y) continue;
                    t.Equal($"{name}: gapless values", (y.Pregap, y.SampleCount, y.Postgap), (x.Pregap, x.SampleCount, x.Postgap));
                    var lossless = plan.Action is IpodAction.ToAlac or IpodAction.ToAlacDownsampled or IpodAction.Rewrap;
                    rows.Add(Compare(t, name, full, x.Path, y.Path, lossless));
                }
            }

            // CD imports: the same WAVs through RipArguments, in every import format.
            var formats = new[] { new RipFormat(RipCodec.Alac), new RipFormat(RipCodec.Flac) }
                .Concat(RipFormat.Bitrates.SelectMany(k => new[] { new RipFormat(RipCodec.Aac, k), new RipFormat(RipCodec.Mp3, k) })).ToList();
            foreach (var wav in songs.Where(s => s is { Format: AudioFormat.Wav, SampleRate: 44100, BitsPerSample: 16, Channels: 2 }))
                foreach (var format in formats)
                {
                    var name = $"CD import: {Path.GetFileName(wav.Path)} → {format.Codec} {format.Bitrate}";
                    string Output(string build) => Path.Combine(root, $"{n:000}-{build}{format.Extension}");
                    var (x, y) = (Output("small"), Output("full"));
                    n++;
                    var a = Start(small, RipArguments.For(format, wav.Path, x), out _);
                    var b = Start(full, RipArguments.For(format, wav.Path, y), out _);
                    t.True($"{name}: both builds convert it", a && b, $"small {a}, full {b}");
                    if (!a || !b) continue;
                    var kind = TagReader.Read(x).Format;
                    t.Equal($"{name}: gapless values", FfmpegConverter.Gapless(y, kind, IpodAction.Copy), FfmpegConverter.Gapless(x, kind, IpodAction.Copy));
                    rows.Add(Compare(t, name, full, x, y, format.IsLossless));
                }

            // Made sources TagLib# can't read (AIFC, Speex): the app has no details to plan with, but ffmpeg must still decode them.
            foreach (var path in made.Where(f => songs.All(s => s.Path != f)))
            {
                var name = $"decoding: {Path.GetFileName(path)} → Alac";
                var (x, y) = (Path.Combine(root, $"{n:000}-small.m4a"), Path.Combine(root, $"{n:000}-full.m4a"));
                n++;
                var a = Start(small, RipArguments.For(new RipFormat(RipCodec.Alac), path, x), out _);
                var b = Start(full, RipArguments.For(new RipFormat(RipCodec.Alac), path, y), out _);
                t.True($"{name}: both builds convert it", a && b, $"small {a}, full {b}");
                if (a && b) rows.Add(Compare(t, name, full, x, y, lossless: true));
            }

            Console.WriteLine();
            Console.WriteLine($"{"Conversion",-62} {"Sound",-22} {"small bytes",12} {"full bytes",12}");
            foreach (var row in rows) Console.WriteLine(row);
            t.True("ffmpeg compare: something was compared", rows.Count > 0);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return t.Summary();
    }

    /// <summary>Kinds of source the test media doesn't have: noise (hard to encode, unlike tones) in other sample formats,
    /// 5.1 sound, and a JPEG cover. Made with the full build: the small one can't generate sound or write WAV.</summary>
    private static List<string> MakeExtraSources(Check t, string full, string folder)
    {
        var made = new List<string>();
        void Make(string file, int rate, int channels, params string[] codec)
        {
            var path = Path.Combine(folder, file);
            string[] args = ["-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $"anoisesrc=d=3:c=pink:a=0.3:r={rate}:s=1",
                .. codec.Contains("-c:v") ? new[] { "-f", "lavfi", "-i", "testsrc=s=300x300:d=0.04", "-map", "0:a", "-map", "1:v", "-disposition:v", "attached_pic" } : [],
                "-ac", channels.ToString(), "-metadata", "title=Noise", "-metadata", "artist=Compare", "-metadata", "album=Extra", .. codec, path];
            var ok = Start(full, args, out _);
            t.True($"ffmpeg compare: {file} made", ok && File.Exists(path));
            if (ok) made.Add(path);
        }
        Make("cd.wav", 44100, 2, "-c:a", "pcm_s16le");
        Make("wav24.wav", 96000, 2, "-c:a", "pcm_s24le");
        Make("wav32.wav", 44100, 2, "-c:a", "pcm_s32le");
        Make("float.wav", 48000, 2, "-c:a", "pcm_f32le");
        Make("wav8.wav", 44100, 2, "-c:a", "pcm_u8");
        Make("aiff16.aiff", 44100, 2, "-c:a", "pcm_s16be");
        Make("aiff24.aiff", 96000, 2, "-c:a", "pcm_s24be");
        Make("aiff32.aiff", 44100, 2, "-c:a", "pcm_s32be");
        Make("surround.flac", 48000, 6, "-c:a", "flac");
        Make("mono.flac", 44100, 1, "-c:a", "flac");
        // Every kind of cover the app may meet: one the small build can't size is dropped, and only a source like this shows it.
        foreach (var (kind, args) in new (string, string[])[] { ("mjpeg", ["-pix_fmt", "yuvj420p"]), ("png", []), ("bmp", []), ("libwebp", []), ("tiff", []) })
        {
            Make($"{kind} cover.flac", 44100, 2, ["-c:a", "flac", "-c:v", kind, .. args]);
            t.True($"ffmpeg compare: {kind} cover.flac has a cover", made.Count > 0 && Cover(made[^1]).Length > 0);
        }
        Make("gif cover.mp3", 44100, 2, "-c:a", "libmp3lame", "-b:a", "320k", "-c:v", "gif");   // FLAC files can't have a GIF
        t.True("ffmpeg compare: gif cover.mp3 has a cover", Cover(made[^1]).Length > 0);
        Make("aiff8.aiff", 44100, 2, "-c:a", "pcm_s8");
        Make("aiff float.aiff", 44100, 2, "-c:a", "pcm_f32be");
        Make("aiff double.aiff", 44100, 2, "-c:a", "pcm_f64be");
        Make("aiff ima4.aiff", 44100, 2, "-c:a", "adpcm_ima_qt");
        Make("wav double.wav", 44100, 2, "-c:a", "pcm_f64le");
        Make("wav alaw.wav", 44100, 2, "-c:a", "pcm_alaw");
        Make("wav mulaw.wav", 44100, 2, "-c:a", "pcm_mulaw");
        Make("wav adpcm ms.wav", 44100, 2, "-c:a", "adpcm_ms");
        Make("wav adpcm ima.wav", 44100, 2, "-c:a", "adpcm_ima_wav");
        Make("layer 2.mp3", 44100, 2, "-c:a", "mp2", "-b:a", "384k", "-f", "mp2");
        Make("speex.ogg", 32000, 2, "-c:a", "libspeex");
        Make("alac24.m4a", 96000, 2, "-c:a", "alac", "-sample_fmt", "s32p");
        Make("wma1.wma", 44100, 2, "-c:a", "wmav1", "-b:a", "128k");
        return made;
    }

    /// <summary>Compares sound, tags and cover; returns the table row.</summary>
    private static string Compare(Check t, string name, string full, string small, string other, bool lossless)
    {
        string sound;
        if (lossless)
        {
            // 32-bit samples hold every lossless format here exactly. Rewrapped AAC decodes the same way both times too.
            var (a, b) = (Decode(full, small, "s32le"), Decode(full, other, "s32le"));
            var same = a.Length > 0 && a.AsSpan().SequenceEqual(b);
            t.True($"{name}: exactly the same sound", same, $"{a.Length} and {b.Length} bytes");
            sound = same ? "identical" : "DIFFERENT";
        }
        else
        {
            var (a, b) = (Decode(full, small, "f32le"), Decode(full, other, "f32le"));
            var info = TagReader.Read(small);
            var frame = (info.Format == AudioFormat.Mp3 ? 1152 : 1024) * Math.Max(1, info.Channels);
            var x = MemoryMarshal.Cast<byte, float>(a);
            var y = MemoryMarshal.Cast<byte, float>(b);
            t.True($"{name}: the same length (± 1 frame)", x.Length > 0 && Math.Abs(x.Length - y.Length) <= frame, $"{x.Length} and {y.Length} samples");
            double difference = 0, signal = 0;
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                var d = (double)x[i] - y[i];
                difference += d * d;
                signal += (double)y[i] * y[i];
            }
            // How loud the difference is, compared with the song itself.
            var db = difference == 0 ? double.NegativeInfinity : 10 * Math.Log10(difference / signal);
            t.True($"{name}: the same sound (difference under {MaxDifferenceDb} dB)", signal > 0 && db < MaxDifferenceDb, $"{db:0.0} dB");
            sound = difference == 0 ? "identical" : $"difference {db:0.0} dB";
        }
        t.Equal($"{name}: tags", Tags(other), Tags(small));
        var (p, q) = (Cover(small), Cover(other));
        t.True($"{name}: cover", p.AsSpan().SequenceEqual(q), $"{p.Length} and {q.Length} bytes");
        return $"{name,-62} {sound,-22} {new FileInfo(small).Length,12:N0} {new FileInfo(other).Length,12:N0}";
    }

    private static string Tags(string path)
    {
        using var f = TagLib.File.Create(path);
        var g = f.Tag;
        return string.Join(" | ", g.Title, g.JoinedPerformers, g.JoinedAlbumArtists, g.Album, g.JoinedGenres, g.Year, g.Track, g.TrackCount, g.Disc, g.DiscCount);
    }

    private static byte[] Cover(string path)
    {
        using var f = TagLib.File.Create(path);
        return f.Tag.Pictures.Length == 0 ? [] : f.Tag.Pictures[0].Data.Data;
    }

    private static byte[] Decode(string ffmpeg, string path, string format) =>
        Start(ffmpeg, ["-hide_banner", "-nostdin", "-loglevel", "error", "-i", path, "-map", "0:a:0", "-f", format, "-"], out var samples) ? samples : [];

    /// <summary>Runs ffmpeg (arguments one by one, no shell); true when it worked. What it wrote to its output is in <paramref name="output"/>.</summary>
    private static bool Start(string ffmpeg, IReadOnlyList<string> arguments, out byte[] output)
    {
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var all = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(all);
        process.WaitForExit();
        output = all.ToArray();
        if (process.ExitCode != 0) Console.WriteLine($"   {Path.GetFileName(ffmpeg)} failed: {errors.Result.Trim()}");
        return process.ExitCode == 0;
    }
}
