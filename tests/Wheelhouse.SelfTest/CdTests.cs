using System.Text.Json;
using Wheelhouse.Cd;
using Wheelhouse.Core.Conversion;

namespace Wheelhouse.SelfTest;

/// <summary>
/// CD ripping, group A (pure logic): the TOC and disc ids, AccurateRip CRCs / dBAR / matching, the offset finder,
/// careful reading on a fake drive, file names and the ffmpeg arguments. Expected disc ids and CRCs come from
/// Fixtures/Cd/*.json, written by tests/tools/make_cd_fixtures.py (a separate Python implementation). No real drive,
/// no network: <see cref="FakeCdDrive"/> stands in for the CD drive.
/// </summary>
public static class CdTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("CD ripping (TOC, disc ids, AccurateRip, careful reading, names):");
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Cd");
        TocHelpers(t);
        DiscIdChecks(t, dir);
        CrcChecks(t, dir);
        DbarChecks(t);
        OffsetChecks(t);
        ReaderChecks(t);
        NamingChecks(t);
        ArgumentChecks(t);
        CdTextTests.Run(t);
        CdLookupTests.Run(t);
    }

    private static CdToc Toc(int leadOut, params (int Number, int Lba, bool Audio)[] tracks) =>
        new(tracks.Select(x => new CdTrack(x.Number, x.Lba, x.Audio)).ToList(), leadOut);

    // ---- Task 1: TOC + disc ids ----------------------------------------------------------------------------

    private static void TocHelpers(Check t)
    {
        var plain = Toc(1000, (1, 0, true), (2, 300, true), (3, 650, true));
        t.Equal("toc: 3 audio tracks", 3, plain.AudioTracks.Count);
        t.Equal("toc: first audio track", 1, plain.FirstAudio?.Number);
        t.Equal("toc: last audio track", 3, plain.LastAudio?.Number);
        t.Equal("toc: track 2 is 350 sectors", 350, plain.LengthSectors(2));
        t.Equal("toc: last track runs to the lead-out", 350, plain.LengthSectors(3));
        t.True("toc: a plain disc isn't enhanced", !plain.IsEnhanced);

        var enhanced = Toc(120000, (1, 0, true), (2, 18000, true), (3, 36500, true), (4, 51000, true), (5, 81000, false));
        t.True("toc: audio then a data track = enhanced CD", enhanced.IsEnhanced);
        t.Equal("toc: enhanced CD has 4 audio tracks", 4, enhanced.AudioTracks.Count);
        t.Equal("toc: enhanced CD's audio ends 11400 sectors before the data track", 81000 - 11400, enhanced.AudioLeadOutLba);
        t.Equal("toc: enhanced CD's last audio track stops at the session gap", 81000 - 11400 - 51000, enhanced.LengthSectors(4));
        t.Equal("toc: last audio of an enhanced CD", 4, enhanced.LastAudio?.Number);
    }

    private static void DiscIdChecks(Check t, string dir)
    {
        // The worked example in MusicBrainz's "Disc ID Calculation" documentation
        // (https://musicbrainz.org/doc/Disc_ID_Calculation): first track 1, last track 6, lead-out offset 95462,
        // track offsets 150, 15363, 32314, 46592, 63414, 80489 (offsets there include the 150-sector pregap, so the
        // LBAs here are 150 less), disc id 49HHV7Eb8UKF3aQiNmu1GR8vKTY-.
        var example = Toc(95462 - 150, (1, 0, true), (2, 15363 - 150, true), (3, 32314 - 150, true), (4, 46592 - 150, true),
            (5, 63414 - 150, true), (6, 80489 - 150, true));
        t.Equal("MusicBrainz disc id: the documentation's worked example", "49HHV7Eb8UKF3aQiNmu1GR8vKTY-", DiscIds.MusicBrainz(example));

        var path = Path.Combine(dir, "discids.json");
        if (!File.Exists(path)) { t.True("CD fixtures found (Fixtures/Cd/discids.json)", false, path); return; }
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var e in doc.RootElement.GetProperty("tocs").EnumerateArray())
        {
            var name = e.GetProperty("name").GetString();
            var toc = new CdToc(e.GetProperty("tracks").EnumerateArray()
                    .Select(x => new CdTrack(x.GetProperty("number").GetInt32(), x.GetProperty("lba").GetInt32(), x.GetProperty("audio").GetBoolean()))
                    .ToList(),
                e.GetProperty("leadout").GetInt32());
            t.Equal($"disc ids ({name}): MusicBrainz = fixture", e.GetProperty("musicbrainz").GetString(), DiscIds.MusicBrainz(toc));
            t.Equal($"disc ids ({name}): CDDB = fixture", e.GetProperty("cddb").GetString(), DiscIds.Cddb(toc).ToString("x8"));
            var ar = DiscIds.AccurateRip(toc);
            t.Equal($"disc ids ({name}): AccurateRip id1 = fixture", e.GetProperty("accuraterip_id1").GetString(), ar.Id1.ToString("x8"));
            t.Equal($"disc ids ({name}): AccurateRip id2 = fixture", e.GetProperty("accuraterip_id2").GetString(), ar.Id2.ToString("x8"));
            t.Equal($"disc ids ({name}): AccurateRip audio track count = fixture", e.GetProperty("accuraterip_count").GetInt32(), ar.AudioCount);
        }

        // Enhanced CD: MusicBrainz leaves the data track out and puts the lead-out at the data track's start - 11400.
        var enhanced = Toc(120000, (1, 0, true), (2, 18000, true), (3, 36500, true), (4, 51000, true), (5, 81000, false));
        var audioOnly = Toc(81000 - 11400, (1, 0, true), (2, 18000, true), (3, 36500, true), (4, 51000, true));
        t.Equal("MusicBrainz: enhanced CD = its audio tracks with lead-out at data start − 11400", DiscIds.MusicBrainz(audioOnly), DiscIds.MusicBrainz(enhanced));
        t.Equal("AccurateRip: enhanced CD counts audio tracks only", 4, DiscIds.AccurateRip(enhanced).AudioCount);
        t.True("AccurateRip: enhanced CD's ids use the real lead-out", DiscIds.AccurateRip(enhanced).Id1 != DiscIds.AccurateRip(audioOnly).Id1);
        t.Equal("CDDB: enhanced CD counts the data track too", 5u, DiscIds.Cddb(enhanced) & 0xFF);

        // Mixed mode (data track first): MusicBrainz keeps it (only a trailing data track is dropped, as libdiscid).
        var mixed = Toc(70000, (1, 0, false), (2, 21000, true), (3, 40500, true), (4, 52345, true));
        var mixedAudio = Toc(70000, (2, 21000, true), (3, 40500, true), (4, 52345, true));
        t.True("MusicBrainz: a leading data track stays in", DiscIds.MusicBrainz(mixed) != DiscIds.MusicBrainz(mixedAudio));
        t.True("toc: mixed mode isn't enhanced; audio runs to the lead-out", !mixed.IsEnhanced && mixed.AudioLeadOutLba == 70000);
        t.Equal("toc: mixed mode's first audio track", 2, mixed.FirstAudio?.Number);

        // MusicBrainz's example disc: id1 000513be → folders e/b/3.
        t.Equal("AccurateRip URL format", "http://www.accuraterip.com/accuraterip/e/b/3/dBAR-006-000513be-001b2231-3404f606.bin",
            DiscIds.AccurateRipUrl(example));
    }

    // ---- Task 2: AccurateRip CRCs, dBAR, matching, offsets -----------------------------------------------------

    /// <summary>The fixture script's samples: a 32-bit LCG (state * 1664525 + 1013904223), one sample per state.</summary>
    private static uint[] Lcg(uint seed, int count)
    {
        var s = seed;
        var a = new uint[count];
        for (var i = 0; i < count; i++) { s = unchecked(s * 1664525u + 1013904223u); a[i] = s; }
        return a;
    }

    private static byte[] Bytes(uint[] samples)
    {
        var b = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, b, 0, b.Length);   // little-endian on Windows/x64, as a CD's PCM
        return b;
    }

    private static void CrcChecks(Check t, string dir)
    {
        var path = Path.Combine(dir, "accuraterip-crcs.json");
        if (!File.Exists(path)) { t.True("CD fixtures found (Fixtures/Cd/accuraterip-crcs.json)", false, path); return; }
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var e in doc.RootElement.GetProperty("tracks").EnumerateArray())
        {
            var name = e.GetProperty("name").GetString();
            var data = Bytes(Lcg(e.GetProperty("seed").GetUInt32(), e.GetProperty("sectors").GetInt32() * 588));
            foreach (var c in e.GetProperty("crcs").EnumerateArray())
            {
                var index = c.GetProperty("index").GetInt32();
                var count = c.GetProperty("count").GetInt32();
                var crc = AccurateRip.Crc(data, index, count);
                t.Equal($"AccurateRip CRC v1, track {name} as {index + 1} of {count} = fixture", c.GetProperty("v1").GetString(), crc.V1.ToString("x8"));
                t.Equal($"AccurateRip CRC v2, track {name} as {index + 1} of {count} = fixture", c.GetProperty("v2").GetString(), crc.V2.ToString("x8"));
            }
        }

        // Skipping: 5 × 588 − 1 = 2939 samples at the start of the disc's first track, 5 × 588 = 2940 at the end of the last.
        var samples = Lcg(7, 12 * 588);
        var n = samples.Length;
        ArCrc With(int index, uint value, int track, int count)
        {
            var copy = (uint[])samples.Clone();
            copy[index] = value;
            return AccurateRip.Crc(Bytes(copy), track, count);
        }
        var first = AccurateRip.Crc(Bytes(samples), 0, 3);
        t.Equal("CRC: first track ignores sample 2939 (1-based)", first, With(2938, 12345, 0, 3));
        t.True("CRC: first track counts sample 2940 (1-based)", first != With(2939, 12345, 0, 3));
        var middle = AccurateRip.Crc(Bytes(samples), 1, 3);
        t.True("CRC: a middle track counts its first sample", middle != With(0, 12345, 1, 3));
        t.True("CRC: a middle track counts its last sample", middle != With(n - 1, 12345, 1, 3));
        var last = AccurateRip.Crc(Bytes(samples), 2, 3);
        t.Equal("CRC: last track ignores its last 2940 samples", last, With(n - 2940, 12345, 2, 3));
        t.True("CRC: last track counts the sample before those", last != With(n - 2941, 12345, 2, 3));
    }

    /// <summary>A dBAR file by hand: per pressing a header (track count, id1, id2, CDDB id), then per track
    /// confidence (1 byte) + CRC + frame-450 CRC (all little-endian).</summary>
    internal static byte[] Dbar(params (uint Id1, uint Id2, uint Cddb, (byte Conf, uint Crc, uint F450)[] Tracks)[] pressings)
    {
        var b = new List<byte>();
        foreach (var p in pressings)
        {
            b.Add((byte)p.Tracks.Length);
            b.AddRange(BitConverter.GetBytes(p.Id1));
            b.AddRange(BitConverter.GetBytes(p.Id2));
            b.AddRange(BitConverter.GetBytes(p.Cddb));
            foreach (var tr in p.Tracks)
            {
                b.Add(tr.Conf);
                b.AddRange(BitConverter.GetBytes(tr.Crc));
                b.AddRange(BitConverter.GetBytes(tr.F450));
            }
        }
        return b.ToArray();
    }

    private static void DbarChecks(Check t)
    {
        var one = AccurateRip.ParseDbar(Dbar((0x513be, 0x1b2231, 0x3404f606, [(12, 0xAABBCCDD, 0x11111111), (3, 0x01020304, 0x22222222)])));
        t.Equal("dBAR: one pressing", 1, one.Pressings.Count);
        t.Equal("dBAR: its track count", 2, one.Pressings[0].Tracks.Count);
        t.Equal("dBAR: id1", 0x513beu, one.Pressings[0].Id1);
        t.Equal("dBAR: id2", 0x1b2231u, one.Pressings[0].Id2);
        t.Equal("dBAR: CDDB id", 0x3404f606u, one.Pressings[0].Cddb);
        t.Equal("dBAR: confidence", 12, one.Pressings[0].Tracks[0].Confidence);
        t.Equal("dBAR: CRC", 0xAABBCCDDu, one.Pressings[0].Tracks[0].Crc);
        t.Equal("dBAR: frame-450 CRC", 0x22222222u, one.Pressings[0].Tracks[1].Frame450Crc);

        var three = AccurateRip.ParseDbar(Dbar(
            (1, 2, 3, [(5, 0x100, 0), (5, 0x200, 0)]),
            (1, 2, 3, [(9, 0x101, 0), (2, 0x201, 0)]),
            (1, 2, 3, [(1, 0x102, 0), (40, 0x202, 0)])));
        t.Equal("dBAR: three pressings", 3, three.Pressings.Count);
        t.Equal("dBAR: third pressing's second track", 0x202u, three.Pressings[2].Tracks[1].Crc);
        t.Equal("dBAR: nothing = no pressings", 0, AccurateRip.ParseDbar([]).Pressings.Count);
        var cut = Dbar((1, 2, 3, [(5, 0x100, 0), (5, 0x200, 0)]));
        t.True("dBAR: a cut-off file is refused", Throws<FormatException>(() => AccurateRip.ParseDbar(cut.AsSpan(0, cut.Length - 3))));
        var empty = Dbar((1, 2, 3, []));
        string? emptyMessage = null;
        try { AccurateRip.ParseDbar(empty); } catch (FormatException ex) { emptyMessage = ex.Message; }
        t.True("dBAR: a pressing with no tracks is refused with its own message", emptyMessage?.Contains("no tracks") == true, emptyMessage);

        // Matching: v1 matches pressing 1 (confidence 5); v2 matches pressing 2 (confidence 9) → best = 9 by v2.
        var dbar = AccurateRip.ParseDbar(Dbar(
            (1, 2, 3, [(5, 0xA1, 0), (4, 0xB1, 0)]),
            (1, 2, 3, [(9, 0xA2, 0), (6, 0xB2, 0)])));
        var m = AccurateRip.Match(new ArCrc(0xA1, 0xA2), dbar, 0);
        t.Equal("match: best confidence over pressings, v1 or v2", 9, m?.Confidence);
        t.Equal("match: … found with v2", true, m?.IsV2);
        var v1 = AccurateRip.Match(new ArCrc(0xB2, 0xFFFF), dbar, 1);
        t.Equal("match: a v1 match", 6, v1?.Confidence);
        t.Equal("match: … found with v1", false, v1?.IsV2);
        t.True("match: no match = null", AccurateRip.Match(new ArCrc(0xCC, 0xDD), dbar, 0) is null);
        t.True("match: a track past the pressing's end = null", AccurateRip.Match(new ArCrc(0xA1, 0xA2), dbar, 5) is null);
    }

    private static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; }
        catch (T) { return true; }
    }

    /// <summary>A disc of LCG samples (3 tracks unless told otherwise); <see cref="ReadWithOffset"/> returns a track as
    /// a drive with that read offset delivers it (true sample i at index margin + i + offset), zeros outside the disc.
    /// The ripper's checks (<see cref="CdRipperTests"/>) use it too.</summary>
    internal sealed class OffsetDisc
    {
        public readonly uint[] Samples;
        public readonly int[] StartSector;
        public readonly int[] Sectors;
        public OffsetDisc(params int[] sectors)
        {
            Sectors = sectors.Length > 0 ? sectors : [20, 25, 22];
            StartSector = Sectors.Select((_, i) => Sectors.Take(i).Sum()).ToArray();
            Samples = Lcg(99, Sectors.Sum() * 588);
        }

        /// <summary>The track's samples as they are on the disc (what a drive corrected for its offset gives).</summary>
        public byte[] TrueTrack(int track) => Bytes(Samples.AsSpan(StartSector[track] * 588, Sectors[track] * 588).ToArray());

        /// <summary>One raw sector as a drive with this read offset delivers it.</summary>
        public void ReadSector(int lba, int offset, Span<byte> into)
        {
            for (var i = 0; i < 588; i++)
            {
                var k = lba * 588 + i - offset;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(into[(i * 4)..], k >= 0 && k < Samples.Length ? Samples[k] : 0);
            }
        }

        public byte[] ReadWithOffset(int track, int offset, int marginSectors = 10)
        {
            var m = marginSectors * 588;
            var n = Sectors[track] * 588;
            var s = StartSector[track] * 588;
            var a = new uint[n + 2 * m];
            for (var j = 0; j < a.Length; j++)
            {
                var k = s + j - m - offset;
                a[j] = k >= 0 && k < Samples.Length ? Samples[k] : 0;
            }
            return Bytes(a);
        }

        public ArCrc TrueCrc(int track) => AccurateRip.Crc(TrueTrack(track), track, Sectors.Length);
    }

    private static void OffsetChecks(Check t)
    {
        var disc = new OffsetDisc();
        var crcs = Enumerable.Range(0, 3).Select(disc.TrueCrc).ToArray();
        var dbar = AccurateRip.ParseDbar(Dbar((1, 2, 3, [(7, crcs[0].V1, 0), (7, crcs[1].V1, 0), (7, crcs[2].V1, 0)])));

        foreach (var planted in new[] { 667, -1164, 0 })
            for (var track = 0; track < 3; track++)
            {
                var found = OffsetFinder.Search(disc.ReadWithOffset(track, planted), 10, track, 3, dbar);
                t.True($"offset finder: planted {planted:+0;-0;0} found on track {track + 1}",
                    found.Any(c => c.Offset == planted && c.Confidence == 7), string.Join(", ", found));
            }

        var wrong = AccurateRip.ParseDbar(Dbar((1, 2, 3, [(7, 0x1234, 0), (7, 0x5678, 0), (7, 0x9ABC, 0)])));
        t.Equal("offset finder: nothing matches = not found", 0, OffsetFinder.Search(disc.ReadWithOffset(1, 30), 10, 1, 3, wrong).Count);

        // A candidate (found by v1) is checked with v2 too: a v2 entry with more confidence wins.
        var v2 = AccurateRip.ParseDbar(Dbar(
            (1, 2, 3, [(4, 0, 0), (3, crcs[1].V1, 0), (4, 0, 0)]),
            (1, 2, 3, [(4, 0, 0), (8, crcs[1].V2, 0), (4, 0, 0)])));
        var byV2 = OffsetFinder.Search(disc.ReadWithOffset(1, 102), 10, 1, 3, v2);
        t.True("offset finder: a candidate's v2 match is used", byV2.Any(c => c.Offset == 102 && c.IsV2 && c.Confidence == 8), string.Join(", ", byV2));

        // Re-cutting: once the offset is known, the margins already read give the true track.
        var read = disc.ReadWithOffset(1, -1164);
        var audio = new TrackAudio(read, 10);
        t.Equal("re-cut: the margins give the track at the found offset", crcs[1], AccurateRip.Crc(audio.Cut(-1164), 1, 3));
        t.Equal("re-cut: the track's sample count", 25 * 588, audio.TrackSamples);

        t.True("offset finder: candidates name their pressing", byV2.Any(c => c.Offset == 102 && c.Pressing == 1 && c.Confidence == 8)
            && byV2.Any(c => c.Offset == 102 && c.Pressing == 0 && c.Confidence == 3), string.Join(", ", byV2));

        // Votes: an offset is saved only with confidence ≥ 2 on two tracks of the same pressing.
        var votes = new OffsetVotes();
        votes.Add(0, [new OffsetCandidate(667, 5, false, 0)]);
        t.True("offset votes: one track isn't enough", votes.Found is null);
        votes.Add(1, [new OffsetCandidate(667, 1, false, 0)]);
        t.True("offset votes: confidence 1 doesn't count", votes.Found is null);
        votes.Add(1, [new OffsetCandidate(667, 1, false, 0)]);
        votes.Add(0, [new OffsetCandidate(667, 9, false, 0)]);
        t.True("offset votes: the same track twice doesn't count", votes.Found is null);
        votes.Add(2, [new OffsetCandidate(667, 4, false, 1)]);
        t.True("offset votes: two tracks in different pressings don't count", votes.Found is null);
        votes.Add(2, [new OffsetCandidate(-30, 3, false, 0), new OffsetCandidate(667, 2, false, 0)]);
        t.Equal("offset votes: confidence ≥ 2 on two tracks of one pressing = found", 667, votes.Found);
        t.Equal("offset votes: … certain, as long as it is the only one", 667, votes.Certain);
        votes.Add(0, [new OffsetCandidate(667, 5, false, 1)]);
        t.Equal("offset votes: the same offset in another pressing is no doubt", 667, votes.Certain);
        votes.Add(0, [new OffsetCandidate(767, 200, false, 2)]);
        t.Equal("offset votes: another offset on one track is no doubt", 667, votes.Certain);
        votes.Add(1, [new OffsetCandidate(767, 200, false, 2)]);
        t.True("offset votes: another offset on two tracks = not certain", votes is { Certain: null, Found: not null });
    }

    // ---- Task 3: careful reading -------------------------------------------------------------------------------

    /// <summary>A fake CD drive: each sector's bytes are a formula of its LBA; some sectors can be flaky (bad on chosen
    /// reads from the disc), random (different every read) or failing (the whole call throws a sector error on chosen
    /// reads). With <see cref="CacheSectors"/> &gt; 0 it models a drive cache: a sector read again before that many other
    /// sectors were read comes back from the cache (the same value, no disc read). Records every read and refuses
    /// reads outside the disc; <see cref="Gone"/> makes every read fail as a removed disc / unplugged drive.</summary>
    internal sealed class FakeCdDrive : ICdDrive
    {
        private readonly CdToc _toc;
        private readonly Random _random = new(5);
        private readonly Dictionary<int, (byte[] Value, long At)> _cache = new();
        private long _clock;                                              // sectors handed out so far
        public readonly Dictionary<int, int> ReadCount = new();           // every sector handed out (cache included)
        public readonly Dictionary<int, int> PhysicalReads = new();       // reads that reached the disc
        public readonly List<(int Lba, int Count)> Calls = new();
        public readonly Dictionary<int, Func<int, bool>> Flaky = new();   // lba → (1-based disc read number → bad?)
        public readonly Dictionary<int, Func<int, bool>> Failing = new(); // lba → (1-based disc read number → error?)
        public readonly HashSet<int> RandomSectors = new();
        public int CacheSectors;
        public CdReadErrorKind? Gone;
        public Action<int>? OnRead;                                       // after each call, with the call count
        public bool Ejected;

        public FakeCdDrive(CdToc toc) => _toc = toc;
        public DriveIdentity Identity { get; } = new("FAKE", "CD-R 1", "1.00");
        public CdToc ReadToc() => _toc;
        public CdText? ReadCdText() => null;
        public void Eject() => Ejected = true;

        public static byte Good(int lba, int k) => (byte)(lba * 31 + k * 7 + 1);

        private bool Cached(int s) => CacheSectors > 0 && _cache.TryGetValue(s, out var c) && _clock - c.At <= CacheSectors;

        public void ReadSectors(int lba, int count, Span<byte> into)
        {
            if (Gone is { } kind) throw new CdReadException(lba, "the disc is gone", kind);
            if (lba < 0 || lba + count > _toc.LeadOutLba || count > 26) throw new CdReadException(lba, "read outside the disc");
            Calls.Add((lba, count));
            for (var i = 0; i < count; i++)
            {
                var s = lba + i;
                if (Cached(s) || !Failing.TryGetValue(s, out var fails)) continue;
                var n = PhysicalReads[s] = PhysicalReads.GetValueOrDefault(s) + 1;
                if (fails(n)) { OnRead?.Invoke(Calls.Count); throw new CdReadException(s, "can't read"); }
                PhysicalReads[s] = n - 1;   // this read goes ahead below
            }
            for (var i = 0; i < count; i++)
            {
                var s = lba + i;
                ReadCount[s] = ReadCount.GetValueOrDefault(s) + 1;
                _clock++;
                var sector = into.Slice(i * 2352, 2352);
                if (Cached(s))
                {
                    _cache[s].Value.CopyTo(sector);
                    _cache[s] = (_cache[s].Value, _clock);
                    continue;
                }
                var n = PhysicalReads[s] = PhysicalReads.GetValueOrDefault(s) + 1;
                if (RandomSectors.Contains(s)) _random.NextBytes(sector);
                else
                {
                    var bad = Flaky.TryGetValue(s, out var f) && f(n);
                    for (var k = 0; k < 2352; k++) sector[k] = (byte)(Good(s, k) ^ (bad ? 0x5A : 0));
                }
                if (CacheSectors > 0) _cache[s] = (sector.ToArray(), _clock);
            }
            OnRead?.Invoke(Calls.Count);
        }
    }

    private sealed class Steps : IProgress<double>
    {
        public readonly List<double> Values = new();
        public void Report(double value) => Values.Add(value);
    }

    private static bool SectorIsGood(TrackAudio a, int sectorInBuffer, int lba)
    {
        var s = a.SamplesWithMargin.AsSpan(sectorInBuffer * 2352, 2352);
        for (var k = 0; k < 2352; k++) if (s[k] != FakeCdDrive.Good(lba, k)) return false;
        return true;
    }

    private static void ReaderChecks(Check t)
    {
        // Track 1: 0–99, track 2: 100–159, track 3: 160–3159; lead-out 3160.
        var toc = Toc(3160, (1, 0, true), (2, 100, true), (3, 160, true));

        var fast = new FakeCdDrive(toc);
        var steps = new Steps();
        var a = SecureReader.ReadTrack(fast, toc, 2, RipAccuracy.FastChecked, steps, CancellationToken.None);
        t.True("reader (fast): each sector of the track and margins read once", Enumerable.Range(90, 80).All(s => fast.ReadCount.GetValueOrDefault(s) == 1));
        t.Equal("reader (fast): nothing else read", 80, fast.ReadCount.Count);
        t.True("reader: no call reads more than 26 sectors", fast.Calls.All(c => c.Count <= 26));
        t.Equal("reader: 10 margin sectors", 10, a.MarginSectors);
        t.Equal("reader: track + margins in the buffer", 80 * 2352, a.SamplesWithMargin.Length);
        t.True("reader: the data is the disc's", Enumerable.Range(0, 80).All(i => SectorIsGood(a, i, 90 + i)));
        t.True("reader: progress reaches 1.0", steps.Values.Count > 0 && steps.Values[^1] == 1.0);
        t.True("reader: progress only goes up", steps.Values.Zip(steps.Values.Skip(1)).All(p => p.Second >= p.First));

        var careful = new FakeCdDrive(toc);
        var c = SecureReader.ReadTrack(careful, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.True("reader (careful): each sector read twice", Enumerable.Range(90, 80).All(s => careful.ReadCount.GetValueOrDefault(s) == 2));
        var outside = careful.Calls.Select((call, i) => (call, i)).Where(x => x.call.Lba + x.call.Count <= 90 || x.call.Lba >= 170).ToList();
        t.True("reader (careful): ≥ 4 MB (1784 sectors) read elsewhere", outside.Sum(x => x.call.Count) >= 1784, $"{outside.Sum(x => x.call.Count)} sectors");
        var inside = careful.Calls.Select((call, i) => (call, i)).Where(x => x.call.Lba < 170 && x.call.Lba + x.call.Count > 90).ToList();
        var firstPassEnd = inside[inside.Count / 2 - 1].i;
        var secondPassStart = inside[inside.Count / 2].i;
        t.True("reader (careful): the cache-defeat read is between the passes",
            outside.Count > 0 && outside.All(x => x.i > firstPassEnd && x.i < secondPassStart));
        t.True("reader (careful): clean disc = nothing fixed or unsure", c.Fixed == 0 && c.Unsure == 0);
        t.True("reader (careful): the data is the disc's", Enumerable.Range(0, 80).All(i => SectorIsGood(c, i, 90 + i)));

        var flaky = new FakeCdDrive(toc);
        flaky.Flaky[120] = n => n % 3 == 1;   // bad on reads 1, 4, 7, …: a different value 1 in 3 reads
        var f = SecureReader.ReadTrack(flaky, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.Equal("reader (careful): a flaky sector is Fixed", 1, f.Fixed);
        t.Equal("reader (careful): … nothing unsure", 0, f.Unsure);
        t.True("reader (careful): … with the right value", SectorIsGood(f, 120 - 90, 120));
        t.True("reader (careful): … re-read", flaky.ReadCount[120] > 2);

        var random = new FakeCdDrive(toc);
        random.RandomSectors.Add(130);
        var r = SecureReader.ReadTrack(random, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.Equal("reader (careful): a random sector is Unsure", 1, r.Unsure);
        t.Equal("reader (careful): … nothing fixed", 0, r.Fixed);
        t.Equal("reader (careful): … after 16 re-reads", 18, random.ReadCount[130]);
        var with130 = random.Calls.Where(x => x.Lba <= 130 && x.Lba + x.Count > 130).ToList();
        t.True("reader (careful): after MinRereads rounds only the undecided sector is re-read, alone",
            with130.Skip(2 + SecureReader.MinRereads).All(x => x == (130, 1)) && random.ReadCount[131] == 2 + SecureReader.MinRereads,
            $"block-mate read {random.ReadCount[131]} times");

        var fastFlaky = new FakeCdDrive(toc);
        fastFlaky.RandomSectors.Add(130);
        var ff = SecureReader.ReadTrack(fastFlaky, toc, 2, RipAccuracy.Fast, null, CancellationToken.None);
        t.True("reader (fast only): reads once and reports nothing", fastFlaky.ReadCount[130] == 1 && ff.Fixed == 0 && ff.Unsure == 0);

        var firstDrive = new FakeCdDrive(toc);
        var first = SecureReader.ReadTrack(firstDrive, toc, 1, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.True("reader: margin before the disc's start is silence", first.SamplesWithMargin.AsSpan(0, 10 * 2352).IndexOfAnyExcept((byte)0) < 0);
        t.True("reader: … and the first sector follows it", SectorIsGood(first, 10, 0));
        var lastDrive = new FakeCdDrive(toc);
        var last = SecureReader.ReadTrack(lastDrive, toc, 3, RipAccuracy.FastChecked, null, CancellationToken.None);
        t.True("reader: margin after the disc's end is silence", last.SamplesWithMargin.AsSpan(last.SamplesWithMargin.Length - 10 * 2352).IndexOfAnyExcept((byte)0) < 0);
        t.True("reader: … and the last sector precedes it", SectorIsGood(last, 10 + 2999, 3159));

        var enhanced = Toc(20000, (1, 0, true), (2, 100, true), (3, 13000, false));
        var enhancedDrive = new FakeCdDrive(enhanced);
        var e = SecureReader.ReadTrack(enhancedDrive, enhanced, 2, RipAccuracy.FastChecked, null, CancellationToken.None);
        t.True("reader: an enhanced CD's last audio track stops at the session gap",
            enhancedDrive.ReadCount.Keys.Max() == 13000 - 11400 - 1 && e.SamplesWithMargin.Length == (13000 - 11400 - 100 + 20) * 2352);

        using var cts = new CancellationTokenSource();
        var stopping = new FakeCdDrive(toc);
        stopping.OnRead = n => { if (n == 2) cts.Cancel(); };
        var stopped = false;
        try { SecureReader.ReadTrack(stopping, toc, 3, RipAccuracy.CarefulChecked, null, cts.Token); }
        catch (OperationCanceledException) { stopped = true; }
        t.True("reader: cancel stops it", stopped);
        t.Equal("reader: … at the block boundary (no read after the block in progress)", 2, stopping.Calls.Count);

        CacheChecks(t, toc);
        ReadErrorChecks(t, toc);
    }

    /// <summary>A drive with a cache answers a quick re-read from the cache: re-reads must defeat it each time.</summary>
    private static void CacheChecks(Check t, CdToc toc)
    {
        // Disc reads of sector 120: 1 good (pass 1), 2 bad (pass 2), 3 good, 4 good, 5 bad, … A re-read straight after
        // pass 2 would come from the cache (bad every time) and "fix" the sector to the bad value.
        var cached = new FakeCdDrive(toc) { CacheSectors = 500 };
        cached.Flaky[120] = n => n % 3 == 2;
        var a = SecureReader.ReadTrack(cached, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.True("cache: a re-read sector gets the right value, not the cached bad one", SectorIsGood(a, 120 - 90, 120));
        t.True("cache: … and is Fixed", a.Fixed == 1 && a.Unsure == 0, $"fixed {a.Fixed}, unsure {a.Unsure}");
        t.True("cache: … every re-read reached the disc", cached.PhysicalReads[120] == cached.ReadCount[120] && cached.PhysicalReads[120] >= 5,
            $"{cached.PhysicalReads[120]} disc reads of {cached.ReadCount[120]}");

        // Re-reads of several disagreeing blocks share one cache-defeat read per round.
        var two = new FakeCdDrive(toc) { CacheSectors = 500 };
        two.Flaky[95] = n => n % 3 == 2;
        two.Flaky[160] = n => n % 3 == 2;
        var b = SecureReader.ReadTrack(two, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.True("cache: two disagreeing blocks both come out right", SectorIsGood(b, 95 - 90, 95) && SectorIsGood(b, 160 - 90, 160) && b.Fixed == 2);

        // A cache-defeat area that can't be read doesn't hang the reader (attempts are capped) and isn't counted.
        var badArea = new FakeCdDrive(toc);
        for (var s = 1376; s < 3160; s++) badArea.Failing[s] = _ => true;
        var c = SecureReader.ReadTrack(badArea, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        var tried = badArea.Calls.Where(x => x.Lba >= 1376).Sum(x => x.Count);
        t.True("cache: an unreadable cache-defeat area is tried a capped number of times", tried > 0 && tried <= 4 * SecureReader.CacheDefeatSectors, tried.ToString());
        t.True("cache: … and the track still reads cleanly", c.Fixed == 0 && c.Unsure == 0 && Enumerable.Range(0, 80).All(i => SectorIsGood(c, i, 90 + i)));

        // A drive cache bigger than 4 MB would still hold last round's cache-defeat sectors, so reading the same ones
        // again would come from the cache and evict nothing: consecutive rounds read different places when the disc
        // has room (start of disc, end of disc, next to the track).
        var big = Toc(20000, (1, 0, true), (2, 5000, true), (3, 5060, true));
        var rounds = new FakeCdDrive(big);
        rounds.RandomSectors.Add(5030);   // never settles: every round runs
        SecureReader.ReadTrack(rounds, big, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        var runs = new List<HashSet<int>>();
        var inRun = false;
        foreach (var (lba, count) in rounds.Calls)
        {
            var outsideTrack = lba + count <= 4990 || lba >= 5070;
            if (!outsideTrack) { inRun = false; continue; }
            if (!inRun) runs.Add(new HashSet<int>());
            inRun = true;
            for (var s = lba; s < lba + count; s++) runs[^1].Add(s);
        }
        t.Equal("cache: one cache-defeat read between the passes and one per round", 1 + SecureReader.MaxRereads, runs.Count);
        t.True("cache: … consecutive ones read different sectors", runs.Zip(runs.Skip(1)).All(p => !p.First.Overlaps(p.Second)));
        t.True("cache: … each still ≥ 4 MB", runs.All(r => r.Count >= SecureReader.CacheDefeatSectors));

        // A drive won't read a data track as audio, so it can't push anything out of the cache: only songs are used.
        foreach (var (name, mixed, dataFrom, dataTo) in new[]
                 {
                     ("data first", Toc(20000, (1, 0, false), (2, 5000, true), (3, 9000, true)), 0, 5000),
                     ("data in the middle", Toc(20000, (1, 0, true), (2, 5000, true), (3, 9000, false), (4, 12000, true)), 9000, 12000),
                     ("data first, little room", Toc(5000, (1, 0, false), (2, 4000, true), (3, 4500, true)), 0, 4000),
                 })
        {
            var drive = new FakeCdDrive(mixed);
            drive.RandomSectors.Add(mixed.Track(2).StartLba + 100);   // never settles: every round runs
            SecureReader.ReadTrack(drive, mixed, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
            t.True($"cache: {name}: the data track is never read", drive.Calls.All(x => x.Lba + x.Count <= dataFrom || x.Lba >= dataTo));
            var (from, to) = (mixed.Track(2).StartLba - 10, mixed.Track(3).StartLba + 10);
            var elsewhere = drive.Calls.Where(x => x.Lba + x.Count <= from || x.Lba >= to).Sum(x => x.Count);
            t.True($"cache: {name}: each round still reads 4 MB of songs", elsewhere >= 17 * SecureReader.CacheDefeatSectors, elsewhere.ToString());
        }
    }

    private static void ReadErrorChecks(Check t, CdToc toc)
    {
        static bool Zeros(TrackAudio a, int sectorInBuffer) => a.SamplesWithMargin.AsSpan(sectorInBuffer * 2352, 2352).IndexOfAnyExcept((byte)0) < 0;

        var once = new FakeCdDrive(toc);
        once.Failing[125] = n => n == 1;
        var a = SecureReader.ReadTrack(once, toc, 2, RipAccuracy.FastChecked, null, CancellationToken.None);
        t.True("read error (fast): one failed read is retried and the track reads cleanly",
            a.Unreadable == 0 && a.IsClean && Enumerable.Range(0, 80).All(i => SectorIsGood(a, i, 90 + i)));

        var dead = new FakeCdDrive(toc);
        dead.Failing[125] = _ => true;
        var b = SecureReader.ReadTrack(dead, toc, 2, RipAccuracy.FastChecked, null, CancellationToken.None);
        t.Equal("read error (fast): a sector that never reads is reported", 1, b.Unreadable);
        t.True("read error (fast): … the track isn't clean", !b.IsClean);
        t.True("read error (fast): … that sector is silence, the rest of its block is read", Zeros(b, 125 - 90)
            && Enumerable.Range(0, 80).Where(i => i != 125 - 90).All(i => SectorIsGood(b, i, 90 + i)));

        var deadCareful = new FakeCdDrive(toc);
        deadCareful.Failing[125] = _ => true;
        var c = SecureReader.ReadTrack(deadCareful, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.True("read error (careful): a sector that never reads is Unreadable and silence",
            c.Unsure == 0 && c.Unreadable == 1 && !c.IsClean && c.FlawedSectors.SequenceEqual([new FlawedSector(125 - 90, SectorFlaw.Unreadable)]) && c.Fixed == 0 && Zeros(c, 125 - 90), $"unsure {c.Unsure}, unreadable {c.Unreadable}, fixed {c.Fixed}");
        t.True("read error (careful): … the rest is read", Enumerable.Range(0, 80).Where(i => i != 125 - 90).All(i => SectorIsGood(c, i, 90 + i)));
        // Each pass/round tries a dead sector 3 times (block, block again, alone). After MinRereads rounds a block with a
        // sector that never gave a value is left alone: 2 passes + 3 rounds, not 2 + 16.
        var bound = 3 * (2 + SecureReader.MinRereads);
        t.True("read error (careful): a sector that never reads stops being re-read after MinRereads rounds",
            deadCareful.PhysicalReads[125] <= bound, $"{deadCareful.PhysicalReads[125]} disc attempts (at most {bound})");
        t.True("read error (careful): … its neighbours aren't re-read 16 times either", deadCareful.ReadCount[126] <= 2 + SecureReader.MinRereads,
            deadCareful.ReadCount[126].ToString());
        var deadMany = new FakeCdDrive(toc);
        foreach (var s in new[] { 95, 120, 125, 150 }) deadMany.Failing[s] = _ => true;
        var dm = SecureReader.ReadTrack(deadMany, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        // Per pass/round: 3 blocks × (2 block tries + 26 single sectors) + the clean blocks; 2 passes + 3 rounds ≈ 430.
        var insideCalls = deadMany.Calls.Count(x => x.Lba < 170 && x.Lba + x.Count > 90);
        t.True("read error (careful): several dead sectors: attempts stay bounded",
            insideCalls <= 450 && dm.Unreadable == 4 && dm.Unsure == 0, $"{insideCalls} calls on the track, unreadable {dm.Unreadable}, unsure {dm.Unsure}");

        var onceCareful = new FakeCdDrive(toc);
        onceCareful.Failing[125] = n => n == 1;
        var d = SecureReader.ReadTrack(onceCareful, toc, 2, RipAccuracy.CarefulChecked, null, CancellationToken.None);
        t.True("read error (careful): one failed read is retried and the track is clean", d.IsClean && SectorIsGood(d, 125 - 90, 125));

        foreach (var kind in new[] { CdReadErrorKind.NoDisc, CdReadErrorKind.DriveGone })
        foreach (var accuracy in new[] { RipAccuracy.CarefulChecked, RipAccuracy.Fast })
        {
            var gone = new FakeCdDrive(toc);
            gone.OnRead = n => { if (n == 2) gone.Gone = kind; };
            CdReadErrorKind? thrown = null;
            try { SecureReader.ReadTrack(gone, toc, 3, accuracy, null, CancellationToken.None); }
            catch (CdReadException ex) { thrown = ex.Kind; }
            t.Equal($"read error: {kind} still stops the read ({accuracy})", kind, thrown);
        }
    }

    // ---- Task 4: names + ffmpeg arguments ----------------------------------------------------------------------

    private static void NamingChecks(Check t)
    {
        var root = @"C:\Music";
        var alac = new RipFormat(RipCodec.Alac);
        string P(RipTrackInfo i, RipFormat? f = null) => RipNaming.PathFor(root, i, f ?? alac);

        t.Equal("names: Artist\\Album\\01 Title.m4a", @"C:\Music\Artist\Album\01 Title.m4a", P(new("Artist", "Album", "Title", 1)));
        t.Equal("names: MP3 → .mp3", @"C:\Music\Artist\Album\07 Title.mp3", P(new("Artist", "Album", "Title", 7), new RipFormat(RipCodec.Mp3, 320)));
        t.Equal("names: compilation → Compilations", @"C:\Music\Compilations\Hits\03 Song.m4a",
            P(new("Various Artists", "Hits", "Song", 3, Compilation: true)));
        t.Equal("names: multi-disc → 1-01", @"C:\Music\A\B\2-05 C.m4a", P(new("A", "B", "C", 5, DiscNumber: 2, DiscCount: 2)));
        t.Equal("names: forbidden characters → _", @"C:\Music\A_C_DC\Wh_t_ ___\01 a_b_c_d.m4a",
            P(new("A/C\\DC", "Wh<t> \"|\"", "a?b*c:d", 1)));
        t.Equal("names: trailing dots and spaces trimmed", @"C:\Music\Mr\Album\01 Title.m4a", P(new("Mr. . ", "Album...", "Title. ", 1)));
        t.Equal("names: reserved names avoided", @"C:\Music\CON_\nul_\01 COM1.m4a", P(new("CON", "nul", "COM1", 1)));
        t.Equal("names: a reserved name with spaces after it avoided", @"C:\Music\AUX_\x\01 y.m4a", P(new("AUX ", "x", "y", 1)));
        t.Equal("names: CONIN$ / CONOUT$ avoided", @"C:\Music\CONIN$_\conout$_\01 x.m4a", P(new("CONIN$", "conout$", "x", 1)));
        t.Equal("names: COM¹ / LPT³ avoided", @"C:\Music\COM¹_\LPT³_\01 x.m4a", P(new("COM¹", "LPT³", "x", 1)));
        t.True("names: reserved name with an extension avoided", !P(new("COM1.txt", "Album", "x", 1)).Contains(@"\COM1.txt\", StringComparison.OrdinalIgnoreCase));
        t.Equal("names: empty → Unknown Artist / Unknown Album / Track 01", @"C:\Music\Unknown Artist\Unknown Album\01 Track 01.m4a",
            P(new("", " ", "  ", 1)));
        t.Equal("names: only forbidden characters still names it", @"C:\Music\Unknown Artist\Unknown Album\02 Track 02.m4a", P(new("...", "", ". .", 2)));

        var longRoot = @"C:\" + new string('r', 120);
        var longName = RipNaming.PathFor(longRoot, new(new string('a', 200), new string('b', 200), new string('t', 200), 1), alac);
        t.True("names: a long path is shortened to ≤ 240 characters", longName.Length <= 240, longName.Length.ToString());
        t.True("names: … keeping every part", longName.StartsWith(longRoot + @"\a", StringComparison.Ordinal) && longName.Contains(@"\b") && longName.EndsWith("t.m4a", StringComparison.Ordinal));
        var shortName = RipNaming.PathFor(longRoot, new("Artist", new string('b', 200), "Title", 1), alac);
        t.True("names: … short parts stay whole", shortName.Contains(@"\Artist\") && shortName.EndsWith(@"\01 Title.m4a", StringComparison.Ordinal) && shortName.Length <= 240);
        t.True("names: a folder too deep is refused", Throws<PathTooLongException>(() => RipNaming.PathFor(@"C:\" + new string('r', 235), new("A", "B", "C", 1), alac)));

        // The folder layouts.
        string L(RipFolderLayout layout, RipTrackInfo i, string? at = null) => RipNaming.PathFor(at ?? root, i, alac, layout);
        var (nested, dash, year, only) = (RipFolderLayout.ArtistAlbum, RipFolderLayout.ArtistDashAlbum, RipFolderLayout.ArtistYearAlbum, RipFolderLayout.Album);
        var space = new RipTrackInfo("Visit Venus", "Music for Space Tourism, Vol. 1", "Brooklyn Sky Port (Departure)", 1, Year: 1996);
        t.Equal("layouts: Artist \\ Album", @"C:\Music\Visit Venus\Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a", L(nested, space));
        t.Equal("layouts: Artist - Album", @"C:\Music\Visit Venus - Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a", L(dash, space));
        t.Equal("layouts: Artist \\ Year - Album", @"C:\Music\Visit Venus\1996 - Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a", L(year, space));
        t.Equal("layouts: … without a year, just the album", @"C:\Music\Visit Venus\Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a", L(year, space with { Year = 0 }));
        t.Equal("layouts: Album", @"C:\Music\Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a", L(only, space));
        t.Equal("layouts: an unknown one counts as the default", L(nested, space), L((RipFolderLayout)99, space));
        var hits = new RipTrackInfo("Someone", "Hits", "Song", 3, Compilation: true, Year: 2001);
        t.Equal("layouts: a compilation", @"C:\Music\Compilations\Hits\03 Song.m4a | C:\Music\Various Artists - Hits\03 Song.m4a | C:\Music\Compilations\2001 - Hits\03 Song.m4a | C:\Music\Hits\03 Song.m4a",
            string.Join(" | ", new[] { nested, dash, year, only }.Select(l => L(l, hits))));
        t.True("layouts: a multi-disc set keeps 1-01 and shares one folder", new[] { nested, dash, year, only }.All(l =>
            L(l, space with { DiscNumber = 1, DiscCount = 2 }) is var one && L(l, space with { DiscNumber = 2, DiscCount = 2 }) is var two
            && Path.GetDirectoryName(one) == Path.GetDirectoryName(two) && Path.GetFileName(one).StartsWith("1-01 ", StringComparison.Ordinal) && Path.GetFileName(two).StartsWith("2-01 ", StringComparison.Ordinal)));
        t.Equal("layouts: forbidden characters, and dots and spaces at the end, in a combined name", @"C:\Music\AC_DC - Who_ Me\01 x.m4a", L(dash, new("AC/DC", "Who? Me... ", "x", 1)));
        t.Equal("layouts: a dot inside a combined name stays", @"C:\Music\Dinosaur Jr. - Bug\01 x.m4a", L(dash, new("Dinosaur Jr. ", " Bug", "x", 1)));
        t.Equal("layouts: empty names in a combined name", @"C:\Music\Unknown Artist - Unknown Album\01 Track 01.m4a", L(dash, new("...", " ", "", 1)));
        t.Equal("layouts: an empty album after the year", @"C:\Music\A\1999 - Unknown Album\01 x.m4a", L(year, new("A", "..", "x", 1, Year: 1999)));
        t.Equal("layouts: a reserved name at the start of a combined name", @"C:\Music\CON_. - x\01 y.m4a", L(dash, new("CON.", "x", "y", 1)));
        t.Equal("layouts: reserved words are fine inside one", @"C:\Music\CON - NUL\01 y.m4a", L(dash, new("CON", "NUL", "y", 1)));
        t.Equal("layouts: … but not as the whole folder", @"C:\Music\NUL_\01 y.m4a", L(only, new("CON", "NUL", "y", 1)));
        var tooLong = new RipTrackInfo(new string('a', 200), new string('b', 200), new string('t', 200), 1, Year: 1999);
        var cut = new[] { nested, dash, year, only }.Select(l => L(l, tooLong, longRoot)).ToList();
        t.True("layouts: a long path is shortened to ≤ 240 characters in each", cut.All(c => c.Length is <= 240 and > 230), string.Join(", ", cut.Select(c => c.Length)));
        t.True("layouts: … keeping both names in a combined one", cut[1].Contains("aaa - bbb", StringComparison.Ordinal) && cut[2].Contains(@"\1999 - bbb", StringComparison.Ordinal) && cut[1].EndsWith("ttt.m4a", StringComparison.Ordinal), cut[1]);
        t.Equal("layouts: shortening leaves short names whole", "Artist - ", Path.GetFileName(Path.GetDirectoryName(L(dash, tooLong with { AlbumArtist = "Artist" }, longRoot)))![..9]);
        t.Equal("layouts: the path inside the folder (for the example)", @"Visit Venus - Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a", RipNaming.PathInside(root, space, alac, dash));
        t.True("layouts: … is the end of the real path, a folder with a \\ at the end and a drive's root too", new[] { root + @"\", @"D:\", longRoot }.All(r =>
            RipNaming.PathInside(r, tooLong, alac, dash) is { } inside && Path.Combine(r, inside) == L(dash, tooLong, r)));
        t.True("layouts: … null when the folder is too deep; without a folder there is one", RipNaming.PathInside(@"C:\" + new string('r', 235), space, alac, dash) is null
            && RipNaming.PathInside("", space, alac, only) == @"Music for Space Tourism, Vol. 1\01 Brooklyn Sky Port (Departure).m4a");

        // An album's songs share one folder, however long their titles are.
        var all = new[] { nested, dash, year, only };
        var flac = new RipFormat(RipCodec.Flac);
        static string FolderOf(string path) => Path.GetDirectoryName(path)!;
        foreach (var layout in all)
        {
            var album = new RipTrackInfo("The Long Players", string.Concat(Enumerable.Repeat("Long Album ", 11))[..110] + "x", "Short", 1, Year: 1999);   // 111 characters
            var titles = new[] { "Short", string.Concat(Enumerable.Repeat("A long title ", 11))[..139] + "x", new string('t', 300), "" };
            var paths = titles.SelectMany((title, i) => new[] { (1, 1, alac), (2, 3, flac), (10, 12, flac) }.Select(x =>
                RipNaming.PathFor(@"D:\Music", album with { Title = title, TrackNumber = i + 9, DiscNumber = x.Item1, DiscCount = x.Item2 }, x.Item3, layout))).ToList();
            t.True($"one folder: short and long titles share it ({layout})", paths.Select(FolderOf).Distinct().Count() == 1, string.Join(" | ", paths.Select(FolderOf).Distinct()));
            t.True($"one folder: … with the album's whole name, all within 240 characters ({layout})", paths.All(x => x.Length <= 240 && FolderOf(x).EndsWith(album.Album, StringComparison.Ordinal)));
            t.True($"one folder: … and the longest titles use all the room there is ({layout})", paths.Count(x => x.Length == 240) >= 3, string.Join(", ", paths.Select(x => x.Length)));
            t.True($"one folder: … (2) still fits, in the same folder ({layout})", paths.All(x =>
                RipNaming.MakeUnique(x, y => y == x) is var second && second.Length <= 240 && second.Contains(" (2).", StringComparison.Ordinal) && FolderOf(second) == FolderOf(x)));
        }

        // Deep roots: down to one character of each name as before, and one folder there too.
        foreach (var layout in all)
        {
            var (split, over, wrong) = (new List<int>(), new List<int>(), new List<int>());
            var least = layout switch { RipFolderLayout.ArtistAlbum => 3, RipFolderLayout.ArtistDashAlbum => 5, RipFolderLayout.ArtistYearAlbum => 10, _ => 1 };
            for (var length = 10; length < 240; length++)
            {
                var r = @"C:\" + new string('r', length - 3);
                var folders = new HashSet<string>();
                foreach (var (song, format) in new[] { (tooLong, alac), (tooLong with { Title = "Short", TrackNumber = 12 }, alac), (tooLong with { DiscNumber = 10, DiscCount = 10 }, flac) })
                {
                    var file = (song.DiscCount > 1 ? "10-01 t" : "01 t").Length + format.Extension.Length;
                    string? path = null;
                    try { path = RipNaming.PathFor(r, song, format, layout); }
                    catch (PathTooLongException) { }
                    if ((path is not null) != (length + 1 + least + 1 + file <= 240)) wrong.Add(length);
                    if (path is null) continue;
                    if (path.Length > 240) over.Add(length);
                    folders.Add(FolderOf(path));
                }
                if (folders.Count > 1) split.Add(length);
            }
            t.True($"deep folders: refused only where not even one character of each name fits ({layout})", wrong.Count == 0, string.Join(", ", wrong));
            t.True($"deep folders: never over 240 characters, and one folder per album ({layout})", over.Count == 0 && split.Count == 0, $"over: {string.Join(", ", over)}; split: {string.Join(", ", split)}");
        }
        t.Equal("names: an album's folder that leaves 40 characters for the file stays whole", @"C:\Music\A\" + new string('b', 188) + @"\01 x.m4a", P(new("A", new string('b', 188), "x", 1)));
        t.Equal("names: … a longer one is shortened to leave them, also for a short title", @"C:\Music\A\" + new string('b', 188) + @"\01 x.m4a", P(new("A", new string('b', 189), "x", 1)));

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Music\A\B\01 T.m4a", @"C:\Music\A\B\01 T (2).m4a" };
        t.Equal("names: a free path is kept", @"C:\Music\A\B\02 T.m4a", RipNaming.MakeUnique(@"C:\Music\A\B\02 T.m4a", taken.Contains));
        taken.Remove(@"C:\Music\A\B\01 T (2).m4a");
        t.Equal("names: an existing file gives (2)", @"C:\Music\A\B\01 T (2).m4a", RipNaming.MakeUnique(@"C:\Music\A\B\01 T.m4a", taken.Contains));
        taken.Add(@"C:\Music\A\B\01 T (2).m4a");
        t.Equal("names: … then (3)", @"C:\Music\A\B\01 T (3).m4a", RipNaming.MakeUnique(@"C:\Music\A\B\01 T.m4a", taken.Contains));
        var full = longName;
        var unique = RipNaming.MakeUnique(full, p => p == full);
        t.True("names: (2) on a full-length path still fits", unique.Length <= 240 && unique.EndsWith(" (2).m4a", StringComparison.Ordinal), unique);
        var deepDir = @"C:\" + new string('d', 230) + @"\01 T.m4a";   // the folder alone leaves no room for " (2)"
        t.True("names: MakeUnique never returns a path over 240 characters",
            Throws<PathTooLongException>(() => RipNaming.MakeUnique(deepDir, _ => true)));
    }

    private static void ArgumentChecks(Check t)
    {
        static string Join(IReadOnlyList<string> a) => string.Join(" ", a);
        const string head = "-hide_banner -nostdin -loglevel error -y -i in.wav -map 0:a:0";
        // "-f ipod" (brand "M4A "): Windows' own tag reader can't read ALAC in a "-f mp4" file.
        t.Equal("rip arguments: ALAC", head + " -c:a alac -f ipod out.m4a", Join(RipArguments.For(new RipFormat(RipCodec.Alac), "in.wav", "out.m4a")));
        t.Equal("rip arguments: FLAC", head + " -c:a flac -compression_level 8 -f flac out.flac", Join(RipArguments.For(new RipFormat(RipCodec.Flac), "in.wav", "out.flac")));
        t.Equal("rip arguments: AAC 256", head + " -c:a aac -b:a 256k -f ipod out.m4a", Join(RipArguments.For(new RipFormat(RipCodec.Aac, 256), "in.wav", "out.m4a")));
        t.Equal("rip arguments: MP3 320", head + " -c:a libmp3lame -b:a 320k -write_xing 1 -f mp3 out.mp3",
            Join(RipArguments.For(new RipFormat(RipCodec.Mp3, 320), "in.wav", "out.mp3")));
        t.Equal("rip arguments: MP3 128", head + " -c:a libmp3lame -b:a 128k -write_xing 1 -f mp3 out.mp3",
            Join(RipArguments.For(new RipFormat(RipCodec.Mp3, 128), "in.wav", "out.mp3")));
        t.True("rip arguments: an odd bit rate is refused", Throws<ArgumentException>(() => RipArguments.For(new RipFormat(RipCodec.Aac, 200), "in.wav", "out.m4a")));
        t.Equal("rip format: ALAC/AAC → .m4a", ".m4a", new RipFormat(RipCodec.Aac, 192).Extension);
        t.Equal("rip format: FLAC → .flac", ".flac", new RipFormat(RipCodec.Flac).Extension);
        t.True("rip format: FLAC has no bit rate either", new RipFormat(RipCodec.Flac, 320) is { Bitrate: 0 } flac && flac == new RipFormat(RipCodec.Flac) && flac != new RipFormat(RipCodec.Alac));
        t.Equal("rip format: ALAC and FLAC are lossless", "True False False True", string.Join(" ", new[] { RipCodec.Alac, RipCodec.Aac, RipCodec.Mp3, RipCodec.Flac }.Select(c => new RipFormat(c).IsLossless)));
        t.Equal("rip format: the default is FLAC", RipCodec.Flac, RipFormat.Default.Codec);
        var alac = new RipFormat(RipCodec.Alac);
        t.Equal("rip format: ALAC ignores the bit rate (equal whatever was passed)", new RipFormat(RipCodec.Alac), new RipFormat(RipCodec.Alac, 320));
        t.Equal("rip format: ALAC's bit rate is 0", 0, new RipFormat(RipCodec.Alac, 192).Bitrate);
        t.True("rip format: AAC keeps its bit rate", new RipFormat(RipCodec.Aac, 320) != new RipFormat(RipCodec.Aac, 256));
        var switched = new RipFormat(RipCodec.Aac, 320) with { Codec = RipCodec.Alac };
        t.Equal("rip format: `with` to ALAC still has bit rate 0", 0, switched.Bitrate);
        t.True("rip format: … and equals plain ALAC (hash too)", switched == alac && switched.GetHashCode() == alac.GetHashCode());
        t.Equal("rip format: `with { Bitrate = 192 }` on ALAC is still 0", 0, (alac with { Bitrate = 192 }).Bitrate);
        t.True("rip format: ALAC 'with' a bit rate equals ALAC", (alac with { Bitrate = 192 }) == alac);
    }
}
