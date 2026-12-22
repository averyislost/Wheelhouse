using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>A watcher the test drives by hand.</summary>
internal sealed class FakeIpodWatcher : IIpodWatcher
{
    private IReadOnlyList<IpodDriveSeen> _current = [];

    public IReadOnlyList<IpodDriveSeen> Current => _current;
    public bool Started { get; private set; }
    public bool Disposed { get; private set; }
    public event EventHandler? Changed;

    /// <summary>Replaces <see cref="Current"/> and raises <see cref="Changed"/>.</summary>
    public void Set(params string[] roots)
    {
        _current = roots.Select(r => new IpodDriveSeen(r, null)).ToList();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>As <see cref="Set"/>, with volume labels.</summary>
    public void SetSeen(params IpodDriveSeen[] drives)
    {
        _current = drives;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Start() => Started = true;

    /// <summary>How many times the view model asked to look again.</summary>
    public int LookAgainCalls { get; private set; }
    public void LookAgainSoon() => LookAgainCalls++;

    public void Dispose() => Disposed = true;
}

/// <summary>A runner that returns queued results and records each call (the plan, the input, startFresh, whether ct was cancelled).</summary>
internal sealed class ScriptedRunner : IIpodSyncRunner
{
    public Queue<Func<IpodSyncInput, IProgress<IpodSyncProgress>?, CancellationToken, IpodSyncResult>> Next { get; } = new();
    public List<(IpodSyncInput Input, bool StartFresh)> Calls { get; } = [];
    public List<IpodSyncPlan> Plans { get; } = [];
    /// <summary>For each call: was the token already cancelled when the call finished waiting?</summary>
    public List<bool> Cancelled { get; } = [];
    /// <summary>When set, Run waits on it (lets tests press Stop mid-sync).</summary>
    public ManualResetEventSlim? Gate { get; set; }

    public IpodSyncResult Run(string ipodRoot, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress = null, CancellationToken ct = default, bool startFresh = false)
    {
        lock (Calls)
        {
            Calls.Add((input, startFresh));
            Plans.Add(plan);
        }
        try { Gate?.Wait(ct); }
        catch (OperationCanceledException) { }
        Func<IpodSyncInput, IProgress<IpodSyncProgress>?, CancellationToken, IpodSyncResult>? next = null;
        lock (Calls)
        {
            Cancelled.Add(ct.IsCancellationRequested);
            if (Next.Count > 0) next = Next.Dequeue();
        }
        if (next is not null) return next(input, progress, ct);
        return ct.IsCancellationRequested
            ? new IpodSyncResult(false, "The sync was cancelled. Nothing was changed.", 0, 0, 0, [], null, null)
            : new IpodSyncResult(true, "Synced: 0 added, 0 updated, 0 removed.", 0, 0, 0, [], null, null);
    }
}

/// <summary>Wraps an access so a test can change what Look reports and count the choice saves.</summary>
internal sealed class WrappedAccess(IIpodAccess inner) : IIpodAccess
{
    public Func<IpodLook, IpodLook>? ChangeLook { get; set; }
    public int SaveChoicesCalls;
    /// <summary>How many more LoadRecord calls answer "busy" (an IOException, as the store does when the file is locked).</summary>
    public int BusyLoads { get; set; }
    /// <summary>When set, SaveChoices waits on it before saving.</summary>
    public ManualResetEventSlim? SaveGate { get; set; }
    /// <summary>Set once a SaveChoices call has started (before it waits on the gate).</summary>
    public ManualResetEventSlim SaveStarted { get; } = new(false);

    public IpodLook Look(string root) => ChangeLook is { } change ? change(inner.Look(root)) : inner.Look(root);
    public IpodDeviceRecord? LoadRecord(string identity)
    {
        if (BusyLoads > 0)
        {
            BusyLoads--;
            throw new IOException("Wheelhouse couldn't read its saved notes about this iPod right now. Nothing was changed. Please try again.");
        }
        return inner.LoadRecord(identity);
    }
    public void SaveChoices(string identity, IpodSyncMode mode, IpodSelection selection, bool ejectWhenDone, IpodFormatSettings? format = null)
    {
        Interlocked.Increment(ref SaveChoicesCalls);
        SaveStarted.Set();
        SaveGate?.Wait(TimeSpan.FromSeconds(30));
        inner.SaveChoices(identity, mode, selection, ejectWhenDone, format);
    }
    public IpodSyncResult Sync(string root, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct, bool startFresh) => inner.Sync(root, plan, input, progress, ct, startFresh);
    public int AddAlbums(IReadOnlyList<string> albumKeys) => inner.AddAlbums(albumKeys);
    public event EventHandler<IReadOnlyList<string>>? AlbumsAdded { add => inner.AlbumsAdded += value; remove => inner.AlbumsAdded -= value; }
    public IpodWorkResult RemoveFromIpod(string root, string identity, IReadOnlyList<IpodPlaylistToRemove> playlists, IReadOnlyList<IpodSongToRemove> songs,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct) => inner.RemoveFromIpod(root, identity, playlists, songs, progress, ct);
    public bool AllowPlaylist(string identity, long libraryPlaylistId) => inner.AllowPlaylist(identity, libraryPlaylistId);
    /// <summary>Runs at the end of an import, on its background thread.</summary>
    public Action? BeforeSaveImported { get; set; }
    public bool SaveImported(string identity, IpodImportNotes notes)
    {
        BeforeSaveImported?.Invoke();
        return inner.SaveImported(identity, notes);
    }
    public string? Eject(string root) => inner.Eject(root);
    public string? CoverHash(Wheelhouse.Core.Models.Track track) => inner.CoverHash(track);
    public bool IsPresent(string root) => inner.IsPresent(root);
    public IIpodBackups? Backups => inner.Backups;

    /// <summary>The same snapshot with a different amount of free space.</summary>
    public static IpodLook WithFree(IpodLook look, long free) => look with
    {
        Snapshot = new IpodSnapshot
        {
            Root = look.Snapshot.Root, Database = look.Snapshot.Database, Fingerprint = look.Snapshot.Fingerprint,
            NeedsRecovery = look.Snapshot.NeedsRecovery, HasPendingPlayCounts = look.Snapshot.HasPendingPlayCounts,
            HeaderTimeZoneOffset = look.Snapshot.HeaderTimeZoneOffset, FreeBytes = free,
            CapacityBytes = look.Snapshot.CapacityBytes, Blocker = look.Snapshot.Blocker,
        },
    };
}

/// <summary>The page's planner, watched: records every input and plan, and can hold one call on a gate.</summary>
internal sealed class PlanSpy
{
    private readonly List<IpodSyncInput> _inputs = [];
    private readonly Dictionary<int, IpodSyncPlan> _plans = [];

    /// <summary>The call number (1-based) that waits on <see cref="Gate"/>; 0 = none.</summary>
    public int HoldCall { get; set; }
    public ManualResetEventSlim Gate { get; } = new(false);
    /// <summary>The call number (1-based) that throws instead of planning; 0 = none.</summary>
    public int ThrowOnCall { get; set; }

    public int Calls { get { lock (_inputs) return _inputs.Count; } }
    public IpodSyncInput LastInput { get { lock (_inputs) return _inputs[^1]; } }
    /// <summary>How many plans have been finished.</summary>
    public int Finished { get { lock (_inputs) return _plans.Count; } }
    /// <summary>The plan made by call <paramref name="call"/> (1-based).</summary>
    public IpodSyncPlan PlanOf(int call) { lock (_inputs) return _plans[call]; }

    public IpodSyncPlan Plan(IpodSyncInput input)
    {
        int n;
        lock (_inputs)
        {
            _inputs.Add(input);
            n = _inputs.Count;
        }
        if (n == HoldCall) Gate.Wait(TimeSpan.FromSeconds(30));
        if (n == ThrowOnCall) throw new InvalidOperationException("a made-up planner failure");
        var plan = IpodSyncPlanner.Plan(input);
        lock (_inputs) _plans[n] = plan;
        return plan;
    }
}

internal static class TestPage
{
    /// <summary>A page over a rig with no waits, its planner watched by <paramref name="spy"/>, active unless told otherwise.</summary>
    public static Wheelhouse.Presentation.ViewModels.IpodPageViewModel For(IpodSyncRunnerTests.Rig rig, IIpodAccess access, PlanSpy spy,
        bool active = true, TimeSpan? debounce = null, Action<string>? beforeFilter = null, FakeUi? ui = null) =>
        new(rig.Root, rig.Library, access, ui ?? new FakeUi(), new Wheelhouse.Presentation.ViewModels.IpodPageOptions
        {
            Plan = spy.Plan, Debounce = debounce ?? TimeSpan.Zero, SaveDelay = TimeSpan.Zero, BeforeFilter = beforeFilter,
        })
        { IsActive = active };

    /// <summary>
    /// Saves empty choices of the person's own for the rig's iPod, so the page opens with nothing ticked (without them the
    /// Selected lists show what is already on the iPod, see IpodFirstConnectionTests).
    /// </summary>
    public static void NothingTicked(IpodSyncRunnerTests.Rig rig) =>
        rig.Records.Save(IpodSyncRunnerTests.Identity, new IpodDeviceRecord { Selection = new IpodSelection { ArtistsLinked = true } });

    /// <summary>The overview's line for what happens (Add, Remove…), or null when there is none.</summary>
    public static IpodOverviewNode? Line(this Wheelhouse.Presentation.ViewModels.IpodPageViewModel page, IpodPreviewKind kind) =>
        page.OverviewLines.FirstOrDefault(l => l.Kind == kind);

    /// <summary>The songs under that line, in the overview's order.</summary>
    public static List<IpodOverviewNode> SongLines(this Wheelhouse.Presentation.ViewModels.IpodPageViewModel page, IpodPreviewKind kind) =>
        page.Line(kind) is { } line ? line.Leaves().ToList() : [];

    /// <summary>Loads the page and waits for everything it started.</summary>
    public static async Task LoadAsync(Wheelhouse.Presentation.ViewModels.IpodPageViewModel page)
    {
        await page.LoadAsync();
        await page.WhenIdleAsync();
    }
}

/// <summary>Identification results for tests (from model numbers only: no serial numbers involved).</summary>
internal static class TestModels
{
    /// <summary>An iPod classic 160 GB (7th generation): may sync.</summary>
    public static Wheelhouse.IPod.Models.IpodModelResult Classic { get; } =
        Wheelhouse.IPod.Models.IpodIdentifier.Identify(new Wheelhouse.IPod.Models.IpodEvidence("MC297", null, null));

    /// <summary>An iPod 10 GB (2nd generation): recognised, but Wheelhouse can't sync it.</summary>
    public static Wheelhouse.IPod.Models.IpodModelResult Unsupported { get; } =
        Wheelhouse.IPod.Models.IpodIdentifier.Identify(new Wheelhouse.IPod.Models.IpodEvidence("M8737", null, null));
}

internal static class TestAccess
{
    /// <summary>A real IpodAccess over a rig's fake iPod and record store, with the given runner and a fake eject
    /// that records calls in <paramref name="ejects"/> and returns <paramref name="ejectAnswer"/>.</summary>
    public static IpodAccess For(IpodSyncRunnerTests.Rig rig, IIpodSyncRunner runner, List<string> ejects, string? ejectAnswer = null, IpodBackups? backups = null) =>
        new(rig.Records, runner, _ => new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Unchecked), _ => TestModels.Classic,
            root => { ejects.Add(root); return ejectAnswer; }, Remover(rig), backups);

    public static IpodBackups Backups(IpodSyncRunnerTests.Rig rig, Wheelhouse.IPod.Models.IpodModelResult? model = null) =>
        new(rig.Library, rig.Records, _ => new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Unchecked), _ => model ?? TestModels.Classic, rig.BackupRoot);

    public static IpodPlaylistRemover Remover(IpodSyncRunnerTests.Rig rig, IpodGuid? guid = null, Wheelhouse.IPod.Models.IpodModelResult? model = null) =>
        new(rig.Records, _ => guid ?? new IpodGuid(IpodSyncRunnerTests.GuidHex, "test", GuidCheck.Unchecked), _ => model ?? TestModels.Classic, rig.BackupRoot);
}
