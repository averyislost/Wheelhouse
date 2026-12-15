using System.ComponentModel;
using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The audio CDs under DEVICES: one sidebar item and one page per CD drive with a disc in it. Runs on the UI thread; the
/// watcher and the pages report from background threads through <c>IUiServices.Post</c>. A page whose import is running
/// is never removed: that waits until the import has ended, so there is never more than one import per drive.
/// </summary>
public sealed partial class MainViewModel
{
    private sealed class Cd
    {
        public required SourceItem Item { get; init; }
        public required CdPageViewModel Page { get; init; }
        public required PropertyChangedEventHandler OnPageChanged { get; init; }
        public required EventHandler OnEjected { get; init; }
    }

    private readonly List<Cd> _cds = [];
    private ICdWatcher? _cdWatcher;
    private Func<CdSeen, CdPageViewModel>? _createCdPage;
    private EventHandler? _onCdWatcherChanged;
    private CdPageViewModel? _currentCdPage;

    /// <summary>The page for the selected CD, else null.</summary>
    public CdPageViewModel? CurrentCdPage => _currentCdPage;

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
            // An import that is still running ends by itself; and the list of how the songs went stays readable (the disc
            // is often ejected at the end) until something else is selected or another disc goes in.
            if (cd.Page.IsImporting || (inDrive is null && selected && cd.Page.HasResults))
            {
                cd.Page.IsDiscOut = true;
                continue;
            }
            RemoveCd(cd);
            if (!selected) continue;
            if (inDrive is not null)
            {
                reselect = cd.Page.Drive;
                // The next CD of a pile: how the last one went stays readable on the status line.
                if (cd.Page is { HasResults: true, ResultText: { } result }) Activity = $"{cd.Page.Name}: {result}";
            }
            else Activity = CdPageViewModel.DiscOut;
        }

        foreach (var disc in seen)
        {
            if (_cds.Any(c => SameRoot(c.Page.Drive, disc.Drive))) continue;
            var added = AddCd(disc);
            if (reselect is not null && SameRoot(reselect, disc.Drive)) SelectedSource = added.Item;
        }
    }

    private Cd AddCd(CdSeen disc)
    {
        var page = _createCdPage!(disc);
        var item = new SourceItem(SourceKind.Cd, page.Name, deviceRoot: disc.Drive);
        var cd = new Cd
        {
            Item = item,
            Page = page,
            OnPageChanged = (_, e) =>
            {
                if (e.PropertyName == nameof(CdPageViewModel.Name)) item.Name = page.Name;
                else if (e.PropertyName is nameof(CdPageViewModel.ProgressValue) or nameof(CdPageViewModel.ProgressIsIndeterminate)) UpdateTaskbar();
                else if (e.PropertyName == nameof(CdPageViewModel.IsImporting)) OnCdImportingChanged(item, page);
            },
            OnEjected = (_, _) => _cdWatcher?.LookAgainSoon(),
        };
        page.PropertyChanged += cd.OnPageChanged;
        page.Ejected += cd.OnEjected;
        _cds.Add(cd);
        DeviceSources.Add(item);
        _ = page.LoadAsync();
        return cd;
    }

    private void OnCdImportingChanged(SourceItem item, CdPageViewModel page)
    {
        UpdateTaskbar();
        OnPropertyChanged(nameof(IsImportingAnyCd));
        OnPropertyChanged(nameof(IsBusyWithDevices));
        if (page.IsImporting) return;
        // Seen from another page, the result goes on the status line.
        if (!ReferenceEquals(_selectedSource, item) && page.ResultText is { } result) Activity = $"{page.Name}: {result}";
        // A disc that seemed to be out may only have been too busy to answer.
        if (page.IsDiscOut) _cdWatcher?.LookAgainSoon();
        _ui.Post(SyncCds);
    }

    /// <summary>Takes a CD out of the list and disposes its page. If it was selected, Music is selected instead.</summary>
    private void RemoveCd(Cd cd)
    {
        _cds.Remove(cd);
        cd.Page.PropertyChanged -= cd.OnPageChanged;
        cd.Page.Ejected -= cd.OnEjected;
        if (ReferenceEquals(_selectedSource, cd.Item)) SelectedSource = MusicSource;
        DeviceSources.Remove(cd.Item);
        cd.Page.Dispose();
    }

    private void OnSelectedSourceChangedForCds(SourceItem value)
    {
        _currentCdPage = value.IsCd ? _cds.FirstOrDefault(c => ReferenceEquals(c.Item, value))?.Page : null;
        _currentCdPage?.RefreshSettings();
        OnPropertyChanged(nameof(CurrentCdPage));
        OnPropertyChanged(nameof(IsCdSource));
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
        foreach (var cd in _cds) cd.Page.Dispose();
        _cds.Clear();
    }
}
