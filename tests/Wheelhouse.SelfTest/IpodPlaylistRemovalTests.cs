using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>Taking playlists off the iPod without a sync, on a fake iPod in a temp folder.</summary>
public static class IpodPlaylistRemovalTests
{
    private const ulong Mix = 0xBBBB, Empty = 0xCCCC;
    private const string MixName = "Mix ß & Æ";

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("Removing playlists from the iPod (fake iPod):");
        RemovesAndStaysOff(t, dir);
        WithoutNotes(t, dir);
        Refusals(t, dir);
    }

    private static IEnumerable<ulong> Lists(Rig r) =>
        IpodSnapshot.Read(r.Root).Database.Playlists.Where(p => !p.IsMaster).Select(p => p.PlaylistId).Distinct();

    /// <summary>A playlist that Wheelhouse synced: removed, and the next sync leaves it off until it is allowed again.</summary>
    private static void RemovesAndStaysOff(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0);
        var gym = r.Library.CreatePlaylist("Gym");
        r.Library.AddToPlaylist(gym.Id, [r.Songs[1].Id, r.Songs[2].Id]);
        var input = Input(r, noRecord: true);
        t.True("remove: the playlist is synced first", r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input).Synced);
        var link = r.Records.Load(Identity)!.Playlists.Single(p => p.LibraryPlaylistId == gym.Id);
        var before = IpodSnapshot.Read(r.Root).Database;
        var music = TreeHash(Path.Combine(r.Root, "iPod_Control", "Music"));

        var access = TestAccess.For(r, r.Runner, []);
        var steps = new List<string>();
        var result = access.RemoveFromIpod(r.Root, Identity, [new(link.IpodPlaylistId, "Gym", gym.Id), new(Mix, MixName, null)], [],
            new Inline(p => steps.Add(p.Step)), default);
        t.True("remove: two playlists go", result is { Done: true, Problems.Count: 0 } && result.Message == "Removed 2 playlists from your iPod. Their songs are still there.", result.Message);
        t.True("remove: with a backup of the song list first", result.BackupFolder is { } b && Directory.Exists(b) && steps.Count == 3 && steps[1].StartsWith("Backing up"));
        var after = IpodSnapshot.Read(r.Root).Database;
        t.True("remove: exactly those two are gone, every song stays", Lists(r).SequenceEqual(before.Playlists.Where(p => !p.IsMaster).Select(p => p.PlaylistId)
            .Distinct().Where(id => id != Mix && id != link.IpodPlaylistId)) && after.Tracks.Select(x => x.DbTrackId).SequenceEqual(before.Tracks.Select(x => x.DbTrackId)));
        t.True("remove: no music file is touched", TreeHash(Path.Combine(r.Root, "iPod_Control", "Music")) == music);
        t.True("remove: the library keeps its playlist", r.Library.Playlists.Any(p => p.Id == gym.Id && p.TrackIds.Count == 2));
        var record = r.Records.Load(Identity)!;
        t.True("remove: the notes lose the link and keep the playlist off", record.Playlists.All(p => p.LibraryPlaylistId != gym.Id) && record.KeptOffPlaylists.SequenceEqual([gym.Id])
            && record.Songs.Count == 12);

        input = Input(r);
        var plan = IpodSyncPlanner.Plan(input);
        t.True("remove: the next sync doesn't bring it back", plan.Playlists.All(p => p.Library?.Id != gym.Id) && plan.Remove.Count == 0);
        t.True("remove: and still remembers that afterwards", r.Runner.Run(r.Root, plan, input).Synced && r.Records.Load(Identity)!.KeptOffPlaylists.Contains(gym.Id));
        access.SaveChoices(Identity, IpodSyncMode.EntireLibrary, new IpodSelection(), false);
        t.True("remove: changing a setting keeps it too", r.Records.Load(Identity)!.KeptOffPlaylists.Contains(gym.Id));
        t.True("remove: allowed again, it is created by the next sync", access.AllowPlaylist(Identity, gym.Id)
            && IpodSyncPlanner.Plan(Input(r)).Playlists.Any(p => p.Library?.Id == gym.Id && p.Action == IpodPlaylistAction.Create));
        t.True("remove: one playlist is named", access.RemoveFromIpod(r.Root, Identity, [new(Empty, NameOf(r, Empty), null)], [], null, default).Message
            == $"Removed \"{NameOf2}\" from your iPod. Its songs are still there.");
    }

    private static string NameOf2 = "";
    private static string NameOf(Rig r, ulong id) => NameOf2 = IpodSnapshot.Read(r.Root).Database.Playlists.First(p => p.PlaylistId == id).Name ?? "";

    /// <summary>An iPod that was never synced: new notes are made only when there is something to remember.</summary>
    private static void WithoutNotes(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 0);
        var access = TestAccess.For(r, r.Runner, []);
        t.True("no notes: a playlist only the iPod has goes", access.RemoveFromIpod(r.Root, Identity, [new(Empty, NameOf(r, Empty), null)], [], null, default).Done
            && !Lists(r).Contains(Empty) && r.Records.Load(Identity) is null);
        var mix = r.Library.CreatePlaylist(MixName);
        t.True("no notes: one with the same name in the library is kept off", access.RemoveFromIpod(r.Root, Identity, [new(Mix, MixName, mix.Id)], [], null, default).Done
            && r.Records.Load(Identity) is { } record && record.KeptOffPlaylists.SequenceEqual([mix.Id]) && IpodFirstMatch.Applies(record));
        t.True("no notes: plays waiting on the iPod aren't lost", IpodSnapshot.Read(r.Root).Database.Tracks.Sum(x => x.PlayCount) > 0);
    }

    private static void Refusals(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 0);
        var before = TreeHash(r.Root);
        void Refused(string name, IpodWorkResult result) =>
            t.True($"refused, nothing changed: {name}", !result.Done && result.Message.Contains("Nothing was changed.") && TreeHash(r.Root) == before, result.Message);
        IReadOnlyList<IpodPlaylistToRemove> mix = [new(Mix, MixName, null)];
        Refused("a model that isn't supported", TestAccess.Remover(r, model: TestModels.Unsupported).Remove(r.Root, Identity, mix));
        Refused("an ID that doesn't match", TestAccess.Remover(r, new IpodGuid(GuidHex, "test", GuidCheck.Mismatch)).Remove(r.Root, Identity, mix));
        Refused("another iPod at this letter", TestAccess.Remover(r, new IpodGuid("fedcba9876543210", "test", GuidCheck.Unchecked)).Remove(r.Root, Identity, mix));
        Refused("a playlist that isn't there any more", TestAccess.Remover(r).Remove(r.Root, Identity, [.. mix, new(0x1234, "Gone", null)]));
        Refused("one that got another name", TestAccess.Remover(r).Remove(r.Root, Identity, [new(Mix, "Other", null)]));
        Refused("a song that isn't there any more", TestAccess.Remover(r).Remove(r.Root, Identity, mix, songs: [new(0x9999_9999, "Gone")]));
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            Refused("stopped", TestAccess.Remover(r).Remove(r.Root, Identity, mix, null, stop.Token));
        }
        Refused("no remover", new IpodAccess(r.Records, r.Runner, _ => null, _ => TestModels.Classic, _ => null).RemoveFromIpod(r.Root, Identity, mix, [], null, default));
        r.Records.FailSave = true;
        var saved = TestAccess.Remover(r).Remove(r.Root, Identity, [new(Mix, MixName, 77)]);
        t.True("notes that can't be saved are a problem to show, not a failure", saved is { Done: true, Problems.Count: 1 } && !Lists(r).Contains(Mix));
    }

    internal sealed class Inline(Action<IpodSyncProgress> report) : IProgress<IpodSyncProgress>
    {
        public void Report(IpodSyncProgress value) => report(value);
    }
}
