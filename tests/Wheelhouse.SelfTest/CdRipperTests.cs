using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// CD ripping, Task 6: the whole import (<see cref="CdRipper"/>) on a fake drive with a planted read offset, a fake
/// CUETools Database and a fake converter that writes silent MP3s (tagged for real). Everything is in a temp folder; no
/// drive, network, ffmpeg or real library. Order is checked with gates (events), never by sleeping; the only timed
/// waits are short ones that check that something does not happen.
/// </summary>
internal static class CdRipperTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);   // a hang fails the check instead of the run
    private const string ReleaseId = "11111111-1111-1111-1111-111111111111";

    public static void Run(Check t)
    {
        Console.WriteLine("CD import (fake drive, fake CUETools Database, fake converter):");
        WholeImport(t);
        Pipeline(t);
        OffsetFound(t);
        OffsetNeverFound(t);
        TwoPressings(t);
        WrongSavedOffset(t);
        RightSavedOffset(t);
        NothingToFindTheOffsetWith(t);
        SavedOffsetAlwaysApplies(t);
        Statuses(t);
        BadSectorsInTheMargin(t);
        MixedModeDisc(t);
        Stopping(t);
        StoppingBeforeTheDatabaseAnswers(t);
        StoppingWhileWaitingForTheOffset(t);
        DiscGone(t);
        UnknownDriveErrors(t);
        ExistingFiles(t);
        FolderLayouts(t);
        FailedSongs(t);
        LibraryTrouble(t);
        AbandonedTempFolders(t);
        Refusals(t);
        Unexpected(t);
        AddToIpod(t);
        Ejecting(t);
        Settings(t);
    }

    // ---- fakes -----------------------------------------------------------------------------------------------

    /// <summary>A drive with this read offset and an <see cref="CdTests.OffsetDisc"/> in it.</summary>
    internal sealed class DiscDrive : ICdDrive
    {
        private readonly CdTests.OffsetDisc _disc;
        private readonly int _offset;
        private readonly object _lock = new();
        public CdToc Toc;
        public readonly Dictionary<int, int> Reads = new();          // sector → times read
        public readonly HashSet<int> Dead = new();                   // never read
        public readonly HashSet<int> BadOnce = new();                // wrong on the first read only
        public readonly HashSet<int> Random = new();                 // different on every read
        public readonly HashSet<int> Doubtful = new();               // right on every second read only, else different each time: the kept value is right, but Unsure
        public Action<int>? Before;                                  // before each call, with its first sector
        public Action? OnEject;
        public Action<int>? OnToc;                                   // before each TOC read; 1 = the first
        public int Ejects, TocReads, Calls;

        public DiscDrive(CdTests.OffsetDisc disc, int offset, params int[] dataTracks)
        {
            (_disc, _offset) = (disc, offset);
            Toc = new CdToc(disc.StartSector.Select((s, i) => new CdTrack(i + 1, s, !dataTracks.Contains(i + 1))).ToList(), disc.Sectors.Sum());
        }

        public DriveIdentity Identity { get; } = new("FAKE", "RIPPER", "1.0");
        public CdToc ReadToc() { TocReads++; OnToc?.Invoke(TocReads); return Toc; }
        public CdText? Text;
        public int TextReads;
        public CdText? ReadCdText() { TextReads++; return Text; }
        public void Eject() { Ejects++; OnEject?.Invoke(); }

        public void ReadSectors(int lba, int count, Span<byte> into)
        {
            Interlocked.Increment(ref Calls);
            Before?.Invoke(lba);
            for (var i = 0; i < count; i++)
            {
                var s = lba + i;
                if (Dead.Contains(s)) throw new CdReadException(s, "can't read");
                int n;
                lock (_lock) n = Reads[s] = Reads.GetValueOrDefault(s) + 1;
                var sector = into.Slice(i * 2352, 2352);
                _disc.ReadSector(s, _offset, sector);
                if (BadOnce.Contains(s) && n == 1) sector[100] ^= 0x5A;
                if (Random.Contains(s) || Doubtful.Contains(s) && n % 2 == 1) BitConverter.TryWriteBytes(sector[200..], n * 7919);
            }
        }

        /// <summary>The first sector the reader asks for when it starts a track (10 margin sectors before it).</summary>
        public int FirstSectorOf(int track) => Math.Max(Toc.Track(track).StartLba - SecureReader.MarginSectors, 0);
    }

    internal sealed class FakeCtdb(CtdbLookupResult result) : ICtdbLookup
    {
        public int Asked;
        public CtdbLookupResult Result = result;
        public Exception? Throw;
        public Task<CtdbLookupResult>? Pending;                        // an answer still on its way
        public Task<CtdbLookupResult> LookupAsync(CdToc toc, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            if (Pending is not null) return Pending;
            return Throw is { } e ? throw e : Task.FromResult(Result);
        }
    }

    /// <summary>Keeps the WAV's samples and writes a silent MP3 of the same length; tags it for real.</summary>
    internal sealed class FakeEncoder(List<string> log) : IRipEncoder
    {
        private byte[] _pcm = [];
        private int _calls;
        public readonly Dictionary<int, byte[]> Pcm = new();         // song number → the samples that were converted
        public readonly Dictionary<int, ImportTags> Tags = new();
        public Action<int, CancellationToken>? OnEncode;             // 1 = the first conversion
        public Func<int, Exception?>? Fail;                          // by song number, when it is tagged
        public Action<string>? OnTag;                                // the converted file's path
        public int Seconds;                                          // > 0: the converted file lasts this long instead

        public void Encode(string wavPath, string outputPath, RipFormat format, CancellationToken ct)
        {
            lock (log) log.Add("encode");
            var wav = File.ReadAllBytes(wavPath);
            _pcm = wav[WavFile.HeaderBytes..];
            File.WriteAllBytes(outputPath, [1, 2, 3]);               // half a file, as if stopped while writing it
            OnEncode?.Invoke(++_calls, ct);
            ct.ThrowIfCancellationRequested();
            var ms = Seconds > 0 ? Seconds * 1000 : _pcm.Length / 4 * 1000 / 44100;
            File.Delete(outputPath);
            IpodTestAlbumTests.WriteSilentMp3(outputPath, (int)Math.Round(ms * 44.1 / 1152), "", "", 0);
        }

        public void Tag(string path, ImportTags tags)
        {
            if (Fail?.Invoke(tags.TrackNumber) is { } e) throw e;
            lock (log) log.Add("tag " + tags.TrackNumber);
            (Pcm[tags.TrackNumber], Tags[tags.TrackNumber]) = (_pcm, tags);
            OnTag?.Invoke(path);
            TagWriter.WriteImported(path, tags);
        }
    }

    internal sealed class Updates(Action<RipUpdate>? on) : IProgress<RipUpdate>
    {
        public readonly List<RipUpdate> All = new();
        public void Report(RipUpdate value) { lock (All) All.Add(value); on?.Invoke(value); }
    }

    internal sealed class Rig : IDisposable
    {
        public readonly string Root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-cdrip-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        public string Music => Path.Combine(Root, "Music");
        public string Temp => Path.Combine(Root, "Temp");
        public readonly CdTests.OffsetDisc Disc;
        public readonly DiscDrive Drive;
        public readonly List<string> Log = new();
        public readonly FakeEncoder Encoder;
        public readonly FakeCtdb Database;
        public readonly MusicLibrary Library = new(null);
        public readonly IpodDeviceRecordStore Ipods;
        public readonly ScriptedRunner SyncRunner = new();
        public readonly IpodAccess Access;
        public readonly List<(string Key, int Offset)> OffsetsFound = new();
        public Action<RipUpdate>? OnUpdate;
        public Updates Updates = new(null);

        public Rig(int driveOffset = 0, int[]? sectors = null, params int[] dataTracks)
        {
            Directory.CreateDirectory(Music);
            Directory.CreateDirectory(Temp);
            Disc = new CdTests.OffsetDisc(sectors ?? []);
            Drive = new DiscDrive(Disc, driveOffset, dataTracks);
            Encoder = new FakeEncoder(Log);
            Database = new FakeCtdb(Known());
            Ipods = new IpodDeviceRecordStore(Path.Combine(Root, "Devices"));
            Access = new IpodAccess(Ipods, SyncRunner, _ => null, _ => Wheelhouse.IPod.Models.IpodModelResult.Unknown, _ => null);
        }

        /// <summary>One entry with every audio track's real checksum at confidence 7; <paramref name="change"/>
        /// edits one (0-based among the audio tracks).</summary>
        public CtdbLookupResult Known(Func<int, uint, uint>? change = null)
        {
            var crcs = Drive.Toc.AudioTracks.Select((a, i) =>
            {
                var crc = Ctdb.Crc(Disc.TrueTrack(a.Number - 1), Ctdb.PlaceOf(Drive.Toc, i));
                return change?.Invoke(i, crc) ?? crc;
            }).ToArray();
            return new CtdbLookupResult(CtdbLookupStatus.Found, CdTests.Answer((7, crcs)));
        }

        /// <summary>Several pressings of this disc: the same audio, each shifted by some samples, with one confidence
        /// for all its songs. <paramref name="change"/> edits a checksum (pressing, then song, both 0-based).</summary>
        public CtdbLookupResult Pressings((byte Confidence, int Shift)[] pressings, Func<int, int, uint, uint>? change = null)
        {
            uint Crc(int song, int shift)
            {
                var pcm = new byte[Disc.Sectors[song] * 2352];
                for (var i = 0; i < pcm.Length / 4; i++)
                {
                    var k = Disc.StartSector[song] * 588 + i + shift;
                    BitConverter.TryWriteBytes(pcm.AsSpan(i * 4), k >= 0 && k < Disc.Samples.Length ? Disc.Samples[k] : 0);
                }
                return Ctdb.Crc(pcm, Disc.Place(song));
            }
            return new CtdbLookupResult(CtdbLookupStatus.Found, CdTests.Answer(pressings.Select((p, at) =>
                ((int)p.Confidence, Enumerable.Range(0, Disc.Sectors.Length).Select(s =>
                {
                    var crc = Crc(s, p.Shift);
                    return change?.Invoke(at, s, crc) ?? crc;
                }).ToArray())).ToArray()));
        }

        public RipRequest Request(RipAccuracy accuracy = RipAccuracy.FastChecked, int? known = 0, params int[] songs)
        {
            var numbers = songs.Length > 0 ? songs : Drive.Toc.AudioTracks.Select(a => a.Number).ToArray();
            return new RipRequest(Drive, Drive.Toc, numbers.Select(n => new RipSong(n, $"Song {n}", "The Band")).ToList(), "The Band", "The Album",
                1999, "Rock", false, 1, 1, null, null, new RipFormat(RipCodec.Mp3, 320), accuracy, Music, KnownOffset: known,
                OnOffsetFound: (key, o) => OffsetsFound.Add((key, o)));
        }

        public CdRipper Ripper(IRipEncoder? encoder = null) => new(Library, Database, encoder ?? Encoder, Access, Temp);

        public Task<RipResult> Start(RipRequest request, CancellationToken ct = default, CdRipper? ripper = null) =>
            (ripper ?? Ripper()).RunAsync(request, Updates = new Updates(OnUpdate), ct);

        public RipResult Rip(RipRequest request, CancellationToken ct = default, CdRipper? ripper = null) =>
            Start(request, ct, ripper).WaitAsync(Patience).GetAwaiter().GetResult();

        /// <summary>Every file under the music folder, relative to it.</summary>
        public List<string> Files => Directory.EnumerateFiles(Music, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Music, f)).Order().ToList();
        public bool TempIsEmpty => !Directory.EnumerateFileSystemEntries(Temp).Any();

        /// <summary>The converted samples are the disc's own (the offset was corrected), with silence only for the few at
        /// the disc's very start or end that a drive with this offset doesn't give.</summary>
        public bool IsTrue(int song)
        {
            var expected = Disc.TrueTrack(song - 1);
            for (var i = 0; i < expected.Length / 4; i++)
            {
                var asRead = Disc.StartSector[song - 1] * 588 + i + DriveOffset;
                if (asRead < 0 || asRead >= Disc.Samples.Length) expected.AsSpan(i * 4, 4).Clear();
            }
            return Encoder.Pcm.TryGetValue(song, out var pcm) && pcm.AsSpan().SequenceEqual(expected);
        }

        /// <summary>The converted samples are as the drive gave them (cut at offset 0).</summary>
        public bool IsUncut(int song)
        {
            if (!Encoder.Pcm.TryGetValue(song, out var pcm)) return false;
            var raw = new byte[Disc.Sectors[song - 1] * 2352];
            var other = new DiscDrive(Disc, DriveOffset);
            for (var i = 0; i < Disc.Sectors[song - 1]; i++) other.ReadSectors(Disc.StartSector[song - 1] + i, 1, raw.AsSpan(i * 2352, 2352));
            return pcm.AsSpan().SequenceEqual(raw);
        }
        public int DriveOffset;

        public void Dispose()
        {
            Library.Dispose();
            try { Directory.Delete(Root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Rig NewRig(int driveOffset = 0, int[]? sectors = null, params int[] dataTracks) => new(driveOffset, sectors, dataTracks) { DriveOffset = driveOffset };

    private static string Show(RipResult r) =>
        string.Join("; ", r.Tracks.Select(x => $"{x.Number}: {x.Status.Text}")) + (r.Stopped ? " [stopped]" : "") + (r.Refused ? " [refused]" : "") + " " + r.Message;

    private static bool All(RipResult r, int count, Func<RipTrackResult, bool> f) => r.Tracks.Count == count && r.Tracks.All(f);

    // ---- the whole import --------------------------------------------------------------------------------------

    private static void WholeImport(Check t)
    {
        using var rig = NewRig(driveOffset: 667);
        var cover = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        var release = new ReleaseChoice(ReleaseId, "Album on MusicBrainz", "Artist on MusicBrainz", 1990, "Pop", 2, 3,
            Enumerable.Range(1, 3).Select(n => new ReleaseTrack(n, $"MB {n}", "MB artist", $"artist-{n}", $"recording-{n}")).ToList(),
            false, "group-1", "album-artist-1", "disc-id-1");
        rig.Drive.Before = lba => { for (var n = 1; n <= 3; n++) if (lba == rig.Drive.FirstSectorOf(n)) lock (rig.Log) if (!rig.Log.Contains("read " + n)) rig.Log.Add("read " + n); };
        var halfFilesSeen = false;
        rig.Encoder.OnTag = _ => halfFilesSeen |= LibraryScanner.EnumerateAudioFiles(rig.Music).Count() != rig.Library.Count;
        rig.Library.Changed += (_, e) =>
        {
            if (e.Kind != LibraryChangeKind.TracksAdded) return;
            var track = rig.Library.Get(e.TrackIds.Single())!;
            lock (rig.Log) rig.Log.Add($"add {track.TrackNumber}{(File.Exists(track.Path) ? "" : " (no file)")}");
        };
        var request = rig.Request(RipAccuracy.CarefulChecked, known: 667) with
        {
            DiscNumber = 2, DiscCount = 3, Cover = cover, Release = release,
            Songs = [new(3, "Third", "Guest"), new(1, "Edited: one", "The Band"), new(2, "Second", "The Band")],
        };
        var r = rig.Rip(request);

        t.True("import: every song is Accurate with its confidence", All(r, 3, x => x.Status is { Kind: RipStatusKind.Accurate, Confidence: 7 }), Show(r));
        t.True("import: not stopped, not refused, no message", r is { Stopped: false, Refused: false, Message: null, FoundOffset: null, Ejected: false, IpodsUpdated: 0 });
        t.True("import: songs go in disc order, whatever order they were ticked in", r.Tracks.Select(x => x.Number).SequenceEqual([1, 2, 3]));
        t.True("import: the files are Artist\\Album\\2-01 Title.mp3 (nothing else is left there)", rig.Files.SequenceEqual(
            [@"The Band\The Album\2-01 Edited_ one.mp3", @"The Band\The Album\2-02 Second.mp3", @"The Band\The Album\2-03 Third.mp3"]), string.Join(", ", rig.Files));
        t.True("import: the temp folder is empty afterwards", rig.TempIsEmpty);
        t.True("import: the samples converted are the disc's own (offset corrected)", rig.IsTrue(1) && rig.IsTrue(2) && rig.IsTrue(3));
        t.True("import: the songs are in the library, with their real ids", r.Tracks.All(x => x.LibraryId is { } id && rig.Library.Get(id)?.Path == x.Path) && rig.Library.Count == 3);
        foreach (var n in new[] { 1, 2, 3 })
        {
            int At(string s) => rig.Log.IndexOf(s);
            t.True($"import: song {n} is read, tagged, then added with its file in place", At($"read {n}") >= 0 && At($"read {n}") < At($"tag {n}") && At($"tag {n}") < At($"add {n}"),
                string.Join(", ", rig.Log));
        }
        t.True("import: a scan during the import never sees a half-made file", !halfFilesSeen);

        var first = rig.Library.Get(r.Tracks[0].LibraryId!.Value)!;
        t.True("tags: edited names win over the release's", first is { Title: "Edited: one", Artist: "The Band", AlbumArtist: "The Band", Album: "The Album", Year: 1999, Genre: "Rock" });
        t.True("tags: track n of total, disc n of total, not a compilation", first is { TrackNumber: 1, TrackCount: 3, DiscNumber: 2, DiscCount: 3, Compilation: false });
        t.True("tags: … and the song's own artist", rig.Library.Get(r.Tracks[2].LibraryId!.Value)!.Artist == "Guest");
        using (var file = TagLib.File.Create(r.Tracks[1].Path!))
        {
            var tag = file.Tag;
            t.True("tags: the cover is embedded", tag.Pictures.Length == 1 && tag.Pictures[0].Data.Data.SequenceEqual(cover) && tag.Pictures[0].MimeType == "image/jpeg"
                && tag.Pictures[0].Type == TagLib.PictureType.FrontCover);
            t.True("tags: the MusicBrainz ids come from the release", tag.MusicBrainzReleaseId == ReleaseId && tag.MusicBrainzReleaseGroupId == "group-1"
                && tag.MusicBrainzReleaseArtistId == "album-artist-1" && tag.MusicBrainzArtistId == "artist-2" && tag.MusicBrainzTrackId == "recording-2"
                && tag.MusicBrainzDiscId == "disc-id-1");
        }

        var updates = rig.Updates.All;
        t.True("progress: never goes backwards", updates.Zip(updates.Skip(1)).All(p => p.Second.Fraction >= p.First.Fraction));
        t.True("progress: ends at 1", updates[^1].Fraction == 1 && updates.Take(updates.Count - 1).All(u => u.Fraction <= 1));
        t.True("progress: each song is reported finished once, with its result", r.Tracks.All(x => updates.Count(u => u.Finished == x) == 1));
        t.True("progress: the song being read has its own progress up to 1", updates.Where(u => u is { Track: 2, Step: RipSteps.Reading }).Max(u => u.SongFraction) == 1);

        // The folder watcher notices the same files a few seconds later.
        var again = new LibraryScanner(rig.Library).ScanFilesAsync(r.Tracks.Select(x => x.Path!)).GetAwaiter().GetResult();
        t.True("import: the folder watcher's scan of the same files adds and changes nothing", again is { Added: 0, Updated: 0, Unchanged: 3 } && rig.Library.Count == 3, again.ToString());

        // Blank names: the files and the tags get the same stand-ins.
        using var blank = NewRig();
        var b = blank.Rip(blank.Request(songs: 1) with { AlbumArtist = " ", Album = "", Songs = [new(1, "", "")] });
        var made = b.Tracks[0].LibraryId is { } blankId ? blank.Library.Get(blankId) : null;
        t.True("names: blank ones become Unknown Artist / Unknown Album / Track 01, in the tags too",
            blank.Files.SequenceEqual([@"Unknown Artist\Unknown Album\01 Track 01.mp3"]) && made is { Title: "Track 01", Artist: "Unknown Artist", Album: "Unknown Album", AlbumArtist: "Unknown Artist" },
            string.Join(", ", blank.Files));
    }

    private static void Pipeline(Check t)
    {
        using var rig = NewRig(sectors: [20, 25, 22, 21, 24, 23]);
        var reading = Enumerable.Range(0, 7).Select(_ => new ManualResetEventSlim()).ToArray();
        var converted = 0;
        var tooFarAhead = false;
        rig.Drive.Before = lba =>
        {
            for (var n = 1; n <= 6; n++)
                if (lba == rig.Drive.FirstSectorOf(n))
                {
                    // At most two songs' samples in memory: song n is read only once song n − 3 is converted.
                    if (Volatile.Read(ref converted) < n - 3) tooFarAhead = true;
                    reading[n].Set();
                }
        };
        bool nextIsRead = false, lookedTooFar = false;
        rig.Encoder.OnEncode = (call, _) =>
        {
            if (call != 1) return;
            nextIsRead = reading[2].Wait(Patience);
            reading[3].Wait(Patience);
            lookedTooFar = reading[4].Wait(300);   // must not happen while song 1 is still converting
        };
        rig.OnUpdate = u => { if (u.Finished is not null) Interlocked.Increment(ref converted); };
        var r = rig.Rip(rig.Request());
        t.True("pipeline: song 2 is read while song 1 is converted", nextIsRead);
        t.True("pipeline: reading doesn't run far ahead (songs' samples would pile up in memory)", !lookedTooFar && !tooFarAhead);
        t.True("pipeline: every song comes out right", All(r, 6, x => x.Status.Kind == RipStatusKind.Accurate) && Enumerable.Range(1, 6).All(rig.IsTrue), Show(r));
    }

    // ---- the drive offset --------------------------------------------------------------------------------------

    private static void OffsetFound(Check t)
    {
        foreach (var planted in new[] { 667, -1164 })
        {
            using var rig = NewRig(driveOffset: planted, sectors: [20, 25, 22, 21]);
            var r = rig.Rip(rig.Request(known: null));
            t.True($"offset {planted:+0;-0}: found from this disc, every song Accurate", r.FoundOffset == planted && All(r, 4, x => x.Status.Kind == RipStatusKind.Accurate), Show(r));
            t.True($"offset {planted:+0;-0}: handed over once, under the drive's key", rig.OffsetsFound.SequenceEqual([("FAKE|RIPPER|1.0", planted)]));
            t.True($"offset {planted:+0;-0}: the earlier songs are re-cut too", Enumerable.Range(1, 4).All(rig.IsTrue));
            var expected = new Dictionary<int, int>();
            for (var n = 1; n <= 4; n++)
                for (var s = rig.Disc.StartSector[n - 1] - 10; s < rig.Disc.StartSector[n - 1] + rig.Disc.Sectors[n - 1] + 10; s++)
                    if (s >= 0 && s < rig.Drive.Toc.LeadOutLba) expected[s] = expected.GetValueOrDefault(s) + 1;
            t.True($"offset {planted:+0;-0}: … without reading anything again", rig.Drive.Reads.Count == expected.Count && rig.Drive.Reads.All(kv => expected[kv.Key] == kv.Value));
            var finished = rig.Updates.All.Where(u => u.Finished is not null).Select(u => u.Finished!).ToList();
            t.True($"offset {planted:+0;-0}: song 1 waits (offset not known yet) and then gets its real result",
                finished[0] is { Number: 1, Path: null, LibraryId: null, Status: { Kind: RipStatusKind.NotChecked, Reason: RipStatus.OffsetNotKnownYet } }
                && finished.Last(f => f.Number == 1).Status.Kind == RipStatusKind.Accurate);
            t.True($"offset {planted:+0;-0}: songs 3 and 4 don't wait", finished.Count(f => f.Number is 3 or 4) == 2);
            t.True($"offset {planted:+0;-0}: temp folder empty, 4 files", rig.TempIsEmpty && rig.Files.Count == 4);
            var updates = rig.Updates.All;
            t.True($"offset {planted:+0;-0}: progress still only goes up, to 1", updates.Zip(updates.Skip(1)).All(p => p.Second.Fraction >= p.First.Fraction) && updates[^1].Fraction == 1);
        }

        using var throws = NewRig(driveOffset: 30);
        var kept = throws.Rip(throws.Request(known: null) with { OnOffsetFound = (_, _) => throw new InvalidOperationException("settings") });
        t.True("offset: a problem saving it doesn't stop the import", kept.FoundOffset == 30 && All(kept, 3, x => x.Status.Kind == RipStatusKind.Accurate), Show(kept));
    }

    private static void OffsetNeverFound(Check t)
    {
        using var rig = NewRig(driveOffset: 30);
        rig.Database.Result = rig.Known((i, crc) => i == 2 ? 0 : crc ^ 0x1234);   // two unknown pressings' checksums, none for song 3
        var r = rig.Rip(rig.Request(known: null));
        t.True("offset not found: the songs are saved, not checked, with the reason",
            r.Tracks.Count == 3 && r.Tracks.Take(2).All(x => x.Status is { Kind: RipStatusKind.NotChecked, Reason: RipStatus.OffsetNotFound }) && rig.Files.Count == 3, Show(r));
        t.Equal("offset not found: a song the database has nothing for is Not in CUETools Database", RipStatusKind.NotInDatabase, r.Tracks[2].Status.Kind);
        t.True("offset not found: … as the drive read them", rig.IsUncut(1) && rig.IsUncut(2) && rig.IsUncut(3));
        t.True("offset not found: nothing is saved for the drive", r.FoundOffset is null && rig.OffsetsFound.Count == 0);
        t.True("offset not found: the temp folder is empty", rig.TempIsEmpty);

        // One ticked song can't give an offset (two must agree): it isn't held back for nothing.
        using var one = NewRig(driveOffset: 30);
        var single = one.Rip(one.Request(known: null, songs: 2));
        t.True("offset: a single song can't find it, and isn't kept waiting", single.Tracks.Single().Status.Reason == RipStatus.OffsetNotFound
            && one.Updates.All.All(u => u.Finished?.Status.Reason != RipStatus.OffsetNotKnownYet), Show(single));
    }

    private const int Real = 6;   // the drive offset in the checks below

    /// <summary>Two pressings with the same table of contents hold the same audio 100 samples apart, so every song
    /// matches at two offsets. This disc's songs are right either way, but the drive's offset isn't known.</summary>
    private static void TwoPressings(Check t)
    {
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            rig.Database.Result = rig.Pressings([(5, 0), (200, 100)]);
            var r = rig.Rip(rig.Request(known: null));
            t.True("two pressings: every song is Accurate", All(r, 4, x => x.Status.Kind == RipStatusKind.Accurate), Show(r));
            t.True("two pressings: two offsets fit, so none is saved", r.FoundOffset is null && rig.OffsetsFound.Count == 0, $"{r.FoundOffset} {string.Join(", ", rig.OffsetsFound)}");
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            // The other pressing only has songs 3 and 4: the first two songs agree on one offset, and the doubt comes later.
            rig.Database.Result = rig.Pressings([(5, 0), (200, 100)], (p, s, crc) => p == 1 && s < 2 ? 0 : crc);
            var r = rig.Rip(rig.Request(known: null));
            t.True("two pressings: the songs read after the offset is in use still count", r.FoundOffset is null && rig.OffsetsFound.Count == 0
                && All(r, 4, x => x.Status.Kind == RipStatusKind.Accurate), Show(r));
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            var songsThen = -1;
            rig.Rip(rig.Request(known: null) with { OnOffsetFound = (_, _) => songsThen = rig.Files.Count });
            t.Equal("offset: handed over only after the last song", 4, songsThen);
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            // A song that wasn't read cleanly can still show the offset: a checksum that matches is the evidence.
            rig.Drive.Dead.Add(rig.Disc.StartSector[1] + 4);   // in song 2, and in the sectors read after song 1
            var r = rig.Rip(rig.Request(known: null, songs: [1, 2, 3]));
            t.True("offset: found from the songs whose checksum matches, also with a bad sector next to one", r.FoundOffset == Real
                && r.Tracks[0].Status.Kind == RipStatusKind.Accurate && r.Tracks[2].Status.Kind == RipStatusKind.Accurate, Show(r));
            t.Equal("offset: … and the song with the bad sector says so", "Couldn't read cleanly (1 bad sector)", r.Tracks[1].Status.Text);
        }
    }

    private static void WrongSavedOffset(Check t)
    {
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            var r = rig.Rip(rig.Request(known: 106));
            t.True("wrong saved offset: the right one is found and every song is Accurate", All(r, 4, x => x.Status.Kind == RipStatusKind.Accurate)
                && Enumerable.Range(1, 4).All(rig.IsTrue), Show(r));
            t.True("wrong saved offset: … and it replaces the saved one", r.FoundOffset == Real && rig.OffsetsFound.SequenceEqual([("FAKE|RIPPER|1.0", Real)]));
            t.True("wrong saved offset: … without reading anything again", rig.Drive.Reads.Values.Max() <= 2 && rig.TempIsEmpty && rig.Files.Count == 4);
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            rig.Database.Result = rig.Pressings([(5, 0), (200, 100)]);
            var r = rig.Rip(rig.Request(known: -300));
            t.True("wrong saved offset, two others fit: this disc is right, the saved one stays", All(r, 4, x => x.Status.Kind == RipStatusKind.Accurate)
                && r.FoundOffset is null && rig.OffsetsFound.Count == 0, Show(r));
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            using var stop = new CancellationTokenSource();
            rig.Drive.Before = lba => { if (lba == rig.Drive.FirstSectorOf(4)) stop.Cancel(); };
            var r = rig.Rip(rig.Request(known: 106), stop.Token);
            t.True("wrong saved offset, stopped after the right one was found: that one is saved", r.Stopped && r.FoundOffset == Real
                && rig.OffsetsFound.Count == 1 && r.Tracks.Count >= 2 && r.Tracks.All(x => x.Status.Kind == RipStatusKind.Accurate), Show(r));
        }
    }

    private static void RightSavedOffset(Check t)
    {
        var mismatch = RipStatus.CouldNotReadCleanly("it doesn't match the CUETools Database");
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            // Songs 1 and 2 only match the shifted pressing; song 3 matches this disc's own at the saved offset.
            rig.Database.Result = rig.Pressings([(5, 0), (200, 100)], (p, s, crc) => p == 0 && s < 2 ? crc ^ 1 : crc);
            var r = rig.Rip(rig.Request(known: Real));
            t.True("right saved offset: a shifted pressing doesn't replace it once a song matches it", r.FoundOffset is null && rig.OffsetsFound.Count == 0, Show(r));
            t.True("right saved offset: … and from then on it is used again", All(r, 4, x => x.Status.Kind == RipStatusKind.Accurate) && rig.IsTrue(3) && rig.IsTrue(4), Show(r));
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            rig.Database.Result = rig.Pressings([(5, 0), (200, 100)], (p, s, crc) => p == 0 && s > 0 ? crc ^ 1 : crc);
            var r = rig.Rip(rig.Request(known: Real));
            t.True("right saved offset: song 1 matches it, so it stays, and songs that match a shifted pressing are Accurate too", r.Tracks[0].Status.Kind == RipStatusKind.Accurate
                && r.Tracks.Skip(1).All(x => x.Status == RipStatus.Accurate(200)) && Enumerable.Range(1, 4).All(rig.IsTrue) && rig.OffsetsFound.Count == 0, Show(r));
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            rig.Database.Result = rig.Known((i, crc) => i == 0 ? crc ^ 1 : crc);   // song 1's copy differs: damaged
            var r = rig.Rip(rig.Request(known: Real));
            t.True("right saved offset, a damaged song: only that song says so", All(r, 4, x => x.Number == 1 ? x.Status == mismatch : x.Status.Kind == RipStatusKind.Accurate)
                && rig.IsTrue(1) && r.FoundOffset is null && rig.OffsetsFound.Count == 0, Show(r));
            var updates = rig.Updates.All;
            int Done(int song) => updates.FindIndex(u => u is { Step: RipSteps.Done, Finished.LibraryId: not null } && u.Track == song);
            t.True("right saved offset, a damaged song: it is finished as soon as another song matches", Done(1) >= 0 && Done(1) < Done(3), $"{Done(1)} {Done(3)}");
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            rig.Database.Result = rig.Known((_, crc) => crc ^ 1);
            var r = rig.Rip(rig.Request(known: Real));
            t.True("saved offset, nothing matches anywhere: finished at the saved offset as mismatches", All(r, 4, x => x.Status == mismatch && x.LibraryId is not null)
                && Enumerable.Range(1, 4).All(rig.IsTrue) && r.FoundOffset is null && rig.TempIsEmpty, Show(r));
        }
        using (var rig = NewRig(driveOffset: Real, sectors: [20, 25, 22, 21]))
        {
            rig.Database.Result = rig.Known((_, crc) => crc ^ 1);
            using var stop = new CancellationTokenSource();
            rig.Drive.Before = lba => { if (lba == rig.Drive.FirstSectorOf(4)) stop.Cancel(); };
            var r = rig.Rip(rig.Request(known: Real), stop.Token);
            t.True("saved offset in doubt, stopped: the songs already read are finished at the saved offset", r.Stopped && All(r, 3, x => x.Status == mismatch && x.LibraryId is not null)
                && rig.IsTrue(1) && rig.IsTrue(2) && rig.IsTrue(3) && rig.OffsetsFound.Count == 0 && rig.TempIsEmpty, Show(r));
        }
    }

    private static void NothingToFindTheOffsetWith(Check t)
    {
        foreach (var (status, kind, reason) in new[]
                 {
                     (CtdbLookupStatus.NotInDatabase, RipStatusKind.NotInDatabase, (string?)null),
                     (CtdbLookupStatus.Unavailable, RipStatusKind.NotChecked, RipStatus.Offline),
                 })
        {
            using var rig = NewRig(driveOffset: 30);
            rig.Database.Result = new CtdbLookupResult(status);
            var r = rig.Rip(rig.Request(known: null));
            t.True($"offset unknown, database {status}: the songs are saved with that status", All(r, 3, x => x.Status.Kind == kind && x.Status.Reason == reason && x.LibraryId is not null), Show(r));
            t.True($"offset unknown, database {status}: no song is kept waiting", rig.Updates.All.All(u => u.Finished?.Status.Reason != RipStatus.OffsetNotKnownYet));
        }

        using var fast = NewRig(driveOffset: 30);
        var f = fast.Rip(fast.Request(RipAccuracy.Fast, known: null));
        t.True("Fast only: Not checked (Fast only), no offset search", All(f, 3, x => x.Status is { Kind: RipStatusKind.NotChecked, Reason: RipStatus.FastOnly }) && f.FoundOffset is null, Show(f));
        t.Equal("Fast only: the database isn't asked", 0, fast.Database.Asked);

        using var broken = NewRig();
        broken.Database.Throw = new InvalidOperationException("boom");
        var b = broken.Rip(broken.Request());
        t.True("a look-up that breaks counts as offline", All(b, 3, x => x.Status.Reason == RipStatus.Offline), Show(b));
    }

    private static void SavedOffsetAlwaysApplies(Check t)
    {
        foreach (var (name, accuracy, status) in new[]
                 {
                     ("Fast only", RipAccuracy.Fast, CtdbLookupStatus.Found),
                     ("offline", RipAccuracy.FastChecked, CtdbLookupStatus.Unavailable),
                     ("not in the database", RipAccuracy.FastChecked, CtdbLookupStatus.NotInDatabase),
                 })
        {
            using var rig = NewRig(driveOffset: -1164);
            if (status != CtdbLookupStatus.Found) rig.Database.Result = new CtdbLookupResult(status);
            rig.Rip(rig.Request(accuracy, known: -1164));
            t.True($"saved offset: applied when {name}", rig.IsTrue(1) && rig.IsTrue(2) && rig.IsTrue(3));
        }
    }

    // ---- statuses ----------------------------------------------------------------------------------------------

    private static void Statuses(Check t)
    {
        // Song 2 covers sectors 20–44. One wrong read there is settled by re-reading (Careful).
        RipResult Careful(Action<Rig> set)
        {
            using var rig = NewRig();
            set(rig);
            return rig.Rip(rig.Request(RipAccuracy.CarefulChecked, 0, 2));
        }
        string One(Action<Rig> set) => Careful(set).Tracks.Single().Status.Text;

        t.Equal("status: Fixed and confirmed by the database = Accurate", "Accurate (confidence 7)", One(r => r.Drive.BadOnce.Add(35)));
        t.Equal("status: Fixed on a disc the database doesn't know = Fixed", "Fixed (re-read)",
            One(r => { r.Drive.BadOnce.Add(35); r.Database.Result = new CtdbLookupResult(CtdbLookupStatus.NotInDatabase); }));
        t.Equal("status: Fixed while offline = Fixed", "Fixed (re-read)",
            One(r => { r.Drive.BadOnce.Add(35); r.Database.Result = new CtdbLookupResult(CtdbLookupStatus.Unavailable); }));
        t.Equal("status: an Unsure sector that spoils the checksum = Couldn't read cleanly","Couldn't read cleanly (1 bad sector)", One(r => r.Drive.Random.Add(35)));
        t.Equal("status: … also offline", "Couldn't read cleanly (1 bad sector)",
            One(r => { r.Drive.Random.Add(35); r.Database.Result = new CtdbLookupResult(CtdbLookupStatus.Unavailable); }));
        t.Equal("status: a checksum that doesn't match = Couldn't read cleanly", "Couldn't read cleanly (it doesn't match the CUETools Database)",
            One(r => r.Database.Result = r.Known((_, crc) => crc ^ 1)));
        t.Equal("status: no entry for this song = Not in CUETools Database", "Not in CUETools Database", One(r => r.Database.Result = r.Known((i, crc) => i == 1 ? 0 : crc)));
        t.Equal("status: offline", "Couldn't check (offline)", One(r => r.Database.Result = new CtdbLookupResult(CtdbLookupStatus.Unavailable)));

        // A sector that stays Unsure, but whose kept value is right. The database's match confirms it, except where it
        // doesn't look: the first 10 sectors of the first song and the last 17 of the last one (67 sectors in all).
        // Songs: 0–19, 20–44, 45–66. With a read offset of +667 they sit 1.13 sectors later.
        const string accurate = "Accurate (confidence 7)", bad = "Couldn't read cleanly (1 bad sector)";
        foreach (var (name, song, offset, sector, expected) in new[]
                 {
                     ("in the middle of a song", 2, 0, 35, accurate),
                     ("at a middle song's start", 2, 0, 22, accurate),
                     ("at a middle song's end", 2, 0, 42, accurate),
                     ("in the first song's unchecked start", 1, 0, 2, bad),
                     ("at the end of the first song's unchecked start", 1, 0, 9, bad),
                     ("just after the first song's unchecked start", 1, 0, 10, accurate),
                     ("in the first song's unchecked start, offset +667", 1, 667, 11, bad),
                     ("just after the first song's unchecked start, offset +667", 1, 667, 12, accurate),
                     ("before the first song's first sample, offset +667", 1, 667, 0, accurate),
                     ("in the last song's unchecked end", 3, 0, 64, bad),
                     ("at the start of the last song's unchecked end", 3, 0, 50, bad),
                     ("just before the last song's unchecked end", 3, 0, 49, accurate),
                     ("just before the last song's unchecked end, offset +667", 3, 667, 50, accurate),
                 })
        {
            using var rig = NewRig(driveOffset: offset);
            rig.Drive.Doubtful.Add(sector);
            t.Equal($"status: an Unsure sector and a match, {name}", expected, rig.Rip(rig.Request(RipAccuracy.CarefulChecked, offset, song)).Tracks.Single().Status.Text);
        }
        foreach (var (name, set) in new (string, Action<Rig>)[]
                 {
                     ("no match", r => r.Database.Result = r.Known((_, crc) => crc ^ 1)),
                     ("no entry for the song", r => r.Database.Result = r.Known((i, crc) => i == 1 ? 0 : crc)),
                     ("disc not known", r => r.Database.Result = new CtdbLookupResult(CtdbLookupStatus.NotInDatabase)),
                     ("offline", r => r.Database.Result = new CtdbLookupResult(CtdbLookupStatus.Unavailable)),
                 })
            t.Equal($"status: an Unsure sector, {name}", bad, One(r => { r.Drive.Doubtful.Add(35); set(r); }));

        // Only a shifted pressing is known (its audio 700 samples later), as when CTDB counts all copies in one entry.
        t.Equal("status: a song that only matches a shifted pressing = Accurate", "Accurate (confidence 9)", One(r => r.Database.Result = r.Pressings([(9, 700)])));
        t.Equal("status: … entries that match at the same place count together", "Accurate (confidence 12)", One(r => r.Database.Result = r.Pressings([(9, 700), (3, 700), (5, -40)])));
        t.Equal("status: … a bad sector that the match covers is no trouble", "Accurate (confidence 9)", One(r => { r.Drive.Doubtful.Add(35); r.Database.Result = r.Pressings([(9, 700)]); }));
        t.Equal("status: … one before the matching part is", bad, One(r => { r.Drive.Doubtful.Add(20); r.Database.Result = r.Pressings([(9, 700)]); }));
        t.Equal("status: … and one after it, for a pressing shifted the other way", bad, One(r => { r.Drive.Doubtful.Add(44); r.Database.Result = r.Pressings([(9, -700)]); }));
        // It differs from the only other copy: that says nothing about which one is damaged. Two that agree do.
        CtdbLookupResult Others(Rig r, params int[] copies) => new(CtdbLookupStatus.Found, CdTests.Answer(copies.Select((c, i) => (c, new uint[] { 1, 2u + (uint)(i / 2), 3 })).ToArray()));
        t.Equal("status: differs from the only other copy = Not checked", "Not checked: too few copies to compare with", One(r => r.Database.Result = Others(r, 1)));
        t.Equal("status: … a bad sector still says so", bad, One(r => { r.Drive.Doubtful.Add(35); r.Database.Result = Others(r, 1); }));
        t.Equal("status: … two copies that agree against it", "Couldn't read cleanly (it doesn't match the CUETools Database)", One(r => r.Database.Result = Others(r, 1, 1)));
        using (var shifted = NewRig())
        {
            shifted.Database.Result = shifted.Pressings([(9, 700)]);
            shifted.Rip(shifted.Request(RipAccuracy.CarefulChecked, 0, 2));
            t.True("status: … and the song is saved at the drive's own offset", shifted.IsTrue(2) && shifted.OffsetsFound.Count == 0);
        }

        using var dead = NewRig();
        dead.Drive.Dead.UnionWith([35, 36]);
        var d = dead.Rip(dead.Request(RipAccuracy.Fast, 0, 2));
        t.Equal("status: unreadable sectors = Couldn't read cleanly, in Fast only too", "Couldn't read cleanly (2 bad sectors)", d.Tracks.Single().Status.Text);
        t.True("status: … the song is still imported", d.Tracks.Single().LibraryId is not null);
    }

    private static void MixedModeDisc(Check t)
    {
        // Track 1 is data, so CD track 3 is the database's second song.
        using var rig = NewRig(driveOffset: 102, sectors: [30, 20, 25, 22], dataTracks: 1);
        var r = rig.Rip(rig.Request(RipAccuracy.FastChecked, 102, 3));
        t.True("mixed-mode disc: CD track 3 is checked as the second song", r.Tracks.Single() is { Number: 3, Status.Kind: RipStatusKind.Accurate }, Show(r));
        t.True("mixed-mode disc: … and tagged 3 of 4", rig.Library.Get(r.Tracks[0].LibraryId!.Value) is { TrackNumber: 3, TrackCount: 4 });
        using var search = NewRig(driveOffset: 102, sectors: [30, 20, 25, 22], dataTracks: 1);
        var s = search.Rip(search.Request(known: null));
        t.True("mixed-mode disc: the offset is found from its songs", s.FoundOffset == 102 && All(s, 3, x => x.Status.Kind == RipStatusKind.Accurate), Show(s));
        t.True("mixed-mode disc: a data track can't be imported", search.Rip(search.Request(songs: 1)) is { Refused: true });

        // A real drive refuses to read the data track as audio.
        foreach (var accuracy in new[] { RipAccuracy.FastChecked, RipAccuracy.CarefulChecked })
        {
            using var refuses = NewRig(driveOffset: 102, sectors: [30, 20, 25, 22], dataTracks: 1);
            refuses.Drive.Dead.UnionWith(Enumerable.Range(0, 30));
            var asked = false;
            refuses.Drive.Before = lba => asked |= lba < 30;
            var c = refuses.Rip(refuses.Request(accuracy, 102));
            t.True($"mixed-mode disc, {accuracy}: the song after the data track is Accurate", All(c, 3, x => x.Status.Kind == RipStatusKind.Accurate), Show(c));
            t.True($"mixed-mode disc, {accuracy}: the data track is never read", !asked);
        }
    }

    /// <summary>10 sectors on each side of a song are read too, so it can be cut at any offset. A bad one there only
    /// matters if the song's own samples come from it.</summary>
    private static void BadSectorsInTheMargin(Check t)
    {
        // Song 1 covers sectors 0–19; with a read offset of +667 its samples reach into sector 21.
        foreach (var (name, accuracy, known, bad, clean) in new[]
                 {
                     ("not touched", RipAccuracy.FastChecked, (int?)667, 22, true),
                     ("not touched, careful", RipAccuracy.CarefulChecked, 667, 22, true),
                     ("touched", RipAccuracy.FastChecked, 667, 21, false),
                     ("touched, careful", RipAccuracy.CarefulChecked, 667, 21, false),
                     ("offset searched, not touched", RipAccuracy.FastChecked, null, 22, true),
                     ("offset searched, touched", RipAccuracy.FastChecked, null, 21, false),
                 })
        {
            using var rig = NewRig(driveOffset: 667, sectors: [20, 25, 22, 21]);
            rig.Drive.Dead.Add(bad);
            var r = rig.Rip(rig.Request(accuracy, known));
            t.Equal($"bad sector next to a song ({name})", clean ? "Accurate (confidence 7)" : "Couldn't read cleanly (1 bad sector)", r.Tracks[0].Status.Text);
            t.True($"bad sector next to a song ({name}): the others", r.Tracks[1].Status.Kind == RipStatusKind.CouldNotReadCleanly   // it is song 2's own
                && r.Tracks.Skip(2).All(x => x.Status.Kind == RipStatusKind.Accurate), Show(r));
        }
        using var fixedOne = NewRig(sectors: [20, 25, 22]);
        fixedOne.Database.Result = new CtdbLookupResult(CtdbLookupStatus.NotInDatabase);
        fixedOne.Drive.BadOnce.Add(25);
        var f = fixedOne.Rip(fixedOne.Request(RipAccuracy.CarefulChecked, 0, 1));
        t.Equal("a re-read sector next to a song doesn't make it Fixed", RipStatusKind.NotInDatabase, f.Tracks.Single().Status.Kind);
    }

    // ---- stopping ----------------------------------------------------------------------------------------------

    private static void Stopping(Check t)
    {
        using (var rig = NewRig())
        {
            using var stop = new CancellationTokenSource();
            rig.Encoder.OnEncode = (call, ct) => { if (call == 2) { stop.Cancel(); ct.WaitHandle.WaitOne(Patience); } };
            var r = rig.Rip(rig.Request() with { EjectWhenDone = true, AddToIpod = true }, stop.Token);
            t.True("stop while converting: stopped, no message", r is { Stopped: true, Message: null, Refused: false }, Show(r));
            t.True("stop while converting: the finished song is kept", r.Tracks.Count == 1 && r.Tracks[0].Number == 1 && File.Exists(r.Tracks[0].Path) && rig.Library.Count == 1, Show(r));
            t.True("stop while converting: nothing of the others is left", rig.Files.Count == 1 && rig.TempIsEmpty, string.Join(", ", rig.Files));
            t.True("stop: no eject", rig.Drive.Ejects == 0 && !r.Ejected);
        }
        using (var rig = NewRig())
        {
            using var stop = new CancellationTokenSource();
            rig.Encoder.OnTag = _ => { if (rig.Encoder.Tags.Count == 1) stop.Cancel(); };
            var r = rig.Rip(rig.Request(), stop.Token);
            t.True("stop while tagging: that song is discarded", r.Stopped && r.Tracks.Count == 0 && rig.Files.Count == 0 && rig.TempIsEmpty && rig.Library.Count == 0, Show(r));
        }
        using (var rig = NewRig())
        {
            using var stop = new CancellationTokenSource();
            rig.Drive.Before = lba => { if (lba == rig.Drive.FirstSectorOf(1)) stop.Cancel(); };
            var r = rig.Rip(rig.Request(), stop.Token);
            t.True("stop while reading: nothing is made", r.Stopped && r.Tracks.Count == 0 && rig.Files.Count == 0 && rig.TempIsEmpty);
            t.True("stop while reading: the drive is left alone at once", rig.Drive.Reads.Keys.Max() < 26);
        }
        using (var rig = NewRig())
        {
            var r = rig.Rip(rig.Request(), new CancellationToken(true));
            t.True("stop before it begins: nothing is read", r is { Stopped: true, Refused: false } && rig.Drive.Reads.Count == 0);
        }
    }

    private static void StoppingBeforeTheDatabaseAnswers(Check t)
    {
        foreach (var known in new int?[] { null, 30 })
        {
            using var rig = NewRig(driveOffset: 30);
            rig.Database.Pending = new TaskCompletionSource<CtdbLookupResult>().Task;   // it never answers
            using var stop = new CancellationTokenSource();
            rig.Drive.Before = lba => { if (lba == rig.Drive.FirstSectorOf(2)) stop.Cancel(); };   // song 1 is read and waits for the answer
            var r = rig.Rip(rig.Request(known: known) with { EjectWhenDone = true }, stop.Token);
            t.True($"stop while the database hasn't answered (offset {known?.ToString() ?? "unknown"}): it stops at once and leaves nothing",
                r is { Stopped: true, Message: null, FoundOffset: null } && r.Tracks.Count == 0 && rig.Files.Count == 0 && rig.TempIsEmpty && rig.Library.Count == 0 && rig.Drive.Ejects == 0, Show(r));
        }
    }

    /// <summary>A drive or disc that went away, but whose errors Windows words in a way Wheelhouse doesn't know: every
    /// read just fails.</summary>
    private static void UnknownDriveErrors(Check t)
    {
        foreach (var (name, toc) in new (string, Action<DiscDrive>)[]
                 {
                     ("can't be read", _ => throw new CdReadException(-1, "no")),
                     ("is another disc's", d => d.Toc = d.Toc with { LeadOutLba = d.Toc.LeadOutLba + 1 }),
                     ("says the drive is gone", _ => throw new CdReadException(-1, "gone", CdReadErrorKind.DriveGone)),
                 })
        {
            using var rig = NewRig(sectors: [20, 3000, 22]);
            rig.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected });
            var bad = false;
            var after = 0;
            using var firstDone = new ManualResetEventSlim();
            rig.OnUpdate = u => { if (u.Finished?.LibraryId is not null) firstDone.Set(); };
            rig.Drive.Before = lba =>
            {
                if (!bad && lba > 200) { firstDone.Wait(Patience); bad = true; }
                if (!bad) return;
                after++;
                throw new CdReadException(lba, "some other error");
            };
            rig.Drive.OnToc = _ => { if (bad) toc(rig.Drive); };
            var request = rig.Request() with { EjectWhenDone = true, AddToIpod = true };
            var r = rig.Rip(request);
            t.True($"every read fails and the table of contents {name}: stopped like a disc or drive that is gone",
                r.Stopped && r.Message == (name.Contains("drive") ? CdRipper.DriveUnplugged : CdRipper.DiscRemoved) && r.Tracks.Count == 1 && rig.Files.Count == 1 && rig.Library.Count == 1, Show(r));
            t.True($"every read fails and the table of contents {name}: soon, not after trying the whole song", after < 200, after.ToString());
            t.True($"every read fails and the table of contents {name}: nothing for the iPod, no eject", r.IpodsUpdated == 0 && rig.Drive.Ejects == 0);
        }

        // The same with the disc still there: a badly scratched disc. The import goes on, and the check stays rare.
        using (var rig = NewRig(sectors: [20, 1500, 22]))
        {
            rig.Drive.Dead.UnionWith(Enumerable.Range(100, 1000));
            var r = rig.Rip(rig.Request());
            t.True("a badly scratched disc: every song is imported, the damaged one says so", All(r, 3, x => x.LibraryId is not null) && !r.Stopped
                && r.Tracks[1].Status.Text == "Couldn't read cleanly (1000 bad sectors)", Show(r));
            t.True("a badly scratched disc: … the table of contents is only looked at now and then", rig.Drive.TocReads is > 1 and <= 8, rig.Drive.TocReads.ToString());
        }

        using (var rig = NewRig())
        {
            rig.Drive.Dead.UnionWith(Enumerable.Range(rig.Disc.StartSector[1], rig.Disc.Sectors[1]));
            var r = rig.Rip(rig.Request());
            t.True("a song of which nothing could be read: not imported, the others are", r.Tracks.Count == 3 && r.Tracks[1] is { Path: null, LibraryId: null, Status.Kind: RipStatusKind.Failed }
                && r.Tracks[0].LibraryId is not null && r.Tracks[2].LibraryId is not null && rig.Files.Count == 2 && rig.TempIsEmpty, Show(r));
        }
        foreach (var accuracy in new[] { RipAccuracy.Fast, RipAccuracy.CarefulChecked })
        {
            using var rig = NewRig();
            rig.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected });
            rig.Drive.Dead.UnionWith(Enumerable.Range(0, rig.Drive.Toc.LeadOutLba));
            var r = rig.Rip(rig.Request(accuracy) with { EjectWhenDone = true, AddToIpod = true });
            t.True($"nothing on the disc can be read ({accuracy}): no song imported, no iPod, no eject", All(r, 3, x => x.Status.Kind == RipStatusKind.Failed) && rig.Files.Count == 0
                && rig.Library.Count == 0 && r is { IpodsUpdated: 0, Ejected: false } && rig.Drive.Ejects == 0 && rig.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count == 0, Show(r));
        }
    }

    private static void StoppingWhileWaitingForTheOffset(Check t)
    {
        using var rig = NewRig(driveOffset: 30, sectors: [20, 25, 22, 21]);
        rig.Database.Result = rig.Known((_, crc) => crc ^ 0x1234);
        using var stop = new CancellationTokenSource();
        rig.Drive.Before = lba => { if (lba == rig.Drive.FirstSectorOf(4)) stop.Cancel(); };
        var r = rig.Rip(rig.Request(known: null) with { EjectWhenDone = true }, stop.Token);
        t.True("stop while waiting for the offset: the songs already read are saved, not thrown away",
            r.Stopped && r.Tracks.Select(x => x.Number).SequenceEqual([1, 2, 3]) && r.Tracks.All(x => x.LibraryId is not null && File.Exists(x.Path)), Show(r));
        t.True("stop while waiting for the offset: … as Not checked: drive offset not known yet", r.Tracks.All(x => x.Status is { Kind: RipStatusKind.NotChecked, Reason: RipStatus.OffsetNotKnownYet }));
        t.True("stop while waiting for the offset: … as the drive read them", rig.IsUncut(1) && rig.IsUncut(2) && rig.IsUncut(3));
        t.True("stop while waiting for the offset: the song being read is discarded, the temp folder is empty", rig.Files.Count == 3 && rig.TempIsEmpty && rig.Drive.Ejects == 0);

        // The same when the disc goes away, with the message.
        using var gone = NewRig(driveOffset: 30, sectors: [20, 25, 22, 21]);
        gone.Database.Result = gone.Known((_, crc) => crc ^ 0x1234);
        gone.Drive.Before = lba => { if (lba == gone.Drive.FirstSectorOf(4)) throw new CdReadException(lba, "gone", CdReadErrorKind.NoDisc); };
        var g = gone.Rip(gone.Request(known: null));
        t.True("disc taken out while waiting for the offset: the songs already read are saved too", g.Stopped && g.Message == CdRipper.DiscRemoved
            && All(g, 3, x => x.LibraryId is not null && x.Status.Reason == RipStatus.OffsetNotKnownYet) && gone.TempIsEmpty, Show(g));

        // Stop while the waiting songs are being finished (the offset has just been found): they are finished too.
        using var late = NewRig(driveOffset: 30, sectors: [20, 25, 22, 21]);
        using var stopLate = new CancellationTokenSource();
        late.Encoder.OnEncode = (call, _) => { if (call == 1) stopLate.Cancel(); };
        var l = late.Rip(late.Request(known: null), stopLate.Token);
        t.True("stop while the waiting songs are being finished: they are all kept, corrected",
            l.Stopped && l.FoundOffset == 30 && l.Tracks.Count >= 2 && l.Tracks.Take(2).All(x => x.Status.Kind == RipStatusKind.Accurate) && late.IsTrue(1) && late.IsTrue(2), Show(l));
        t.True("stop while the waiting songs are being finished: temp folder empty", late.TempIsEmpty && late.Files.Count == l.Tracks.Count);
    }

    private static void DiscGone(Check t)
    {
        foreach (var (kind, message) in new[] { (CdReadErrorKind.NoDisc, CdRipper.DiscRemoved), (CdReadErrorKind.DriveGone, CdRipper.DriveUnplugged) })
        {
            using var rig = NewRig();
            // Song 1 finishes first; then, while song 2 is being converted, the disc goes during song 3.
            using var converting2 = new ManualResetEventSlim();
            rig.Encoder.OnEncode = (call, ct) => { if (call == 2) { converting2.Set(); ct.WaitHandle.WaitOne(Patience); } };
            rig.Drive.Before = lba =>
            {
                if (lba != rig.Drive.FirstSectorOf(3)) return;
                converting2.Wait(Patience);
                throw new CdReadException(lba, "gone", kind);
            };
            var r = rig.Rip(rig.Request() with { EjectWhenDone = true });
            t.True($"{kind}: counts as Stop, with a message", r.Stopped && !r.Refused && r.Message == message, Show(r));
            t.True($"{kind}: finished songs stay, the rest leaves nothing", r.Tracks.Count == 1 && rig.Files.Count == 1 && rig.TempIsEmpty && rig.Drive.Ejects == 0, Show(r));
        }
    }

    // ---- files -------------------------------------------------------------------------------------------------

    private static void ExistingFiles(Check t)
    {
        using var rig = NewRig();
        var folder = Directory.CreateDirectory(Path.Combine(rig.Music, "The Band", "The Album")).FullName;
        var mine = Path.Combine(folder, "01 Song 1.mp3");
        File.WriteAllText(mine, "my own file");
        var r = rig.Rip(rig.Request());
        t.True("an existing file is never overwritten: the new one is \"(2)\"", File.ReadAllText(mine) == "my own file" && Path.GetFileName(r.Tracks[0].Path) == "01 Song 1 (2).mp3", r.Tracks[0].Path);

        // The name gets taken between choosing it and the move: it picks another.
        using var race = NewRig();
        Directory.CreateDirectory(Path.Combine(race.Music, "The Band", "The Album"));
        var taken = Path.Combine(race.Music, "The Band", "The Album", "02 Song 2.mp3");
        var ripper = race.Ripper();
        var asked = 0;
        ripper.FileExists = p =>
        {
            if (p == taken && asked++ == 0) { File.WriteAllText(taken, "just arrived"); return false; }
            return File.Exists(p);
        };
        var q = race.Rip(race.Request(), ripper: ripper);
        t.True("a name taken at the last moment: that file stays and the song gets another name",
            File.ReadAllText(taken) == "just arrived" && Path.GetFileName(q.Tracks[1].Path) == "02 Song 2 (2).mp3" && race.Files.Count == 4, Show(q));
    }

    /// <summary>Two discs of an album in one folder; another layout for the rest of a partly imported album; and two albums
    /// of the same name in the "Album" layout.</summary>
    private static void FolderLayouts(Check t)
    {
        using var rig = new Rig(0);
        var dash = RipFolderLayout.ArtistDashAlbum;
        rig.Rip(rig.Request(songs: [1]) with { DiscNumber = 1, DiscCount = 2, Layout = dash });
        rig.Rip(rig.Request(songs: [1]) with { DiscNumber = 2, DiscCount = 2, Layout = dash });
        t.True("layouts: both discs of a set go in one folder", rig.Files.SequenceEqual([@"The Band - The Album\1-01 Song 1.mp3", @"The Band - The Album\2-01 Song 1.mp3"]), string.Join(", ", rig.Files));
        var r = rig.Rip(rig.Request(songs: [2]) with { DiscNumber = 1, DiscCount = 2, Layout = RipFolderLayout.ArtistYearAlbum });
        t.True("layouts: the rest of an album under another layout goes in its folder, the first songs stay", r.Tracks.Single().LibraryId is not null && rig.Files.Count == 3
            && rig.Files.Contains(@"The Band\1999 - The Album\1-02 Song 2.mp3") && rig.Library.Count == 3, string.Join(", ", rig.Files));

        using var same = new Rig(0);
        same.Rip(same.Request(songs: [1]) with { Layout = RipFolderLayout.Album });
        var first = File.ReadAllBytes(Path.Combine(same.Music, "The Album", "01 Song 1.mp3"));
        r = same.Rip(same.Request(songs: [1]) with { Layout = RipFolderLayout.Album, AlbumArtist = "Others" });
        t.True("layouts: two albums of the same name share a folder, and nothing is overwritten", same.Files.SequenceEqual([@"The Album\01 Song 1 (2).mp3", @"The Album\01 Song 1.mp3"])
            && File.ReadAllBytes(Path.Combine(same.Music, "The Album", "01 Song 1.mp3")).AsSpan().SequenceEqual(first) && same.Library.Count == 2, string.Join(", ", same.Files));
    }

    private static void FailedSongs(Check t)
    {
        foreach (var (name, error, reason) in new (string, Exception, string)[]
                 {
                     ("converting", new RipEncodeException("ffmpeg couldn't convert it: bad"), "ffmpeg couldn't convert it: bad"),
                     ("disk full", new IOException("There is not enough space on the disk. : 'C:\\secret\\path'", unchecked((int)0x80070070)), "the disk is full"),
                     ("not allowed", new UnauthorizedAccessException("Access to the path 'C:\\x' is denied."), "Windows didn't allow writing there"),
                 })
        {
            using var rig = NewRig();
            rig.Encoder.Fail = n => n == 2 ? error : null;
            var r = rig.Rip(rig.Request() with { EjectWhenDone = true });
            t.True($"a song that fails ({name}): its reason, and the others carry on", r.Tracks.Count == 3 && r.Tracks[1] is { Number: 2, Path: null, LibraryId: null, Status.Kind: RipStatusKind.Failed }
                && r.Tracks[1].Status.Reason == reason && r.Tracks[0].LibraryId is not null && r.Tracks[2].LibraryId is not null, Show(r));
            t.True($"a song that fails ({name}): its temp files are gone", rig.Files.Count == 2 && rig.TempIsEmpty);
            t.True($"a song that fails ({name}): the import still completes", !r.Stopped && rig.Updates.All[^1].Fraction == 1);
        }

        using var cut = NewRig();
        cut.Encoder.Seconds = 3;   // the songs last about 0.3 s
        var c = cut.Rip(cut.Request());
        t.True("a converted file of the wrong length isn't imported", All(c, 3, x => x.Status.Kind == RipStatusKind.Failed) && cut.Files.Count == 0 && cut.Library.Count == 0, Show(c));
    }

    /// <summary>Something that listens to the library breaks while the song is being added: the file is in place, and the
    /// song is in the library all the same.</summary>
    private static void LibraryTrouble(Check t)
    {
        using var rig = NewRig();
        rig.Library.Changed += (_, e) =>
        {
            if (e.Kind == LibraryChangeKind.TracksAdded && rig.Library.Get(e.TrackIds.Single())!.TrackNumber == 2) throw new InvalidOperationException("boom");
        };
        var r = rig.Rip(rig.Request());
        t.True("library trouble after a song was added: it counts as imported, with its file and id", All(r, 3, x => x.Status.Kind == RipStatusKind.Accurate && File.Exists(x.Path)
            && x.LibraryId is { } id && rig.Library.Get(id)?.Path == x.Path) && rig.Library.Count == 3 && rig.TempIsEmpty, Show(r));
    }

    /// <summary>Temp folders left by a crash are cleared away at the next import, never one that is in use.</summary>
    private static void AbandonedTempFolders(Check t)
    {
        using var rig = NewRig();
        string Folder(string name, bool marker, bool old = false)
        {
            var path = Directory.CreateDirectory(Path.Combine(rig.Temp, name)).FullName;
            File.WriteAllText(Path.Combine(path, "01.samples"), "x");
            if (marker) File.WriteAllText(Path.Combine(path, "in-use"), "");
            if (old) Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
            return path;
        }
        var crashed = Folder("wheelhouse-rip-0123abcd", marker: true);
        var oldWithout = Folder("wheelhouse-rip-00000001", marker: false, old: true);
        var justMade = Folder("wheelhouse-rip-00000002", marker: false);
        var other = Folder("wheelhouse-rip-mine", marker: true, old: true);
        var another = Folder("wheelhouse-ripped-0123abcd", marker: true, old: true);
        var running = Folder("wheelhouse-rip-0123abce", marker: true, old: true);
        var part = Path.Combine(rig.Music, "~0123abcd.part");
        File.WriteAllText(part, "x");
        using (new FileStream(Path.Combine(running, "in-use"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r = rig.Rip(rig.Request());
            t.True("temp folders: the import works as usual", All(r, 3, x => x.LibraryId is not null), Show(r));
        }
        t.True("temp folders: an abandoned one is deleted", !Directory.Exists(crashed) && !Directory.Exists(oldWithout));
        t.True("temp folders: one in use by another import stays", Directory.Exists(running) && File.Exists(Path.Combine(running, "01.samples")));
        t.True("temp folders: one just made (maybe about to be used) stays", Directory.Exists(justMade));
        t.True("temp folders: other names stay", Directory.Exists(other) && Directory.Exists(another));
        t.True("temp folders: a stray .part file in the music folder is left alone", File.Exists(part));

        // Two imports at once: the second one doesn't touch the first one's folder.
        using var one = NewRig();
        using var two = NewRig(driveOffset: 0);
        one.Encoder.OnEncode = (call, _) =>
        {
            if (call == 1) new CdRipper(two.Library, two.Database, two.Encoder, null, one.Temp).RunAsync(two.Request(), null, CancellationToken.None).WaitAsync(Patience).GetAwaiter().GetResult();
        };
        var both = one.Rip(one.Request());
        t.True("temp folders: an import that starts during another doesn't disturb it", All(both, 3, x => x.LibraryId is not null) && two.Library.Count == 3 && one.TempIsEmpty, Show(both));
    }

    private static void Refusals(Check t)
    {
        using var rig = NewRig();
        var noConverter = new CdRipper(rig.Library, rig.Database, null, rig.Access, rig.Temp);
        var r = rig.Rip(rig.Request(), ripper: noConverter);
        t.True("ffmpeg missing: refused with the reason", r is { Refused: true, Stopped: false } && r.Message == CdRipper.ConverterMissing && r.Tracks.Count == 0);
        t.True("ffmpeg missing: the iPod page's wording", CdRipper.ConverterMissing.Split(", so ")[0] == IpodPageText.ConverterMissing.Split(", so ")[0]);
        t.True("ffmpeg missing: nothing is read or asked", rig.Drive.Reads.Count == 0 && rig.Drive.TocReads == 0 && rig.Database.Asked == 0);

        var aFile = Path.Combine(rig.Root, "a file");
        File.WriteAllText(aFile, "x");
        foreach (var (name, folder) in new[] { ("a file", aFile), ("inside a file", Path.Combine(aFile, "x")), ("blank", " "), ("not a full path", "Music"), ("too deep", @"C:\" + new string('r', 235)) })
        {
            var f = rig.Rip(rig.Request() with { Folder = folder });
            t.True($"a folder that can't be used ({name}) is refused up front", f.Refused && !string.IsNullOrEmpty(f.Message) && rig.Drive.Reads.Count == 0, f.Message);
        }
        t.True("no songs ticked: refused", rig.Rip(rig.Request() with { Songs = [] }).Refused);

        var before = rig.Request();
        rig.Drive.Toc = rig.Drive.Toc with { LeadOutLba = rig.Drive.Toc.LeadOutLba + 1 };
        var other = rig.Rip(before);
        t.True("another disc in the drive: refused, nothing read", other.Refused && other.Message == CdRipper.OtherDisc && rig.Drive.Reads.Count == 0, other.Message);
        t.True("refused: nothing is left in the folders", rig.Files.Count == 0 && rig.TempIsEmpty);
    }

    private static void Unexpected(Check t)
    {
        // The converting side breaks in a way nobody foresaw (here: the progress callback throws) while the drive is in
        // the middle of a read: the import waits for that read, stops, cleans up and passes the problem on.
        using (var rig = NewRig())
        {
            using var inRead = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var readsAfter = 0;
            var broken = false;
            rig.Drive.Before = lba =>
            {
                if (Volatile.Read(ref broken)) Interlocked.Increment(ref readsAfter);
                if (lba != rig.Drive.FirstSectorOf(2)) return;
                inRead.Set();
                release.Wait(Patience);
            };
            rig.Encoder.OnEncode = (_, _) => inRead.Wait(Patience);
            rig.OnUpdate = u =>
            {
                if (u.Finished is null) return;
                Volatile.Write(ref broken, true);
                throw new InvalidOperationException("boom");
            };
            var task = rig.Start(rig.Request());
            SpinWait.SpinUntil(() => Volatile.Read(ref broken), Patience);
            var returnedEarly = task.ContinueWith(_ => { }).Wait(200);   // must not: the drive is still reading
            release.Set();
            Exception? thrown = null;
            try { task.WaitAsync(Patience).GetAwaiter().GetResult(); }
            catch (Exception e) { thrown = e; }
            t.True("unexpected problem while converting: passed on, not hidden", thrown is InvalidOperationException { Message: "boom" }, thrown?.ToString());
            t.True("unexpected problem while converting: it waits for the read in progress, then reads nothing more", !returnedEarly && readsAfter == 0, $"{returnedEarly} {readsAfter}");
            t.True("unexpected problem while converting: the temp folder is empty", rig.TempIsEmpty);
        }
        using (var rig = NewRig())
        {
            rig.Drive.Before = lba => { if (lba == rig.Drive.FirstSectorOf(3)) throw new InvalidOperationException("boom"); };
            Exception? thrown = null;
            try { rig.Rip(rig.Request()); }
            catch (Exception e) { thrown = e; }
            t.True("unexpected problem while reading: passed on, temp folder empty", thrown is InvalidOperationException { Message: "boom" } && rig.TempIsEmpty, thrown?.ToString());
        }
    }

    // ---- after all songs ---------------------------------------------------------------------------------------

    private static void AddToIpod(Check t)
    {
        using var rig = NewRig();
        rig.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected, Selection = new IpodSelection { Artists = ["Someone"] }, Fingerprint = "keep" });
        rig.Ipods.Save("guid:2", new IpodDeviceRecord { Mode = IpodSyncMode.EntireLibrary });
        var r = rig.Rip(rig.Request() with { AddToIpod = true });
        var selected = rig.Ipods.Load("guid:1")!;
        t.Equal("add to iPod: one iPod in Selected mode was updated", 1, r.IpodsUpdated);
        t.True("add to iPod: the album is ticked, the rest of its notes stay", selected.Selection.AlbumKeys.Count == 1 && selected.Selection.Artists.SequenceEqual(["Someone"]) && selected.Fingerprint == "keep");
        t.True("add to iPod: it selects exactly the imported songs", IpodSyncSelection.Chosen(rig.Library, IpodSyncMode.Selected, selected.Selection).SetEquals(r.Tracks.Select(x => x.LibraryId!.Value)));
        t.True("add to iPod: the picker shows it ticked", IpodSyncSelection.PickerRows(rig.Library, selected.Selection).Albums.Single() is { Ticked: true, Songs: 3 });
        t.Equal("add to iPod: an iPod that gets the entire library needs nothing", 0, rig.Ipods.Load("guid:2")!.Selection.AlbumKeys.Count);
        var again = rig.Rip(rig.Request() with { AddToIpod = true });
        t.True("add to iPod: importing it again adds it only once", again.IpodsUpdated == 0 && rig.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count == 1);

        using (var busy = NewRig())
        {
            busy.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected });
            busy.SyncRunner.Gate = new ManualResetEventSlim(false);
            var sync = Task.Run(() => busy.Access.Sync("", null!, null!, null, CancellationToken.None, false));
            SpinWait.SpinUntil(() => busy.SyncRunner.Calls.Count == 1, 5000);
            var during = busy.Rip(busy.Request() with { AddToIpod = true });
            t.True("add to iPod during a sync: the import ends without waiting for it", !sync.IsCompleted && during is { Stopped: false, IpodsUpdated: 1 }, Show(during));
            busy.SyncRunner.Gate.Set();
            sync.GetAwaiter().GetResult();
            t.Equal("add to iPod during a sync: ticked once the sync has ended", 1, busy.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count);
        }

        using var va = NewRig();
        va.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected });
        var v = va.Rip(va.Request() with { AddToIpod = true, Compilation = true, AlbumArtist = "", Songs = [new(1, "A", "Ann"), new(2, "B", "Bob")] });
        t.True("add to iPod: a compilation without an album artist is one album", v.IpodsUpdated == 1 && va.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count == 1
            && IpodSyncSelection.Chosen(va.Library, IpodSyncMode.Selected, va.Ipods.Load("guid:1")!.Selection).Count == 2);
        t.True("compilation: under Compilations, tagged as one, songs keep their artists", va.Files[0] == @"Compilations\The Album\01 A.mp3"
            && va.Library.Snapshot().All(x => x is { Compilation: true, AlbumArtist: "Various Artists" }) && va.Library.Snapshot().Any(x => x.Artist == "Bob"), string.Join(", ", va.Files));

        using var none = NewRig();
        none.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected });
        none.Encoder.Fail = _ => new RipEncodeException("no");
        none.Rip(none.Request() with { AddToIpod = true });
        t.Equal("add to iPod: nothing imported = nothing ticked", 0, none.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count);
        none.Encoder.Fail = null;
        none.Rip(none.Request());
        t.Equal("add to iPod: off = nothing ticked", 0, none.Ipods.Load("guid:1")!.Selection.AlbumKeys.Count);

        // Notes that could only be read from a backup copy are left alone, as the iPod page does: saving them would make
        // the old copy look current, and plays could then be counted twice.
        var path = none.Ipods.PathFor("guid:1");
        none.Ipods.Save("guid:1", new IpodDeviceRecord { Mode = IpodSyncMode.Selected, Fingerprint = "newer" });
        File.WriteAllText(path, "{ damaged");
        var edited = none.Ipods.EditAll(x => { x.Fingerprint = "edited"; return true; });
        t.True("add to iPod: notes read from a backup copy aren't saved over", edited == 0 && none.Ipods.Load("guid:1")!.LoadedFromBackup);
    }

    private static void Ejecting(Check t)
    {
        using var rig = NewRig();
        t.True("eject: not when the setting is off", !rig.Rip(rig.Request()).Ejected && rig.Drive.Ejects == 0);
        var filesWhenEjected = 0;
        rig.Drive.OnEject = () => filesWhenEjected = rig.Files.Count;
        var r = rig.Rip(rig.Request() with { EjectWhenDone = true });
        t.True("eject: once, after the last song is in place", r.Ejected && rig.Drive.Ejects == 1 && filesWhenEjected == 6);
        rig.Drive.OnEject = () => throw new CdReadException(-1, "stuck");
        var stuck = rig.Rip(rig.Request() with { EjectWhenDone = true });
        t.True("eject: a drive that won't is only a message", stuck is { Ejected: false, Stopped: false, Message: CdRipper.CouldNotEject } && All(stuck, 3, x => x.LibraryId is not null));
        rig.Drive.OnEject = null;
        rig.Encoder.Fail = _ => new RipEncodeException("no");
        t.True("eject: not when no song was imported", !rig.Rip(rig.Request() with { EjectWhenDone = true }).Ejected);
    }

    // ---- settings ----------------------------------------------------------------------------------------------

    private static void Settings(Check t)
    {
        var s = new AppSettings();
        t.True("settings: the defaults are FLAC, Careful + checked, no eject, no iPod, the first music folder",
            RipSettings.Format(s) == new RipFormat(RipCodec.Flac) && RipSettings.Accuracy(s) == RipAccuracy.CarefulChecked && !RipSettings.EjectWhenDone(s) && !RipSettings.AddToIpod(s)
            && RipSettings.Folder(s, [@"D:\Music", @"D:\More"]) == @"D:\Music" && RipSettings.Folder(s, []) is null);
        RipSettings.SetFormat(s, new RipFormat(RipCodec.Mp3, 192));
        RipSettings.SetFormat(s, new RipFormat(RipCodec.Alac));
        t.True("settings: choosing ALAC keeps the bit rate for next time", RipSettings.Format(s) == new RipFormat(RipCodec.Alac) && s.RipBitrate == 192);
        RipSettings.SetFormat(s, new RipFormat(RipCodec.Flac));
        t.True("settings: … and so does FLAC", RipSettings.Format(s) == new RipFormat(RipCodec.Flac) && s.RipBitrate == 192);
        t.Equal("settings: the folders are Artist \\ Album unless chosen", RipFolderLayout.ArtistAlbum, RipSettings.FolderLayout(s));
        s.RipFolderLayout = RipFolderLayout.ArtistYearAlbum;
        s.RipFormat = RipCodec.Aac;
        s.RipAccuracy = RipAccuracy.Fast;
        s.RipFolder = @"D:\CDs";
        s.RipEjectWhenDone = s.RipAddToIpod = true;
        var drive = new DriveIdentity("FAKE", "RIPPER", "1.0");
        RipSettings.SetOffset(s, drive.Key, -1164);
        RipSettings.SetOffset(s, "OTHER|DRIVE|2", 9999);
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-cdset-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var store = new SettingsStore(dir);
            store.Save(s);
            var back = store.Load();
            t.True("settings: they are saved and read back", RipSettings.Format(back) == new RipFormat(RipCodec.Aac, 192) && RipSettings.Accuracy(back) == RipAccuracy.Fast
                && RipSettings.Folder(back, [@"D:\Music"]) == @"D:\CDs" && RipSettings.EjectWhenDone(back) && RipSettings.AddToIpod(back) && RipSettings.OffsetFor(back, drive) == -1164);
            t.Equal("settings: … the folder layout too", RipFolderLayout.ArtistYearAlbum, back.RipFolderLayout);
            t.True("settings: … by its name", File.ReadAllText(Path.Combine(dir, "settings.json")).Contains("\"RipFolderLayout\": \"ArtistYearAlbum\"", StringComparison.Ordinal));
            AppSettings Read(string name, string value)
            {
                File.WriteAllText(Path.Combine(dir, "settings.json"), $$"""{ "Volume": 0.25, "{{name}}": {{value}}, "RipBitrate": 128 }""");
                return store.Load();
            }
            foreach (var (name, get) in new (string, Func<AppSettings, object?>)[]
                     { ("RipFormat", x => x.RipFormat), ("RipAccuracy", x => x.RipAccuracy), ("RipFolderLayout", x => x.RipFolderLayout) })
            {
                foreach (var unknown in new[] { "\"Wavpack\"", "\"77\"", "77", "-1", "1.5", "99999999999", "\"\"", "null", "true", "[1, 2]", "{ \"a\": [1] }" })
                {
                    var loaded = Read(name, unknown);
                    t.True($"settings: {name} {unknown} counts as not set, and the other settings stay", get(loaded) is null && loaded is { Volume: 0.25, RipBitrate: 128 });
                }
            }
            // As before: names in any case, and numbers.
            foreach (var (text, codec) in new[] { ("\"Alac\"", RipCodec.Alac), ("\"Aac\"", RipCodec.Aac), ("\"mp3\"", RipCodec.Mp3), ("\"Flac\"", RipCodec.Flac), ("2", RipCodec.Mp3), ("\"1\"", RipCodec.Aac) })
                t.Equal($"settings: the format {text} is read", codec, Read("RipFormat", text).RipFormat);
            foreach (var (text, accuracy) in new[] { ("\"CarefulChecked\"", RipAccuracy.CarefulChecked), ("\"FASTCHECKED\"", RipAccuracy.FastChecked), ("2", RipAccuracy.Fast) })
                t.Equal($"settings: the accuracy {text} is read", accuracy, Read("RipAccuracy", text).RipAccuracy);
            static bool Same<T>(T[] values, Func<T, T?> saved) where T : struct => values.All(v => EqualityComparer<T?>.Default.Equals(v, saved(v)));
            AppSettings Again(AppSettings x) { store.Save(x); return store.Load(); }
            t.True("settings: every format, accuracy and folder layout is saved and read back", Same(Enum.GetValues<RipCodec>(), v => Again(new AppSettings { RipFormat = v }).RipFormat)
                && Same(Enum.GetValues<RipAccuracy>(), v => Again(new AppSettings { RipAccuracy = v }).RipAccuracy)
                && Same(Enum.GetValues<RipFolderLayout>(), v => Again(new AppSettings { RipFolderLayout = v }).RipFolderLayout)
                && Again(new AppSettings()) is { RipFormat: null, RipAccuracy: null, RipFolderLayout: null });
            store.Save(new AppSettings { RipFormat = RipCodec.Flac, RipAccuracy = RipAccuracy.FastChecked });
            var text1 = File.ReadAllText(Path.Combine(dir, "settings.json"));
            t.True("settings: … by name", text1.Contains("\"RipFormat\": \"Flac\"", StringComparison.Ordinal) && text1.Contains("\"RipAccuracy\": \"FastChecked\"", StringComparison.Ordinal));
            store.Save(s);
            t.True("settings: an impossible offset isn't saved", back.DriveOffsets!.Count == 1);
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{ "RipBitrate": 100, "DriveOffsets": { "FAKE|RIPPER|1.0": 5881, "||": 30 } }""");
            var odd = store.Load();
            t.True("settings: odd values in the file count as not set", RipSettings.Format(odd) == RipFormat.Default && odd.RipBitrate is null && RipSettings.OffsetFor(odd, drive) is null);
            RipSettings.SetOffset(odd, DriveIdentity.Unknown.Key, 30);
            t.True("settings: a drive that won't say what it is gets no saved offset", odd.DriveOffsets!.Count == 0 && RipSettings.OffsetFor(odd, DriveIdentity.Unknown) is null);

            // A saved offset is replaced only when two different discs agree.
            var o = new AppSettings();
            RipSettings.OffsetFound(o, drive.Key, 6, "disc A");
            t.True("offset found: nothing saved yet = saved at once", RipSettings.OffsetFor(o, drive) == 6 && o.DriveOffsetDoubts is not { Count: > 0 });
            RipSettings.OffsetFound(o, drive.Key, 106, "disc B");
            RipSettings.OffsetFound(o, drive.Key, 106, "disc B");
            t.Equal("offset found: one disc, also twice, doesn't replace the saved one", 6, RipSettings.OffsetFor(o, drive));
            store.Save(o);
            o = store.Load();
            t.True("offset found: … what it said is remembered", o.DriveOffsetDoubts!.Single() is { Key: "FAKE|RIPPER|1.0", Value: { Offset: 106, DiscId: "disc B" } });
            RipSettings.OffsetFound(o, drive.Key, -20, "disc C");
            t.Equal("offset found: another disc with yet another offset doesn't either", 6, RipSettings.OffsetFor(o, drive));
            RipSettings.OffsetFound(o, drive.Key, -20, "disc D");
            t.True("offset found: two different discs that agree replace it", RipSettings.OffsetFor(o, drive) == -20 && o.DriveOffsetDoubts!.Count == 0);
            RipSettings.OffsetFound(o, drive.Key, 106, "disc B");
            RipSettings.OffsetConfirmed(o, drive.Key);
            RipSettings.OffsetFound(o, drive.Key, 106, "disc E");
            t.Equal("offset found: a disc that matched at the saved one in between starts the count again", -20, RipSettings.OffsetFor(o, drive));
            RipSettings.OffsetFound(o, DriveIdentity.Unknown.Key, 30, "disc A");
            RipSettings.OffsetFound(o, "OTHER|DRIVE|2", 9999, "disc A");
            t.True("offset found: none for an unknown drive, or one that can't be", o.DriveOffsets!.Count == 1);
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{ "DriveOffsetDoubts": { "FAKE|RIPPER|1.0": null, "A|B|C": { "Offset": 9999, "DiscId": "x" }, "D|E|F": { "Offset": 3 } } }""");
            t.Equal("offset found: odd notes in the file are dropped", 0, store.Load().DriveOffsetDoubts!.Count);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
