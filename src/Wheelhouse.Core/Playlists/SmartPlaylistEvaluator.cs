using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Playlists;

public static class SmartPlaylistEvaluator
{
    public static IReadOnlyList<Track> Evaluate(IEnumerable<Track> tracks, SmartRules rules, DateTime nowUtc, Random? random = null)
    {
        var matches = tracks.Where(t => Matches(t, rules, nowUtc)).ToList();
        if (rules.Limit is not int limit || limit <= 0 || matches.Count <= limit) return Order(matches, rules.LimitOrder, random, keepAll: true);
        return Order(matches, rules.LimitOrder, random, keepAll: false).Take(limit).ToList();
    }

    public static bool Matches(Track t, SmartRules rules, DateTime nowUtc)
    {
        if (rules.Rules.Count == 0) return true;
        return rules.MatchAll
            ? rules.Rules.All(r => Matches(t, r, nowUtc))
            : rules.Rules.Any(r => Matches(t, r, nowUtc));
    }

    public static bool Matches(Track t, SmartRule rule, DateTime nowUtc)
    {
        switch (rule.Field)
        {
            case SmartField.LastPlayed:
                return MatchDate(t.LastPlayedUtc, rule, nowUtc);
            case SmartField.DateAdded:
                return MatchDate(t.DateAddedUtc, rule, nowUtc);
            case SmartField.Year:
                return MatchNumber(t.Year, rule);
            case SmartField.Rating:
                return MatchNumber(t.Stars, rule);
            case SmartField.PlayCount:
                return MatchNumber(t.PlayCount, rule);
            case SmartField.SkipCount:
                return MatchNumber(t.SkipCount, rule);
            case SmartField.Duration:
                return MatchNumber(t.DurationMs / 1000.0, rule);
            case SmartField.Compilation:
                var want = rule.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || rule.Value.Trim() == "1";
                return rule.Operator == SmartOperator.IsNot ? t.Compilation != want : t.Compilation == want;
            default:
                return MatchText(TextOf(t, rule.Field), rule);
        }
    }

    private static string TextOf(Track t, SmartField field) => field switch
    {
        SmartField.Title => t.DisplayTitle,
        SmartField.Artist => t.Artist,
        SmartField.AlbumArtist => t.EffectiveAlbumArtist,
        SmartField.Album => t.Album,
        SmartField.Genre => t.Genre,
        SmartField.Composer => t.Composer,
        SmartField.Format => FormatInfo.ShortName(t.Format),
        _ => "",
    };

    private static bool MatchText(string value, SmartRule rule)
    {
        var v = rule.Value ?? "";
        return rule.Operator switch
        {
            SmartOperator.Contains => value.Contains(v, StringComparison.OrdinalIgnoreCase),
            SmartOperator.DoesNotContain => !value.Contains(v, StringComparison.OrdinalIgnoreCase),
            SmartOperator.Is => string.Equals(value.Trim(), v.Trim(), StringComparison.OrdinalIgnoreCase),
            SmartOperator.IsNot => !string.Equals(value.Trim(), v.Trim(), StringComparison.OrdinalIgnoreCase),
            SmartOperator.StartsWith => value.StartsWith(v, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool MatchNumber(double value, SmartRule rule)
    {
        if (!double.TryParse(rule.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var target)) return false;
        return rule.Operator switch
        {
            SmartOperator.Is => Math.Abs(value - target) < 0.0001,
            SmartOperator.IsNot => Math.Abs(value - target) >= 0.0001,
            SmartOperator.AtLeast => value >= target,
            SmartOperator.AtMost => value <= target,
            _ => false,
        };
    }

    private static bool MatchDate(DateTime? value, SmartRule rule, DateTime nowUtc)
    {
        if (!double.TryParse(rule.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var days)) return false;
        var cutoff = nowUtc - TimeSpan.FromDays(days);
        return rule.Operator switch
        {
            SmartOperator.InTheLastDays => value is DateTime d && d >= cutoff,
            // "Not played in the last 180 days" includes songs that were never played.
            SmartOperator.NotInTheLastDays => value is not DateTime d2 || d2 < cutoff,
            _ => false,
        };
    }

    private static List<Track> Order(List<Track> items, SmartLimitOrder order, Random? random, bool keepAll)
    {
        IEnumerable<Track> sorted = order switch
        {
            SmartLimitOrder.MostPlayed => items.OrderByDescending(t => t.PlayCount),
            SmartLimitOrder.LeastPlayed => items.OrderBy(t => t.PlayCount),
            SmartLimitOrder.HighestRated => items.OrderByDescending(t => t.Rating).ThenByDescending(t => t.PlayCount),
            SmartLimitOrder.MostRecentlyAdded => items.OrderByDescending(t => t.DateAddedUtc),
            SmartLimitOrder.MostRecentlyPlayed => items.OrderByDescending(t => t.LastPlayedUtc ?? DateTime.MinValue),
            SmartLimitOrder.LeastRecentlyPlayed => items.OrderBy(t => t.LastPlayedUtc ?? DateTime.MinValue),
            _ => keepAll ? items : Shuffle(items, random ?? Random.Shared),
        };
        return sorted.ToList();
    }

    private static List<Track> Shuffle(List<Track> items, Random random)
    {
        var copy = items.ToList();
        for (var i = copy.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }
        return copy;
    }
}

public static class SmartPlaylistPresets
{
    public static IEnumerable<(string name, SmartRules rules)> All()
    {
        yield return ("Top Rated", new SmartRules
        {
            Rules = { new SmartRule(SmartField.Rating, SmartOperator.AtLeast, "4") },
        });
        yield return ("Recently Added", new SmartRules
        {
            Rules = { new SmartRule(SmartField.DateAdded, SmartOperator.InTheLastDays, "30") },
            Limit = 500,
            LimitOrder = SmartLimitOrder.MostRecentlyAdded,
        });
        yield return ("Recently Played", new SmartRules
        {
            Rules = { new SmartRule(SmartField.LastPlayed, SmartOperator.InTheLastDays, "14") },
            Limit = 100,
            LimitOrder = SmartLimitOrder.MostRecentlyPlayed,
        });
        yield return ("Top 25 Most Played", new SmartRules
        {
            Rules = { new SmartRule(SmartField.PlayCount, SmartOperator.AtLeast, "1") },
            Limit = 25,
            LimitOrder = SmartLimitOrder.MostPlayed,
        });
        yield return ("Not Played in 6 Months", new SmartRules
        {
            Rules =
            {
                new SmartRule(SmartField.Rating, SmartOperator.AtLeast, "4"),
                new SmartRule(SmartField.LastPlayed, SmartOperator.NotInTheLastDays, "180"),
            },
            Limit = 300,
            LimitOrder = SmartLimitOrder.Random,
        });
    }
}
