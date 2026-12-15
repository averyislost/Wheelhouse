using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The real IpodAccess on a fake iPod in a temp folder (never a real drive or the real record folder).</summary>
public static class IpodAccessTests
{
    private const string Identity = IpodSyncRunnerTests.Identity;

    /// <summary>A description source that never has an answer (like an iPod that doesn't respond).</summary>
    private sealed class NoDescription : IIpodDescriptionSource
    {
        public int Calls { get; private set; }
        public byte[]? Read(string ipodRoot) { Calls++; return null; }
    }

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod access (fake iPod):");
        Looking(t, dir);
        Choices(t, dir);
        Forwarding(t, dir);
        SaveDuringSync(t, dir);
        AlbumsAddedDuringSync(t, dir);
        EjectChecksTheDrive(t, dir);
    }

    /// <summary>Just before ejecting, the drive must still be the iPod the page showed (a drive letter can change hands).</summary>
    private static void EjectChecksTheDrive(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 0);
        var hex = IpodSyncRunnerTests.GuidHex;
        var noGuid = false;
        var ejects = new List<string>();
        var access = new IpodAccess(r.Records, r.Runner,
            _ => noGuid ? null : new IpodGuid(hex, "test", GuidCheck.Unchecked), _ => TestModels.Classic, root => { ejects.Add(root); return null; });
        access.Look(r.Root);
        t.True("eject check: the same iPod ejects", access.Eject(r.Root) is null && ejects.Count == 1);

        hex = "fedcba9876543210";   // another iPod now has this drive letter
        var other = access.Eject(r.Root);
        t.True("eject check: another iPod on the same drive letter is refused, with nothing ejected",
            other == IpodAccess.NotTheSameIpod && ejects.Count == 1 && other.EndsWith("Nothing was changed."));
        t.True("eject check: the refusal never shows an ID", !other!.Contains(hex) && !other.Contains(IpodSyncRunnerTests.GuidHex));

        hex = IpodSyncRunnerTests.GuidHex;
        noGuid = true;
        t.True("eject check: a drive whose ID can't be read any more is refused", access.Eject(r.Root) == IpodAccess.NotTheSameIpod && ejects.Count == 1);
        noGuid = false;

        using var gone = IpodSyncRunnerTests.MakeRig(dir, [1], 0);
        var goneEjects = new List<string>();
        var goneAccess = new IpodAccess(gone.Records, gone.Runner,
            _ => new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Unchecked), _ => TestModels.Classic, root => { goneEjects.Add(root); return null; });
        goneAccess.Look(gone.Root);
        Directory.Delete(Path.Combine(gone.Root, "iPod_Control"), true);
        t.True("eject check: a drive with no iPod on it any more is refused", goneAccess.Eject(gone.Root) == IpodAccess.NotTheSameIpod && goneEjects.Count == 0);
    }

    private static void Looking(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 0);
        var access = TestAccess.For(r, r.Runner, []);
        var before = IpodSyncRunnerTests.TreeHash(r.Root);
        var look = access.Look(r.Root);
        var db = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        var masterName = db.Master?.Name;
        t.True("Look: the name is the fixture's master playlist name", masterName == "Fixture iPod" && look.Name == "Fixture iPod", look.Name);
        t.True("Look: music bytes are the sum of the iPod songs' sizes",
            look.MusicBytes == db.Tracks.GroupBy(x => x.DbTrackId).Sum(g => (long)g.First().Size) && look.MusicBytes > 0);
        t.True("Look: the identity is the runner's", look.Identity == Identity && look.IdentityProblem is null);
        t.True("Look: the snapshot is the iPod's", look.Snapshot.Database.Tracks.Count == db.Tracks.Count);
        t.True("Look leaves the iPod byte-identical", IpodSyncRunnerTests.TreeHash(r.Root) == before);

        var noGuid = new IpodAccess(r.Records, r.Runner, _ => null, _ => TestModels.Classic, _ => null).Look(r.Root);
        t.True("Look: no GUID means no identity and a plain explanation that doesn't show any ID",
            noGuid.Identity is null && noGuid.IdentityProblem is { Length: > 0 } p && !p.Contains(IpodSyncRunnerTests.GuidHex) && !p.Contains("Nothing was changed"));
        var mismatch = new IpodAccess(r.Records, r.Runner, _ => new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Mismatch), _ => TestModels.Classic, _ => null).Look(r.Root);
        t.True("Look: a GUID that doesn't match the signature is explained",
            mismatch.Identity is null && mismatch.IdentityProblem is { } m && m.Contains("doesn't match") && !m.Contains(IpodSyncRunnerTests.GuidHex));
        var oddModel = new IpodAccess(r.Records, r.Runner, _ => new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Unchecked),
            _ => throw new FormatException("odd SysInfo"), _ => null).Look(r.Root);
        t.True("Look: an error while telling the model leaves it unknown and the iPod still loads",
            oddModel.Model == Wheelhouse.IPod.Models.IpodModelResult.Unknown && oddModel.Identity == Identity
            && IpodSyncEligibility.WhyNot(oddModel.Model) is { } why && why.Contains("doesn't recognise"));

        // The real IdentifyModel with a description source that answers nothing (a fake; no drive is asked): the
        // files alone decide, as before the iPod could be asked.
        using var silent = IpodSyncRunnerTests.MakeRig(dir, [1], 0);
        Directory.CreateDirectory(Path.Combine(silent.Root, "iPod_Control", "Device"));
        File.WriteAllText(Path.Combine(silent.Root, "iPod_Control", "Device", "SysInfo"), "ModelNumStr: xC297\n");
        var nothing = new NoDescription();
        var silentLook = new IpodAccess(silent.Records, silent.Runner, _ => new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Unchecked),
            root => IpodDevice.TryOpen(root)!.IdentifyModel(nothing), _ => null).Look(silent.Root);
        t.True("Look: when the iPod gives no description, the model comes from its files as before",
            nothing.Calls == 1 && silentLook.Model!.Kind == Wheelhouse.IPod.Models.IpodModelKind.Recognised
            && silentLook.Model.Model?.ModelNumber == "MC297" && !silentLook.Model.Sources.Contains("from the iPod")
            && silentLook.Identity == Identity, silentLook.Model!.Sources);

        using var gone = IpodSyncRunnerTests.MakeRig(dir, [1], 0);
        var goneAccess = TestAccess.For(gone, gone.Runner, []);
        t.True("IsPresent: true while the iPod is there", goneAccess.IsPresent(gone.Root));
        Directory.Delete(gone.Root, true);
        t.True("IsPresent: false once it is gone", !goneAccess.IsPresent(gone.Root));
        var threw = false;
        try { goneAccess.Look(gone.Root); }
        catch (IOException) { threw = true; }
        t.True("Look on a removed iPod throws an IOException", threw);
    }

    private static void Choices(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var access = TestAccess.For(r, r.Runner, []);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        var first = r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input);
        t.True("setup sync succeeds", first.Synced, first.Message);
        var synced = r.Records.Load(Identity)!;
        var pids = synced.Songs.Select(l => l.IpodPersistentId).ToList();

        var selection = new IpodSelection { Artists = ["Made Up Artist"], Genres = ["Made Up Genre"] };
        access.SaveChoices(Identity, IpodSyncMode.Selected, selection, true);
        var after = access.LoadRecord(Identity)!;
        t.True("SaveChoices keeps every song link", after.Songs.Count == pids.Count && after.Songs.Select(l => l.IpodPersistentId).SequenceEqual(pids));
        t.True("SaveChoices stores mode, selection and Eject when done", after.Mode == IpodSyncMode.Selected && after.EjectWhenDone
            && after.Selection.Artists.SequenceEqual(["Made Up Artist"]) && after.Selection.Genres.SequenceEqual(["Made Up Genre"]));
        t.True("SaveChoices keeps the sync time and fingerprint", after.LastSyncedUtc == synced.LastSyncedUtc && after.Fingerprint == synced.Fingerprint);
        selection.Artists.Clear();
        t.True("the saved selection is a copy", access.LoadRecord(Identity)!.Selection.Artists.Count == 1);

        // The main file is damaged but a backup is fine: the record came from a backup, so nothing is saved.
        File.WriteAllText(r.Records.PathFor(Identity), "not json {{{");
        t.True("the damaged main file falls back to a backup", access.LoadRecord(Identity)!.LoadedFromBackup);
        var recordsBefore = IpodSyncRunnerTests.TreeHash(r.RecordFolder);
        access.LoadRecord(Identity);
        t.True("LoadRecord on a damaged main file leaves the record folder byte-identical", IpodSyncRunnerTests.TreeHash(r.RecordFolder) == recordsBefore);
        access.SaveChoices(Identity, IpodSyncMode.EntireLibrary, new IpodSelection(), false);
        t.True("SaveChoices does nothing while the record came from a backup", IpodSyncRunnerTests.TreeHash(r.RecordFolder) == recordsBefore);

        // Everything is damaged: the exception reaches the caller and nothing is replaced.
        foreach (var f in Directory.GetFiles(r.RecordFolder)) File.WriteAllText(f, "not json {{{");
        var damagedBefore = IpodSyncRunnerTests.TreeHash(r.RecordFolder);
        var threw = false;
        try { access.SaveChoices(Identity, IpodSyncMode.EntireLibrary, new IpodSelection(), false); }
        catch (InvalidDataException) { threw = true; }
        t.True("SaveChoices on an entirely damaged record throws InvalidDataException and leaves it alone",
            threw && IpodSyncRunnerTests.TreeHash(r.RecordFolder) == damagedBefore);

        // No record yet: one is created.
        using var fresh = IpodSyncRunnerTests.MakeRig(dir, [1], 0);
        TestAccess.For(fresh, fresh.Runner, []).SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection { Genres = ["G"] }, false);
        t.True("SaveChoices with no record yet creates one", fresh.Records.Load(Identity) is { Mode: IpodSyncMode.Selected } rec
            && rec.Selection.Genres.SequenceEqual(["G"]) && rec.Songs.Count == 0);
    }

    private static void Forwarding(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, [1, 2, 3], 0);
        var runner = new ScriptedRunner();
        var expected = new IpodSyncResult(true, "scripted", 1, 2, 3, [], null, null);
        runner.Next.Enqueue((_, _, _) => expected);
        var ejects = new List<string>();
        var access = TestAccess.For(r, runner, ejects, "The iPod is busy. Close anything using it and try again.");

        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        var result = access.Sync(r.Root, plan, input, null, CancellationToken.None, startFresh: true);
        t.True("Sync forwards the plan, input and startFresh to the runner and returns its result",
            ReferenceEquals(result, expected) && runner.Calls.Count == 1 && ReferenceEquals(runner.Plans[0], plan)
            && ReferenceEquals(runner.Calls[0].Input, input) && runner.Calls[0].StartFresh);

        t.True("Eject forwards to the eject function and returns its answer",
            access.Eject(r.Root) == "The iPod is busy. Close anything using it and try again." && ejects.SequenceEqual([r.Root]));
        var okAccess = TestAccess.For(r, runner, ejects);
        t.True("Eject returns null when it worked", okAccess.Eject(r.Root) is null && ejects.Count == 2);
    }

    /// <summary>A choices save made during a sync waits for it, then adds to the record the sync wrote.</summary>
    private static void SaveDuringSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var scripted = new ScriptedRunner { Gate = new ManualResetEventSlim() };
        scripted.Next.Enqueue((input, _, _) => r.Runner.Run(r.Root, IpodSyncPlanner.Plan(input), input));
        var access = TestAccess.For(r, scripted, []);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        var sync = Task.Run(() => access.Sync(r.Root, IpodSyncPlanner.Plan(input), input, null, CancellationToken.None, false));
        SpinWait.SpinUntil(() => scripted.Calls.Count == 1, 5000);
        var save = Task.Run(() => access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection { Genres = ["Mid Sync"] }, true));
        t.True("a choices save made mid-sync waits for the sync", !save.Wait(300));
        scripted.Gate.Set();
        var result = sync.GetAwaiter().GetResult();
        save.GetAwaiter().GetResult();
        var record = r.Records.Load(Identity)!;
        t.True("the sync worked", result.Synced, result.Message);
        t.True("afterwards the record has the sync's links and the new choices", record.Songs.Count == 12 && record.Fingerprint is not null
            && record.Mode == IpodSyncMode.Selected && record.EjectWhenDone && record.Selection.Genres.SequenceEqual(["Mid Sync"]));
    }

    /// <summary>Albums added during a sync (by a CD import) don't wait for it, and are in the record once it has ended.</summary>
    private static void AlbumsAddedDuringSync(Check t, string dir)
    {
        using var r = IpodSyncRunnerTests.MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var scripted = new ScriptedRunner { Gate = new ManualResetEventSlim() };
        // As the real runner does at the end: the record gets the choices the sync was given.
        scripted.Next.Enqueue((_, _, _) =>
        {
            r.Records.Save(Identity, new IpodDeviceRecord { Mode = IpodSyncMode.Selected, Selection = new IpodSelection { Genres = ["Pop"] }, Fingerprint = "synced" });
            return new IpodSyncResult(true, "Synced", 0, 0, 0, [], null, null);
        });
        var access = TestAccess.For(r, scripted, []);
        access.SaveChoices(Identity, IpodSyncMode.Selected, new IpodSelection { Genres = ["Pop"] }, false);
        var input = IpodSyncRunnerTests.Input(r, noRecord: true);
        var plan = IpodSyncPlanner.Plan(input);
        var sync = Task.Run(() => access.Sync(r.Root, plan, input, null, CancellationToken.None, false));
        t.True("albums added mid-sync: the sync is running", SpinWait.SpinUntil(() => scripted.Calls.Count == 1, 5000));
        var add = Task.Run(() => access.AddAlbums(["band\u001fone", "band\u001ftwo", "BAND\u001fONE"]));
        var returned = add.Wait(TimeSpan.FromSeconds(30));
        t.True("albums added mid-sync: doesn't wait for the sync, and counts the iPod", returned && add.Result == 1 && !sync.IsCompleted);
        var opened = access.LoadRecord(Identity)!;
        t.True("albums added mid-sync: a page opened meanwhile already has them", !sync.IsCompleted && opened.Selection.AlbumKeys.SequenceEqual(["band\u001fone", "band\u001ftwo"])
            && opened.Selection.Genres.SequenceEqual(["Pop"]), string.Join(" | ", opened.Selection.AlbumKeys));
        t.Equal("albums added mid-sync: … though they aren't saved yet", 0, r.Records.Load(Identity)!.Selection.AlbumKeys.Count);
        scripted.Gate.Set();
        sync.GetAwaiter().GetResult();
        add.GetAwaiter().GetResult();
        var record = r.Records.Load(Identity)!;
        t.True("albums added mid-sync: in the record the sync wrote, each once", record.Fingerprint == "synced" && record.Selection.Genres.SequenceEqual(["Pop"])
            && record.Selection.AlbumKeys.SequenceEqual(["band\u001fone", "band\u001ftwo"]), string.Join(" | ", record.Selection.AlbumKeys));
        t.True("albums added: again = nothing to do", access.AddAlbums(["Band\u001fOne"]) == 0 && r.Records.Load(Identity)!.Selection.AlbumKeys.Count == 2);
    }
}
