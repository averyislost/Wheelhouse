using System.Globalization;
using Wheelhouse.Core.Library;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>Settings for the iPod page (tests make the waits zero and watch the planner).</summary>
public sealed record IpodPageOptions
{
    public Func<IpodSyncInput, IpodSyncPlan> Plan { get; init; } = IpodSyncPlanner.Plan;
    /// <summary>How long background work waits for more changes before it starts (latest wins).</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>How long after the last change the sync choices are saved.</summary>
    public TimeSpan SaveDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;
    /// <summary>False when ffmpeg is missing: the preview skips songs that need converting (<see cref="Sync.IpodSyncInput.CanConvert"/>).</summary>
    public bool CanConvert { get; init; } = true;
    /// <summary>Debug timing: told how long reading, planning, sizing and each UI step took (no song names, no IDs).</summary>
    public Action<string>? Trace { get; init; }
    /// <summary>Tests only: called in the background with the search text before a picker filter runs (lets a test hold one).</summary>
    internal Action<string>? BeforeFilter { get; init; }
    /// <summary>The app's settings: where songs copied from an iPod go (<see cref="IpodImportSettings"/>).</summary>
    public AppSettings Settings { get; init; } = new();
    public Action SaveSettings { get; init; } = static () => { };
}

/// <summary>
/// The page of one plugged-in iPod (spec "The iPod page"). This part: loading, the header, notices, Sync music mode,
/// "Eject when done" and saving those choices. The picker, preview and sync live in the other partial files.
/// <para>
/// Background work, everywhere on this page: each job captures plain copies of what it needs on the calling (UI)
/// thread, runs in <see cref="Task.Run(Func{Task})"/>, waits <see cref="IpodPageOptions.Debounce"/> first when asked,
/// checks it is still the latest of its kind, does the work, and posts the result with <see cref="IUiServices.Post"/>.
/// The posted result is applied only if the job is still the latest. Jobs are tracked so <see cref="WhenIdleAsync"/>
/// can wait for all of them (tests and the debug page).
/// </para>
/// </summary>
public sealed partial class IpodPageViewModel : ObservableObject, IDisposable
{
    private readonly MusicLibrary _library;
    private readonly IIpodAccess _access;
    private readonly IUiServices _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _pending = [];
    /// <summary>Serialises posted results (in the app they all run on the UI thread anyway).</summary>
    private readonly object _applyGate = new();
    private bool _disposed;

    // What the last good load found.
    private IpodLook? _look;
    private string? _identity;
    private IpodDeviceRecord? _record;
    /// <summary>The choices on screen came from a record that was really read (not busy, not damaged).</summary>
    private bool _choicesLoaded;
    /// <summary>The person changed a choice on this page.</summary>
    private bool _choicesTouched;
    /// <summary>The choices changed during a sync that worked: save them after the next load (set by the sync part).</summary>
    private bool _saveChoicesAfterLoad;
    /// <summary>Set by "Start fresh": the next sync ignores the old record (task 7 passes it to the runner).</summary>
    private bool _startFresh;
    private int _loadVersion;

    // The person's choices (UI thread only; the selection is replaced, never changed in place).
    private IpodSyncMode _mode = IpodSyncMode.EntireLibrary;
    private IpodSelection _selection = new() { ArtistsLinked = true };
    /// <summary>While the ticks follow the iPod (<see cref="IpodSelection.FollowIpod"/>): what is ticked besides, which is all that is saved.</summary>
    private IpodSelection _followStart = new() { ArtistsLinked = true, FollowIpod = true };
    /// <summary>What the first look at this iPod found; null once there are choices of the person's own.</summary>
    private IpodFirstMatchResult? _first;
    private bool _ejectWhenDone;

    // Notices, kept by source so each can be replaced on its own.
    private IReadOnlyList<string> _loadNotices = [];
    private string? _damagedNotice;
    private string? _planWarning;
    private string? _planError;
    private string? _saveError;

    // Saving choices (decision 2).
    private int _saveVersion;
    private PendingSave? _pendingSave;
    /// <summary>One choices save at a time.</summary>
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    /// <summary>The newest save written (guarded by <see cref="_saveGate"/>).</summary>
    private int _savedSeq;

    public IpodPageViewModel(string root, MusicLibrary library, IIpodAccess access, IUiServices ui, IpodPageOptions? options = null)
    {
        Root = root;
        _library = library;
        _access = access;
        _ui = ui;
        Options = options ?? new IpodPageOptions();
        StartFreshCommand = new RelayCommand(StartFresh, () => CanStartFresh);
        SyncCommand = new RelayCommand(() => _ = SyncAsync(), () => CanOpenOverview);
        StopCommand = new RelayCommand(Stop, () => IsSyncing && !IsStopping);
        EjectCommand = new RelayCommand(() => _ = EjectAsync(), () => CanEject);
        ReviewCommand = new RelayCommand(() => _ = ReviewAsync(), () => CanReview);
        TickAllCommand = new RelayCommand(p => SetListTicked(p, true), p => CanSetListTicked(p, true));
        UntickAllCommand = new RelayCommand(p => SetListTicked(p, false), p => CanSetListTicked(p, false));
        Contents = new IpodContentsViewModel(this);
        Backups = new IpodBackupsViewModel(this);
        PropertyChanged += OnOwnPropertyChanged;
        _library.Changed += OnLibraryChanged;
        _access.AlbumsAdded += OnAlbumsAdded;
    }

    public string Root { get; }
    public IpodPageOptions Options { get; }

    // ---------- Background jobs ----------

    /// <summary>
    /// Runs <paramref name="work"/> off the UI thread after <paramref name="delay"/>, if <paramref name="isCurrent"/> still
    /// holds. The action it returns (if any) is posted to the UI thread and run only if the job is still current.
    /// </summary>
    private Task StartJob(TimeSpan delay, Func<bool> isCurrent, Func<Action?> work)
    {
        var ct = _cts.Token;
        var task = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested || !isCurrent()) return;
            var trace = Options.Trace;
            var watch = trace is null ? null : System.Diagnostics.Stopwatch.StartNew();
            var apply = work();
            var name = trace is null ? "" : work.Method.Name;
            if (watch is not null) trace!($"iPod page: {name} took {watch.ElapsedMilliseconds} ms in the background");
            if (apply is null) return;
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var posted = watch is null ? 0 : watch.ElapsedMilliseconds;
            _ui.Post(() =>
            {
                try
                {
                    var start = watch?.ElapsedMilliseconds ?? 0;
                    lock (_applyGate)
                        if (!_disposed && isCurrent()) apply();
                    if (watch is not null)
                        trace!($"iPod page: {name} waited {start - posted} ms for the UI thread, then took {watch.ElapsedMilliseconds - start} ms on it");
                }
                finally { applied.TrySetResult(); }
            });
            await applied.Task.ConfigureAwait(false);
        });
        Track(task);
        return task;
    }

    private void Track(Task task)
    {
        lock (_pending)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
    }

    /// <summary>Waits until no background job is running or waiting (jobs started by finished jobs included).</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_pending)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                tasks = [.. _pending];
            }
            if (tasks.Length == 0) return;
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (Exception) { /* a failed job has nothing left to wait for */ }
        }
    }

    private static int Next(ref int version) => Interlocked.Increment(ref version);

    private static bool Is(ref int version, int expected) => Volatile.Read(ref version) == expected;

    // ---------- Load and header ----------

    private sealed record LoadResult(IpodLook? Look, string? Problem, IpodDeviceRecord? Record, string? Damaged, string? Busy)
    {
        /// <summary>No choices of the person's own yet: the ticks for what is on the iPod.</summary>
        public IpodFirstMatchResult? First { get; init; }
        public bool LibraryEmpty { get; init; }
    }

    /// <summary>Reads the iPod and its record off the UI thread, fills the header, then builds the picker and plans
    /// (if active). Safe to call again (after a sync or "iPod changed").</summary>
    public Task LoadAsync()
    {
        var version = Next(ref _loadVersion);
        LoadingText = IpodPageText.Reading;
        IsLoading = true;
        return StartJob(TimeSpan.Zero, () => Is(ref _loadVersion, version), () =>
        {
            var result = WithFirstMatch(Read(), version);
            return () => ApplyLoad(result);
        });
    }

    /// <summary>For an iPod without choices of its own, matches its songs with the library (older choices need nothing here).</summary>
    private LoadResult WithFirstMatch(LoadResult r, int version)
    {
        if (r.Look is not { } look || r.Busy is not null) return r;
        var tracks = _library.Snapshot();
        r = r with { LibraryEmpty = tracks.Count == 0 };
        if (!IpodFirstMatch.Applies(r.Record)) return r;
        _ui.Post(() =>
        {
            lock (_applyGate)
                if (!_disposed && IsLoading && Is(ref _loadVersion, version)) LoadingText = IpodPageText.Matching;
        });
        return r with { First = IpodFirstMatch.Match(tracks, look.Snapshot.Database.Tracks, r.Record?.Songs ?? [], r.Record?.Selection ?? new IpodSelection()) };
    }

    private LoadResult Read()
    {
        IpodLook look;
        // Anything going wrong here must end in a plain message, or IsLoading would stay on.
        try { look = _access.Look(Root); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new LoadResult(null, IpodPageText.ReadFailed(e.Message), null, null, null);
        }
        if (look.Identity is not { } identity) return new LoadResult(look, null, null, null, null);
        try { return new LoadResult(look, null, _access.LoadRecord(identity), null, null); }
        catch (InvalidDataException e) { return new LoadResult(look, null, null, e.Message, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new LoadResult(look, null, null, null, e.Message); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new LoadResult(look, null, null, null, IpodPageText.RecordUnreadable(e.Message));
        }
    }

    private void ApplyLoad(LoadResult r)
    {
        IsLoading = false;
        if (r.Look is not { } look)
        {
            LoadProblem = r.Problem;
            return;
        }
        var sameIpod = _look is null || _identity == look.Identity;
        _look = look;
        _identity = look.Identity;
        _record = r.Record;
        LoadProblem = null;
        RecordBusy = r.Busy is not null;
        if (_startFresh && sameIpod)
        {
            _damagedNotice = null;
            RecordDamaged = false;
        }
        else
        {
            _startFresh = false;
            _damagedNotice = r.Damaged;
            RecordDamaged = r.Damaged is not null;
        }
        CanStartFresh = RecordDamaged;

        Name = look.Name;
        ModelLine = look.Model?.DisplayName ?? "";
        PictureShape = IpodPicture.ShapeFor(look.Model);
        PictureColors = IpodFinish.For(look.Model);
        OnPropertyChanged(nameof(HasPodcasts));
        DetailLine = IpodPageText.DetailLine(look.Snapshot.CapacityBytes, look.Format);
        // A record that couldn't be opened says nothing about past syncs: don't call the iPod new.
        SyncedTag = RecordBusy ? IpodPageText.RecordBusyTag : IpodPageText.SyncedTag(_record?.LastSyncedUtc, Options.Zone, CultureInfo.CurrentCulture);
        IsSyncedBefore = !RecordBusy && _record?.LastSyncedUtc is not null;

        // Choices come from the record once it has really been read (or for a different iPod); later loads keep what's
        // on screen, which may not be saved yet (record from a backup, or damaged). A busy record tells us nothing, so
        // the choices aren't touched; a damaged one gives the defaults unless the person already chose something.
        if (!sameIpod)
        {
            _choicesLoaded = false;
            _choicesTouched = false;
            _saveChoicesAfterLoad = false;
            ResetFormatSizes();
        }
        if (!_choicesLoaded && r.Busy is null && !(r.Damaged is not null && _choicesTouched))
        {
            var selection = r.First?.Selection ?? _record?.Selection.Clone() ?? new IpodSelection();
            if (selection.FollowIpod)
            {
                _followStart = _record?.Selection.Clone() ?? new IpodSelection();
                (_followStart.ArtistsLinked, _followStart.FollowIpod) = (true, true);
            }
            SetChoices(_record?.Mode ?? IpodSyncMode.EntireLibrary, selection, _record?.EjectWhenDone ?? false);
            SetFormatChoices(IpodFormatSettings.From(_record));
            _choicesLoaded = r.Damaged is null;
        }
        _first = _selection.FollowIpod ? r.First : null;
        LibraryIsEmpty = r.LibraryEmpty;
        TakeInAddedAlbums();
        if (_saveChoicesAfterLoad)
        {
            // Choices changed during a sync: now that the record the sync wrote has been read, store them in it.
            _saveChoicesAfterLoad = false;
            ScheduleSaveChoices();
        }

        var notices = new List<string>();
        if (_record?.LoadedFromBackup == true) notices.Add(IpodPageText.LoadedFromBackup);
        if (look.Snapshot.NeedsRecovery) notices.Add(IpodPageText.NeedsRecovery);
        if (look.Snapshot.Blocker is { } blocker) notices.Add(blocker);
        if (look.IdentityProblem is { } identityProblem) notices.Add(identityProblem);
        if (IpodSyncEligibility.WhyNot(look.Model) is { } notAllowed) notices.Add(notAllowed);
        if (IpodSyncEligibility.UntriedNote(look.Model) is { } untried) notices.Add(untried);
        if (r.Busy is { } busy) notices.Add(busy);
        _loadNotices = notices;
        RebuildNotices();

        SetBaseCapacity(look);
        ScheduleRowsBuild();
        ScheduleTotal();
        ScheduleReplan();
        ScheduleContents();
        ScheduleBackups();
    }

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (Set(ref _isLoading, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    private string _loadingText = IpodPageText.Reading;
    /// <summary>What a load is doing: "Reading the iPod…", then for a new iPod "Matching the songs on this iPod with your library…".</summary>
    public string LoadingText { get => _loadingText; private set => Set(ref _loadingText, value); }

    private bool _libraryIsEmpty;
    /// <summary>No songs to match a new iPod with: Sync stays off.</summary>
    private bool LibraryIsEmpty
    {
        get => _libraryIsEmpty;
        set
        {
            if (Set(ref _libraryIsEmpty, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    /// <summary>A new iPod can't be matched with anything yet.</summary>
    private bool NeedsLibraryFirst => _libraryIsEmpty && _selection.FollowIpod;

    private string _name = "iPod";
    public string Name { get => _name; private set => Set(ref _name, value); }

    private string _modelLine = "";
    /// <summary>Which iPod model this is ("iPod classic 160 GB (7th generation), Black"), or "" when not recognised.</summary>
    public string ModelLine { get => _modelLine; private set => Set(ref _modelLine, value); }

    private IpodPictureShape _pictureShape = IpodPictureShape.Generic;
    /// <summary>Which outline picture the header draws (<see cref="IpodPicture.ShapeFor"/>).</summary>
    public IpodPictureShape PictureShape { get => _pictureShape; private set => Set(ref _pictureShape, value); }

    private IpodPictureColors? _pictureColors;
    /// <summary>The picture in the iPod's own colour (<see cref="IpodFinish.For(IpodModelResult?)"/>); null = the theme's greys.</summary>
    public IpodPictureColors? PictureColors { get => _pictureColors; private set => Set(ref _pictureColors, value); }

    private string _detailLine = "";
    public string DetailLine { get => _detailLine; private set => Set(ref _detailLine, value); }

    private string _syncedTag = IpodPageText.SyncedTag(null, TimeZoneInfo.Utc, CultureInfo.CurrentCulture);
    public string SyncedTag { get => _syncedTag; private set => Set(ref _syncedTag, value); }

    private bool _isSyncedBefore;
    public bool IsSyncedBefore { get => _isSyncedBefore; private set => Set(ref _isSyncedBefore, value); }

    private string? _loadProblem;
    /// <summary>The iPod couldn't be read; the page shows only this and Eject.</summary>
    public string? LoadProblem
    {
        get => _loadProblem;
        private set
        {
            if (Set(ref _loadProblem, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    private bool _recordDamaged;
    /// <summary>Every copy of the device record is damaged; syncing needs "Start fresh".</summary>
    public bool RecordDamaged
    {
        get => _recordDamaged;
        private set
        {
            if (Set(ref _recordDamaged, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    private bool _recordBusy;
    /// <summary>The record couldn't be opened right now; Sync stays off until a later load works.</summary>
    public bool RecordBusy
    {
        get => _recordBusy;
        private set
        {
            if (Set(ref _recordBusy, value)) OnPropertyChanged(nameof(CanSync));
        }
    }

    private bool _isSyncing;
    /// <summary>True while a sync runs, or an import or removal (<see cref="Work"/>; set by the sync part). Library changes then only mark the preview stale; when
    /// it goes false, anything marked stale is brought up to date.</summary>
    public bool IsSyncing
    {
        get => _isSyncing;
        private set
        {
            if (!Set(ref _isSyncing, value)) return;
            OnPropertyChanged(nameof(CanSync));
            OnPropertyChanged(nameof(ShowsSyncButton));
            OnPropertyChanged(nameof(ShowsContentsButtons));
            OnPropertyChanged(nameof(ShowsBackupsButtons));
            RaiseListTickCommands();
            if (!value) CatchUp();
        }
    }

    private bool _isActive;
    /// <summary>True while this page is the selected sidebar item. Becoming true plans the preview if it is stale.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (!Set(ref _isActive, value) || !value) return;
            CatchUp();
        }
    }

    /// <summary>Rebuilds the picker and re-plans if something changed while the page was hidden or syncing.</summary>
    private void CatchUp()
    {
        if (!IsActive || IsSyncing) return;
        if (_rowsStale)
        {
            ScheduleRowsBuild();
            ScheduleTotal();
        }
        if (_previewStale) ScheduleReplan();
        if (_contentsStale) ScheduleContents();
        if (_backupsStale) ScheduleBackups();
    }

    // ---------- Notices ----------

    private IReadOnlyList<string> _notices = [];
    /// <summary>Plain lines shown above the preview.</summary>
    public IReadOnlyList<string> Notices { get => _notices; private set => Set(ref _notices, value); }

    private void RebuildNotices()
    {
        var all = new List<string>(_loadNotices);
        if (NeedsLibraryFirst) all.Add(IpodPageText.LibraryEmpty);
        else if (_first is { } first && _look is not null && !RecordDamaged && !RecordBusy && _record?.LastSyncedUtc is null)
            all.Add(IpodPageText.FirstTime(first, _mode == IpodSyncMode.Selected, _startFresh));
        if (KeptOffNotice() is { } keptOff) all.Add(keptOff);
        if (_planWarning is not null) all.Add(_planWarning);
        if (_damagedNotice is not null) all.Add(_damagedNotice);
        if (_planError is not null) all.Add(_planError);
        if (_saveError is not null) all.Add(_saveError);
        Notices = all;
    }

    private bool _canStartFresh;
    public bool CanStartFresh
    {
        get => _canStartFresh;
        private set
        {
            if (!Set(ref _canStartFresh, value)) return;
            StartFreshCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanSync));
        }
    }

    public RelayCommand StartFreshCommand { get; }

    private void StartFresh()
    {
        if (!_ui.Confirm(IpodPageText.StartFreshTitle, IpodPageText.StartFreshQuestion)) return;
        _startFresh = true;
        _record = null;
        RecordDamaged = false;
        CanStartFresh = false;
        _damagedNotice = null;
        RebuildNotices();
        OnPropertyChanged(nameof(CanSync));
        TakeInAddedAlbums();
        ScheduleReplan();
    }

    // ---------- Albums added by a CD import ----------

    /// <summary>Albums added elsewhere that aren't in <see cref="_selection"/> yet (guarded by itself).</summary>
    private readonly List<string> _addedAlbums = [];

    private void OnAlbumsAdded(object? sender, IReadOnlyList<string> albumKeys)
    {
        lock (_addedAlbums) _addedAlbums.AddRange(albumKeys);
        _ui.Post(() =>
        {
            lock (_applyGate)
                if (!_disposed) TakeInAddedAlbums();
        });
    }

    /// <summary>Ticks the added albums in the choices on screen and saves those, so a save of older choices can't undo
    /// them. Until the choices have been read they wait for the next load. Only Selected mode needs them.</summary>
    private void TakeInAddedAlbums()
    {
        if (!_choicesLoaded && !_startFresh) return;
        List<string> missing;
        lock (_addedAlbums)
        {
            missing = _mode == IpodSyncMode.Selected ? _selection.MissingAlbums(_addedAlbums) : [];
            _addedAlbums.Clear();
        }
        if (missing.Count == 0) return;
        if (_selection.FollowIpod)
        {
            _followStart = _followStart.Clone();
            _followStart.AlbumKeys.AddRange(missing);
        }
        var selection = _selection.Clone();
        selection.AlbumKeys.AddRange(missing);
        _selection = selection;
        _selectionVersion++;
        ScheduleSaveChoices();
        if (IsSyncing) _saveChoicesAfterLoad = true;   // the save above may be skipped: the sync can be the first to write this record
        if (!IsActive || IsSyncing) _rowsStale = true;
        else
        {
            ScheduleRowsBuild();
            ScheduleTotal();
        }
        ScheduleReplan();
    }

    /// <summary><paramref name="selection"/> with the added albums that this page hasn't taken in yet.</summary>
    private IpodSelection WithAddedAlbums(IpodSyncMode mode, IpodSelection selection)
    {
        if (mode != IpodSyncMode.Selected) return selection;
        lock (_addedAlbums) selection.AlbumKeys.AddRange(selection.MissingAlbums(_addedAlbums));
        return selection;
    }

    // ---------- Sync music mode and "Eject when done" ----------

    public bool IsEntireLibrary
    {
        get => _mode == IpodSyncMode.EntireLibrary;
        set { if (value) ChangeMode(IpodSyncMode.EntireLibrary); }
    }

    /// <summary>Shows the picker.</summary>
    public bool IsSelectedMode
    {
        get => _mode == IpodSyncMode.Selected;
        set { if (value) ChangeMode(IpodSyncMode.Selected); }
    }

    public bool EjectWhenDone
    {
        get => _ejectWhenDone;
        set
        {
            if (!Set(ref _ejectWhenDone, value)) return;
            _choicesTouched = true;
            ScheduleSaveChoices();
            // The plan's input carries "Eject when done", and Sync uses that input exactly.
            ScheduleReplan();
        }
    }

    // ---------- Audiobooks and podcasts: all of them or none, whatever the mode ----------

    /// <summary>This iPod has a Podcasts menu (all but the 1st to 3rd generation); without one the check box isn't shown.</summary>
    public bool HasPodcasts => _look?.Model?.Capabilities?.Podcasts != false;

    public bool SyncsAudiobooks
    {
        get => !_selection.SkipAudiobooks;
        set { if (value != SyncsAudiobooks) ChangeKinds(s => s.SkipAudiobooks = !value, nameof(SyncsAudiobooks)); }
    }

    public bool SyncsPodcasts
    {
        get => !_selection.SkipPodcasts;
        set { if (value != SyncsPodcasts) ChangeKinds(s => s.SkipPodcasts = !value, nameof(SyncsPodcasts)); }
    }

    private void ChangeKinds(Action<IpodSelection> change, string property)
    {
        if (_disposed || IsSyncing) return;
        IpodSelection Changed(IpodSelection from)
        {
            var copy = from.Clone();
            change(copy);
            return copy;
        }
        _selection = Changed(_selection);
        _followStart = Changed(_followStart);   // what is saved while the ticks follow the iPod
        _selectionVersion++;
        _choicesTouched = true;
        OnPropertyChanged(property);
        ScheduleSaveChoices();
        ScheduleTotal();
        ScheduleReplan();
    }

    private void ChangeMode(IpodSyncMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        _choicesTouched = true;
        OnPropertyChanged(nameof(IsEntireLibrary));
        OnPropertyChanged(nameof(IsSelectedMode));
        RebuildNotices();   // the first-connection line differs
        ScheduleSaveChoices();
        ScheduleReplan();
    }

    /// <summary>Takes the choices from a record without saving them back.</summary>
    private void SetChoices(IpodSyncMode mode, IpodSelection selection, bool eject)
    {
        _mode = mode;
        _selection = selection;
        _selectionVersion++;
        _ejectWhenDone = eject;
        OnPropertyChanged(nameof(IsEntireLibrary));
        OnPropertyChanged(nameof(IsSelectedMode));
        OnPropertyChanged(nameof(EjectWhenDone));
        OnPropertyChanged(nameof(SyncsAudiobooks));
        OnPropertyChanged(nameof(SyncsPodcasts));
    }

    // ---------- Saving choices (decision 2) ----------

    /// <summary>
    /// Saves mode, selection, "Eject when done" and the format settings <see cref="IpodPageOptions.SaveDelay"/> after the last change, off
    /// the UI thread. Skipped while the record is damaged, busy or came from a backup, after "Start fresh", and without
    /// an identity: the next sync saves the choices instead.
    /// </summary>
    private void ScheduleSaveChoices()
    {
        if (_identity is not { } identity || RecordDamaged || RecordBusy || _record?.LoadedFromBackup == true || _startFresh) return;
        var version = Next(ref _saveVersion);
        var (mode, selection, eject, format) = (_mode, (_selection.FollowIpod ? _followStart : _selection).Clone(), _ejectWhenDone, CurrentFormat());
        Volatile.Write(ref _pendingSave, new PendingSave(version, () => _access.SaveChoices(identity, mode, WithAddedAlbums(mode, selection), eject, format)));
        StartJob(Options.SaveDelay, () => Is(ref _saveVersion, version), () =>
            Interlocked.Exchange(ref _pendingSave, null) is { } save ? RunSave(save) : null);
    }

    /// <summary>A choices save waiting to run; <paramref name="Seq"/> orders saves so an older one never lands last.</summary>
    private sealed record PendingSave(int Seq, Action Save);

    /// <summary>
    /// Runs a save off the UI thread, one at a time, and returns what to show afterwards (null = nothing changed).
    /// A save older than one already written is dropped. With <paramref name="save"/> null it only waits for a save
    /// that is running.
    /// </summary>
    private Action? RunSave(PendingSave? save)
    {
        _saveGate.Wait();
        try
        {
            if (save is null || save.Seq <= _savedSeq) return null;
            string? error = null;
            try
            {
                save.Save();
                _savedSeq = save.Seq;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                error = $"Wheelhouse couldn't save your sync choices ({e.Message.Trim().TrimEnd('.')}). They'll be saved with the next sync.";
            }
            return () =>
            {
                _saveError = error;
                RebuildNotices();
            };
        }
        finally { _saveGate.Release(); }
    }

    /// <summary>Runs any waiting choices save now and waits for it, and for one already running (the sync part calls
    /// this before syncing).</summary>
    internal async Task FlushChoicesAsync()
    {
        Next(ref _saveVersion);
        var save = Interlocked.Exchange(ref _pendingSave, null);
        var show = await Task.Run(() => RunSave(save)).ConfigureAwait(true);
        if (show is null) return;
        _ui.Post(() =>
        {
            lock (_applyGate) if (!_disposed) show();
        });
    }

    // ---------- Library changes ----------

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if (e.Kind == LibraryChangeKind.WatchFoldersChanged) return;
        _ui.Post(() =>
        {
            lock (_applyGate)
            {
                if (_disposed || _look is null) return;
                if (!IsActive || IsSyncing)
                {
                    _rowsStale = true;
                    _previewStale = true;
                    _contentsStale = true;
                    return;
                }
                ScheduleRowsBuild();
                ScheduleTotal();
                ScheduleReplan();
                _formatsList?.Rebuild();
                ScheduleContents();
                RebuildNotices();   // a playlist kept off the iPod may have another name, or be gone
            }
        });
    }

    public void Dispose()
    {
        lock (_applyGate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _library.Changed -= OnLibraryChanged;
        _access.AlbumsAdded -= OnAlbumsAdded;
        // An open Formats or Sync Overview window closes with its page (e.g. the iPod was unplugged).
        _formatsList?.Close();
        _overview?.Close();
        _contentsAction?.Close();
        _cts.Cancel();
        // A sync still running stops at its next safe point (closing during a sync asks first; see MainViewModel).
        _syncCts?.Cancel();
        // Best effort: a choices save still waiting runs now, in the background.
        if (Interlocked.Exchange(ref _pendingSave, null) is { } save)
            Track(Task.Run(() => RunSave(save)));
    }
}
