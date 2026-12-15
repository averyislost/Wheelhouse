namespace Wheelhouse.Cd;

/// <summary>A read offset at which a track matched one pressing in the dBAR (by its index), with that entry's
/// confidence and whether it was the v2 checksum.</summary>
public sealed record OffsetCandidate(int Offset, int Confidence, bool IsV2, int Pressing = 0);

/// <summary>
/// Finds a drive's read offset from a track that AccurateRip knows. Offsets use EAC's sign: with offset +667 the
/// track's true sample i sits at index margin + i + 667 of the read data, so correcting means cutting the track
/// 667 samples later (<see cref="TrackAudio.Cut"/>).
/// <para>Every offset from −3000 to +3000 is tried with the rolling form of the v1 checksum: moving the window one
/// sample on changes v1 by −(sum of the counted samples) − (from − 1)·x[first] + to·x[next] (all mod 2^32), so each
/// shift costs O(1). Only offsets whose v1 equals a CRC in the dBAR are then checked in full (v1 and v2) against each
/// pressing, giving one candidate per matching pressing. A track whose database entries are all v2 checksums can't be
/// used to find the offset (v2 can't be rolled); AccurateRip keeps v1 entries for discs submitted by older rippers,
/// which is what this relies on. If no track gives an offset, the songs stay "Not checked" (see the spec's wording).</para>
/// </summary>
public static class OffsetFinder
{
    public const int MaxOffset = 3000;

    public static IReadOnlyList<OffsetCandidate> Search(TrackAudio audio, int trackIndex, int trackCount, DbarResponse dbar) =>
        Search(audio.SamplesWithMargin, audio.MarginSectors, trackIndex, trackCount, dbar);

    /// <param name="samplesWithMargin">The track read with <paramref name="marginSectors"/> extra sectors on each side.</param>
    /// <param name="trackIndex">0-based among the disc's audio tracks (the first and last skip samples).</param>
    public static IReadOnlyList<OffsetCandidate> Search(ReadOnlySpan<byte> samplesWithMargin, int marginSectors, int trackIndex, int trackCount,
        DbarResponse dbar, int maxOffset = MaxOffset)
    {
        var x = AccurateRip.AsSamples(samplesWithMargin);
        var margin = marginSectors * CdAudio.SamplesPerSector;
        var n = x.Length - 2 * margin;
        maxOffset = Math.Min(maxOffset, margin);
        if (n <= 0 || maxOffset < 0) return [];
        var (from, to) = AccurateRip.CountedRange(n, trackIndex, trackCount);
        if (from > to) return [];

        var targets = new HashSet<uint>();
        foreach (var p in dbar.Pressings)
            if (trackIndex < p.Tracks.Count && p.Tracks[trackIndex].Crc != 0) targets.Add(p.Tracks[trackIndex].Crc);
        if (targets.Count == 0) return [];

        var found = new List<OffsetCandidate>();
        unchecked
        {
            // Window for offset o starts at s = margin + o; v1(s) = Σ m·x[s+m−1] and sum(s) = Σ x[s+m−1] for m = from..to.
            var s = margin - maxOffset;
            uint v1 = 0, sum = 0;
            for (var m = from; m <= to; m++)
            {
                v1 += (uint)m * x[s + m - 1];
                sum += x[s + m - 1];
            }
            for (var offset = -maxOffset; ; offset++, s++)
            {
                if (targets.Contains(v1))
                {
                    var crc = AccurateRip.Crc(samplesWithMargin.Slice(s * CdAudio.BytesPerSample, n * CdAudio.BytesPerSample), trackIndex, trackCount);
                    for (var p = 0; p < dbar.Pressings.Count; p++)
                    {
                        var tracks = dbar.Pressings[p].Tracks;
                        if (trackIndex >= tracks.Count || tracks[trackIndex].Crc == 0) continue;
                        var entry = tracks[trackIndex];
                        if (entry.Crc == crc.V1 || entry.Crc == crc.V2)
                            found.Add(new OffsetCandidate(offset, entry.Confidence, entry.Crc != crc.V1, p));
                    }
                }
                if (offset == maxOffset) break;
                var leaving = x[s + from - 1];
                var entering = x[s + to];
                v1 = v1 - sum - (uint)(from - 1) * leaving + (uint)to * entering;
                sum = sum - leaving + entering;
            }
        }
        return found;
    }
}

/// <summary>
/// Collects offset candidates track by track. An offset is <see cref="Found"/> once it matched with confidence ≥ 2 on
/// two different tracks of the same pressing; that is good enough for this disc, because its songs then match a real
/// pressing. Whether it is also the drive's own offset is less sure: pressings with the same table of contents often hold
/// the same audio a few samples apart, and then a disc matches each of them at a different offset
/// (<see cref="Certain"/>).
/// </summary>
public sealed class OffsetVotes
{
    public const int MinConfidence = 2;
    public const int TracksNeeded = 2;
    private readonly Dictionary<(int Offset, int Pressing), Dictionary<int, int>> _votes = new();   // → track → best confidence

    public void Add(int trackIndex, IEnumerable<OffsetCandidate> candidates)
    {
        foreach (var c in candidates)
        {
            if (c.Confidence < MinConfidence) continue;
            var key = (c.Offset, c.Pressing);
            if (!_votes.TryGetValue(key, out var tracks)) _votes[key] = tracks = new();
            tracks[trackIndex] = Math.Max(tracks.GetValueOrDefault(trackIndex), c.Confidence);
        }
    }

    /// <summary>The agreed offset (most tracks in one pressing, then most confidence, then nearest 0), or null.</summary>
    public int? Found => _votes
        .Where(kv => kv.Value.Count >= TracksNeeded)
        .OrderByDescending(kv => kv.Value.Count).ThenByDescending(kv => kv.Value.Values.Sum()).ThenBy(kv => Math.Abs(kv.Key.Offset))
        .Select(kv => (int?)kv.Key.Offset)
        .FirstOrDefault();

    /// <summary>The agreed offset if it is the only one that fits this disc, else null; to be asked once every song read
    /// has voted. One disc can't prove that it is the drive's: when AccurateRip knows a shifted pressing but not the
    /// disc's own, the shifted offset is the only one that fits, and wrong for the drive. So it may be saved when the
    /// drive has none yet, but it replaces a saved one only when a second, different disc agrees.</summary>
    public int? Certain => _votes.Where(kv => kv.Value.Count >= TracksNeeded).Select(kv => kv.Key.Offset).Distinct().Count() == 1 ? Found : null;
}
