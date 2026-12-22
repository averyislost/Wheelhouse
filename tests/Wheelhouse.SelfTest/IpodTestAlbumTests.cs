using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.ArtworkDb;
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

    /// <summary>The test album's cover: a white "W" on a teal-to-blue gradient, easy to spot on the iPod.</summary>
    public static RgbImage TestCover(int size)
    {
        var px = new byte[size * size * 3];
        double s = size / 600.0;
        (double X, double Y)[] w = [(120 * s, 150 * s), (210 * s, 450 * s), (300 * s, 250 * s), (390 * s, 450 * s), (480 * s, 150 * s)];
        var thickness = 30 * s;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var t = (x + y) / (2.0 * size);
                byte r = (byte)(20 + 20 * t), g = (byte)(160 - 110 * t), b = (byte)(170 + 60 * t);
                for (var k = 0; k < w.Length - 1; k++)
                    if (DistanceToSegment(x, y, w[k], w[k + 1]) <= thickness) { r = g = b = 255; break; }
                var i = (y * size + x) * 3;
                px[i] = r; px[i + 1] = g; px[i + 2] = b;
            }
        return new RgbImage(size, size, px);

        static double DistanceToSegment(double x, double y, (double X, double Y) a, (double X, double Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            var u = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
            return Math.Sqrt(Math.Pow(x - (a.X + u * dx), 2) + Math.Pow(y - (a.Y + u * dy), 2));
        }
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
            var artFixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArtworkDB");
            var artwork = Directory.CreateDirectory(Path.Combine(ipod, "iPod_Control", "Artwork")).FullName;
            File.Copy(Path.Combine(artFixtures, "mm-style.ArtworkDB"), Path.Combine(artwork, "ArtworkDB"));
            foreach (var f in Directory.GetFiles(artFixtures, "F*.ithmb")) File.Copy(f, Path.Combine(artwork, Path.GetFileName(f)));
            var artBefore = Directory.GetFiles(artwork).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);

            var album = Directory.CreateDirectory(Path.Combine(work, "album")).FullName;
            WriteSilentMp3(Path.Combine(album, "01 Tone.mp3"), 120, "Tone One", "Wheelhouse Test Album", 1);
            WriteSilentMp3(Path.Combine(album, "02 Tone.mp3"), 80, "Tone Two", "Wheelhouse Test Album", 2);
            ArtworkTests.WritePng(Path.Combine(album, "cover.png"), TestCover(500));
            var other = Directory.CreateDirectory(Path.Combine(work, "other")).FullName;
            WriteSilentMp3(Path.Combine(other, "01.mp3"), 40, "Real Song", "My Real Album", 1);
            var flac = Directory.CreateDirectory(Path.Combine(work, "flac")).FullName;
            File.WriteAllBytes(Path.Combine(flac, "01.flac"), new byte[100]);

            var read = TagReader.Read(Path.Combine(album, "01 Tone.mp3"));
            t.True("made-up MP3 reads as MP3 with length and sample rate", read.Format == AudioFormat.Mp3 && read.DurationMs > 3000 && read.SampleRate == 44100,
                $"{read.Format} {read.DurationMs} ms {read.SampleRate} Hz");
            t.True("mapper accepts it", IpodTrackMapper.WhyNotCopyable(read) is null, IpodTrackMapper.WhyNotCopyable(read));

            string[] serials = [Guid16];
            // Which model: from the fake iPod's own SysInfo only (no live USB ids, so the test doesn't depend on this PC).
            static Wheelhouse.IPod.Models.IpodModelResult files(IpodDevice d) =>
                Wheelhouse.IPod.Models.IpodIdentifier.Identify(Wheelhouse.IPod.Models.IpodEvidence.Read(d.Root, null));
            var sysInfo = Path.Combine(Directory.CreateDirectory(Path.Combine(ipod, "iPod_Control", "Device")).FullName, "SysInfo");
            File.WriteAllText(sysInfo, "ModelNumStr: M8737\n");   // made-up: an iPod (2nd generation)
            var treeBefore = IpodSyncRunnerTests.TreeHash(ipod);
            t.True("test album: an iPod 2nd generation is refused with --yes", !IpodTestAlbum.Add(ipod, album, true, Log, backups, serials, identifyModel: files)
                && log.Last() == "Wheelhouse can't sync an iPod (2nd generation): it can't play Apple Lossless songs and connects only by FireWire. Nothing was changed.", log.LastOrDefault());
            t.True("test album: …and nothing on it changed, no backup made", IpodSyncRunnerTests.TreeHash(ipod) == treeBefore && !Directory.Exists(backups));
            t.True("test album: an unrecognised iPod is refused too", !IpodTestAlbum.Add(ipod, album, true, Log, backups, serials,
                identifyModel: _ => Wheelhouse.IPod.Models.IpodModelResult.Unknown) && IpodSyncRunnerTests.TreeHash(ipod) == treeBefore);
            File.WriteAllText(sysInfo, "ModelNumStr: xC297\n");   // made-up: an iPod classic 160 GB (7th generation)
            t.True("album not named \"Wheelhouse Test\" is refused", !IpodTestAlbum.Add(ipod, other, true, Log, backups, serials, identifyModel: files));
            t.True("files needing conversion are refused", !IpodTestAlbum.Add(ipod, flac, true, Log, backups, serials, identifyModel: files));
            t.True("dry run succeeds", IpodTestAlbum.Add(ipod, album, false, Log, backups, serials, identifyModel: files));
            t.True("dry run wrote nothing (database, Play Counts, no backup)",
                File.ReadAllBytes(db).AsSpan().SequenceEqual(signed) && File.Exists(Path.Combine(itunes, "Play Counts")) && !Directory.Exists(backups));
            t.True("wrong GUID: refused", !IpodTestAlbum.Add(ipod, album, true, Log, backups, ["FEDCBA9876543210"], identifyModel: files)
                && File.ReadAllBytes(db).AsSpan().SequenceEqual(signed));
            t.True("dry run with covers: picture files and ArtworkDB untouched", Unchanged(artwork, artBefore));

            // A save that fails part-way through publishing puts the picture files and ArtworkDB back exactly.
            var songs = Directory.GetFiles(album, "*.mp3").Order().Select(f => IpodTrackMapper.ToIpodSong(TagReader.Read(f), DateTimeOffset.UtcNow)).ToList();
            t.True("both songs pick up the folder's cover.png", songs.All(s => s.Cover is { Length: > 0 }));
            var failing = IpodLibrarySave.Open(ipod);
            failing.BeforePublishStep = step => { if (step == 4) throw new IOException("simulated unplug"); };
            t.True("failed save with covers: refused", Throws(() => failing.Save([], songs, Hash58.ParseGuid(Guid16))));
            t.True("failed save with covers: picture files, ArtworkDB and database restored",
                Unchanged(artwork, artBefore) && File.ReadAllBytes(db).AsSpan().SequenceEqual(signed)
                && !Directory.Exists(Path.Combine(ipod, IpodTransaction.RecoveryFolder)));

            t.True("add with --yes succeeds", IpodTestAlbum.Add(ipod, album, true, Log, backups, serials, identifyModel: files), string.Join(" | ", log.TakeLast(3)));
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
            t.True("adding it again is refused", !IpodTestAlbum.Add(ipod, album, true, Log, backups, serials, identifyModel: files));

            // Covers: one shared entry for the album, all four classic sizes, existing pictures byte-for-byte unchanged.
            var art = ArtworkDbDocument.Parse(File.ReadAllBytes(Path.Combine(artwork, "ArtworkDB")));
            var newImages = art.Images.Where(i => i.ImageId >= 105).ToList();
            t.True("one new cover entry for the album, with 4 picture sizes", newImages.Count == 1 && newImages[0].Thumbnails.Count == 4,
                string.Join(",", art.Images.Select(i => i.ImageId)));
            t.True("existing pictures unchanged; new ones appended", artBefore.Where(p => p.Key.EndsWith(".ithmb")).All(p =>
            {
                var now = File.ReadAllBytes(Path.Combine(artwork, p.Key));
                return now.Length > p.Value.Length && now.AsSpan(0, p.Value.Length).SequenceEqual(p.Value);
            }) && File.Exists(Path.Combine(artwork, "F1068_1.ithmb")));
            t.True("both songs linked to the cover and it reads back",
                IpodTestAlbum.CheckCovers(ipod, File.ReadAllBytes(db), ITunesDbDocument.Load(File.ReadAllBytes(db)).Tracks
                    .Where(m => added.Any(a => a.TrackId == m.U32(0x10))).Select(m => new AddedIpodTrack(m.U32(0x10), m.U64(0x70), "")).ToList()) is null);
            var big = Ithmb.Read(artwork, newImages[0].Thumbnails.Single(x => x.FormatId == 1060));
            var expectedCover = Ithmb.DecodeRgb565(Ithmb.EncodeRgb565(CoverArt.Prepare(File.ReadAllBytes(Path.Combine(album, "cover.png"))), IthmbFormats.F1060), 320, 320, 640);
            t.True("the 320×320 picture is the album's cover", big.Pixels.AsSpan().SequenceEqual(expectedCover.Pixels));
            var picturesAfterAdd = Directory.GetFiles(artwork, "*.ithmb").ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);

            t.True("removing a non-test album is refused", !IpodTestAlbum.Remove(ipod, "Alpha Album", true, Log, backups, serials, identifyModel: files));
            t.True("remove with --yes succeeds", IpodTestAlbum.Remove(ipod, "Wheelhouse Test Album", true, Log, backups, serials, identifyModel: files));
            var removed = ITunesDbReader.ReadFile(db);
            t.True("back to 11 songs, test files gone", removed.Tracks.Count == 11
                && added.All(x => !File.Exists(IpodDevice.LocationToPath(ipod, x.Location!))));
            t.True("other songs' files untouched", Enumerable.Range(1, 12).Where(i => i != 3)
                .All(i => File.Exists(Path.Combine(ipod, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"))));
            var artAfterRemove = ArtworkDbDocument.Parse(File.ReadAllBytes(Path.Combine(artwork, "ArtworkDB")));
            t.True("after removal: the cover entry stays but no longer points at a song (like iOpenPod)",
                artAfterRemove.Images.Single(i => i.ImageId == newImages[0].ImageId).DbTrackId == 0);
            t.True("after removal: picture files unchanged", Unchanged(artwork, picturesAfterAdd));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private static bool Unchanged(string folder, IReadOnlyDictionary<string, byte[]> before) =>
        before.All(p => File.Exists(Path.Combine(folder, p.Key)) && File.ReadAllBytes(Path.Combine(folder, p.Key)).AsSpan().SequenceEqual(p.Value))
        && Directory.GetFiles(folder).Where(f => f.EndsWith(".ithmb")).All(f => before.ContainsKey(Path.GetFileName(f)));

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (Exception) { return true; }
    }
}
