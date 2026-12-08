namespace Wheelhouse.Core.Models;

public sealed class Playlist
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsSmart { get; set; }

    /// <summary>Ordered track ids for regular playlists.</summary>
    public List<long> TrackIds { get; set; } = new();

    /// <summary>Rules for smart playlists.</summary>
    public SmartRules? Rules { get; set; }
}

public enum SmartField
{
    Title,
    Artist,
    AlbumArtist,
    Album,
    Genre,
    Composer,
    Year,
    Rating,      // stars, 0-5
    PlayCount,
    SkipCount,
    LastPlayed,  // date
    DateAdded,   // date
    Format,      // e.g. "FLAC"
    Duration,    // seconds
    Compilation, // "true"/"false"
}

public enum SmartOperator
{
    Contains,
    DoesNotContain,
    Is,
    IsNot,
    StartsWith,
    AtLeast,
    AtMost,
    InTheLastDays,
    NotInTheLastDays,
}

public enum SmartLimitOrder
{
    Random,
    MostPlayed,
    LeastPlayed,
    HighestRated,
    MostRecentlyAdded,
    MostRecentlyPlayed,
    LeastRecentlyPlayed,
}

public sealed class SmartRule
{
    public SmartField Field { get; set; }
    public SmartOperator Operator { get; set; }
    public string Value { get; set; } = "";

    public SmartRule() { }

    public SmartRule(SmartField field, SmartOperator op, string value)
    {
        Field = field;
        Operator = op;
        Value = value;
    }
}

public sealed class SmartRules
{
    /// <summary>False: a song must match every rule. True: any one rule is enough.</summary>
    public bool MatchAny { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool MatchAll
    {
        get => !MatchAny;
        set => MatchAny = !value;
    }
    public List<SmartRule> Rules { get; set; } = new();
    public int? Limit { get; set; }
    public SmartLimitOrder LimitOrder { get; set; } = SmartLimitOrder.Random;
}
