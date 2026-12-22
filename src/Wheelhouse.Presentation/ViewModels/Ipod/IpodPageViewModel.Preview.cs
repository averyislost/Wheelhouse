using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The live preview: planning in the background (latest wins), the one-line summary, the Sync Overview's lines, unticks and the capacity bar.</summary>
public sealed partial class IpodPageViewModel
{
    private int _planVersion;
    /// <summary>Something changed while the page wasn't showing (decision 5): plan again when it is.</summary>
    private bool _previewStale = true;
    /// <summary>For the next sync only (task 7 clears them after a successful sync).</summary>
    private readonly HashSet<string> _unticked = [];
    private readonly HashSet<string> _ticked = [];
    private readonly Dictionary<ulong, ReviewChoice> _reviewChoices = [];
    private readonly Dictionary<ulong, long> _reviewPairs = [];
    /// <summary>The exact input that made <see cref="Plan"/>: Sync must use it.</summary>
    private IpodSyncInput? _planInput;
    /// <summary>The format rules behind <see cref="Plan"/>.</summary>
    private IpodFormatRules? _planRules;
    /// <summary>The bar without a plan (Music, Other, Free now); also the picker's fit check.</summary>
    private IpodCapacity _baseCapacity = IpodCapacity.From(0, 0, 0, null);

    private IpodSyncPlan? _plan;
    public IpodSyncPlan? Plan { get => _plan; private set => Set(ref _plan, value); }

    private bool _isPlanning;
    public bool IsPlanning
    {
        get => _isPlanning;
        private set
        {
            if (Set(ref _isPlanning, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    /// <summary>The latest re-plan failed: the plan on screen is out of date and mustn't be synced.</summary>
    private bool _planFailed;

    private IReadOnlyList<IpodOverviewNode> _overviewLines = [];
    /// <summary>What the plan on screen does, for the Sync Overview (<see cref="IpodOverviewTree"/>).</summary>
    public IReadOnlyList<IpodOverviewNode> OverviewLines { get => _overviewLines; private set => Set(ref _overviewLines, value); }

    private string? _belowOwnFormatText;
    /// <summary>The overview's warning about albums and playlists with songs below their own format, or null.</summary>
    public string? BelowOwnFormatText { get => _belowOwnFormatText; private set => Set(ref _belowOwnFormatText, value); }

    private string? _previewSummary;
    /// <summary>"Next sync: add 120, convert 96 again, remove 8", "Everything is up to date." or "Working out the preview…".</summary>
    public string? PreviewSummary { get => _previewSummary; private set => Set(ref _previewSummary, value); }

    private IpodCapacity _capacity = IpodCapacity.From(0, 0, 0, null);
    public IpodCapacity Capacity { get => _capacity; private set => Set(ref _capacity, value); }

    public double MusicShare { get; private set; }
    public double OtherShare { get; private set; }
    public double ThisSyncShare { get; private set; }
    public double FreeShare { get; private set; }
    public string MusicLabel => Capacity.MusicLabel;
    public string OtherLabel => Capacity.OtherLabel;
    public string ThisSyncLabel => Capacity.ThisSyncLabel;
    public string FreeLabel => Capacity.FreeLabel;
    /// <summary>The plan doesn't fit: the bar turns red.</summary>
    public bool DoesNotFit => !Capacity.Fits;
    /// <summary>"Needs 2.3 GB more", or null when it fits.</summary>
    public string? NeedsMoreLabel => Capacity.NeedsMoreLabel;

    /// <summary>The input behind the plan on screen (for the sync part).</summary>
    internal IpodSyncInput? PlanInput => _planInput;

    private void SetBaseCapacity(IpodLook look)
    {
        _baseCapacity = IpodCapacity.From(look.Snapshot.CapacityBytes, look.Snapshot.FreeBytes, look.MusicBytes, null);
        if (Plan is null) ShowCapacity(_baseCapacity);
    }

    private void ShowCapacity(IpodCapacity capacity)
    {
        Capacity = capacity;
        (MusicShare, OtherShare, ThisSyncShare, FreeShare) = capacity.Shares();
        foreach (var name in new[] { nameof(MusicShare), nameof(OtherShare), nameof(ThisSyncShare), nameof(FreeShare),
                     nameof(MusicLabel), nameof(OtherLabel), nameof(ThisSyncLabel), nameof(FreeLabel), nameof(DoesNotFit), nameof(NeedsMoreLabel) })
            OnPropertyChanged(name);
    }

    /// <param name="Input">The input that made the plan; null for a plan the runner made (it can't be synced).</param>
    private sealed record PlanResult(IpodSyncInput? Input, IpodSyncPlan Plan, IpodFormatRules Rules, IReadOnlyList<IpodOverviewNode> Lines,
        string Summary, string? BelowOwnFormat, int Staying, IpodCapacity Capacity, IReadOnlyList<IpodFormatOption>? FormatOptions = null);

    /// <summary>
    /// Plans again in the background after any change to the choices, unticks, review choices or the library, after
    /// load and start fresh, and when the page becomes active. While the page isn't showing (or a sync runs) the
    /// preview is only marked stale.
    /// </summary>
    private void ScheduleReplan()
    {
        if (_look is not { } look) return;
        if (!IsActive || IsSyncing)
        {
            _previewStale = true;
            return;
        }
        _previewStale = false;
        var version = Next(ref _planVersion);
        if (RecordBusy)
        {
            // Without the record every song would look new: show a plain waiting state instead of a misleading plan.
            ShowWaitingForRecord();
            return;
        }
        IsPlanning = true;
        PreviewSummary = IpodPageText.PreviewWorking;
        var mode = _mode;
        var selection = _selection.Clone();
        // Ticks that only follow the iPod aren't stored by an entire-library sync.
        var stored = selection.FollowIpod && mode == IpodSyncMode.EntireLibrary ? _followStart.Clone() : selection;
        var unticked = new HashSet<string>(_unticked);
        var ticked = new HashSet<string>(_ticked);
        var reviewChoices = new Dictionary<ulong, ReviewChoice>(_reviewChoices);
        var reviewPairs = new Dictionary<ulong, long>(_reviewPairs);
        var record = _startFresh ? null : _record;
        var eject = _ejectWhenDone;
        var format = CurrentFormat();
        var podcasts = HasPodcasts;
        StartJob(Options.Debounce, () => Is(ref _planVersion, version), () =>
        {
            PlanResult result;
            try
            {
                var tracks = _library.Snapshot();
                var chosen = IpodSyncSelection.Chosen(_library, mode, selection, podcasts);
                var (playlists, members) = IpodSyncPlanner.PlaylistsToSync(_library, mode, selection);
                var rules = RulesFor(format, members);
                var input = new IpodSyncInput(tracks, playlists, chosen, look.Snapshot, record, unticked, reviewChoices, _access.CoverHash)
                {
                    Mode = mode, PlaylistMembers = members, ReviewPairs = reviewPairs, Ticked = ticked,
                    Selection = stored, EjectWhenDone = eject, CanConvert = Options.CanConvert,
                    FormatFor = rules.PlanFor, FormatSettings = format,
                };
                var plan = Options.Plan(input);
                result = MakePlanResult(input, plan, look, rules) with { FormatOptions = OptionsFor(plan, tracks, look, rules, record, unticked) };
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                var error = $"Wheelhouse couldn't work out the preview ({e.Message.Trim().TrimEnd('.')}).";
                return () =>
                {
                    // The old plan stays on screen for reference, but it no longer matches the choices: no syncing it.
                    _planFailed = true;
                    _planInput = null;
                    PreviewSummary = null;   // the notice says what went wrong
                    IsPlanning = false;
                    OnPropertyChanged(nameof(CanSync));
                    _planError = error;
                    RebuildNotices();
                };
            }
            return () => ApplyPlan(result);
        });
    }

    /// <summary>The overview's lines, the summary and the capacity for a plan (off the UI thread).</summary>
    /// <param name="input">What the plan was made from. A plan the runner made can't be synced, so the result leaves it out
    /// (<paramref name="canSync"/> false).</param>
    private static PlanResult MakePlanResult(IpodSyncInput input, IpodSyncPlan plan, IpodLook look, IpodFormatRules rules, bool canSync = true)
    {
        // "Keep 552 songs as they are" explains a format the person chose; with "Choose target format" off there is nothing to explain.
        var kept = input.FormatSettings is { ChooseFormat: true } ? IpodKeptSongs.Find(input, plan, rules) : null;
        var lines = IpodOverviewTree.Make(IpodPreview.Sections(plan, kept));
        var below = IpodKeptSongs.BelowOwnFormat(input, rules);
        var belowText = below.Count == 0 ? null
            : IpodPageText.BelowFormat(below) + (below.Count == 1 ? "" : "\n" + string.Join("\n", below.Take(5).Select(IpodPageText.BelowFormatLine))
                + (below.Count > 5 ? $"\n… and {below.Count - 5} more" : ""));
        var capacity = IpodCapacity.From(look.Snapshot.CapacityBytes, look.Snapshot.FreeBytes, look.MusicBytes, plan);
        return new PlanResult(canSync ? input : null, plan, rules, lines, IpodPreview.Summary(plan), belowText,
            IpodKeptSongs.StayingUnderMain(input, rules), capacity);
    }

    private void ApplyPlan(PlanResult r)
    {
        _planInput = r.Input;
        _planFailed = false;
        Plan = r.Plan;
        _planRules = r.Rules;
        OverviewLines = r.Lines;
        PreviewSummary = r.Summary;
        BelowOwnFormatText = r.BelowOwnFormat;
        SetStaying(r.Staying);
        ShowCapacity(r.Capacity);
        if (r.FormatOptions is { } formatOptions) FormatOptions = formatOptions;
        _planWarning = r.Plan.Warning;
        _planError = null;
        RebuildNotices();
        IsPlanning = false;
        OnPropertyChanged(nameof(CanSync));
    }

    /// <summary>The record couldn't be opened: no plan, no sections, just a plain line saying why.</summary>
    private void ShowWaitingForRecord()
    {
        _planInput = null;
        Plan = null;
        OverviewLines = [];
        BelowOwnFormatText = null;
        PreviewSummary = IpodPageText.PreviewWaitingForRecord;
        _planWarning = null;
        RebuildNotices();
        IsPlanning = false;
        if (_look is { } look) SetBaseCapacity(look);
        OnPropertyChanged(nameof(CanSync));
    }

    /// <summary>
    /// Ticks or unticks every song under a line of the overview: unticking puts its keys in the unticked set (and out of the
    /// ticked one); ticking does the reverse, so a removal the planner held back can be ticked by hand (decision 4). One new
    /// plan. False (and nothing done) during a sync, which uses the plan as it was when it started.
    /// </summary>
    internal bool TickOverview(IpodOverviewNode line, bool ticked)
    {
        if (IsSyncing || _disposed) return false;
        foreach (var key in line.SetTicked(ticked)) MarkTicked(key, ticked);
        ScheduleReplan();
        return true;
    }

    // ---------- Review (decision 1) ----------

    /// <summary>The overview's "Review…" button.</summary>
    public RelayCommand ReviewCommand { get; }

    private bool _reviewOpen;

    private bool CanReview => Plan is { } p && p.Review.Count + p.Kept.Count > 0 && !IsSyncing && !_reviewOpen && !_disposed;

    /// <summary>
    /// Opens the Review dialog for the plan on screen. On Done every row's choice (Keep included) and pair is kept for
    /// the next sync, and the preview is planned again. Songs nobody reviewed keep their earlier choice, if any.
    /// </summary>
    public async Task ReviewAsync()
    {
        if (!CanReview) return;
        var plan = Plan!;
        _reviewOpen = true;
        ReviewCommand.RaiseCanExecuteChanged();
        try
        {
            var vm = await IpodReviewViewModel.CreateAsync([.. plan.Review, .. plan.Kept], new Dictionary<ulong, ReviewChoice>(_reviewChoices),
                new Dictionary<ulong, long>(_reviewPairs), _library, plan.OnIpod).ConfigureAwait(true);
            if (_disposed || IsSyncing || !_ui.ShowIpodReview(vm)) return;
            var choices = vm.Choices;
            var pairs = vm.Pairs;
            lock (_applyGate)
            {
                if (_disposed || IsSyncing) return;
                foreach (var (pid, choice) in choices)
                {
                    _reviewChoices[pid] = choice;
                    _reviewPairs.Remove(pid);
                }
                foreach (var (pid, songId) in pairs) _reviewPairs[pid] = songId;
                ScheduleReplan();
            }
        }
        finally
        {
            _reviewOpen = false;
            ReviewCommand.RaiseCanExecuteChanged();
        }
    }

    private void MarkTicked(string key, bool ticked)
    {
        if (ticked)
        {
            _unticked.Remove(key);
            _ticked.Add(key);
        }
        else
        {
            _ticked.Remove(key);
            _unticked.Add(key);
        }
    }
}
