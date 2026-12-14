namespace Wheelhouse.Presentation.Cd;

public enum RipStatusKind
{
    /// <summary>AccurateRip confirms the copy (with its confidence).</summary>
    Accurate,
    /// <summary>Some sectors disagreed and were settled by re-reading; nothing could confirm the result.</summary>
    Fixed,
    /// <summary>AccurateRip doesn't know this disc (or this track).</summary>
    NotInAccurateRip,
    /// <summary>Not checked: Fast only, offline, drive offset not known yet / not findable from this disc.</summary>
    NotChecked,
    /// <summary>Unsure or unreadable sectors, or AccurateRip knows the disc and this copy doesn't match.</summary>
    CouldNotReadCleanly,
    /// <summary>The song couldn't be converted or saved (it isn't in the library).</summary>
    Failed,
}

/// <summary>A song's result, as the page's Status column shows it (<see cref="Text"/>).</summary>
public sealed record RipStatus(RipStatusKind Kind, int Confidence = 0, string? Reason = null)
{
    public const string FastOnly = "Fast only";
    public const string Offline = "offline";
    public const string OffsetNotKnownYet = "drive offset not known yet";
    public const string OffsetNotFound = "the drive offset couldn't be found from this disc";

    public static RipStatus Accurate(int confidence) => new(RipStatusKind.Accurate, confidence);
    public static RipStatus Fixed { get; } = new(RipStatusKind.Fixed);
    public static RipStatus NotInAccurateRip { get; } = new(RipStatusKind.NotInAccurateRip);
    public static RipStatus NotChecked(string reason) => new(RipStatusKind.NotChecked, 0, reason);
    public static RipStatus CouldNotReadCleanly(string? reason = null) => new(RipStatusKind.CouldNotReadCleanly, 0, reason);
    public static RipStatus Failed(string reason) => new(RipStatusKind.Failed, 0, reason);

    public string Text => Kind switch
    {
        RipStatusKind.Accurate => $"Accurate (confidence {Confidence})",
        RipStatusKind.Fixed => "Fixed (re-read)",
        RipStatusKind.NotInAccurateRip => "Not in AccurateRip",
        RipStatusKind.NotChecked when Reason == Offline => "Couldn't check (offline)",
        RipStatusKind.NotChecked => "Not checked: " + Reason,
        RipStatusKind.CouldNotReadCleanly => Reason is null ? "Couldn't read cleanly" : $"Couldn't read cleanly ({Reason})",
        _ => "Couldn't import: " + Reason,
    };
}

/// <summary>One imported (or failed) song: its file and library id when it was finished.</summary>
public sealed record RipTrackResult(int Number, string? Path, RipStatus Status, long? LibraryId = null);

/// <summary>Progress during an import: the song being worked on, what is happening, the whole import's progress
/// (0 → 1), and a song's result when it has just finished (or is waiting for the drive offset).</summary>
public sealed record RipUpdate(int Track, string Step, double Fraction, RipTrackResult? Finished = null);

/// <summary>
/// What an import did. <see cref="Refused"/> = it didn't start (<see cref="Message"/> says why). <see cref="Stopped"/> =
/// Stop, or the disc/drive went away (with a <see cref="Message"/>): finished songs are kept, the song being worked on
/// is discarded. <see cref="FoundOffset"/> = the drive offset this import found (already handed to
/// <see cref="RipRequest.OnOffsetFound"/>).
/// </summary>
public sealed record RipResult(IReadOnlyList<RipTrackResult> Tracks, bool Stopped, string? Message, int? FoundOffset = null, bool Refused = false,
    int IpodsUpdated = 0, bool Ejected = false)
{
    public static RipResult Refuse(string message) => new([], false, message, Refused: true);
}
