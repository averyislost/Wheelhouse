using System.Collections.ObjectModel;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The live "Next sync" preview: planning in the background (latest wins), sections, unticks and the capacity bar.</summary>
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
    private readonly Dictionary<IpodPreviewKind, bool> _expanded = [];
    /// <summary>The exact input that made <see cref="Plan"/>: Sync must use it.</summary>
    private IpodSyncInput? _planInput;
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

    private readonly ObservableCollection<IpodPreviewSectionViewModel> _sections = [];
    /// <summary>The preview's sections. Always the same collection: a re-plan updates the sections in place (see
    /// <see cref="ShowSections"/>), so ticking a song doesn't rebuild the lists or make them jump.</summary>
    public IReadOnlyList<IpodPreviewSectionViewModel> Sections => _sections;

    private string? _previewSummary;
    /// <summary>"Everything is up to date." when the plan changes nothing.</summary>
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
    private sealed record PlanResult(IpodSyncInput? Input, IpodSyncPlan Plan, IReadOnlyList<IpodPreviewSectionViewModel> Sections,
        bool IsEmpty, IpodCapacity Capacity, IReadOnlyList<IpodFormatOption>? FormatOptions = null);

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
        var mode = _mode;
        var selection = _selection.Clone();
        var unticked = new HashSet<string>(_unticked);
        var ticked = new HashSet<string>(_ticked);
        var reviewChoices = new Dictionary<ulong, ReviewChoice>(_reviewChoices);
        var reviewPairs = new Dictionary<ulong, long>(_reviewPairs);
        var record = _startFresh ? null : _record;
        var eject = _ejectWhenDone;
        var format = CurrentFormat();
        StartJob(Options.Debounce, () => Is(ref _planVersion, version), () =>
        {
            PlanResult result;
            try
            {
                var tracks = _library.Snapshot();
                var chosen = IpodSyncSelection.Chosen(_library, mode, selection);
                var (playlists, members) = IpodSyncPlanner.PlaylistsToSync(_library, mode, selection);
                var rules = RulesFor(format, members);
                var input = new IpodSyncInput(tracks, playlists, chosen, look.Snapshot, record, unticked, reviewChoices, _access.CoverHash)
                {
                    Mode = mode, PlaylistMembers = members, ReviewPairs = reviewPairs, Ticked = ticked,
                    Selection = selection, EjectWhenDone = eject, CanConvert = Options.CanConvert,
                    FormatFor = rules.PlanFor, FormatSettings = format,
                };
                var plan = Options.Plan(input);
                result = MakePlanResult(input, plan, look) with { FormatOptions = OptionsFor(plan, tracks, look, rules, record, unticked) };
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                var error = $"Wheelhouse couldn't work out the preview ({e.Message.Trim().TrimEnd('.')}).";
                return () =>
                {
                    // The old plan stays on screen for reference, but it no longer matches the choices: no syncing it.
                    _planFailed = true;
                    _planInput = null;
                    IsPlanning = false;
                    OnPropertyChanged(nameof(CanSync));
                    _planError = error;
                    RebuildNotices();
                };
            }
            return () => ApplyPlan(result);
        });
    }

    /// <summary>Sections and capacity for a plan (off the UI thread).</summary>
    private PlanResult MakePlanResult(IpodSyncInput? input, IpodSyncPlan plan, IpodLook look)
    {
        var sections = IpodPreview.Sections(plan);
        var capacity = IpodCapacity.From(look.Snapshot.CapacityBytes, look.Snapshot.FreeBytes, look.MusicBytes, plan);
        return new PlanResult(input, plan, sections.Select(MakeSection).ToList(), sections.Count == 0, capacity);
    }

    private IpodPreviewSectionViewModel MakeSection(IpodPreviewSection section)
    {
        var lines = section.Lines.Select(l => new IpodPreviewLineViewModel(l, section.CanUntick ? OnPreviewLineTicked : null)).ToList();
        return new IpodPreviewSectionViewModel(section, lines, SetSectionTicked, (kind, open) => _expanded[kind] = open);
    }

    /// <summary>
    /// Makes <see cref="Sections"/> match a new plan's sections (they come in a fixed order by kind): a section that was
    /// already showing keeps its view model and takes the new title and ticks; new kinds are put in their place and
    /// kinds that went away are taken out.
    /// </summary>
    private void ShowSections(IReadOnlyList<IpodPreviewSectionViewModel> fresh)
    {
        for (var i = _sections.Count - 1; i >= 0; i--)
            if (!fresh.Any(s => s.Kind == _sections[i].Kind)) _sections.RemoveAt(i);
        for (var i = 0; i < fresh.Count; i++)
        {
            var section = fresh[i];
            if (i < _sections.Count && _sections[i].Kind == section.Kind) _sections[i].UpdateFrom(section);
            else
            {
                section.ShowExpanded(_expanded.TryGetValue(section.Kind, out var open) && open);
                _sections.Insert(i, section);
            }
        }
    }

    private void ApplyPlan(PlanResult r)
    {
        _planInput = r.Input;
        _planFailed = false;
        Plan = r.Plan;
        ShowSections(r.Sections);
        PreviewSummary = r.IsEmpty ? IpodPageText.UpToDate : null;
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
        _sections.Clear();
        PreviewSummary = IpodPageText.PreviewWaitingForRecord;
        _planWarning = null;
        RebuildNotices();
        IsPlanning = false;
        if (_look is { } look) SetBaseCapacity(look);
        OnPropertyChanged(nameof(CanSync));
    }

    /// <summary>
    /// A line was ticked or unticked. Unticking puts its key in the unticked set (and out of the ticked one); ticking
    /// does the reverse, so a removal the planner held back can be ticked by hand (decision 4).
    /// </summary>
    private void OnPreviewLineTicked(IpodPreviewLineViewModel line)
    {
        if (line.Key is not { } key) return;
        if (IsSyncing)
        {
            // The sync uses the plan as it was when Sync was pressed; a change now would be lost when it ends.
            line.ShowTicked(!line.IsTicked);
            return;
        }
        MarkTicked(key, line.IsTicked);
        ScheduleReplan();
    }

    /// <summary>"Tick all" / "Untick all": every key in the section in one step, then one re-plan.</summary>
    private void SetSectionTicked(IpodPreviewSectionViewModel section, bool ticked)
    {
        if (IsSyncing) return;   // as for single lines
        foreach (var line in section.Lines)
        {
            if (line.Key is not { } key) continue;
            MarkTicked(key, ticked);
            line.ShowTicked(ticked);
        }
        ScheduleReplan();
    }

    // ---------- Review (decision 1) ----------

    /// <summary>The Review section's "Review…" button.</summary>
    public RelayCommand ReviewCommand { get; }

    private bool _reviewOpen;

    private bool CanReview => Plan is { Review.Count: > 0 } && !IsSyncing && !_reviewOpen && !_disposed;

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
            var vm = await IpodReviewViewModel.CreateAsync(plan.Review, new Dictionary<ulong, ReviewChoice>(_reviewChoices),
                new Dictionary<ulong, long>(_reviewPairs), _library).ConfigureAwait(true);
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
