using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The Phase C/D test-album command, run against a fake iPod folder with made-up MP3s (no ffmpeg needed).</summary>
public static class IpodTestAlbumTests
{
    private const string Guid16 = "0123456789ABCDEF";   // the fixtures' made-up GUID

    /// <summary>A silent MPEG-1 Layer III file (128 kbps, 44.1 kHz, stereo): all-zero frames decode as silence.</summary>
    public static void WriteSilentMp3(string path, int frames, string title, string album, int trackNumber, int trackCount = 2)
    {
        const int frameSize = 417;   // 144 × 128000 / 44100
        var data = new byte[frames * frameSize];
        for (var f = 0; f < frames; f++)
        {
            data[f * frameSize] = 0xFF; data[f * frameSize + 1] = 0xFB; data[f * frameSize + 2] = 0x90; data[f * frameSize + 3] = 0x00;
        }
        File.WriteAllBytes(path, data);
        TagWriter.Write(new Track
        {
            Path = path, Title = title, Artist = "Wheelhouse", AlbumArtist = "Wheelhouse", Album = album, Genre = "Test", Year = 2026,
            TrackNumber = trackNumber, TrackCount = trackCount,
        });
    }

    public static void Run(Check t, string fixtures)
    {
        Console.WriteLine("iPod test-album command (fake iPod):");
        var signed = File.ReadAllBytes(Path.Combine(fixtures, "mm-style.remove-3.itdb"));   // signed, 11 songs
        var playCounts = File.ReadAllBytes(Path.Combine(fixtures, "play-counts.bin"));
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-testalbum-" + Guid.NewGuid().ToString("N")[..8]);
        var log = new List<string>();
        void Log(string s) => log.Add(s);
        try
        {
            var ipod = Path.Combine(work, "iPod");
            var itunes = Directory.CreateDirectory(Path.Combine(ipod, "iPod_Control", "iTunes")).FullName;
            for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(ipod, "iPod_Control", "Music", $"F{f:00}"));
            for (var i = 1; i <= 12; i++)
                File.WriteAllText(Path.Combine(ipod, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"), $"song {i}");
            var db = Path.Combine(itunes, "iTunesDB");
            File.WriteAllBytes(db, signed);
            File.WriteAllBytes(Path.Combine(itunes, "Play Counts"), playCounts);
            var backups = Path.Combine(work, "Backups");

            var album = Directory.CreateDirectory(Path.Combine(work, "album")).FullName;
            WriteSilentMp3(Path.Combine(album, "01 Tone.mp3"), 120, "Tone One", "Wheelhouse Test Album", 1);
            WriteSilentMp3(Path.Combine(album, "02 Tone.mp3"), 80, "Tone Two", "Wheelhouse Test Album", 2);
            var other = Directory.CreateDirectory(Path.Combine(work, "other")).FullName;
            WriteSilentMp3(Path.Combine(other, "01.mp3"), 40, "Real Song", "My Real Album", 1);
            var flac = Directory.CreateDirectory(Path.Combine(work, "flac")).FullName;
            File.WriteAllBytes(Path.Combine(flac, "01.flac"), new byte[100]);

            var read = TagReader.Read(Path.Combine(album, "01 Tone.mp3"));
            t.True("made-up MP3 reads as MP3 with length and sample rate", read.Format == AudioFormat.Mp3 && read.DurationMs > 3000 && read.SampleRate == 44100,
                $"{read.Format} {read.DurationMs} ms {read.SampleRate} Hz");
            t.True("mapper accepts it", IpodTrackMapper.WhyNotCopyable(read) is null, IpodTrackMapper.WhyNotCopyable(read));

            string[] serials = [Guid16];
            t.True("album not named \"Wheelhouse Test\" is refused", !IpodTestAlbum.Add(ipod, other, true, Log, backups, serials));
            t.True("files needing conversion are refused", !IpodTestAlbum.Add(ipod, flac, true, Log, backups, serials));
            t.True("dry run succeeds", IpodTestAlbum.Add(ipod, album, false, Log, backups, serials));
            t.True("dry run wrote nothing (database, Play Counts, no backup)",
                File.ReadAllBytes(db).AsSpan().SequenceEqual(signed) && File.Exists(Path.Combine(itunes, "Play Counts")) && !Directory.Exists(backups));
            t.True("wrong GUID: refused", !IpodTestAlbum.Add(ipod, album, true, Log, backups, ["FEDCBA9876543210"])
                && File.ReadAllBytes(db).AsSpan().SequenceEqual(signed));

            t.True("add with --yes succeeds", IpodTestAlbum.Add(ipod, album, true, Log, backups, serials), string.Join(" | ", log.TakeLast(3)));
            var after = ITunesDbReader.ReadFile(db);
            t.Equal("iPod has 13 songs", 13, after.Tracks.Count);
            t.True("new database is signed for this iPod", Hash58.Verify(File.ReadAllBytes(db), Hash58.ParseGuid(Guid16)));
            var added = after.Tracks.Where(x => x.Album == "Wheelhouse Test Album").ToList();
            t.True("both songs on the iPod with their files", added.Count == 2
                && added.All(x => File.Exists(IpodDevice.LocationToPath(ipod, x.Location!))));
            t.True("backup was made first, with the original database",
                Directory.GetDirectories(backups).Single() is { } b
                && File.ReadAllBytes(Path.Combine(b, "iPod_Control", "iTunes", "iTunesDB")).AsSpan().SequenceEqual(signed));
            t.True("Play Counts merged and kept as .bak", !File.Exists(Path.Combine(itunes, "Play Counts")) && File.Exists(Path.Combine(itunes, "Play Counts.bak")));
            t.True("adding it again is refused", !IpodTestAlbum.Add(ipod, album, true, Log, backups, serials));

            t.True("removing a non-test album is refused", !IpodTestAlbum.Remove(ipod, "Alpha Album", true, Log, backups, serials));
            t.True("remove with --yes succeeds", IpodTestAlbum.Remove(ipod, "Wheelhouse Test Album", true, Log, backups, serials));
            var removed = ITunesDbReader.ReadFile(db);
            t.True("back to 11 songs, test files gone", removed.Tracks.Count == 11
                && added.All(x => !File.Exists(IpodDevice.LocationToPath(ipod, x.Location!))));
            t.True("other songs' files untouched", Enumerable.Range(1, 12).Where(i => i != 3)
                .All(i => File.Exists(Path.Combine(ipod, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"))));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }
}
