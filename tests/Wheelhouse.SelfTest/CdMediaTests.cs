using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>
/// `-- --cd-media &lt;ffmpeg.exe&gt; [full ffmpeg.exe]`: imports the practice CD (generated tones, made-up names and checksums) through its
/// page and the real ffmpeg encoder, in every kind of format, and reads the files back. No drive, no network; everything
/// is in a temp folder.
/// </summary>
internal static class CdMediaTests
{
    public static async Task<int> RunAsync(string ffmpeg, string decoder)
    {
        var t = new Check();
        ffmpeg = Path.GetFullPath(ffmpeg);   // Windows can't start "tools/ffmpeg/ffmpeg.exe" as typed
        decoder = Path.GetFullPath(decoder); // reads the samples back (a full build: the small one can't write them)
        if (!File.Exists(ffmpeg) || !File.Exists(decoder))
        {
            t.True("cd media: ffmpeg found", false, File.Exists(ffmpeg) ? decoder : ffmpeg);
            return t.Summary();
        }
        await ImportAsync(t, ffmpeg, decoder, new RipFormat(RipCodec.Alac), AudioFormat.Alac, ".m4a", RipFolderLayout.ArtistAlbum, false, @"The Sine Waves\Five Quiet Tones");
        await ImportAsync(t, ffmpeg, decoder, new RipFormat(RipCodec.Flac), AudioFormat.Flac, ".flac", RipFolderLayout.ArtistDashAlbum, false, "The Sine Waves - Five Quiet Tones");
        await ImportAsync(t, ffmpeg, decoder, new RipFormat(RipCodec.Aac, 256), AudioFormat.Aac, ".m4a", RipFolderLayout.ArtistYearAlbum, true, @"Compilations\1998 - Five Quiet Tones");
        await ImportAsync(t, ffmpeg, decoder, new RipFormat(RipCodec.Mp3, 320), AudioFormat.Mp3, ".mp3", RipFolderLayout.Album, true, "Five Quiet Tones");
        return t.Summary();
    }

    /// <summary>The real encoder, keeping the samples that were ripped for each song.</summary>
    private sealed class KeepingEncoder(IRipEncoder real) : IRipEncoder
    {
        public readonly Dictionary<int, byte[]> Ripped = new();
        private byte[] _last = [];

        public void Encode(string wavPath, string outputPath, RipFormat format, CancellationToken ct)
        {
            _last = File.ReadAllBytes(wavPath)[WavFile.HeaderBytes..];
            real.Encode(wavPath, outputPath, format, ct);
        }

        public void Tag(string path, ImportTags tags)
        {
            Ripped[tags.TrackNumber] = _last;
            real.Tag(path, tags);
        }
    }

    /// <summary>The file's samples as ffmpeg decodes them, as 16-bit stereo.</summary>
    private static byte[] Decode(string ffmpeg, string path)
    {
        var start = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", path, "-map", "0:a:0", "-f", "s16le", "-" }) start.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(start)!;
        using var all = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(all);
        process.WaitForExit();
        return all.ToArray();
    }

    /// <summary>Every MusicBrainz id, written to a copy of an imported file and read back.</summary>
    private static void CheckIds(Check t, string name, string file, string copy)
    {
        File.Copy(file, copy);
        string[] ids = [.. Enumerable.Range(1, 5).Select(n => $"00000000-0000-4000-8000-00000000000{n}"), "practice.disc.id-"];
        TagWriter.WriteImported(copy, new ImportTags("T", "A", "AA", "Al", 2, 9, 1, 2, 2001, "G", false, null, ids[0], ids[1], ids[2], ids[3], ids[4], ids[5]));
        using (var f = TagLib.File.Create(copy))
            t.Equal($"{name}: the MusicBrainz ids are read back", string.Join(" ", ids),
                string.Join(" ", f.Tag.MusicBrainzReleaseId, f.Tag.MusicBrainzReleaseGroupId, f.Tag.MusicBrainzReleaseArtistId, f.Tag.MusicBrainzArtistId, f.Tag.MusicBrainzTrackId, f.Tag.MusicBrainzDiscId));
        File.Delete(copy);
    }

    private static async Task ImportAsync(Check t, string ffmpeg, string decoder, RipFormat format, AudioFormat expected, string extension, RipFolderLayout layout, bool compilation, string folder)
    {
        var name = CdPageViewModel.AllFormats.First(f => f.Format == format).Label;
        Console.WriteLine($"Practice CD as {name}:");
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-cdmedia-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var music = Directory.CreateDirectory(Path.Combine(root, "Music")).FullName;
            var work = Directory.CreateDirectory(Path.Combine(root, "Work")).FullName;
            using var library = new MusicLibrary(null);
            var settings = new AppSettings();
            var errors = new List<string>();
            var encoder = new KeepingEncoder(new FfmpegRipEncoder(ffmpeg));
            using var services = new PracticeCd(TimeSpan.Zero, TimeSpan.Zero).Services(library, null, encoder, settings, () => { },
                new FakeUi(), music, work, (what, e) => { lock (errors) errors.Add($"{what}: {e}"); });
            using var page = new CdPageViewModel(new CdSeen(PracticeCd.Root, PracticeCd.Toc), services);
            await page.LoadAsync();
            await page.WhenIdleAsync();
            t.True($"{name}: several releases to choose from", page.ShowReleases && page.Releases.Count >= 2);
            page.SelectedFormat = page.Formats.First(f => f.Label == name);
            page.SelectedFolderLayout = page.FolderLayouts.First(l => l.Layout == layout);
            page.Compilation = compilation;
            var release = page.SelectedRelease!;
            var example = page.ExamplePath;
            t.Equal($"{name}: the example path", folder + @"\01 Morning C" + extension, example);
            page.ImportCommand.Execute(null);
            await page.WhenIdleAsync();

            t.True($"{name}: nothing unforeseen", errors.Count == 0, string.Join("; ", errors));
            t.Equal($"{name}: 5 songs imported", 5, library.Snapshot().Count);
            t.Equal($"{name}: the result says so", true, page.ResultText?.StartsWith("5 songs imported.", StringComparison.Ordinal) == true && !page.ResultIsProblem);
            t.Equal($"{name}: the statuses are a mix",
                "Accurate (confidence 12) | Accurate (confidence 12) | Fixed (re-read) | Couldn't read cleanly (1 bad sector) | Not in CUETools Database",
                string.Join(" | ", page.Songs.Select(s => s.StatusText)));
            t.Equal($"{name}: the drive's offset was found and saved", PracticeCd.DriveOffset, settings.DriveOffsets?.Values.SingleOrDefault());

            foreach (var song in page.Songs)
            {
                var track = library.Snapshot().FirstOrDefault(x => x.TrackNumber == song.Number);
                if (track is null)
                {
                    t.True($"{name}: song {song.Number} is in the library", false);
                    continue;
                }
                var read = TagReader.Read(track.Path);
                var seconds = PracticeCd.Toc.LengthSectors(song.Number) / 75.0;
                // MP3 and AAC add up to a few frames of silence, and an MP3's length is in whole frames.
                var slack = format.IsLossless ? 0.02 : 0.12;
                t.True($"{name}: song {song.Number} lasts {seconds:0.0} s", Math.Abs(read.DurationMs / 1000.0 - seconds) <= slack, $"{read.DurationMs} ms");
                t.True($"{name}: song {song.Number} is a {extension} of that format", Path.GetExtension(track.Path) == extension && read.Format == expected && read.SampleRate == 44100,
                    $"{Path.GetFileName(track.Path)} {read.Format} {read.SampleRate}");
                t.Equal($"{name}: song {song.Number} is tagged",
                    (song.Title, song.Artist, release.Album, release.AlbumArtist, release.Year, release.Genre, song.Number, (5, compilation)),
                    (read.Title, read.Artist, read.Album, read.AlbumArtist, read.Year, read.Genre, read.TrackNumber, (read.TrackCount, read.Compilation)));
                t.Equal($"{name}: song {song.Number} is in the chosen folder", Path.Combine(music, folder), Path.GetDirectoryName(track.Path));
                using var file = TagLib.File.Create(track.Path);
                var cover = file.Tag.Pictures.Length == 1 ? file.Tag.Pictures[0].Data.Data : [];
                t.True($"{name}: song {song.Number} has the cover", cover.SequenceEqual(page.Cover!), $"{file.Tag.Pictures.Length} pictures, {cover.Length} bytes");
                t.Equal($"{name}: song {song.Number} has the MusicBrainz release id", release.ReleaseId, file.Tag.MusicBrainzReleaseId);
                if (format.IsLossless)
                {
                    t.Equal($"{name}: song {song.Number} is 16-bit", 16, read.BitsPerSample);
                    t.True($"{name}: song {song.Number} decodes to exactly the ripped samples", encoder.Ripped.TryGetValue(song.Number, out var ripped)
                        && ripped.Length == PracticeCd.Toc.LengthSectors(song.Number) * CdAudio.SectorBytes && ripped.AsSpan().SequenceEqual(Decode(decoder, track.Path)));
                }
                else t.True($"{name}: song {song.Number} is about {format.Bitrate} kbps", read.Bitrate >= format.Bitrate * 0.5 && read.Bitrate <= format.Bitrate * 1.1, $"{read.Bitrate} kbps");
                if (extension == ".m4a")
                {
                    using var bytes = File.OpenRead(track.Path);
                    var head = new byte[12];
                    bytes.ReadExactly(head);
                    t.Equal($"{name}: song {song.Number} is marked as a music file", "ftypM4A ", System.Text.Encoding.ASCII.GetString(head, 4, 8));
                    var samples = (ulong)(PracticeCd.Toc.LengthSectors(song.Number) * CdAudio.SamplesPerSector);
                    var (gapless, _) = Mp4AudioInfo.ReadDetailed(track.Path);
                    t.Equal($"{name}: song {song.Number}'s sample count and encoder delay", (samples, format.IsLossless ? 0u : 1024u), (gapless.SampleCount, gapless.Pregap));
                }
                // What File Explorer shows comes from Windows' own readers, not from TagLib.
                if (OperatingSystem.IsWindows())
                {
                    var seen = WindowsProperties.Read(track.Path);
                    t.True($"{name}: File Explorer sees song {song.Number}'s title, artist, album and length",
                        (seen.Title, seen.Artist, seen.Album) == (song.Title, song.Artist, release.Album) && Math.Abs(seen.Seconds - seconds) <= 0.2, seen.ToString());
                }
            }
            t.True($"{name}: the example is where song 1 went", example is not null && File.Exists(Path.Combine(music, example)), example);
            CheckIds(t, name, Path.Combine(music, example!), Path.Combine(root, "ids" + extension));
            if (format.Codec == RipCodec.Flac)
            {
                // On the iPod it becomes ALAC, as any FLAC in the library.
                var song = library.Snapshot().First(x => x.TrackNumber == 1);
                var plan = Wheelhouse.Core.Formats.FormatInfo.PlanForIpod(song);
                var converted = Path.Combine(root, "ipod.m4a");
                var result = new FfmpegConverter(ffmpeg).Convert(song, plan, converted, CancellationToken.None);
                t.True($"{name}: an iPod sync converts it to 16-bit ALAC", plan.Action == Wheelhouse.Core.Formats.IpodAction.ToAlac && result.Audio is { Format: AudioFormat.Alac, BitsPerSample: 16, SampleRate: 44100 }, result.Error);
                t.True($"{name}: … with the same samples", File.Exists(converted) && Decode(decoder, converted).AsSpan().SequenceEqual(encoder.Ripped[1]));
            }
            t.Equal($"{name}: no other file is left in the music folder", 5, Directory.GetFiles(music, "*", SearchOption.AllDirectories).Length);
            t.Equal($"{name}: no work file is left", 0, Directory.GetFileSystemEntries(work).Length);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
