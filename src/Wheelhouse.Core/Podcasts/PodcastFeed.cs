using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Wheelhouse.Core.Podcasts;

/// <summary>A show the person subscribed to, and what its feed said the last time it was read.</summary>
public sealed class PodcastShow
{
    /// <summary>The feed's address: which show it is.</summary>
    public string Feed { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string? ImageUrl { get; set; }
    public DateTime? CheckedUtc { get; set; }
    /// <summary>New episodes are downloaded by themselves (the person turned it on for this show).</summary>
    public bool DownloadNew { get; set; }
    /// <summary>Newest first.</summary>
    public List<PodcastEpisode> Episodes { get; set; } = new();
}

public sealed class PodcastEpisode
{
    /// <summary>The episode's id in its feed; its audio address when the feed gives none.</summary>
    public string Guid { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Plain text.</summary>
    public string Description { get; set; } = "";
    public DateTime? PublishedUtc { get; set; }
    public string AudioUrl { get; set; } = "";
    public string AudioType { get; set; } = "";
    public long Bytes { get; set; }
    public long DurationMs { get; set; }
    public int Season { get; set; }
    public int Number { get; set; }
    /// <summary>Heard (also after its download was deleted), or marked as played by hand.</summary>
    public bool Played { get; set; }
}

/// <summary>Reads a podcast's RSS feed. Pure; feeds in the wild are untidy, so anything missing is just left empty.</summary>
public static partial class PodcastFeed
{
    private static readonly XNamespace Itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
    private static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";
    private const int MaxText = 4000;

    /// <summary>The show in this feed; null when it isn't a podcast feed (a web page, damaged XML).</summary>
    public static PodcastShow? Parse(byte[] xml, string feed)
    {
        XElement? channel;
        try
        {
            // DTDs are skipped and nothing outside the document is ever fetched.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false, MaxCharactersFromEntities = 0 };
            using var reader = XmlReader.Create(new MemoryStream(xml), settings);
            channel = XDocument.Load(reader).Root?.Element("channel");
        }
        catch (Exception e) when (e is XmlException or ArgumentException or InvalidOperationException) { return null; }
        if (channel is null) return null;

        var show = new PodcastShow
        {
            Feed = feed,
            Title = Line(channel.Element("title")?.Value),
            Author = Line(channel.Element(Itunes + "author")?.Value ?? channel.Element(Itunes + "owner")?.Element(Itunes + "name")?.Value),
            Description = PlainText(channel.Element("description")?.Value ?? channel.Element(Itunes + "summary")?.Value),
            ImageUrl = WebAddress(channel.Element(Itunes + "image")?.Attribute("href")?.Value ?? channel.Element("image")?.Element("url")?.Value, feed),
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in channel.Elements("item"))
        {
            var audio = item.Elements("enclosure").FirstOrDefault(IsAudio) ?? item.Element("enclosure");
            if (WebAddress(audio?.Attribute("url")?.Value, feed) is not { } url) continue;   // a text-only post
            var guid = item.Element("guid")?.Value.Trim();
            if (string.IsNullOrEmpty(guid)) guid = url;
            if (!seen.Add(guid)) continue;
            var title = Line(item.Element("title")?.Value ?? item.Element(Itunes + "title")?.Value);
            var published = Date(item.Element("pubDate")?.Value);
            show.Episodes.Add(new PodcastEpisode
            {
                Guid = guid,
                Title = title.Length > 0 ? title : published is { } d ? d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : "Untitled Episode",
                Description = PlainText(item.Element("description")?.Value ?? item.Element(Itunes + "summary")?.Value ?? item.Element(Content + "encoded")?.Value),
                PublishedUtc = published,
                AudioUrl = url,
                AudioType = audio!.Attribute("type")?.Value.Trim().ToLowerInvariant() ?? "",
                Bytes = long.TryParse(audio.Attribute("length")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0,
                DurationMs = Duration(item.Element(Itunes + "duration")?.Value),
                Season = Whole(item.Element(Itunes + "season")?.Value),
                Number = Whole(item.Element(Itunes + "episode")?.Value),
            });
        }
        // Feeds are usually newest first already; those without dates stay in the feed's order, after the others.
        show.Episodes = show.Episodes.OrderByDescending(e => e.PublishedUtc ?? DateTime.MinValue).ToList();
        if (show.Title.Length == 0) show.Title = Uri.TryCreate(feed, UriKind.Absolute, out var u) ? u.Host : "Untitled Podcast";
        return show;
    }

    /// <summary>
    /// Takes what a newly read feed says into the show the person has: their own choices stay, and so do episodes the feed
    /// no longer lists when <paramref name="keep"/> says so (downloaded ones). Returns the episodes that are new and
    /// newer than any known before: a feed that suddenly lists its old archive has no "new" ones.
    /// </summary>
    public static IReadOnlyList<PodcastEpisode> Merge(PodcastShow show, PodcastShow read, Func<PodcastEpisode, bool> keep)
    {
        var known = new Dictionary<string, PodcastEpisode>(StringComparer.Ordinal);
        foreach (var e in show.Episodes) known[e.Guid] = e;
        var newest = show.Episodes.Max(e => e.PublishedUtc);
        var fresh = new List<PodcastEpisode>();
        foreach (var e in read.Episodes)
        {
            if (known.Remove(e.Guid, out var old)) e.Played = old.Played;
            else if (e.PublishedUtc is { } at && (newest is null || at > newest)) fresh.Add(e);
        }
        show.Title = read.Title;
        show.Author = read.Author;
        show.Description = read.Description;
        show.ImageUrl = read.ImageUrl;
        show.Episodes = read.Episodes.Concat(known.Values.Where(keep)).OrderByDescending(e => e.PublishedUtc ?? DateTime.MinValue).ToList();
        return fresh;
    }

    /// <summary>An address typed or pasted by a person, as an http(s) one; null = it isn't one. "feed:" and "podcast:" links count.</summary>
    public static string? FeedAddress(string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return null;
        foreach (var scheme in new[] { "feed://", "podcast://", "pcast://", "itpc://" })
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) text = "https://" + text[scheme.Length..];
        if (text.StartsWith("feed:", StringComparison.OrdinalIgnoreCase)) text = text[5..];
        if (!text.Contains("://") && text.Contains('.')) text = "https://" + text;
        return WebAddress(text, null);
    }

    /// <summary>An http(s) address, made whole with the feed's own when it is relative; null for anything else.</summary>
    private static string? WebAddress(string? url, string? feed)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            if (url.Contains(':') || !Uri.TryCreate(feed, UriKind.Absolute, out var from) || !Uri.TryCreate(from, url, out u)) return null;
        return u.Scheme is "http" or "https" && u.Host.Length > 0 ? u.AbsoluteUri : null;
    }

    private static bool IsAudio(XElement enclosure) =>
        enclosure.Attribute("type")?.Value.TrimStart().StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true;

    private static int Whole(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 100_000 ? n : 0;

    /// <summary>"3723", "62:03" or "1:02:03" as milliseconds; 0 = not given.</summary>
    public static long Duration(string? text)
    {
        var parts = (text ?? "").Trim().Split(':');
        if (parts.Length is 0 or > 3) return 0;
        double seconds = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return 0;
            seconds = seconds * 60 + n;
        }
        return seconds is > 0 and < 1_000_000 ? (long)(seconds * 1000) : 0;
    }

    private static readonly Dictionary<string, string> Zones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GMT"] = "+00:00", ["UT"] = "+00:00", ["UTC"] = "+00:00", ["Z"] = "+00:00", ["EST"] = "-05:00", ["EDT"] = "-04:00",
        ["CST"] = "-06:00", ["CDT"] = "-05:00", ["MST"] = "-07:00", ["MDT"] = "-06:00", ["PST"] = "-08:00", ["PDT"] = "-07:00",
    };

    /// <summary>An RSS date ("Tue, 03 Jun 2025 09:05:00 -0400", the weekday often wrong or left out) or an ISO one.</summary>
    public static DateTime? Date(string? text)
    {
        text = (text ?? "").Trim();
        var comma = text.IndexOf(',');
        if (comma >= 0) text = text[(comma + 1)..].Trim();
        var space = text.LastIndexOf(' ');
        if (space > 0)
        {
            var zone = text[(space + 1)..];
            if (Zones.TryGetValue(zone, out var offset)) text = text[..space] + " " + offset;
            else if (zone.Length == 5 && zone[0] is '+' or '-') text = text[..space] + " " + zone[..3] + ":" + zone[3..];
        }
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var d)
            && d.Year is > 1990 and < 2200 ? d.UtcDateTime : null;
    }

    private static string Line(string? text) => Cut(Spaces().Replace(WebUtility.HtmlDecode(text ?? ""), " ").Trim(), 500);

    /// <summary>A description without its HTML: paragraphs and line breaks become new lines.</summary>
    public static string PlainText(string? html)
    {
        var text = html ?? "";
        text = Hidden().Replace(text, "");
        text = Breaks().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tags().Replace(text, ""));
        var lines = text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return Cut(BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim(), MaxText);
    }

    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        if (char.IsHighSurrogate(text[max - 1])) max--;   // never half a character
        return text[..max].TrimEnd() + "…";
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Hidden();
    [GeneratedRegex(@"<\s*(br|/p|/li|/div|/h\d)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex BlankLines();
}
