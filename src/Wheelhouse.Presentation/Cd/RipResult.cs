namespace Wheelhouse.Presentation.Cd;

public enum RipStatusKind
{
    /// <summary>The CUETools Database confirms the copy (with its confidence), however hard it was to read.</summary>
    Accurate,
    /// <summary>Some sectors disagreed and were settled by re-reading; nothing could confirm the result.</summary>
    Fixed,
    /// <summary>The CUETools Database doesn't know this disc (or this track).</summary>
    NotInDatabase,
    /// <summary>Not checked: Fast only, offline, drive offset not known yet / not findable from this disc, or it
    /// differs only from copies that nobody else has confirmed.</summary>
    NotChecked,
    /// <summary>Unsure or unreadable sectors that the CUETools Database doesn't confirm, or it knows the song and this copy doesn't match.</summary>
    CouldNotReadCleanly,
    /// <summary>Nothing of the song could be read, or it couldn't be converted or saved (it isn't in the library).</summary>
    Failed,
}

/// <summary>A song's result, as the page's Status column shows it (<see cref="Text"/>).</summary>
public sealed record RipStatus(RipStatusKind Kind, int Confidence = 0, string? Reason = null)
{
    public const string FastOnly = "Fast only";
    public const string Offline = "offline";
    public const string OffsetNotKnownYet = "drive offset not known yet";
    public const string OffsetNotFound = "the drive offset couldn't be found from this disc";

    public const string TooFewCopies = "too few copies to compare with";

    public static RipStatus Accurate(int confidence) => new(RipStatusKind.Accurate, confidence);
    public static RipStatus Fixed { get; } = new(RipStatusKind.Fixed);
    public static RipStatus NotInDatabase { get; } = new(RipStatusKind.NotInDatabase);
    public static RipStatus NotChecked(string reason) => new(RipStatusKind.NotChecked, 0, reason);
    public static RipStatus CouldNotReadCleanly(string? reason = null) => new(RipStatusKind.CouldNotReadCleanly, 0, reason);
    public static RipStatus Failed(string reason) => new(RipStatusKind.Failed, 0, reason);

    public string Text => Kind switch
    {
        RipStatusKind.Accurate => $"Accurate (confidence {Confidence})",
        RipStatusKind.Fixed => "Fixed (re-read)",
        RipStatusKind.NotInDatabase => "Not in CUETools Database",
        RipStatusKind.NotChecked when Reason == Offline => "Couldn't check (offline)",
        RipStatusKind.NotChecked => "Not checked: " + Reason,
        RipStatusKind.CouldNotReadCleanly => Reason is null ? "Couldn't read cleanly" : $"Couldn't read cleanly ({Reason})",
        _ => "Couldn't import: " + Reason,
    };
}

/// <summary>One imported (or failed) song: its file and library id when it was finished. A failed song has a file only
/// when it was saved but then couldn't be added to the library.</summary>
public sealed record RipTrackResult(int Number, string? Path, RipStatus Status, long? LibraryId = null);

/// <summary>Progress during an import: the song being worked on, what is happening, the whole import's progress
/// (0 → 1), and a song's result when it has just finished (or is waiting for the drive offset).</summary>
/// <param name="Step">One of <see cref="RipSteps"/>.</param>
/// <param name="SongFraction">How far <paramref name="Step"/> has got with this song (0 → 1; only reading reports steps between).</param>
public sealed record RipUpdate(int Track, string Step, double Fraction, RipTrackResult? Finished = null, double SongFraction = 0);

/// <summary>
/// What an import did. <see cref="Refused"/> = it didn't start (<see cref="Message"/> says why). <see cref="Stopped"/> =
/// Stop, or the disc/drive went away (with a <see cref="Message"/>): finished songs are kept, the song being worked on
/// is discarded. <see cref="FoundOffset"/> = the drive offset this import found and is sure of (already handed to
/// <see cref="RipRequest.OnOffsetFound"/>); null when the saved one was right, none was found, or more than one fits.
/// <see cref="SavedOffsetFits"/> = a song matched the CUETools Database at the saved offset.
/// </summary>
public sealed record RipResult(IReadOnlyList<RipTrackResult> Tracks, bool Stopped, string? Message, int? FoundOffset = null, bool Refused = false,
    int IpodsUpdated = 0, bool Ejected = false, bool SavedOffsetFits = false)
{
    public static RipResult Refuse(string message) => new([], false, message, Refused: true);
}
