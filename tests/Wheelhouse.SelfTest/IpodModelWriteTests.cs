using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Databases like the ones iTunes writes for each iPod model, edited by Wheelhouse and by iOpenPod: every result must be the
/// same, byte for byte. Made by tests/tools/make_ipod_model_fixtures.py (random but seeded edits; only iOpenPod's SHA-256 is kept).
/// </summary>
public static class IpodModelWriteTests
{
    /// <summary>A folder of iOpenPod's full databases (the generator's third argument), to say where a difference is.</summary>
    private static readonly string? DebugFolder = Environment.GetEnvironmentVariable("WHEELHOUSE_MODEL_FIXTURES_DEBUG");

    public static void Run(Check t)
    {
        Console.WriteLine("iPod models (same bytes as iOpenPod):");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodModels"), "*.json").Order())
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var scenario = JsonNode.Parse(File.ReadAllText(file))!;
            var model = scenario["model"]!;
            var chains = scenario["chains"]!.AsArray();
            for (var c = 0; c < chains.Count; c++)
            {
                var data = Unpack(chains[c]!["base"]!.GetValue<string>());
                var steps = chains[c]!["steps"]!.AsArray();
                var good = 0;
                string? problem = null;
                for (var s = 0; s < steps.Count && problem is null; s++)
                {
                    try
                    {
                        data = Edit(data, steps[s]!, model, steps[s]!["version"]!.GetValue<int>());
                        if (Convert.ToHexString(SHA256.HashData(data)).Equals(steps[s]!["sha"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase)) good++;
                        else problem = $"step {s} differs{Where(data, name, c, s)}";
                    }
                    catch (Exception e) { problem = $"step {s}: {(DebugFolder is null ? $"{e.GetType().Name}: {e.Message}" : e.ToString().ReplaceLineEndings(" "))}"; }
                }
                t.True($"{name} chain {c}: {good} of {steps.Count} edits match iOpenPod{(problem is null ? "" : $" ({problem})")}", problem is null && good > 0);
            }
        }
    }

    internal static byte[] Unpack(string text)
    {
        using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
        using var result = new MemoryStream();
        zip.CopyTo(result);
        return result.ToArray();
    }

    private static byte[] Edit(byte[] data, JsonNode step, JsonNode model, int version)
    {
        var document = ITunesDbDocument.Load(data);
        Edit(document, step, version);
        return document.Write(model["checksum"]!.GetValue<string>() == "none" ? null : Convert.FromHexString("0123456789abcdef"));
    }

    /// <summary>A step's edits, on a document.</summary>
    internal static void Edit(ITunesDbDocument document, JsonNode step, int version)
    {
        document.TargetVersion = version;
        if (step["plays"] is { } plays) document.MergePlayCounts(Convert.FromBase64String(plays.GetValue<string>()));
        uint[] Ids(JsonNode? n) => n!.AsArray().Select(i => i!.GetValue<uint>()).ToArray();
        int[] Indexes(JsonNode? n) => n!.AsArray().Select(i => i!.GetValue<int>()).ToArray();
        var playlists = step["playlists"]!.AsArray().Select(p => p!["op"]!.GetValue<string>() switch
        {
            "create" => (PlaylistEdit)new NewPlaylistEdit(p["name"]!.GetValue<string>(), Ids(p["songs"]), Indexes(p["new_songs"])),
            "set" => new ChangePlaylistEdit(p["id"]!.GetValue<ulong>(), p["name"]!.GetValue<string>(), Ids(p["songs"]), Indexes(p["new_songs"])),
            _ => new DeletePlaylistEdit(p["id"]!.GetValue<ulong>()),
        }).ToList();
        var songs = IpodTests.NewTracksFromJson(new JsonObject { ["tracks"] = step["add"]!.DeepClone() }.ToJsonString());
        var updates = step["update"]!.AsArray().Select(u => Update(u!)).ToList();
        foreach (var r in step["replace"]?.AsArray() ?? [])
            updates.Add(new IpodTrackUpdate(r!["id"]!.GetValue<uint>())
            {
                Encoding = IpodAudioEncoding.Mp3, SizeBytes = r["size"]!.GetValue<uint>(), Location = r["location"]!.GetValue<string>(),
            });
        document.Apply(Ids(step["remove"]), updates, songs, playlists);
    }

    private static IpodTrackUpdate Update(JsonNode u)
    {
        JsonNode track = u["track"]!, meta = u["metadata"]!;
        string? S(JsonNode n, string k) => n[k]?.GetValue<string>();
        uint? U(JsonNode n, string k) => n[k]?.GetValue<uint>();
        return new IpodTrackUpdate(u["id"]!.GetValue<uint>())
        {
            Title = S(track, "title"), Artist = S(track, "artist"), Album = S(track, "album"), AlbumArtist = S(track, "album_artist"),
            Genre = S(track, "genre"), Rating = (byte?)U(track, "rating"), TrackNumber = U(track, "track_number"),
            Composer = S(meta, "composer"), SortAlbum = S(meta, "sort_album"), SortAlbumArtist = S(meta, "sort_album_artist"),
            Compilation = meta["compilation"]?.GetValue<bool>(), DiscNumber = U(meta, "disc_number"),
            Kind = u["kind"] is { } kind ? Enum.Parse<IpodMediaKind>(kind.GetValue<string>(), true) : null, BookmarkMs = U(meta, "bookmark_time_ms"),
        };
    }

    private static string Where(byte[] data, string name, int chain, int step)
    {
        if (DebugFolder is null) return "";
        var file = Path.Combine(DebugFolder, name, $"{chain}-{step}.itdb");
        if (!File.Exists(file)) return "";
        var expected = File.ReadAllBytes(file);
        File.WriteAllBytes(Path.ChangeExtension(file, ".wheelhouse"), data);
        var at = 0;
        while (at < data.Length && at < expected.Length && data[at] == expected[at]) at++;
        return $" at 0x{at:x} (sizes {data.Length} and {expected.Length})";
    }
}
