namespace Wheelhouse.Cd;

/// <summary>What was wrong with a sector that wasn't simply read.</summary>
public enum SectorFlaw
{
    /// <summary>Its reads disagreed; re-reading gave one value a clear majority.</summary>
    Fixed,
    /// <summary>Its reads disagreed and no value got a majority: the most common one is a guess.</summary>
    Unsure,
    /// <summary>It could never be read: silence stands in for it.</summary>
    Unreadable,
}

/// <summary>A sector with something wrong. <paramref name="Index"/> is its place in <see cref="TrackAudio.SamplesWithMargin"/>
/// (0 = the first margin sector).</summary>
public readonly record struct FlawedSector(int Index, SectorFlaw Flaw)
{
    /// <summary>Unsure or unreadable: its samples may be wrong.</summary>
    public bool IsBad => Flaw != SectorFlaw.Fixed;
}

/// <summary>
/// One track as read: its samples with <paramref name="MarginSectors"/> extra sectors on each side (silence where
/// they lie off the disc or in a data track), and which sectors had something wrong. Those may lie in the margins, so
/// what they mean for the song depends on where it is cut: <see cref="FlawsIn"/>.
/// </summary>
public sealed record TrackAudio(byte[] SamplesWithMargin, int MarginSectors, IReadOnlyList<FlawedSector>? FlawedSectors = null)
{
    public IReadOnlyList<FlawedSector> FlawedSectors { get; } = FlawedSectors ?? [];

    // These count the margins too.
    public int Fixed => FlawedSectors.Count(f => f.Flaw == SectorFlaw.Fixed);
    public int Unsure => FlawedSectors.Count(f => f.Flaw == SectorFlaw.Unsure);
    public int Unreadable => FlawedSectors.Count(f => f.Flaw == SectorFlaw.Unreadable);
    public bool IsClean => !FlawedSectors.Any(f => f.IsBad);

    /// <summary>The track's own length in samples (without the margins).</summary>
    public int TrackSamples => SamplesWithMargin.Length / CdAudio.BytesPerSample - 2 * MarginSectors * CdAudio.SamplesPerSector;

    /// <summary>Not one of the track's own sectors could be read.</summary>
    public bool NothingRead => FlawedSectors.Count(f => f.Flaw == SectorFlaw.Unreadable && f.Index >= MarginSectors
        && f.Index < MarginSectors + TrackSamples / CdAudio.SamplesPerSector) == TrackSamples / CdAudio.SamplesPerSector;

    /// <summary>The flawed sectors that give at least one of the samples <paramref name="from"/> up to (not including)
    /// <paramref name="to"/> of the track as <see cref="Cut"/> at <paramref name="offset"/>; the whole cut by default.</summary>
    public IReadOnlyList<FlawedSector> FlawsIn(int offset, int from = 0, int to = int.MaxValue)
    {
        to = Math.Min(to, TrackSamples);
        if (from >= to) return [];
        var start = MarginSectors * CdAudio.SamplesPerSector + offset;
        return FlawedSectors.Where(f => f.Index * CdAudio.SamplesPerSector < start + to && (f.Index + 1) * CdAudio.SamplesPerSector > start + from).ToList();
    }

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
/// up to ±5880 samples). Sectors before the disc's start, after the audio's end or in a data track are not read: they
/// are silence.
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
/// read). A removed disc or drive (<see cref="CdReadErrorKind.NoDisc"/>, <see cref="CdReadErrorKind.DriveGone"/>) stops
/// the read with its <see cref="CdReadException"/>. Windows doesn't always say it that clearly, so when whole blocks in a
/// row can't be read, or nothing of the track, the table of contents is read again: if that fails or it is another
/// disc's, the read stops in the same way. A scratched disc passes, and is read on.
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
        var songs = toc.AudioStretches();
        var around = songs.First(s => s.From <= t.StartLba && t.StartLba < s.To);
        var readFrom = Math.Max(first, around.From);
        var readTo = Math.Min(first + sectors, around.To);            // exclusive
        var disc = new DiscCheck(drive, toc);
        var buffer = new byte[sectors * CdAudio.SectorBytes];

        Span<byte> Into(byte[] b, int lba, int count) => b.AsSpan((lba - first) * CdAudio.SectorBytes, count * CdAudio.SectorBytes);

        var failed1 = new HashSet<int>();
        if (!accuracy.IsCareful())
        {
            ReadPass(disc, readFrom, readTo, (lba, count) => Into(buffer, lba, count), failed1, progress, 0, 1, ct);
            return Done(failed1.Order().Select(lba => new FlawedSector(lba - first, SectorFlaw.Unreadable)));
        }

        TrackAudio Done(IEnumerable<FlawedSector> flaws)
        {
            var audio = new TrackAudio(buffer, MarginSectors, flaws.ToList());
            if (audio.NothingRead) disc.MustBeThere();
            progress?.Report(1.0);
            return audio;
        }

        // Careful: pass 1, cache defeat, pass 2; then collect the blocks that disagree (or had sectors fail).
        ReadPass(disc, readFrom, readTo, (lba, count) => Into(buffer, lba, count), failed1, progress, 0, 0.5, ct);
        ct.ThrowIfCancellationRequested();
        var defeats = 0;
        DefeatCache(drive, songs, readFrom, readTo, defeats++, ct);
        var second = new byte[buffer.Length];
        var failed2 = new HashSet<int>();
        ReadPass(disc, readFrom, readTo, (lba, count) => Into(second, lba, count), failed2, progress, 0.5, 0.5, ct);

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
        // whole blocks; after that a block with a sector that has never given a value is left alone (it stays
        // Unreadable: a dead sector would only cost 3 attempts a round), and the other blocks re-read only their
        // undecided sectors, one at a time.
        var scratch = new byte[BlockSectors * CdAudio.SectorBytes];
        for (var round = 1; round <= MaxRereads && unsettled.Count > 0; round++)
        {
            ct.ThrowIfCancellationRequested();
            DefeatCache(drive, songs, readFrom, readTo, defeats++, ct);
            foreach (var block in unsettled)
            {
                if (round <= MinRereads)
                {
                    ct.ThrowIfCancellationRequested();
                    var into = scratch.AsSpan(0, block.Count * CdAudio.SectorBytes);
                    var failed = new HashSet<int>();
                    ReadSafely(disc, block.Lba, block.Count, into, failed);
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

        var flaws = new List<FlawedSector>();
        foreach (var block in bad) block.Resolve(Into(buffer, block.Lba, block.Count), (i, flaw) => flaws.Add(new FlawedSector(block.Lba + i - first, flaw)));
        return Done(flaws);
    }

    private delegate Span<byte> Target(int lba, int count);

    /// <summary>Notices a disc or drive that went away while Windows only reports failed reads: after
    /// <see cref="FirstLook"/> blocks in a row of which nothing could be read it looks whether the disc is still there,
    /// then again each time the run has doubled.</summary>
    private sealed class DiscCheck(ICdDrive drive, CdToc toc)
    {
        private const int FirstLook = 3;
        private int _deadBlocks, _nextLook = FirstLook;

        public ICdDrive Drive => drive;

        public void BlockRead() => (_deadBlocks, _nextLook) = (0, FirstLook);

        public void BlockDead()
        {
            if (++_deadBlocks < _nextLook) return;
            _nextLook = 2 * _deadBlocks;
            MustBeThere();
        }

        /// <summary>Reads the table of contents again (twice if it fails: a struggling drive may miss once).</summary>
        /// <exception cref="CdReadException">NoDisc or DriveGone: it can't be read, or it is another disc's.</exception>
        public void MustBeThere()
        {
            for (var attempt = 1; ; attempt++)
                try
                {
                    if (drive.ReadToc().IsSameDisc(toc)) return;
                    throw new CdReadException(-1, "Another disc is in the drive", CdReadErrorKind.NoDisc);
                }
                catch (CdReadException e) when (e.Kind == CdReadErrorKind.SectorError)
                {
                    if (attempt == 2) throw new CdReadException(-1, "The disc can't be read any more", CdReadErrorKind.NoDisc, e);
                }
        }
    }

    private static void ReadPass(DiscCheck disc, int from, int to, Target into, ISet<int> failed, IProgress<double>? progress, double start, double share,
        CancellationToken ct)
    {
        var total = Math.Max(to - from, 1);
        for (var lba = from; lba < to; lba += BlockSectors)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(BlockSectors, to - lba);
            ReadSafely(disc, lba, count, into(lba, count), failed);
            progress?.Report(start + share * (lba + count - from) / total);
        }
    }

    /// <summary>Reads a block; on a sector error tries the block once more, then sector by sector. Sectors that still
    /// fail are left as silence and added to <paramref name="failed"/>. A missing disc or drive throws.</summary>
    private static void ReadSafely(DiscCheck disc, int lba, int count, Span<byte> into, ISet<int> failed)
    {
        var ok = TryRead(disc.Drive, lba, count, into) || TryRead(disc.Drive, lba, count, into);
        if (!ok)
            for (var i = 0; i < count; i++)
                if (TryRead(disc.Drive, lba + i, 1, into.Slice(i * CdAudio.SectorBytes, CdAudio.SectorBytes))) ok = true;
                else failed.Add(lba + i);
        if (ok) disc.BlockRead();
        else disc.BlockDead();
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

    /// <summary>The songs' sectors before and after [from, to), in stretches. A data track's are no use: the drive won't
    /// read them as audio.</summary>
    private static (List<(int From, int To)> Before, List<(int From, int To)> After) AwayFrom(IReadOnlyList<(int From, int To)> songs, int from, int to) =>
        (songs.Select(s => (s.From, To: Math.Min(s.To, from))).Where(s => s.To > s.From).ToList(),
         songs.Select(s => (From: Math.Max(s.From, to), s.To)).Where(s => s.To > s.From).ToList());

    /// <summary>The 4 MB windows away from [from, to) that a cache-defeat read can use, none overlapping: the start of
    /// the longest stretch of songs before the track, the end of the longest one after it, and the other end of the
    /// first of them (or else of the second) when that is clear of the window already there. On a disc with only songs
    /// those are the disc's start, its end, and the 4 MB next to the track.</summary>
    private static List<(int From, int To)> DefeatWindows(List<(int From, int To)> before, List<(int From, int To)> after)
    {
        const int s = CacheDefeatSectors;
        var b = before.OrderByDescending(x => x.To - x.From).FirstOrDefault();
        var a = after.OrderByDescending(x => x.To - x.From).FirstOrDefault();
        var windows = new List<(int From, int To)>();
        if (b.To - b.From >= s) windows.Add((b.From, b.From + s));
        if (a.To - a.From >= s) windows.Add((a.To - s, a.To));
        if (b.To - b.From >= 2 * s) windows.Add((b.To - s, b.To));
        else if (a.To - a.From >= 2 * s) windows.Add((a.From, a.From + s));
        return windows;
    }

    /// <summary>Reads at least <see cref="CacheDefeatSectors"/> sectors away from [from, to). Call number
    /// <paramref name="call"/> takes the next of <see cref="DefeatWindows"/> in turn, so consecutive reads use different
    /// sectors where the disc has room: a cache bigger than 4 MB might still hold the last one's, and reading those again
    /// would evict nothing. On a disc too small for any window it reads whatever songs lie outside the track, round and
    /// round. Only sectors read successfully count, and it gives up after <see cref="CacheDefeatMaxAttempts"/> sectors
    /// tried. A missing disc or drive throws.</summary>
    private static void DefeatCache(ICdDrive drive, IReadOnlyList<(int From, int To)> songs, int from, int to, int call, CancellationToken ct)
    {
        var (before, after) = AwayFrom(songs, from, to);
        var windows = DefeatWindows(before, after);
        var regions = windows.Count > 0 ? [windows[call % windows.Count]] : before.Concat(after).ToList();
        if (regions.Count == 0) return;   // the track is the only song: nothing else to read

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

        /// <summary>Writes each sector's most common value (silence if none) and tells which ones had something wrong
        /// (by their place in the block).</summary>
        public void Resolve(Span<byte> into, Action<int, SectorFlaw> flawed)
        {
            for (var i = 0; i < Count; i++)
            {
                var target = into.Slice(i * CdAudio.SectorBytes, CdAudio.SectorBytes);
                var seen = _seen[i];
                if (seen.Count == 0) { target.Clear(); flawed(i, SectorFlaw.Unreadable); continue; }
                var best = Best(seen);
                best.Value.CopyTo(target);
                if (seen.Count == 1 && best.Count == _reads[i]) continue;   // every read agreed: clean
                flawed(i, best.Count * 2 > _reads[i] ? SectorFlaw.Fixed : SectorFlaw.Unsure);
            }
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
