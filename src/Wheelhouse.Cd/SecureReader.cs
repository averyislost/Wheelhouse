namespace Wheelhouse.Cd;

/// <summary>
/// One track as read: its samples with <paramref name="MarginSectors"/> extra sectors on each side (silence where
/// they lie off the disc), how many sectors were <paramref name="Fixed"/> by re-reading or stayed
/// <paramref name="Unsure"/>, and how many could not be read at all (<paramref name="Unreadable"/>, filled with
/// silence; in Careful mode these are counted in <paramref name="Unsure"/> too). Only a track with no Unsure and no
/// Unreadable sectors <see cref="IsClean"/>.
/// </summary>
public sealed record TrackAudio(byte[] SamplesWithMargin, int MarginSectors, int Fixed, int Unsure, int Unreadable = 0)
{
    public bool IsClean => Unsure == 0 && Unreadable == 0;

    /// <summary>The track's own length in samples (without the margins).</summary>
    public int TrackSamples => SamplesWithMargin.Length / CdAudio.BytesPerSample - 2 * MarginSectors * CdAudio.SamplesPerSector;

    /// <summary>The track's PCM corrected for a drive read offset (EAC's sign, see <see cref="OffsetFinder"/>): true
    /// sample i is at margin + i + <paramref name="offset"/>. The offset can't be larger than the margin.</summary>
    public ReadOnlySpan<byte> Cut(int offset)
    {
        var margin = MarginSectors * CdAudio.SamplesPerSector;
        if (Math.Abs(offset) > margin) throw new ArgumentOutOfRangeException(nameof(offset), $"Offsets up to ±{margin} samples only.");
        return SamplesWithMargin.AsSpan((margin + offset) * CdAudio.BytesPerSample, TrackSamples * CdAudio.BytesPerSample);
    }
}

/// <summary>
/// Reads one track plus <see cref="MarginSectors"/> sectors on each side (so the data can be re-cut at any drive offset
/// up to ±5880 samples). Sectors before the disc's start or after the audio's end are not read: they are silence.
/// <list type="bullet">
/// <item><b>Fast</b> (Fast + checked, Fast only): every block is read once.</item>
/// <item><b>Careful</b> (Careful + checked): every block is read twice, in two passes, with a cache-defeat read of at
/// least 4 MB (<see cref="CacheDefeatSectors"/>) elsewhere on the disc between them, so the drive's cache can't answer
/// the second pass. Blocks whose two reads differ are then re-read in up to <see cref="MaxRereads"/> rounds; each round
/// first does one cache-defeat read and then re-reads every block not yet settled, so no re-read comes from the cache.
/// Each sector keeps its most common value; it is Fixed when that value came up in more than half the reads, else
/// Unsure (a tie is Unsure; the most common value is still kept as the best guess). A block is settled once every
/// sector has such a majority, after at least <see cref="MinRereads"/> rounds. After those rounds a block with a sector
/// that never gave a value is no longer re-read, and the other blocks re-read only their undecided sectors, one by one.
/// Consecutive cache-defeat reads use different places on the disc where it has room.</item>
/// </list>
/// <b>Read errors.</b> A block that fails with <see cref="CdReadErrorKind.SectorError"/> is tried again once, then sector by
/// sector; a sector that still fails is silence and counted Unreadable (in Careful mode it counts as no value for that
/// read, and a sector with no value at all is Unsure too). A removed disc or drive (<see cref="CdReadErrorKind.NoDisc"/>,
/// <see cref="CdReadErrorKind.DriveGone"/>) stops the read with its <see cref="CdReadException"/>.
/// <para>Blocks are <see cref="BlockSectors"/> sectors (the most Windows reads at once). Cancelling stops at the next
/// block boundary with <see cref="OperationCanceledException"/>. Progress runs 0 → 1 (Careful: each pass is half).</para>
/// </summary>
public static class SecureReader
{
    public const int BlockSectors = 26;
    public const int MarginSectors = 10;
    public const int MaxRereads = 16;
    /// <summary>4 MB of audio sectors: 4 × 1024 × 1024 / 2352, rounded up.</summary>
    public const int CacheDefeatSectors = (4 * 1024 * 1024 + CdAudio.SectorBytes - 1) / CdAudio.SectorBytes;
    /// <summary>Re-read rounds done before a block may stop early (when every sector has a clear majority).</summary>
    public const int MinRereads = 3;
    /// <summary>A cache-defeat read gives up after trying this many sectors (failed ones don't count as read).</summary>
    public const int CacheDefeatMaxAttempts = 2 * CacheDefeatSectors;

    /// <param name="track">The track number.</param>
    public static TrackAudio ReadTrack(ICdDrive drive, CdToc toc, int track, RipAccuracy accuracy, IProgress<double>? progress, CancellationToken ct)
    {
        var t = toc.Track(track);
        if (!t.IsAudio) throw new ArgumentException($"Track {track} is a data track.", nameof(track));
        var first = t.StartLba - MarginSectors;                       // first sector of the buffer
        var sectors = toc.LengthSectors(track) + 2 * MarginSectors;   // sectors in the buffer
        var readFrom = Math.Max(first, 0);
        var readTo = Math.Min(first + sectors, toc.AudioLeadOutLba);  // exclusive
        var buffer = new byte[sectors * CdAudio.SectorBytes];

        Span<byte> Into(byte[] b, int lba, int count) => b.AsSpan((lba - first) * CdAudio.SectorBytes, count * CdAudio.SectorBytes);

        var failed1 = new HashSet<int>();
        if (!accuracy.IsCareful())
        {
            ReadPass(drive, readFrom, readTo, (lba, count) => Into(buffer, lba, count), failed1, progress, 0, 1, ct);
            progress?.Report(1.0);
            return new TrackAudio(buffer, MarginSectors, 0, 0, failed1.Count);
        }

        // Careful: pass 1, cache defeat, pass 2; then collect the blocks that disagree (or had sectors fail).
        ReadPass(drive, readFrom, readTo, (lba, count) => Into(buffer, lba, count), failed1, progress, 0, 0.5, ct);
        ct.ThrowIfCancellationRequested();
        var defeats = 0;
        DefeatCache(drive, toc, readFrom, readTo, defeats++, ct);
        var second = new byte[buffer.Length];
        var failed2 = new HashSet<int>();
        ReadPass(drive, readFrom, readTo, (lba, count) => Into(second, lba, count), failed2, progress, 0.5, 0.5, ct);

        var unsettled = new List<BadBlock>();
        for (var lba = readFrom; lba < readTo; lba += BlockSectors)
        {
            var count = Math.Min(BlockSectors, readTo - lba);
            var anyFailed = Enumerable.Range(lba, count).Any(s => failed1.Contains(s) || failed2.Contains(s));
            if (!anyFailed && Into(buffer, lba, count).SequenceEqual(Into(second, lba, count))) continue;
            var block = new BadBlock(lba, count);
            block.TallyBlock(Into(buffer, lba, count), failed1);
            block.TallyBlock(Into(second, lba, count), failed2);
            unsettled.Add(block);
        }
        var bad = unsettled.ToList();

        // Re-read rounds: one cache-defeat read, then every block not yet settled. The first MinRereads rounds re-read
        // whole blocks; after that a block with a sector that has never given a value is left alone (it stays Unsure and
        // Unreadable: a dead sector would only cost 3 attempts a round), and the other blocks re-read only their
        // undecided sectors, one at a time.
        var scratch = new byte[BlockSectors * CdAudio.SectorBytes];
        for (var round = 1; round <= MaxRereads && unsettled.Count > 0; round++)
        {
            ct.ThrowIfCancellationRequested();
            DefeatCache(drive, toc, readFrom, readTo, defeats++, ct);
            foreach (var block in unsettled)
            {
                if (round <= MinRereads)
                {
                    ct.ThrowIfCancellationRequested();
                    var into = scratch.AsSpan(0, block.Count * CdAudio.SectorBytes);
                    var failed = new HashSet<int>();
                    ReadSafely(drive, block.Lba, block.Count, into, failed);
                    block.TallyBlock(into, failed);
                    continue;
                }
                for (var i = 0; i < block.Count; i++)
                {
                    if (!block.Undecided(i)) continue;
                    ct.ThrowIfCancellationRequested();
                    var sector = scratch.AsSpan(0, CdAudio.SectorBytes);
                    var ok = TryRead(drive, block.Lba + i, 1, sector);
                    block.TallySector(i, ok, sector);
                }
            }
            if (round >= MinRereads) unsettled.RemoveAll(b => b.Settled || b.HasDeadSector);
        }

        int fixedCount = 0, unsure = 0, unreadable = 0;
        foreach (var block in bad)
        {
            var (f, u, n) = block.Resolve(Into(buffer, block.Lba, block.Count));
            fixedCount += f;
            unsure += u;
            unreadable += n;
        }
        progress?.Report(1.0);
        return new TrackAudio(buffer, MarginSectors, fixedCount, unsure, unreadable);
    }

    private delegate Span<byte> Target(int lba, int count);

    private static void ReadPass(ICdDrive drive, int from, int to, Target into, ISet<int> failed, IProgress<double>? progress, double start, double share,
        CancellationToken ct)
    {
        var total = Math.Max(to - from, 1);
        for (var lba = from; lba < to; lba += BlockSectors)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(BlockSectors, to - lba);
            ReadSafely(drive, lba, count, into(lba, count), failed);
            progress?.Report(start + share * (lba + count - from) / total);
        }
    }

    /// <summary>Reads a block; on a sector error tries the block once more, then sector by sector. Sectors that still
    /// fail are left as silence and added to <paramref name="failed"/>. A missing disc or drive throws.</summary>
    private static void ReadSafely(ICdDrive drive, int lba, int count, Span<byte> into, ISet<int> failed)
    {
        if (TryRead(drive, lba, count, into) || TryRead(drive, lba, count, into)) return;
        for (var i = 0; i < count; i++)
            if (!TryRead(drive, lba + i, 1, into.Slice(i * CdAudio.SectorBytes, CdAudio.SectorBytes)))
                failed.Add(lba + i);
    }

    private static bool TryRead(ICdDrive drive, int lba, int count, Span<byte> into)
    {
        try
        {
            drive.ReadSectors(lba, count, into);
            return true;
        }
        catch (CdReadException e) when (e.Kind == CdReadErrorKind.SectorError)
        {
            into.Clear();
            return false;
        }
    }

    /// <summary>The 4 MB windows away from [from, to) that a cache-defeat read can use, none overlapping: the start of
    /// the disc, its end, and the 4 MB just before the track (or just after it) when that is clear of the other two.</summary>
    internal static List<(int From, int To)> DefeatWindows(int from, int to, int end)
    {
        const int s = CacheDefeatSectors;
        var windows = new List<(int From, int To)>();
        if (from >= s) windows.Add((0, s));
        if (end - to >= s) windows.Add((end - s, end));
        if (from >= 2 * s) windows.Add((from - s, from));
        else if (end - to >= 2 * s) windows.Add((to, to + s));
        return windows;
    }

    /// <summary>Reads at least <see cref="CacheDefeatSectors"/> sectors away from [from, to). Call number
    /// <paramref name="call"/> takes the next of <see cref="DefeatWindows"/> in turn, so consecutive reads use different
    /// sectors where the disc has room: a cache bigger than 4 MB might still hold the last one's, and reading those again
    /// would evict nothing. On a disc too small for any window it reads whatever lies outside the track, round and
    /// round. Only sectors read successfully count, and it gives up after <see cref="CacheDefeatMaxAttempts"/> sectors
    /// tried. A missing disc or drive throws.</summary>
    private static void DefeatCache(ICdDrive drive, CdToc toc, int from, int to, int call, CancellationToken ct)
    {
        var end = toc.AudioLeadOutLba;
        var regions = new List<(int From, int To)>();
        var windows = DefeatWindows(from, to, end);
        if (windows.Count > 0) regions.Add(windows[call % windows.Count]);
        else
        {
            if (from > 0) regions.Add((0, from));
            if (end > to) regions.Add((to, end));
        }
        if (regions.Count == 0) return;   // the track is the whole disc: nothing else to read

        var scratch = new byte[BlockSectors * CdAudio.SectorBytes];
        int read = 0, tried = 0;
        while (read < CacheDefeatSectors && tried < CacheDefeatMaxAttempts)
            foreach (var (rf, rt) in regions)
                for (var lba = rf; lba < rt && read < CacheDefeatSectors && tried < CacheDefeatMaxAttempts; lba += BlockSectors)
                {
                    ct.ThrowIfCancellationRequested();
                    var count = Math.Min(BlockSectors, rt - lba);
                    tried += count;
                    if (TryRead(drive, lba, count, scratch.AsSpan(0, count * CdAudio.SectorBytes))) read += count;
                }
    }

    /// <summary>A block whose reads disagreed: per sector, the distinct values seen and how often, and how many reads
    /// of it were made (a failed sector read counts as a read with no value).</summary>
    private sealed class BadBlock(int lba, int count)
    {
        public int Lba { get; } = lba;
        public int Count { get; } = count;
        private readonly List<(byte[] Value, int Count)>[] _seen = Enumerable.Range(0, count).Select(_ => new List<(byte[], int)>()).ToArray();
        private readonly int[] _reads = new int[count];

        /// <summary>One read of the whole block; sectors in <paramref name="failed"/> gave no value.</summary>
        public void TallyBlock(ReadOnlySpan<byte> data, ISet<int> failed)
        {
            for (var i = 0; i < Count; i++)
                TallySector(i, !failed.Contains(Lba + i), data.Slice(i * CdAudio.SectorBytes, CdAudio.SectorBytes));
        }

        /// <summary>One read of sector <paramref name="i"/> of the block: its value, or none when <paramref name="ok"/> is false.</summary>
        public void TallySector(int i, bool ok, ReadOnlySpan<byte> sector)
        {
            _reads[i]++;
            if (!ok) return;
            var seen = _seen[i];
            var k = 0;
            while (k < seen.Count && !sector.SequenceEqual(seen[k].Value)) k++;
            if (k < seen.Count) seen[k] = (seen[k].Value, seen[k].Count + 1);
            else seen.Add((sector.ToArray(), 1));
        }

        /// <summary>Sector <paramref name="i"/> has no value seen in more than half its reads yet.</summary>
        public bool Undecided(int i) => _seen[i].Count == 0 || Best(_seen[i]).Count * 2 <= _reads[i];

        /// <summary>Every sector has a value seen in more than half its reads.</summary>
        public bool Settled => Enumerable.Range(0, Count).All(i => !Undecided(i));

        /// <summary>Some sector has never given a value (every read of it failed).</summary>
        public bool HasDeadSector => _seen.Any(s => s.Count == 0);

        /// <summary>Writes each sector's most common value (silence if none) and counts Fixed, Unsure and Unreadable.</summary>
        public (int Fixed, int Unsure, int Unreadable) Resolve(Span<byte> into)
        {
            int f = 0, u = 0, n = 0;
            for (var i = 0; i < Count; i++)
            {
                var target = into.Slice(i * CdAudio.SectorBytes, CdAudio.SectorBytes);
                var seen = _seen[i];
                if (seen.Count == 0) { target.Clear(); u++; n++; continue; }
                var best = Best(seen);
                best.Value.CopyTo(target);
                if (seen.Count == 1 && best.Count == _reads[i]) continue;   // every read agreed: clean
                if (best.Count * 2 > _reads[i]) f++;
                else u++;
            }
            return (f, u, n);
        }

        /// <summary>The most common value; on a tie, the one seen first.</summary>
        private static (byte[] Value, int Count) Best(List<(byte[] Value, int Count)> seen)
        {
            var best = seen[0];
            foreach (var s in seen) if (s.Count > best.Count) best = s;
            return best;
        }
    }
}
