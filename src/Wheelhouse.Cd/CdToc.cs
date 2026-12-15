namespace Wheelhouse.Cd;

/// <summary>Sizes of CD audio.</summary>
public static class CdAudio
{
    /// <summary>One raw audio sector: 588 stereo 16-bit samples.</summary>
    public const int SectorBytes = 2352;
    public const int SamplesPerSector = 588;
    /// <summary>One sample = one stereo frame (left + right, 16 bits each).</summary>
    public const int BytesPerSample = 4;
    /// <summary>The 2-second pregap before LBA 0: CDDB and MusicBrainz count offsets from the very start.</summary>
    public const int PregapSectors = 150;
    /// <summary>On an enhanced CD (audio, then a data session), the audio session's lead-out, the data session's
    /// lead-in and its pregap take 11400 sectors before the data track's start.</summary>
    public const int SessionGapSectors = 11400;
}

/// <summary>One track in a CD's table of contents. <paramref name="StartLba"/> counts from LBA 0 (after the pregap).</summary>
public sealed record CdTrack(int Number, int StartLba, bool IsAudio);

/// <summary>A CD's table of contents: its tracks in order and the lead-out (the sector after the last track).</summary>
public sealed record CdToc(IReadOnlyList<CdTrack> Tracks, int LeadOutLba)
{
    public IReadOnlyList<CdTrack> AudioTracks => Tracks.Where(t => t.IsAudio).ToList();
    public CdTrack? FirstAudio => Tracks.FirstOrDefault(t => t.IsAudio);
    public CdTrack? LastAudio => Tracks.LastOrDefault(t => t.IsAudio);

    /// <summary>An enhanced CD (CD-Extra): audio tracks, then a data track in a second session.</summary>
    public bool IsEnhanced => Tracks.Count > 1 && !Tracks[^1].IsAudio && Tracks.Take(Tracks.Count - 1).Any(t => t.IsAudio);

    /// <summary>Where the audio ends: the lead-out, or on an enhanced CD the data track's start − 11400.</summary>
    public int AudioLeadOutLba => IsEnhanced ? Tracks[^1].StartLba - CdAudio.SessionGapSectors : LeadOutLba;

    /// <summary>The same disc, as far as its table of contents tells (the record's own equality compares the lists' references).</summary>
    public bool IsSameDisc(CdToc other) => LeadOutLba == other.LeadOutLba && Tracks.SequenceEqual(other.Tracks);

    /// <summary>The stretches of neighbouring audio tracks, each up to the next data track or the end of the audio. The
    /// first starts at sector 0 when the disc begins with a song (its track 1 may start a little later).</summary>
    public IReadOnlyList<(int From, int To)> AudioStretches()
    {
        var stretches = new List<(int From, int To)>();
        for (var i = 0; i < Tracks.Count; i++)
        {
            if (!Tracks[i].IsAudio) continue;
            var from = i == 0 ? 0 : Tracks[i].StartLba;
            while (i + 1 < Tracks.Count && Tracks[i + 1].IsAudio) i++;
            stretches.Add((from, Tracks[i].StartLba + LengthSectors(Tracks[i].Number)));
        }
        return stretches;
    }

    public CdTrack Track(int number) =>
        Tracks.FirstOrDefault(t => t.Number == number) ?? throw new ArgumentOutOfRangeException(nameof(number), $"No track {number} on this disc.");

    /// <summary>How many sectors track <paramref name="number"/> has: up to the next track, the lead-out, or (for the
    /// last audio track of an enhanced CD) the session gap.</summary>
    public int LengthSectors(int number)
    {
        var i = IndexOf(number);
        var track = Tracks[i];
        int end;
        if (i + 1 < Tracks.Count)
            end = IsEnhanced && i + 1 == Tracks.Count - 1 && track.IsAudio ? AudioLeadOutLba : Tracks[i + 1].StartLba;
        else
            end = LeadOutLba;
        return end - track.StartLba;
    }

    /// <summary>The track's position in <see cref="Tracks"/>.</summary>
    public int IndexOf(int number)
    {
        for (var i = 0; i < Tracks.Count; i++) if (Tracks[i].Number == number) return i;
        throw new ArgumentOutOfRangeException(nameof(number), $"No track {number} on this disc.");
    }
}
