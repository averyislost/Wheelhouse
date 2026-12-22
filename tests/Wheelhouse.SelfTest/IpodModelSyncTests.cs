using System.Text.Json.Nodes;
using Wheelhouse.Core.Tags;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.IPod.Models;
using Wheelhouse.Presentation.Sync;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>A whole sync (preview, save, notes, next preview) with a fake iPod of every model Wheelhouse may sync.</summary>
public static class IpodModelSyncTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod models, whole syncs (fake iPods):");
        foreach (var generation in Enum.GetValues<IpodGeneration>().Where(IpodModelCatalog.IsSupported))
        {
            string? problem = null;
            try { problem = One(dir, generation); }
            catch (Exception e) { problem = e.ToString().ReplaceLineEndings(" "); }
            t.True($"{IpodModelCatalog.ShortName(generation)}: add with covers, edit, remove; nothing is left to do after each sync", problem is null, problem);
        }
    }

    private static string? One(string dir, IpodGeneration generation)
    {
        using var r = MakeRig(dir, [], 3, withPlayCounts: false);
        var model = IpodIdentifier.Identify(new IpodEvidence(IpodModelCatalog.Models.First(m => m.Generation == generation).ModelNumber, null, null));
        var capabilities = model.Capabilities!;
        var itunes = Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB");
        var artwork = Path.Combine(r.Root, "iPod_Control", "Artwork");
        File.WriteAllBytes(itunes, StartDatabase(generation));
        File.Delete(Path.Combine(artwork, "ArtworkDB"));
        foreach (var song in r.Library.Snapshot())
        {
            var png = Path.Combine(r.Work, song.Id + ".png");
            ArtworkTests.WritePng(png, ArtworkTests.Seeded(64, 64, (int)song.Id));
            TagWriter.ChangePictures(song, old => TagWriter.WithFrontCover(old, File.ReadAllBytes(png)));
            song.FileSize = new FileInfo(song.Path).Length;
        }
        var runner = new IpodSyncRunner(r.Library, r.Records, r.Tags, _ => new IpodGuid(GuidHex, "test", GuidCheck.Unchecked), _ => model, r.BackupRoot);
        var before = IpodSnapshot.Read(r.Root).Database.Tracks.Count;

        string? Sync(string what, int added, int updated, int removed, int left)
        {
            var input = Input(r) with { CoverHash = IpodSyncRunner.CoverHashOf };
            var result = runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
            if (!result.Synced || (result.Added, result.Updated, result.Removed) != (added, updated, removed))
                return $"{what}: {result.Message} ({result.Added}, {result.Updated}, {result.Removed})";
            var next = IpodSyncPlanner.Plan(Input(r) with { CoverHash = IpodSyncRunner.CoverHashOf });
            if (next.Add.Count + next.Update.Count + next.Remove.Count > 0) return $"{what}: the next preview still has {next.Add.Count} to add, {next.Update.Count} to update, {next.Remove.Count} to remove";
            var bytes = File.ReadAllBytes(itunes);
            var tracks = ITunesDbReader.Read(bytes).Tracks.Count;
            if (tracks != left) return $"{what}: {tracks} songs on the iPod, expected {left}";
            if (capabilities.Checksum == IpodChecksum.Hash58 ? !Hash58.Verify(bytes, Convert.FromHexString(GuidHex)) : BitConverter.ToUInt16(bytes, 0x30) != 0)
                return $"{what}: wrong signature";
            return File.Exists(Path.Combine(artwork, "ArtworkDB")) == capabilities.CoverFormats.Count > 0 ? null : $"{what}: covers written for a screen that can't show them, or missing";
        }

        if (Sync("add", 3, 0, 0, before + 3) is { } first) return first;
        var songs = r.Library.Snapshot();
        r.Tags.ApplyAsync([songs[0].Id], new TagEdit { Title = "Renamed on the PC", Album = "Another Album" }).GetAwaiter().GetResult();
        if (Sync("edit", 0, 1, 0, before + 3) is { } second) return second;
        r.Library.Remove([songs[1].Id]);
        return Sync("remove", 0, 0, 1, before + 2);
    }

    /// <summary>A small database of the kind this model uses (the start of its IpodModelSaveTests scenario).</summary>
    internal static byte[] StartDatabase(IpodGeneration generation) => IpodModelWriteTests.Unpack(JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "iPodModelSaves", generation + ".json")))!["base"]!.GetValue<string>());
}
