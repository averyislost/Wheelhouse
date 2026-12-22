using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Whole saves (songs removed and added; covers added, shared, changed and taken away) on a fake iPod of every model Wheelhouse can
/// write, with that model's own values: song list, ArtworkDB and picture files must be the same as iOpenPod's, byte for byte.
/// </summary>
public static class IpodModelSaveTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("iPod models, whole saves (same bytes as iOpenPod):");
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodModelSaves"), "*.json").Order().ToList();
        t.Equal("every supported model with a plain database has whole saves to compare", "",
            string.Join(", ", Enum.GetValues<IpodGeneration>().Where(g => IpodModelCatalog.Capabilities(g) is { Supported: true, UsesCompressedDatabase: false })
                .Select(g => g.ToString()).Except(files.Select(f => Path.GetFileNameWithoutExtension(f)!))));
        foreach (var file in files) One(t, Enum.Parse<IpodGeneration>(Path.GetFileNameWithoutExtension(file)), JsonNode.Parse(File.ReadAllText(file))!);
    }

    private static void One(Check t, IpodGeneration model, JsonNode scenario)
    {
        var capabilities = IpodModelCatalog.Capabilities(model)!;
        var guid = capabilities.Checksum == IpodChecksum.None ? null : Convert.FromHexString("0123456789abcdef");
        var root = Path.Combine(Path.GetTempPath(), "wheelhouse-model-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var sources = Directory.CreateDirectory(Path.Combine(root, "sources")).FullName;
            var ipod = Path.Combine(root, "iPod");
            var control = Path.Combine(ipod, "iPod_Control");
            Directory.CreateDirectory(Path.Combine(control, "iTunes"));
            var database = Path.Combine(control, "iTunes", "iTunesDB");
            var artwork = Path.Combine(control, "Artwork");
            File.WriteAllBytes(database, IpodModelWriteTests.Unpack(scenario["base"]!.GetValue<string>()));
            byte[]? Cover(JsonNode? c)
            {
                if (c is null) return null;
                var path = Path.Combine(sources, $"cover-{c[2]}.png");
                if (!File.Exists(path)) ArtworkTests.WritePng(path, ArtworkTests.Seeded(c[0]!.GetValue<int>(), c[1]!.GetValue<int>(), c[2]!.GetValue<int>()));
                return File.ReadAllBytes(path);
            }
            var number = 0;
            foreach (var step in scenario["steps"]!.AsArray())
            {
                string? problem = null;
                try
                {
                    var add = new List<IpodSongToAdd>();
                    var tracks = IpodTests.NewTracksFromJson(new JsonObject { ["tracks"] = step!["add"]!.DeepClone() }.ToJsonString());
                    for (var i = 0; i < tracks.Count; i++)
                    {
                        var source = Path.Combine(sources, $"{tracks[i].SizeBytes}.mp3");
                        File.WriteAllBytes(source, new byte[tracks[i].SizeBytes]);
                        add.Add(new IpodSongToAdd(source, tracks[i], Cover: Cover(step["add"]![i]!["cover"])));
                    }
                    IpodLibrarySave.Open(ipod).Save(new IpodChangeSet
                    {
                        Remove = step["remove"]!.AsArray().Select(x => x!.GetValue<uint>()).ToArray(),
                        Covers = step["covers"]!.AsArray().Select(c => new IpodCoverChange(c!["id"]!.GetValue<uint>(), Cover(c["cover"]))).ToArray(),
                        Add = add,
                    }, guid, pathStart: step["slot"]!.GetValue<int>(), capabilities: capabilities with { Supported = true });
                    static string Sha(string path) => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() : "none";
                    if (Sha(database) != step["sha"]!.GetValue<string>()) problem = "the song list differs";
                    else if (Sha(Path.Combine(artwork, "ArtworkDB")) != (step["artwork"]?.GetValue<string>() ?? "none")) problem = "the ArtworkDB differs";
                    else
                    {
                        var want = step["files"]!.AsObject().OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key} {f.Value}");
                        var got = !Directory.Exists(artwork) ? [] : Directory.GetFiles(artwork, "*.ithmb").Order(StringComparer.Ordinal).Select(f => $"{Path.GetFileName(f)} {Sha(f)}");
                        if (!want.SequenceEqual(got)) problem = "a picture file differs";
                    }
                }
                catch (Exception e) { problem = e.ToString().ReplaceLineEndings(" "); }
                t.True($"{model}: save {++number} matches iOpenPod", problem is null, problem);
                if (problem is not null) return;
            }
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
