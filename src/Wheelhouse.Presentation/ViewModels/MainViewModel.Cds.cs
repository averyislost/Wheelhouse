using System.ComponentModel;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The audio CDs under DEVICES: one sidebar item per CD drive with a disc in it, and its two pages: the one that plays the CD
/// (see <c>MainViewModel.CdPlayback</c>) and the one that imports it. Runs on the UI thread; the
/// watcher and the pages report from background threads through <c>IUiServices.Post</c>. A page whose import is running
/// is never removed: that waits until the import has ended, so there is never more than one import per drive.
/// </summary>
public sealed partial class MainViewModel
{
    private sealed class Cd
    {
        public required SourceItem Item { get; init; }
        public required CdPageViewModel Page { get; init; }
        public required CdPlayerViewModel Player { get; init; }
        public PropertyChangedEventHandler? OnPageChanged { get; set; }
        public EventHandler? OnDriveNeeded { get; set; }
        public required EventHandler OnEjected { get; init; }
        /// <summary>The import page shows while this CD is selected, not the player page.</summary>
        public bool ShowImport { get; set; }
        /// <summary>The import page was left after its last import.</summary>
        public bool ResultsSeen { get; set; }
    }

    private readonly List<Cd> _cds = [];
    private ICdWatcher? _cdWatcher;
    private Func<CdSeen, CdPageViewModel>? _createCdPage;
    private EventHandler? _onCdWatcherChanged;
    private Cd? _currentCd;

    /// <summary>The import page for the selected CD, else null.</summary>
    public CdPageViewModel? CurrentCdPage => _currentCd?.Page;

    public bool IsCdSource => _selectedSource?.IsCd == true;

    /// <summary>Some CD is being imported right now (or its last songs are finishing).</summary>
    public bool IsImportingAnyCd => _cds.Any(c => c.Page.IsImporting);

    /// <summary>Closing Wheelhouse now would cut something off: see <see cref="StopSyncsForCloseAsync"/>.</summary>
    public bool IsBusyWithDevices => IsSyncingAnyIpod || IsImportingAnyCd;

    /// <summary>Hooks up CD detection. Call once after construction (the App passes the real watcher; tests a fake).
    /// The caller starts the watcher.</summary>
    public void AttachCds(ICdWatcher watcher, Func<CdSeen, CdPageViewModel> createPage)
    {
        if (_cdWatcher is not null) throw new InvalidOperationException("CD detection is already attached.");
        _cdWatcher = watcher;
        _createCdPage = createPage;
        _onCdWatcherChanged = (_, _) => _ui.Post(SyncCds);
        watcher.Changed += _onCdWatcherChanged;
        _ui.Post(SyncCds);
    }

    /// <summary>Makes the list match what the watcher sees.</summary>
    private void SyncCds()
    {
        if (_devicesDisposed || _cdWatcher is null || _createCdPage is null) return;
        var seen = _cdWatcher.Current;
        string? reselect = null;
        foreach (var cd in _cds.ToList())
        {
            var inDrive = seen.FirstOrDefault(s => SameRoot(s.Drive, cd.Page.Drive));
            if (inDrive is not null && inDrive.Toc.IsSameDisc(cd.Page.Toc))
            {
                cd.Page.IsDiscOut = false;
                continue;
            }
            var selected = ReferenceEquals(_selectedSource, cd.Item);
            var wasPlaying = cd.Player.TrackIds.Contains(NowPlayingId);
            // An import that is still running ends by itself; and the list of how the songs went stays readable (the disc
            // is often ejected at the end) until the import page is left or another disc goes in.
            if (cd.Page.IsImporting || (inDrive is null && selected && cd.ShowImport && cd.Page.HasResults))
            {
                cd.Page.IsDiscOut = true;
                TakeCdOutOfPlayback(cd);
                if (wasPlaying) SayDiscOut();
                continue;
            }
            RemoveCd(cd);
            if (selected && inDrive is not null)
            {
                reselect = cd.Page.Drive;
                // The next CD of a pile: how the last one went stays readable on the status line.
                if (cd.Page is { HasResults: true, ResultText: { } result } && cd.ShowImport) Activity = $"{cd.Page.Name}: {result}";
                else if (wasPlaying) SayDiscOut();
            }
            else if (selected || wasPlaying) SayDiscOut();
        }

        foreach (var disc in seen)
        {
            if (_cds.Any(c => SameRoot(c.Page.Drive, disc.Drive))) continue;
            var added = AddCd(disc);
            if (reselect is not null && SameRoot(reselect, disc.Drive)) SelectedSource = added.Item;
        }
    }

    /// <summary>"The CD was taken out.", unless playback has just said that it was the drive.</summary>
    private void SayDiscOut()
    {
        if (Activity != DriveUnplugged) Activity = CdPageViewModel.DiscOut;
    }

    private Cd AddCd(CdSeen disc)
    {
        var page = _createCdPage!(disc);
        var item = new SourceItem(SourceKind.Cd, page.Name, deviceRoot: disc.Drive);
        var cd = new Cd
        {
            Item = item,
            Page = page,
            Player = new CdPlayerViewModel(page, this),
            OnEjected = (_, _) => _cdWatcher?.LookAgainSoon(),
        };
        cd.OnPageChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(CdPageViewModel.Name)) item.Name = page.Name;
            else if (e.PropertyName is nameof(CdPageViewModel.ProgressValue) or nameof(CdPageViewModel.ProgressIsIndeterminate)) UpdateTaskbar();
            else if (e.PropertyName == nameof(CdPageViewModel.IsImporting)) OnCdImportingChanged(cd);
            else if (e.PropertyName == nameof(CdPageViewModel.EjectProblem) && page.EjectProblem is { } problem && !(ReferenceEquals(cd, _currentCd) && cd.ShowImport))
            {
                // The import page shows it itself.
                Activity = problem;
                ClearActivityLater(8);
            }
        };
        cd.OnDriveNeeded = (_, _) => TakeCdOutOfPlayback(cd);
        page.PropertyChanged += cd.OnPageChanged;
        page.DriveNeeded += cd.OnDriveNeeded;
        page.Ejected += cd.OnEjected;
        _cds.Add(cd);
        DeviceSources.Add(item);
        _ = page.LoadAsync();
        return cd;
    }

    private void OnCdImportingChanged(Cd cd)
    {
        var page = cd.Page;
        if (page.IsImporting)
        {
            // The CD plays on until the drive is needed (OnDriveNeeded): the question about songs already there may be cancelled.
            cd.ResultsSeen = false;
            ShowPage(cd, import: true);
        }
        UpdateTaskbar();
        OnPropertyChanged(nameof(IsImportingAnyCd));
        OnPropertyChanged(nameof(IsBusyWithDevices));
        if (page.IsImporting) return;
        PreloadNext();   // called off while the CD played: its next song can be got ready again
        // Seen from another page, the result goes on the status line.
        if (!ReferenceEquals(_selectedSource, cd.Item) && page.ResultText is { } result) Activity = $"{page.Name}: {result}";
        // A disc that seemed to be out may only have been too busy to answer.
        if (page.IsDiscOut) _cdWatcher?.LookAgainSoon();
        _ui.Post(SyncCds);
    }

    /// <summary>Takes a CD out of the list and disposes its pages. If it was selected, Music is selected instead.</summary>
    private void RemoveCd(Cd cd)
    {
        TakeCdOutOfPlayback(cd);   // while its songs can still be found
        _cds.Remove(cd);
        Unhook(cd);
        if (ReferenceEquals(_selectedSource, cd.Item)) SelectedSource = MusicSource;
        DeviceSources.Remove(cd.Item);
        cd.Player.Dispose();
        cd.Page.Dispose();
    }

    private static void Unhook(Cd cd)
    {
        cd.Page.PropertyChanged -= cd.OnPageChanged;
        cd.Page.DriveNeeded -= cd.OnDriveNeeded;
        cd.Page.Ejected -= cd.OnEjected;
    }

    private void OnSelectedSourceChangedForCds(SourceItem value)
    {
        if (_currentCd is { } left) LeaveImportPage(left);
        _currentCd = value.IsCd ? _cds.FirstOrDefault(c => ReferenceEquals(c.Item, value)) : null;
        if (_currentCd is { } cd) cd.ShowImport = cd.Page.IsImporting || (cd.Page.HasResults && !cd.ResultsSeen);
        CurrentCdPage?.RefreshSettings();
        OnPropertyChanged(nameof(CurrentCdPage));
        OnPropertyChanged(nameof(IsCdSource));
        RaiseCdPageChanged();
        // A page that only stayed to show its results goes once it is left.
        if (_cds.Any(c => c.Page.IsDiscOut && !c.Page.IsImporting && !ReferenceEquals(c.Item, value))) _ui.Post(SyncCds);
    }

    /// <summary>Stops every import; completes once the songs that were already read have been finished.</summary>
    private Task StopAllImportsAsync()
    {
        var importing = _cds.Where(c => c.Page.IsImporting).Select(c => c.Page).ToList();
        foreach (var page in importing) page.StopCommand.Execute(null);
        return Task.WhenAll(importing.Select(p => WhenEndedAsync(p, nameof(CdPageViewModel.IsImporting), () => !p.IsImporting)));
    }

    private void DisposeCds()
    {
        if (_cdWatcher is { } watcher)
        {
            if (_onCdWatcherChanged is not null) watcher.Changed -= _onCdWatcherChanged;
            watcher.Dispose();
        }
        foreach (var cd in _cds)
        {
            Unhook(cd);
            cd.Player.Dispose();
            cd.Page.Dispose();
        }
        _cds.Clear();
    }
}
