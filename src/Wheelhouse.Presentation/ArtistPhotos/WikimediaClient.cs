using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.Presentation.ArtistPhotos;

/// <summary>What Wikidata says about an artist: the name of their main picture's file and of their category on Commons ("" = none).</summary>
internal sealed record WikidataEntry(string Picture, string Category);

/// <param name="Width">The original's size.</param>
internal sealed record CommonsFile(string Title, int Width, int Height, string Mime, string PictureUrl, string Page, string Author, string License)
{
    /// <summary>Not a drawing (logos, signatures), a tiny picture or a strip.</summary>
    public bool IsUsable => Mime is "image/jpeg" or "image/png" && Math.Min(Width, Height) >= 150 && Math.Max(Width, Height) <= 3 * Math.Min(Width, Height);
}

/// <summary>An artist's entry on Wikidata and the pictures on Wikimedia Commons.</summary>
public sealed partial class WikimediaClient(HttpMessageHandler handler, LookupOptions? options = null) : IDisposable
{
    /// <summary>The copies' width: sharp on a tile, and one of the widths Commons keeps ready.</summary>
    private const int Width = 500;
    private const int MaxFiles = 30;
    private const string PageHost = "https://commons.wikimedia.org/";
    /// <summary>Where Commons keeps its pictures: originals, and (since 2026) resized copies.</summary>
    private static readonly string[] PictureHosts = ["https://upload.wikimedia.org/", "https://thumb.wikimedia.org/"];
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = options?.Delay ?? Task.Delay;
    private readonly Func<DateTimeOffset> _now = options?.Now ?? (() => DateTimeOffset.UtcNow);
    /// <summary>Picture servers that had enough of us, and until when. The one with the originals (used for small pictures)
    /// allows only a few dozen, and then says 10 minutes; the other goes on.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _quietUntil = new();
    private readonly LookupHttp _http = new(handler, ForQuestions(options ?? new LookupOptions()));
    /// <summary>The pictures themselves come from servers made for many requests.</summary>
    private readonly LookupHttp _pictures = new(handler, ForPictures(options ?? new LookupOptions()));

    /// <summary>Wikimedia answers 10 questions a minute from an app that gives no contact address (ours gives its project page; it may allow more now), and then says
    /// how long to wait, up to a minute. A search takes 3 to 5, so that is rare; then it waits as long as it says.</summary>
    private static LookupOptions ForQuestions(LookupOptions o) => new()
    {
        Timeout = o.Timeout, Spacing = o.Spacing, BusyRetries = 2, MaxBusyWait = TimeSpan.FromSeconds(65), Now = o.Now, Delay = o.Delay, Version = o.Version,
    };
    private static LookupOptions ForPictures(LookupOptions o) => new()
    {
        Timeout = o.Timeout, Spacing = TimeSpan.FromMilliseconds(200), BusyRetries = 1, MaxBusyWait = o.MaxBusyWait, Now = o.Now, Delay = o.Delay, Version = o.Version,
    };

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();

    /// <summary>An artist's entry ("Q…"); null = no answer.</summary>
    internal async Task<WikidataEntry?> EntryAsync(string wikidataId, CancellationToken ct)
    {
        var answer = await _http.GetAsync($"https://www.wikidata.org/w/api.php?action=wbgetclaims&entity={Uri.EscapeDataString(wikidataId)}&format=json", "application/json", ct).ConfigureAwait(false);
        return !answer.Ok ? null : Read(answer.Body!, root => root.TryGetProperty("error", out _) ? null
            : root.TryGetProperty("claims", out var claims) && claims.ValueKind == JsonValueKind.Object ? new WikidataEntry(Best(claims, "P18"), Best(claims, "P373"))
            : new WikidataEntry("", ""));

        static string Best(JsonElement claims, string property) => !claims.TryGetProperty(property, out var values) ? ""
            : values.EnumerateArray().Where(v => Text(v, "rank") != "deprecated").OrderBy(v => Text(v, "rank") == "preferred" ? 0 : 1)
                .Select(v => v.TryGetProperty("mainsnak", out var snak) && snak.TryGetProperty("datavalue", out var value) ? Text(value, "value") : "")
                .FirstOrDefault(v => v.Length > 0) ?? "";
    }

    /// <summary>One file by its name. For this and the next two: empty = there is none, null = no answer.</summary>
    internal Task<IReadOnlyList<CommonsFile>?> FileAsync(string name, CancellationToken ct) => FilesAsync($"titles={Uri.EscapeDataString("File:" + name)}", ct);

    /// <summary>The files in a category.</summary>
    internal Task<IReadOnlyList<CommonsFile>?> CategoryAsync(string category, CancellationToken ct) =>
        FilesAsync($"generator=categorymembers&gcmtype=file&gcmlimit={MaxFiles}&gcmtitle={Uri.EscapeDataString("Category:" + category)}", ct);

    /// <summary>Files whose title or description has the name. Commons' search is often too busy, for a moment.</summary>
    internal async Task<IReadOnlyList<CommonsFile>?> ByNameAsync(string name, CancellationToken ct)
    {
        var plain = name.Replace("\"", " ").Trim();
        if (plain.Length == 0) return [];
        for (var attempt = 1; ; attempt++)
        {
            var files = await FilesAsync($"generator=search&gsrnamespace=6&gsrlimit={MaxFiles}&gsrsearch={Uri.EscapeDataString($"\"{plain}\"")}", ct).ConfigureAwait(false);
            if (files is not null || attempt == 3) return files;
            await _delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<CommonsFile>?> FilesAsync(string which, CancellationToken ct)
    {
        var url = $"{PageHost}w/api.php?action=query&{which}&prop=imageinfo&iiprop=url%7Csize%7Cmime%7Cextmetadata&iiextmetadatafilter=Artist%7CLicenseShortName&iiurlwidth={Width}&format=json";
        var answer = await _http.GetAsync(url, "application/json", ct).ConfigureAwait(false);
        return !answer.Ok ? null : Read<IReadOnlyList<CommonsFile>>(answer.Body!, root =>
        {
            if (root.TryGetProperty("error", out _)) return null;   // "too busy" comes as a normal answer
            if (!root.TryGetProperty("query", out var query) || !query.TryGetProperty("pages", out var pages)) return [];
            // A search's files say where they come in the results; the others keep their order.
            return pages.EnumerateObject().Select(p => p.Value).OrderBy(p => Number(p, "index")).Select(File).OfType<CommonsFile>().ToList();
        });
    }

    /// <summary>Null = a missing file.</summary>
    private static CommonsFile? File(JsonElement page)
    {
        if (!page.TryGetProperty("imageinfo", out var infos) || infos.ValueKind != JsonValueKind.Array || infos.GetArrayLength() == 0) return null;
        var info = infos[0];
        string Meta(string key) => info.TryGetProperty("extmetadata", out var meta) && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty(key, out var item)
            ? WebUtility.HtmlDecode(Tags().Replace(Text(item, "value"), "")).Trim() : "";
        var title = Text(page, "title");
        title = title[(title.IndexOf(':') + 1)..];   // without "File:"
        return new CommonsFile(Path.GetFileNameWithoutExtension(title), Number(info, "width"), Number(info, "height"), Text(info, "mime"),
            Text(info, "thumburl") is { Length: > 0 } thumb ? thumb : Text(info, "url"), Text(info, "descriptionurl"), Meta("Artist"), Meta("LicenseShortName"));
    }

    /// <summary>The picture; empty = not a JPEG or PNG, null = no answer, or an address that isn't Commons' (not fetched).</summary>
    internal async Task<byte[]?> DownloadAsync(string url, CancellationToken ct)
    {
        if (PictureHosts.FirstOrDefault(h => url.StartsWith(h, StringComparison.Ordinal)) is not { } host) return null;
        if (_quietUntil.TryGetValue(host, out var until) && _now() < until) return null;
        var answer = await _pictures.GetAsync(url, null, ct).ConfigureAwait(false);
        if (answer.Busy) _quietUntil[host] = _now() + (answer.RetryAfter ?? TimeSpan.FromMinutes(1));
        if (!answer.Ok) return answer.NotFound ? [] : null;
        return answer.Body is [0xFF, 0xD8, 0xFF, ..] or [0x89, 0x50, 0x4E, 0x47, ..] ? answer.Body : [];
    }

    /// <summary>Null when it isn't JSON, or not in the shape expected.</summary>
    private static T? Read<T>(byte[] json, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? read(doc.RootElement) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static int Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    public void Dispose()
    {
        _http.Dispose();
        _pictures.Dispose();
    }
}
