using System.ComponentModel;
using System.Globalization;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// Sync, Stop, progress, the result and Eject. The umbrella plan's "Stage 3 must do" rules live here: (1) a plan that
/// doesn't fit is never synced, (2) a big removal is pointed out in the overview first, (3) a damaged record needs "Start fresh" and then
/// a sync with <c>startFresh: true</c>, (4) problems after a sync that worked are still shown.
/// </summary>
public sealed partial class IpodPageViewModel
{
    /// <summary>Cancels the running sync (null when none runs).</summary>
    private CancellationTokenSource? _syncCts;

    public RelayCommand SyncCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand EjectCommand { get; }

    /// <summary>
    /// The plan on screen can be synced: it was made from the current choices, the iPod was read and has an ID, it is a
    /// model Wheelhouse supports (<see cref="IpodSyncEligibility"/>), its record was read (or start fresh was chosen), nothing blocks the iPod, it fits, and nothing else is running.
    /// </summary>
    public bool CanSync => WhyNotSync() is null;

    /// <summary>Why the plan on screen can't be synced, in plain words (null while it can, or while a sync runs).</summary>
    public string? SyncOffReason => IsSyncing ? null : WhyNotSync();

    /// <summary>Why the overview can't open (the "Sync…" button is off), or null. It may open before the preview is ready,
    /// or when the plan doesn't fit: it says so.</summary>
    public string? OverviewOffReason => IsSyncing ? null : WhyNoOverview();

    private bool CanOpenOverview => !IsSyncing && _overview is null && WhyNoOverview() is null;

    private string? WhyNotSync()
    {
        if (WhyNoOverview() is { } reason) return reason;
        if (_planFailed) return _planError ?? IpodPageText.PreviewWorking;
        if (IsPlanning || Plan is null || _planInput is null) return IpodPageText.PreviewWorking;
        return Plan.Fits ? null : IpodPageText.NotEnoughSpace(Capacity.NeedsMore);
    }

    private string? WhyNoOverview()
    {
        if (_disposed) return IpodPageText.Disconnected;
        if (IsSyncing) return IpodPageText.Stopping;   // never shown: SyncOffReason is null while syncing
        if (IsUnplugged) return IpodPageText.Disconnected;
        if (IsEjected) return IpodPageText.Ejected;
        if (IsEjecting) return IpodPageText.Ejecting;
        if (LoadProblem is { } problem) return problem;
        if (IsLoading || _look is not { } look) return IpodPageText.Reading;
        if (_identity is null) return look.IdentityProblem ?? IpodPageText.NoIdentity;
        if (IpodSyncEligibility.WhyNot(look.Model) is { } notAllowed) return notAllowed;
        if (RecordDamaged || CanStartFresh) return IpodPageText.NeedsStartFreshFirst;
        if (RecordBusy) return IpodPageText.PreviewWaitingForRecord;
        if (look.Snapshot.Blocker is { } blocker) return blocker;
        return NeedsLibraryFirst ? IpodPageText.LibraryEmpty : null;
    }

    /// <summary>Keeps the commands and <see cref="SyncOffReason"/> in step with the properties they depend on.</summary>
    private void OnOwnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CanSync):
                OnPropertyChanged(nameof(SyncOffReason));
                OnPropertyChanged(nameof(OverviewOffReason));
                SyncCommand.RaiseCanExecuteChanged();
                StopCommand.RaiseCanExecuteChanged();
                EjectCommand.RaiseCanExecuteChanged();
                ReviewCommand.RaiseCanExecuteChanged();
                break;
            case nameof(IsStopping):
                StopCommand.RaiseCanExecuteChanged();
                break;
            case nameof(IsEjecting):
                EjectCommand.RaiseCanExecuteChanged();
                break;
            case nameof(Plan):
                ReviewCommand.RaiseCanExecuteChanged();
                break;
        }
    }

    private bool _isStopping;
    public bool IsStopping { get => _isStopping; private set => Set(ref _isStopping, value); }

    private string _progressStep = "";
    /// <summary>The runner's current step, or "Stopping at a safe point…" after Stop.</summary>
    public string ProgressStep { get => _progressStep; private set => Set(ref _progressStep, value); }

    private string? _progressSong;
    public string? ProgressSong { get => _progressSong; private set => Set(ref _progressSong, value); }

    private double _progressValue;
    /// <summary>Done / Total, from 0 to 1.</summary>
    public double ProgressValue { get => _progressValue; private set => Set(ref _progressValue, value); }

    private bool _progressIsIndeterminate = true;
    /// <summary>The step has no count (Total is 0).</summary>
    public bool ProgressIsIndeterminate { get => _progressIsIndeterminate; private set => Set(ref _progressIsIndeterminate, value); }

    private string? _resultText;
    /// <summary>The line under the Sync button after a sync (or a refusal, or a failed eject).</summary>
    public string? ResultText
    {
        get => _resultText;
        private set
        {
            if (Set(ref _resultText, value)) OnPropertyChanged(nameof(ShowsResult));
        }
    }

    /// <summary>The one tab the result belongs to; null = every tab.</summary>
    private IpodPageTab? _resultTab;
    /// <summary>The result and its problems are on the tab in front. What an import or removal says is only on On This iPod, what a backup or
    /// restore says only on Backups; the rest is on all, as Sync… and Eject are above the tabs.</summary>
    public bool ShowsResult => !string.IsNullOrEmpty(_resultText) && (_resultTab is null || _resultTab == _tab);

    private bool _resultIsProblem;
    /// <summary>The result line reports a failure (the sync didn't happen, crashed, needs Start fresh) or an "updated,
    /// but…" partial success; the page shows it in the error colour. Cleared when a new sync starts.</summary>
    public bool ResultIsProblem { get => _resultIsProblem; private set => Set(ref _resultIsProblem, value); }

    private bool _lastSyncFailed;
    /// <summary>The last sync didn't happen (the runner reported it not synced, or it crashed). Set before
    /// <see cref="IsSyncing"/> turns off; cleared when a sync starts. The taskbar shows red for a while after one.</summary>
    public bool LastSyncFailed { get => _lastSyncFailed; private set => Set(ref _lastSyncFailed, value); }

    /// <summary>Sets the result line and whether it reports a problem, together.</summary>
    private void ShowResult(string? text, bool problem, IpodPageTab? only = null)
    {
        _resultTab = only;
        ResultText = text;
        ResultIsProblem = problem;
        OnPropertyChanged(nameof(ShowsResult));   // also when the same words now belong to another tab
    }

    private IReadOnlyList<string> _problems = [];
    /// <summary>Things that need attention after a sync, shown even when the sync worked.</summary>
    public IReadOnlyList<string> Problems { get => _problems; private set => Set(ref _problems, value); }

    private bool _isUnplugged;
    /// <summary>The drive left during a sync (set by MainViewModel).</summary>
    public bool IsUnplugged
    {
        get => _isUnplugged;
        private set
        {
            if (Set(ref _isUnplugged, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    private bool _isEjecting;
    public bool IsEjecting
    {
        get => _isEjecting;
        private set
        {
            if (Set(ref _isEjecting, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    private bool _isEjected;
    /// <summary>The iPod was ejected; it is going away, so Sync stays off.</summary>
    public bool IsEjected
    {
        get => _isEjected;
        private set
        {
            if (Set(ref _isEjected, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    /// <summary>Eject is off while syncing, loading or already ejecting.</summary>
    private bool CanEject => !IsSyncing && !IsLoading && !IsEjecting && !IsEjected;

    /// <summary>Message for the status line once the iPod was ejected.</summary>
    public event EventHandler<string>? Ejected;

    /// <summary>Raised after a sync ends while <see cref="IsUnplugged"/> (MainViewModel then closes the page).</summary>
    public event EventHandler? Finished;

    /// <summary>The drive left while a sync ran: the page closes once the sync has ended.</summary>
    internal void MarkUnplugged() => IsUnplugged = true;

    /// <summary>What the background part of a sync found. <paramref name="Crash"/> is set when the access threw.</summary>
    private sealed record SyncOutcome(IpodSyncResult? Result, string? Crash, PlanResult? Shown, bool Present);

    /// <summary>The Sync Overview while its window is open, else null.</summary>
    private IpodOverviewViewModel? _overview;

    /// <summary>
    /// What <see cref="SyncCommand"/> runs: shows the Sync Overview, and syncs the plan it showed if the person pressed Sync
    /// now. Cancel starts nothing; unticks made there are kept for the next sync. Tests await it.
    /// </summary>
    public async Task SyncAsync()
    {
        if (_disposed || !CanOpenOverview) return;
        var overview = new IpodOverviewViewModel(this);
        _overview = overview;
        SyncCommand.RaiseCanExecuteChanged();
        try { _ui.ShowIpodOverview(overview); }
        finally
        {
            overview.Close();
            _overview = null;
            SyncCommand.RaiseCanExecuteChanged();
        }
        // The window is modal, but an unplug can still close this page while it is open: no sync on a closed page.
        if (overview.Accepted is not { } plan || _disposed) return;
        // A new plan can still land between the click and here: only the plan that was on screen is synced.
        if (!ReferenceEquals(Plan, plan) || !CanSync || IsSyncing)
        {
            ShowResult(IpodPageText.PreviewChanged, problem: false);
            return;
        }
        var input = _planInput!;
        var rules = _planRules!;
        var startFresh = _startFresh;
        var look = _look!;
        var cts = StartWork(IpodWork.Sync, IpodPageText.Starting);

        SyncOutcome outcome;
        try
        {
            await FlushChoicesAsync().ConfigureAwait(true);
            var progress = new CoalescingProgress(this);
            outcome = await Task.Run(() => RunSync(plan, input, rules, look, progress, cts.Token, startFresh)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            outcome = new SyncOutcome(null, IpodPageText.SyncStopped(e.Message), null, true);
        }

        Task? load = null;
        var eject = false;
        lock (_applyGate)
        {
            _syncCts = null;
            IsStopping = false;
            if (!_disposed) load = ApplyOutcome(outcome, input, out eject);
            // Stopped by the person: not a failure (the taskbar stays calm), unless the iPod changed since the preview.
            if (cts.IsCancellationRequested && outcome.Shown is null) LastSyncFailed = false;
            // Last, so anything marked stale during the sync is planned again now (after a failure too).
            IsSyncing = false;
        }

        if (_disposed) return;
        if (IsUnplugged)
        {
            Finished?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (outcome.Result is { Synced: true } && load is not null)
        {
            // Before ejecting: which backups are this iPod's is known from the iPod.
            await load.ConfigureAwait(true);
            if (_disposed) return;
            await CleanUpAfterSyncAsync().ConfigureAwait(true);
            if (_disposed) return;
        }
        if (eject && load is not null)
        {
            // A newer load (or another sync) can still be running: don't eject under it, and say so.
            if (CanEject) await EjectAsync().ConfigureAwait(true);
            else ResultText = ResultText is { Length: > 0 } line ? line + " " + IpodPageText.EjectSkipped : IpodPageText.EjectSkipped;
        }
    }

    private IpodWork _work;
    /// <summary>What <see cref="IsSyncing"/> is about: a sync, or something done on the On This iPod tab.</summary>
    public IpodWork Work { get => _work; private set => Set(ref _work, value); }

    /// <summary>Clears the last result and turns <see cref="IsSyncing"/> on.</summary>
    private CancellationTokenSource StartWork(IpodWork work, string step)
    {
        var cts = new CancellationTokenSource();
        _syncCts = cts;
        ShowResult(null, problem: false);
        Problems = [];
        IsStopping = false;
        ProgressStep = step;
        ProgressSong = null;
        ProgressValue = 0;
        ProgressIsIndeterminate = true;
        LastSyncFailed = false;
        Work = work;
        IsSyncing = true;
        return cts;
    }

    /// <summary>The background part: the sync itself, then what the result needs from the disk.</summary>
    private SyncOutcome RunSync(IpodSyncPlan plan, IpodSyncInput input, IpodFormatRules rules, IpodLook look, IProgress<IpodSyncProgress> progress,
        CancellationToken ct, bool startFresh)
    {
        IpodSyncResult result;
        try { result = _access.Sync(Root, plan, input, progress, ct, startFresh); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new SyncOutcome(null, IpodPageText.SyncStopped(e.Message), null, true);
        }
        var present = true;
        if (!result.Synced && result.NewPlan is null && !result.NeedsStartFresh)
        {
            try { present = _access.IsPresent(Root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { present = false; }
        }
        var shown = result.NewPlan is { } newPlan ? MakePlanResult(input, newPlan, look, rules, canSync: false) : null;
        return new SyncOutcome(result, null, shown, present);
    }

    /// <summary>Shows what a sync ended with. Returns the reload it started, if any; <paramref name="eject"/> says
    /// whether to eject once that reload is done.</summary>
    private Task? ApplyOutcome(SyncOutcome outcome, IpodSyncInput input, out bool eject)
    {
        eject = false;
        LastSyncFailed = outcome.Result is not { Synced: true };   // crashed, or the runner didn't sync
        if (outcome.Result is not { } result)
        {
            ShowResult(outcome.Crash, problem: true);
            return null;
        }
        if (result.NeedsStartFresh)
        {
            // Must do (3): offer start fresh; the next sync plans without the record and tells the runner.
            ShowResult(result.Message, problem: true);
            Problems = result.Problems;
            _startFresh = false;
            RecordDamaged = true;
            CanStartFresh = true;
            return null;
        }
        if (!result.Synced)
        {
            if (outcome.Shown is { } changed)
            {
                // The iPod changed since the preview: show the runner's fresh plan now, then read the iPod again.
                ShowResult(result.Message, problem: true);
                Problems = result.Problems;
                ShowPlanFromSync(changed);
                return LoadAsync();
            }
            ShowResult(IpodPageText.FailureMessage(result, outcome.Present), problem: true);
            Problems = result.Problems;
            // A failure that doesn't promise "Nothing was changed." may have changed the iPod (an earlier interrupted
            // sync was finished, say): read it again so the old plan can't be synced a second time.
            if (outcome.Present && !IsUnplugged && !result.Message.Contains("Nothing was changed.")) return LoadAsync();
            return null;
        }

        // Must do (4): the result line, plus any problems even though the sync worked. A message other than the plain
        // success one ("Your iPod was updated, but…") is a problem too: the result line alone would hide it.
        var plainSuccess = result.Message == IpodSyncRunner.SuccessMessage(result.Added, result.Updated, result.Removed);
        ShowResult(IpodPageText.ResultLine(result, Options.Now(), CultureInfo.CurrentCulture), problem: !plainSuccess);
        Problems = plainSuccess ? result.Problems : [result.Message, .. result.Problems];
        _unticked.Clear();
        _ticked.Clear();
        _reviewChoices.Clear();
        _reviewPairs.Clear();
        _startFresh = false;
        // As the runner stored them: what was synced as "Selected" is a choice of its own now, and the links say the rest.
        _selection = _selection.Clone();
        _selection.FoundOnIpod = [];
        if (input.Mode == IpodSyncMode.Selected)
        {
            _selection.FollowIpod = false;
            _first = null;
        }
        // The runner stored the choices this sync was given. The choices on screen stay as they are (the reload mustn't
        // swap them for the stored ones), and if they changed during the sync they are saved once the reload has read
        // the new record. Before that a save could be skipped (after Start fresh, or with a record from a backup).
        _choicesLoaded = true;
        if (_ejectWhenDone != (input.EjectWhenDone ?? _ejectWhenDone) || _mode != input.Mode) _saveChoicesAfterLoad = true;
        if (outcome.Shown is { } next) ShowPlanFromSync(next);
        if (IsUnplugged) return null;
        // Both: it was on when the sync started, and the person didn't turn it off while it ran.
        eject = input.EjectWhenDone == true && _ejectWhenDone;
        return LoadAsync();
    }

    /// <summary>Shows a plan the runner made, through the same path as a re-plan. Older re-plans still running are
    /// dropped. It has no input of its own, so it can't be synced; the reload that follows plans again.</summary>
    private void ShowPlanFromSync(PlanResult result)
    {
        Next(ref _planVersion);
        ApplyPlan(result);
    }

    private void Stop()
    {
        if (!IsSyncing || IsStopping || _syncCts is not { } cts) return;
        IsStopping = true;
        ProgressStep = IpodPageText.Stopping;
        // The runner stops at its next safe point; nothing is left half-written.
        cts.Cancel();
    }

    private void ShowProgress(IpodSyncProgress p)
    {
        lock (_applyGate)
        {
            if (_disposed || !IsSyncing) return;
            if (!IsStopping) ProgressStep = p.Step;
            ProgressSong = p.Current;
            ProgressValue = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0;
            ProgressIsIndeterminate = p.Total <= 0;
        }
    }

    /// <summary>
    /// Keeps only the latest report and has at most one UI update waiting at a time, so copying thousands of files
    /// doesn't flood the UI thread.
    /// </summary>
    private sealed class CoalescingProgress(IpodPageViewModel page) : IProgress<IpodSyncProgress>
    {
        private IpodSyncProgress? _latest;
        private int _posted;

        public void Report(IpodSyncProgress value)
        {
            Interlocked.Exchange(ref _latest, value);
            if (Interlocked.Exchange(ref _posted, 1) == 1) return;
            page._ui.Post(() =>
            {
                Volatile.Write(ref _posted, 0);
                if (Interlocked.Exchange(ref _latest, null) is { } latest) page.ShowProgress(latest);
            });
        }
    }

    /// <summary>Safely ejects the iPod in the background. Done → <see cref="Ejected"/>; otherwise the result line says
    /// what to do.</summary>
    public async Task EjectAsync()
    {
        if (_disposed || !CanEject) return;
        IsEjecting = true;
        string? error;
        try { error = await Task.Run(() => _access.Eject(Root)).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
        finally { IsEjecting = false; }
        if (error is null)
        {
            IsEjected = true;
            Ejected?.Invoke(this, IpodPageText.Ejected);
        }
        else ShowResult(IpodPageText.EjectFailed(error), problem: false);
    }
}
