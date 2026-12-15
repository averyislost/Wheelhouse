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
/// `-- --cd-media &lt;ffmpeg.exe&gt;`: imports the practice CD (generated tones, made-up names and checksums) through its
/// page and the real ffmpeg encoder, in every kind of format, and reads the files back. No drive, no network; everything
/// is in a temp folder.
/// </summary>
internal static class CdMediaTests
{
    public static async Task<int> RunAsync(string ffmpeg)
    {
        var t = new Check();
        ffmpeg = Path.GetFullPath(ffmpeg);   // Windows can't start "tools/ffmpeg/ffmpeg.exe" as typed
        if (!File.Exists(ffmpeg))
        {
            t.True("cd media: ffmpeg found", false, ffmpeg);
            return t.Summary();
        }
        await ImportAsync(t, ffmpeg, new RipFormat(RipCodec.Alac, 256), AudioFormat.Alac, ".m4a");
        await ImportAsync(t, ffmpeg, new RipFormat(RipCodec.Aac, 256), AudioFormat.Aac, ".m4a");
        await ImportAsync(t, ffmpeg, new RipFormat(RipCodec.Mp3, 320), AudioFormat.Mp3, ".mp3");
        return t.Summary();
    }

    private static async Task ImportAsync(Check t, string ffmpeg, RipFormat format, AudioFormat expected, string extension)
    {
        var name = CdPageViewModel.AllFormats.First(f => f.Format.Codec == format.Codec && (format.Codec == RipCodec.Alac || f.Format.Bitrate == format.Bitrate)).Label;
        Console.WriteLine($"Practice CD as {name}:");
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-cdmedia-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var music = Directory.CreateDirectory(Path.Combine(root, "Music")).FullName;
            var work = Directory.CreateDirectory(Path.Combine(root, "Work")).FullName;
            using var library = new MusicLibrary(null);
            var settings = new AppSettings();
            var errors = new List<string>();
            using var services = new PracticeCd(TimeSpan.Zero, TimeSpan.Zero).Services(library, null, new FfmpegRipEncoder(ffmpeg), settings, () => { },
                new FakeUi(), music, work, (what, e) => { lock (errors) errors.Add($"{what}: {e}"); });
            using var page = new CdPageViewModel(new CdSeen(PracticeCd.Root, PracticeCd.Toc), services);
            await page.LoadAsync();
            await page.WhenIdleAsync();
            t.True($"{name}: several releases to choose from", page.ShowReleases && page.Releases.Count >= 2);
            page.SelectedFormat = page.Formats.First(f => f.Label == name);
            var release = page.SelectedRelease!;
            page.ImportCommand.Execute(null);
            await page.WhenIdleAsync();

            t.True($"{name}: nothing unforeseen", errors.Count == 0, string.Join("; ", errors));
            t.Equal($"{name}: 5 songs imported", 5, library.Snapshot().Count);
            t.Equal($"{name}: the result says so", true, page.ResultText?.StartsWith("5 songs imported.", StringComparison.Ordinal) == true && !page.ResultIsProblem);
            t.Equal($"{name}: the statuses are a mix",
                "Accurate (confidence 12) | Accurate (confidence 19) | Fixed (re-read) | Couldn't read cleanly (1 bad sector) | Not in AccurateRip",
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
                var slack = format.Codec == RipCodec.Alac ? 0.02 : 0.12;
                t.True($"{name}: song {song.Number} lasts {seconds:0.0} s", Math.Abs(read.DurationMs / 1000.0 - seconds) <= slack, $"{read.DurationMs} ms");
                t.True($"{name}: song {song.Number} is a {extension} of that format", Path.GetExtension(track.Path) == extension && read.Format == expected && read.SampleRate == 44100,
                    $"{Path.GetFileName(track.Path)} {read.Format} {read.SampleRate}");
                t.Equal($"{name}: song {song.Number} is tagged",
                    (song.Title, song.Artist, release.Album, release.AlbumArtist, release.Year, release.Genre, song.Number, 5),
                    (read.Title, read.Artist, read.Album, read.AlbumArtist, read.Year, read.Genre, read.TrackNumber, read.TrackCount));
                using var file = TagLib.File.Create(track.Path);
                var cover = file.Tag.Pictures.Length == 1 ? file.Tag.Pictures[0].Data.Data : [];
                t.True($"{name}: song {song.Number} has the cover", cover.SequenceEqual(page.Cover!), $"{file.Tag.Pictures.Length} pictures, {cover.Length} bytes");
                if (format.Codec == RipCodec.Alac) t.Equal($"{name}: song {song.Number} is 16-bit", 16, read.BitsPerSample);
                else t.True($"{name}: song {song.Number} is about {format.Bitrate} kbps", read.Bitrate >= format.Bitrate * 0.5 && read.Bitrate <= format.Bitrate * 1.1, $"{read.Bitrate} kbps");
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
