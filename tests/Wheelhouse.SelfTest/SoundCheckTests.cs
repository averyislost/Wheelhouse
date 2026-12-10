using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playlists;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>Sound Check, lyrics fingerprint, one-time reread, iPod format rules and ratings in files.
/// The pure parts run in --ipod (made-up files only); <see cref="RunMedia"/> needs ffmpeg-made media.</summary>
public static class SoundCheckTests
{
    private const string FixtureGuid = "0123456789abcdef";

    public static void RunPure(Check t, string fixtureDir)
    {
        Console.WriteLine("Sound Check, lyrics, format rules, ratings (made-up files):");
        SoundCheckMath(t);
        FormatRules(t);
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-soundcheck-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(work);
            ExtensionRules(t, fixtureDir, work);
            RereadOnce(t, work);
            ScanSafety(t, work);
            RatingsInMp3(t, work);
            RatingsInM4a(t, work);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static void SoundCheckMath(Check t)
    {
        t.Equal("ReplayGain \"-6.5 dB\"", -6.5, SoundCheck.FromTags("-6.5 dB", null));
        t.Equal("ReplayGain \"+3\"", 3.0, SoundCheck.FromTags("+3", null));
        const string norm = " 000003E8 000003E8 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000";
        t.True("iTunNORM energy 1000 = 0 dB", SoundCheck.FromTags(null, norm) is { } z && Math.Abs(z) < 1e-9);
        t.True("iTunNORM uses the larger of the first two words", SoundCheck.FromTags(null, " 000001F4 000007D0 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000") is { } w && Math.Abs(w - 10 * Math.Log10(1000.0 / 0x7D0)) < 1e-9);
        t.Equal("\"abc\" with no iTunNORM", (double?)null, SoundCheck.FromTags("abc", null));
        t.True("\"abc\" falls through to iTunNORM", SoundCheck.FromTags("abc", norm) is { } a && Math.Abs(a) < 1e-9);
        t.True("\"200 dB\" falls through to iTunNORM", SoundCheck.FromTags("200 dB", norm) is { });
        t.True("\"NaN\" falls through to iTunNORM", SoundCheck.FromTags("NaN", norm) is { });
        t.Equal("\"200 dB\" alone", (double?)null, SoundCheck.FromTags("200 dB", null));
        t.Equal("iTunNORM with 9 words", (double?)null, SoundCheck.FromTags(null, "000003E8 000003E8 0 0 0 0 0 0 0"));
        t.Equal("iTunNORM with bad hex", (double?)null, SoundCheck.FromTags(null, " 000003E8 000003EZ 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000"));
        t.Equal("iTunNORM with zero energy", (double?)null, SoundCheck.FromTags(null, " 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000 00000000"));
        t.Equal("ReplayGain wins over iTunNORM", -2.0, SoundCheck.FromTags("-2 dB", norm));
        t.Equal("nothing at all", (double?)null, SoundCheck.FromTags(null, null));

        var a1 = new Track { SoundCheckDb = -3.5, LyricsHash = "ab" };
        var copy = a1.Clone();
        t.True("Clone keeps Sound Check and lyrics fingerprint", copy.SoundCheckDb == -3.5 && copy.LyricsHash == "ab" && copy.HasLyrics);
        var target = new Track();
        target.CopyFileDataFrom(a1);
        t.True("CopyFileDataFrom copies them", target.SoundCheckDb == -3.5 && target.LyricsHash == "ab");
        t.True("no lyrics fingerprint means HasLyrics is false", !new Track().HasLyrics);
        t.Equal("lyrics fingerprint is lowercase SHA-256 hex", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", FileTagExtras.LyricsHash("abc"));
        t.Equal("empty lyrics have no fingerprint", (string?)null, FileTagExtras.LyricsHash(""));
    }

    private static void FormatRules(Check t)
    {
        static Track Song(string path, AudioFormat f, int bits = 0, int rate = 44100, int kbps = 256) =>
            new() { Path = path, Format = f, BitsPerSample = bits, SampleRate = rate, Bitrate = kbps, DurationMs = 5000, FileSize = 100 };
        static IpodAction Plan(Track s) => FormatInfo.PlanForIpod(s).Action;

        t.Equal(".mp3 copies", IpodAction.Copy, Plan(Song("a.mp3", AudioFormat.Mp3)));
        t.Equal(".m4a AAC copies", IpodAction.Copy, Plan(Song("a.m4a", AudioFormat.Aac)));
        t.Equal(".m4a ALAC 16/44.1 copies", IpodAction.Copy, Plan(Song("a.m4a", AudioFormat.Alac, 16)));
        t.Equal(".m4a ALAC 16/48 copies", IpodAction.Copy, Plan(Song("a.m4a", AudioFormat.Alac, 16, 48000)));
        t.Equal(".m4b copies", IpodAction.Copy, Plan(Song("a.m4b", AudioFormat.Aac)));
        t.Equal(".mp4 audio copies", IpodAction.Copy, Plan(Song("a.mp4", AudioFormat.Aac)));
        var adts = FormatInfo.PlanForIpod(Song("a.aac", AudioFormat.Aac));
        t.True(".aac (ADTS) is repackaged into .m4a", adts.Action == IpodAction.Rewrap && adts.Label == "AAC (repackaged)" && adts.TargetFormat == AudioFormat.Aac);
        t.Equal(".m4p is unsupported", IpodAction.Unsupported, Plan(Song("a.m4p", AudioFormat.Aac)));
        t.Equal("WAV to ALAC", IpodAction.ToAlac, Plan(Song("a.wav", AudioFormat.Wav, 16)));
        t.Equal("AIFF to ALAC", IpodAction.ToAlac, Plan(Song("a.aif", AudioFormat.Aiff, 16)));
        t.Equal("FLAC to ALAC", IpodAction.ToAlac, Plan(Song("a.flac", AudioFormat.Flac, 16)));
        t.Equal("hi-res FLAC downsampled", IpodAction.ToAlacDownsampled, Plan(Song("a.flac", AudioFormat.Flac, 24, 96000)));
        t.Equal("hi-res ALAC downsampled", IpodAction.ToAlacDownsampled, Plan(Song("a.m4a", AudioFormat.Alac, 24, 96000)));
        t.Equal("Ogg to AAC", IpodAction.ToAac, Plan(Song("a.ogg", AudioFormat.Ogg)));
        t.Equal("Opus to AAC", IpodAction.ToAac, Plan(Song("a.opus", AudioFormat.Opus)));
        t.Equal("WMA to AAC", IpodAction.ToAac, Plan(Song("a.wma", AudioFormat.Wma)));
        t.Equal("unknown is unsupported", IpodAction.Unsupported, Plan(Song("a.xyz", AudioFormat.Unknown)));

        var dir = Path.Combine(Path.GetTempPath(), "wheelhouse-formatrules-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            Track Real(string name, AudioFormat f)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllBytes(p, new byte[100]);
                return Song(p, f);
            }
            t.True(".mp3 / .m4a / .m4b / .mp4 are copyable",
                new[] { Real("a.mp3", AudioFormat.Mp3), Real("a.m4a", AudioFormat.Aac), Real("a.m4b", AudioFormat.Aac), Real("a.mp4", AudioFormat.Aac) }
                    .All(s => IpodTrackMapper.WhyNotCopyable(s) is null));
            t.True(".aac is listed as needing conversion", IpodTrackMapper.WhyNotCopyable(Real("b.aac", AudioFormat.Aac)) is { } r1 && r1.Contains("AAC (repackaged)"));
            t.Equal(".m4p refused for DRM", "it's copy-protected (DRM)", IpodTrackMapper.WhyNotCopyable(Real("b.m4p", AudioFormat.Aac)));
            t.True("unknown format refused", IpodTrackMapper.WhyNotCopyable(Real("b.xyz", AudioFormat.Unknown)) is { } r2 && r2.Contains("isn't supported"));
            t.True("FLAC still needs converting", IpodTrackMapper.WhyNotCopyable(Real("b.flac", AudioFormat.Flac)) is { } r3 && r3.Contains("ALAC"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void ExtensionRules(Check t, string fixtureDir, string work)
    {
        var guid = Hash58.ParseGuid(FixtureGuid);
        var mm = File.ReadAllBytes(Path.Combine(fixtureDir, "mm-style.itdb"));
        var song = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(fixtureDir, "songs-1.json")))[0];
        var n = 0;
        string MakeIpod()
        {
            var root = Path.Combine(work, $"ipod{n++}");
            var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
            for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", $"F{f:00}"));
            File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), mm);
            return root;
        }
        string Try(string ext, IpodAudioEncoding encoding)
        {
            var file = Path.Combine(work, "song" + ext);
            File.WriteAllBytes(file, new byte[song.SizeBytes]);
            var root = MakeIpod();
            try
            {
                IpodLibrarySave.Open(root).Save(new IpodChangeSet { Add = [new IpodSongToAdd(file, song with { Encoding = encoding })] }, guid, pathStart: 0, dryRun: true);
                return "ok";
            }
            catch (ArgumentException ex)
            {
                return ex.Message;
            }
        }
        foreach (var (ext, enc) in new[]
        {
            (".mp3", IpodAudioEncoding.Mp3), (".m4a", IpodAudioEncoding.Aac), (".m4b", IpodAudioEncoding.Aac), (".mp4", IpodAudioEncoding.Aac),
            (".m4a", IpodAudioEncoding.Alac), (".wav", IpodAudioEncoding.Wav), (".aif", IpodAudioEncoding.Aiff), (".aiff", IpodAudioEncoding.Aiff),
        })
            t.Equal($"save accepts {ext} for {enc}", "ok", Try(ext, enc));
        foreach (var (ext, enc) in new[]
        {
            (".aac", IpodAudioEncoding.Aac), (".m4b", IpodAudioEncoding.Alac), (".mp3", IpodAudioEncoding.Aac), (".m4a", IpodAudioEncoding.Mp3),
        })
        {
            var message = Try(ext, enc);
            t.True($"save refuses {ext} for {enc}, changing nothing", message.EndsWith("Nothing was changed."), message);
        }
    }

    // A silent MPEG file: all-zero frames decode as silence.
    private static void WriteMp3(string path, int frames)
    {
        const int frameSize = 417;
        var data = new byte[frames * frameSize];
        for (var f = 0; f < frames; f++) { data[f * frameSize] = 0xFF; data[f * frameSize + 1] = 0xFB; data[f * frameSize + 2] = 0x90; }
        File.WriteAllBytes(path, data);
    }

    private static void RereadOnce(Check t, string work)
    {
        var folder = Directory.CreateDirectory(Path.Combine(work, "reread", "Music")).FullName;
        var file = Path.Combine(folder, "old song.mp3");
        WriteMp3(file, 100);
        using (var f = TagLib.File.Create(file))
        {
            f.Tag.Title = "Old Song";
            f.Tag.Lyrics = "la la la";
            f.Save();
        }
        var info = new FileInfo(file);

        var data = Path.Combine(work, "reread", "data");
        var store = new LibraryStore(data);
        var v1 = new LibraryData { Version = 1, NextId = 10, WatchFolders = [folder] };
        v1.Tracks.Add(new Track
        {
            Id = 5, Path = MusicLibrary.NormalizePath(file), FileSize = info.Length, FileModifiedUtc = info.LastWriteTimeUtc, Title = "Old Song",
            Rating = 80, PlayCount = 7, DateAddedUtc = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        });
        v1.Playlists.Add(new Playlist { Id = 6, Name = "Mine", TrackIds = [5] });
        store.Save(v1);

        var reads = 0;
        using (var library = new MusicLibrary(store, TimeSpan.FromMilliseconds(20)))
        {
            t.True("a version-1 library asks for a full reread", library.NeedsFullReread);
            var scanner = new LibraryScanner(library, p => { Interlocked.Increment(ref reads); return TagReader.Read(p); });
            var r = scanner.ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();
            t.Equal("unchanged file reread once", 1, reads);
            t.Equal("scan counts it as updated", 1, r.Updated);
            var track = library.Get(5)!;
            t.True("rating, plays, date added kept", track.Rating == 80 && track.PlayCount == 7 && track.DateAddedUtc == new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            t.True("lyrics fingerprint filled in by the reread", track.HasLyrics && track.LyricsHash == FileTagExtras.LyricsHash("la la la"));
            t.True("playlist kept", library.Playlists.Any(p => p.Name == "Mine" && p.TrackIds.Contains(5)));
            t.True("no longer needs a reread", !library.NeedsFullReread);
            library.SaveNow();
            t.Equal("library saved as the current version", LibraryData.CurrentVersion, store.Load().Version);
            scanner.ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();
            t.Equal("second scan skips the unchanged file", 1, reads);
        }
        using (var again = new MusicLibrary(store, TimeSpan.FromMilliseconds(20)))
            t.True("a current-version library needs no reread", !again.NeedsFullReread);
    }

    private static (LibraryStore store, string folder, string file) V1Library(string work, string name, Func<string, Track> track, int frames = 100)
    {
        var folder = Directory.CreateDirectory(Path.Combine(work, name, "Music")).FullName;
        var file = Path.Combine(folder, "song.mp3");
        WriteMp3(file, frames);
        var store = new LibraryStore(Path.Combine(work, name, "data"));
        var v1 = new LibraryData { Version = 1, NextId = 10, WatchFolders = [folder] };
        v1.Tracks.Add(track(file));
        store.Save(v1);
        return (store, folder, file);
    }

    private static Track Known(string file)
    {
        var info = new FileInfo(file);
        return new Track { Id = 5, Path = MusicLibrary.NormalizePath(file), FileSize = info.Length, FileModifiedUtc = info.LastWriteTimeUtc, Title = "Keep Me", DurationMs = 5000, Rating = 0 };
    }

    private static void ScanSafety(Check t, string work)
    {
        // The one-time reread is only done by a scan of every watch folder.
        var a = V1Library(work, "partial", Known);
        var other = Directory.CreateDirectory(Path.Combine(work, "partial", "Other")).FullName;
        WriteMp3(Path.Combine(other, "x.mp3"), 50);
        using (var library = new MusicLibrary(a.store, TimeSpan.FromMilliseconds(20)))
        {
            library.AddWatchFolder(other);
            var scanner = new LibraryScanner(library);
            scanner.ScanFoldersAsync([a.folder]).GetAwaiter().GetResult();
            library.SaveNow();
            t.True("a scan of only some watch folders doesn't clear the reread", library.NeedsFullReread && a.store.Load().Version == 1);
            scanner.ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();
            library.SaveNow();
            t.True("a scan of every watch folder clears it and saves as the current version", !library.NeedsFullReread && a.store.Load().Version == LibraryData.CurrentVersion);
        }
        var b = V1Library(work, "unreachable", Known);
        using (var library = new MusicLibrary(b.store, TimeSpan.FromMilliseconds(20)))
        {
            library.AddWatchFolder(Path.Combine(work, "unreachable", "Unplugged drive"));
            new LibraryScanner(library).ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();
            t.True("an unreachable watch folder keeps the reread pending", library.NeedsFullReread);
        }

        // A file that can't be read during the reread keeps its existing data; a file's own rating isn't imported.
        var c = V1Library(work, "locked", Known);
        using (var library = new MusicLibrary(c.store, TimeSpan.FromMilliseconds(20)))
        {
            using (var f = TagLib.File.Create(c.file))
            {
                var id3 = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
                TagLib.Id3v2.PopularimeterFrame.Get(id3, "Windows Media Player 9 Series", true).Rating = 196;
                f.Save();
            }
            var info = new FileInfo(c.file);   // the save changed size/time: tell the library about it, so only the version forces a reread
            library.Update([5], x => { x.FileSize = info.Length; x.FileModifiedUtc = info.LastWriteTimeUtc; });
            using (new FileStream(c.file, FileMode.Open, FileAccess.Read, FileShare.None))
                new LibraryScanner(library).ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();
            var kept = library.Get(5)!;
            t.True("an unreadable file keeps its title and length through a reread", kept.Title == "Keep Me" && kept.DurationMs == 5000, $"{kept.Title} {kept.DurationMs}");
            t.True("the reread isn't treated as complete data loss (library still has the song)", library.Count == 1);
            library.SetRating([5], 0);
            new LibraryScanner(library).ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();   // unchanged size/time: not read again
            File.SetLastWriteTimeUtc(c.file, DateTime.UtcNow.AddMinutes(1));
            new LibraryScanner(library).ScanFoldersAsync(library.WatchFolders).GetAwaiter().GetResult();   // changed: read, but a known song's rating isn't imported
            t.True("a known song's file rating is not imported by a rescan", library.Get(5)!.Rating == 0 && library.Get(5)!.DurationMs > 0, $"{library.Get(5)!.Rating}");
        }
    }

    private static void RatingsInMp3(Check t, string work)
    {
        var path = Path.Combine(work, "rated.mp3");
        WriteMp3(path, 120);
        using (var f = TagLib.File.Create(path))
        {
            f.Tag.Title = "Rated"; f.Tag.Album = "Album"; f.Tag.Performers = ["Artist"];
            f.Tag.Lyrics = "words";
            var id3 = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
            TagLib.Id3v2.UserTextInformationFrame.Get(id3, "REPLAYGAIN_TRACK_GAIN", true).Text = ["-6.5 dB"];
            f.Save();
        }
        var before = TagReader.Read(path);
        t.True("MP3 ReplayGain tag read", before.SoundCheckDb == -6.5, before.SoundCheckDb?.ToString());
        t.True("MP3 lyrics read", before.HasLyrics);
        t.Equal("MP3 starts unrated", 0, before.Rating);
        CheckRatingWrites(t, "MP3", path, before);

        using var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan([TagReader.Read(path), new Track { Path = Path.Combine(work, "missing.mp3"), Title = "Gone" }]);
        var ids = library.Snapshot().Select(x => x.Id).ToList();
        var editor = new TagEditor(library);
        var result = editor.Apply(ids, new TagEdit { Stars = 4 });
        t.True("rating-only edit updates the library at once", library.Snapshot().All(x => x.Stars == 4));
        t.Equal("rating-only edit writes the file", 4, TagReader.Read(path).Stars);
        t.True("a file that can't be written is reported, not thrown", result.Failures.Count == 1 && result.Succeeded == 1);
        editor.Undo();
        t.Equal("undo of a rating puts the file back", 0, TagReader.Read(path).Stars);

        // A file in use (the playing song): no failure reported, the rating waits and is written later.
        var mine = library.Snapshot().First(x => x.Path == MusicLibrary.NormalizePath(path)).Id;
        FileInfo held;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var busy = editor.Apply([mine], new TagEdit { Stars = 2 });
            t.True("rating a file that is in use reports no failure", busy.Failures.Count == 0, string.Join(";", busy.Failures));
            t.Equal("...and keeps it pending", 1, editor.PendingRatingCount);
            t.Equal("...while the library has the rating", 2, library.Get(mine)!.Stars);
            editor.Apply([mine], new TagEdit { Stars = 5 });
            t.Equal("a newer rating replaces the pending one", 1, editor.PendingRatingCount);
            held = new FileInfo(path);
        }
        editor.RetryPendingRatingWritesAsync().GetAwaiter().GetResult();
        t.True("retry writes the latest rating into the file", TagReader.Read(path).Stars == 5 && editor.PendingRatingCount == 0 && held.Exists);
        t.True("a rescan after the retry sees an unchanged file", library.Get(mine)!.FileSize == new FileInfo(path).Length);
    }

    private static void CheckRatingWrites(Check t, string label, string path, Track before)
    {
        foreach (var stars in new[] { 0, 1, 3, 5, 0 })
        {
            var edit = before.Clone();
            edit.Rating = stars * 20;
            TagWriter.WriteRating(edit);
            var after = TagReader.Read(path);
            t.Equal($"{label}: {stars} stars read back", stars, after.Stars);
        }
        var last = TagReader.Read(path);
        t.True($"{label}: other tags unchanged by rating writes",
            last.Title == before.Title && last.Album == before.Album && last.Artist == before.Artist
            && last.SoundCheckDb == before.SoundCheckDb && last.LyricsHash == before.LyricsHash);
        t.True($"{label}: duration and audio properties unchanged", last.DurationMs == before.DurationMs && last.SampleRate == before.SampleRate && last.Bitrate == before.Bitrate);
    }

    // The smallest MP4 TagLib# will tag: ftyp, a moov with a movie header, and an mdat of recognisable bytes.
    private static byte[] MinimalM4a(byte[] audio)
    {
        static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(p => p).ToArray();
            var size = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(body.Length + 8);
            return BitConverter.GetBytes(size).Concat(System.Text.Encoding.ASCII.GetBytes(type)).Concat(body).ToArray();
        }
        var mvhd = new byte[100];
        mvhd[15] = 1;                                   // timescale 1
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(12), 1000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(16), 3000);
        return Box("ftyp", System.Text.Encoding.ASCII.GetBytes("M4A "), new byte[4], System.Text.Encoding.ASCII.GetBytes("M4A mp42isom"))
            .Concat(Box("moov", Box("mvhd", mvhd))).Concat(Box("mdat", audio)).ToArray();
    }

    private static void RatingsInM4a(Check t, string work)
    {
        var path = Path.Combine(work, "rated.m4a");
        var audio = Enumerable.Range(0, 4000).Select(i => (byte)(i * 7 + 3)).ToArray();
        File.WriteAllBytes(path, MinimalM4a(audio));
        try
        {
            using var f = TagLib.File.Create(path);
            f.Tag.Title = "Rated M4A"; f.Tag.Album = "Album"; f.Tag.Performers = ["Artist"];
            f.Save();
        }
        catch (Exception ex)
        {
            t.True("made-up M4A can be tagged", false, ex.Message);
            return;
        }
        var before = TagReader.Read(path);
        t.Equal("M4A starts unrated", 0, before.Rating);
        CheckRatingWrites(t, "M4A", path, before);
        t.True("M4A audio bytes unchanged", File.ReadAllBytes(path).AsSpan().IndexOf(audio) >= 0);
    }

    // ---------- Media-folder run (needs ffmpeg-made files in <media>/tagged) ----------

    public static void RunMedia(Check t, string mediaRoot, string work)
    {
        Console.WriteLine("Sound Check, lyrics, formats, ratings (ffmpeg media):");
        var src = Path.Combine(mediaRoot, "tagged");
        if (!Directory.Exists(src))
        {
            Console.WriteLine("  (skipped: no tagged/ folder; make the media again with tests/make-test-media.sh)");
            return;
        }
        var dir = Path.Combine(work, "tagged");
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));

        // ffmpeg only makes plain audio; the gain and lyrics tags are added here with TagLib on the copies.
        var mp3Path = Path.Combine(dir, "plain.mp3");
        using (var f = TagLib.File.Create(mp3Path))
        {
            var id3 = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
            TagLib.Id3v2.UserTextInformationFrame.Get(id3, "REPLAYGAIN_TRACK_GAIN", true).Text = ["-6.5 dB"];
            f.Tag.Lyrics = "line one\nline two";
            f.Save();
        }
        var mp3 = TagReader.Read(mp3Path);
        t.True("mp3: ReplayGain -6.5 dB read", mp3.SoundCheckDb == -6.5, mp3.SoundCheckDb?.ToString());
        t.Equal("mp3: lyrics fingerprint", FileTagExtras.LyricsHash("line one\nline two"), mp3.LyricsHash);

        // Several names in one field are all kept: "; " between them (as MediaMonkey and the iPod show), except in
        // older ID3v2.3 tags, where "AC/DC" must come back as "AC/DC" (TagLib# splits those at "/").
        foreach (var version in new byte[] { 4, 3 })
        {
            var multiPath = Path.Combine(dir, $"multi-v{version}.mp3");
            File.Copy(mp3Path, multiPath);
            using (var f = TagLib.File.Create(multiPath))
            {
                var id3 = (TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2, true);
                id3.Version = version;
                TagLib.Id3v2.TextInformationFrame.Get(id3, "TPE1", true).Text = version == 4 ? ["Drake", "Future"] : ["AC/DC"];
                TagLib.Id3v2.TextInformationFrame.Get(id3, "TCOM", true).Text = ["Danny Carey", "Adam Jones"];
                TagLib.Id3v2.TextInformationFrame.Get(id3, "TSO2", true).Text = ["﻿​"];   // "empty" sort album artist
                f.Save();
            }
            var multi = TagReader.Read(multiPath);
            t.Equal($"mp3 v2.{version}: a tag of only invisible characters reads as blank", "", multi.SortAlbumArtist);
            if (version == 4)
            {
                t.Equal("mp3 v2.4: both artists kept", "Drake; Future", multi.Artist);
                t.Equal("mp3 v2.4: both composers kept", "Danny Carey; Adam Jones", multi.Composer);
            }
            else
            {
                t.Equal("mp3 v2.3: \"AC/DC\" stays one artist", "AC/DC", multi.Artist);
                t.True("mp3 v2.3: both composers kept", multi.Composer.Contains("Danny Carey") && multi.Composer.Contains("Adam Jones"), multi.Composer);
            }
            // Writing the song back (as Get Info does) keeps every name.
            TagWriter.Write(multi);
            var again = TagReader.Read(multiPath);
            t.True($"mp3 v2.{version}: names survive a tag edit", again.Artist == multi.Artist && again.Composer == multi.Composer,
                $"{again.Artist} | {again.Composer}");
        }

        var m4aPath = Path.Combine(dir, "plain.m4a");
        using (var f = TagLib.File.Create(m4aPath))
        {
            var apple = (TagLib.Mpeg4.AppleTag)f.GetTag(TagLib.TagTypes.Apple, true);
            apple.SetDashBox("com.apple.iTunes", "replaygain_track_gain", "-4.25 dB");
            f.Tag.Lyrics = "m4a words";
            f.Save();
        }
        var m4a = TagReader.Read(m4aPath);
        t.True("m4a: ReplayGain -4.25 dB read", m4a.SoundCheckDb == -4.25, m4a.SoundCheckDb?.ToString());
        t.Equal("m4a: lyrics fingerprint", FileTagExtras.LyricsHash("m4a words"), m4a.LyricsHash);

        var adts = TagReader.Read(Path.Combine(dir, "raw.aac"));
        t.Equal("adts .aac reads as AAC", AudioFormat.Aac, adts.Format);
        t.Equal("adts .aac is repackaged", IpodAction.Rewrap, FormatInfo.PlanForIpod(adts).Action);
        var m4b = TagReader.Read(Path.Combine(dir, "book.m4b"));
        t.Equal(".m4b is AAC, copied", IpodAction.Copy, FormatInfo.PlanForIpod(m4b).Action);
        t.True(".m4b can go on the iPod", IpodTrackMapper.WhyNotCopyable(m4b) is null, IpodTrackMapper.WhyNotCopyable(m4b));
        var mp4 = TagReader.Read(Path.Combine(dir, "audio.mp4"));
        t.Equal("audio-only .mp4 is copied", IpodAction.Copy, FormatInfo.PlanForIpod(mp4).Action);
        var drm = mp4.Clone(); drm.Path = Path.Combine(dir, "protected.m4p");
        File.Copy(mp4.Path, drm.Path, overwrite: true); // the mapper checks the file exists before the format
        t.Equal(".m4p is refused", "it's copy-protected (DRM)", IpodTrackMapper.WhyNotCopyable(drm) ?? "");

        foreach (var track in new[] { mp3, m4a })
        {
            var label = Path.GetExtension(track.Path).TrimStart('.');
            foreach (var stars in new[] { 0, 1, 3, 5 })
            {
                var edit = track.Clone(); edit.Rating = stars * 20;
                TagWriter.WriteRating(edit);
                var back = TagReader.Read(track.Path);
                t.Equal($"{label}: {stars} stars read back", stars, back.Stars);
                t.True($"{label}: {stars} stars: tags, duration, gain unchanged",
                    back.Title == track.Title && back.Artist == track.Artist && back.Album == track.Album
                    && back.DurationMs == track.DurationMs && back.SoundCheckDb == track.SoundCheckDb);
            }
        }
    }
}
