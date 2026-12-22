using System.Collections.ObjectModel;
using System.ComponentModel;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The DEVICES list of the sidebar: one item and one <see cref="IpodPageViewModel"/> per plugged-in iPod. Everything
/// here runs on the UI thread (the watcher's notices are posted through <c>IUiServices</c>).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>One plugged-in iPod: its sidebar item, its page and the handlers hooked to the page.</summary>
    private sealed class Device
    {
        public required string Root { get; init; }
        /// <summary>The volume label seen when it arrived. A new label on the same drive may be a different iPod.</summary>
        public required string? Label { get; init; }
        public required SourceItem Item { get; init; }
        public required IpodPageViewModel Page { get; init; }
        /// <summary>The person ejected it; the "ejected" message stays on the status line when it disappears.</summary>
        public bool Ejected { get; set; }
        public PropertyChangedEventHandler? OnPageChanged { get; set; }
        public EventHandler<string>? OnEjected { get; set; }
        public EventHandler? OnFinished { get; set; }
    }

    private readonly List<Device> _devices = [];
    /// <summary>Drives ejected from Wheelhouse that Windows may still report; hidden until they're seen to go.</summary>
    private readonly HashSet<string> _ejectedRoots = new(StringComparer.OrdinalIgnoreCase);
    private IIpodWatcher? _ipodWatcher;
    private Func<string, IpodPageViewModel>? _createIpodPage;
    private EventHandler? _onWatcherChanged;
    private IpodPageViewModel? _currentIpodPage;
    private bool _devicesDisposed;

    /// <summary>The iPods plugged in now (the DEVICES list).</summary>
    public ObservableCollection<SourceItem> DeviceSources { get; private set; } = new();

    public bool HasDevices => DeviceSources.Count > 0;

    /// <summary>The page for the selected iPod, else null.</summary>
    public IpodPageViewModel? CurrentIpodPage => _currentIpodPage;

    public bool IsIpodSource => _selectedSource?.IsIpod == true;

    /// <summary>The song grid, Cover Flow and the browser are showing (an iPod's or CD's page replaces them).</summary>
    public bool ShowSongList => !IsIpodSource && !IsCdSource && !IsTilePage && !IsPodcastsSource;

    /// <summary>Some iPod is being synced right now.</summary>
    public bool IsSyncingAnyIpod => _devices.Any(d => d.Page.IsSyncing);

    /// <summary>Called by the constructor.</summary>
    private void InitDevices() =>
        DeviceSources.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasDevices));

    /// <summary>Hooks up iPod detection. Call once after construction (the App passes the real watcher; tests a fake).
    /// The caller starts the watcher.</summary>
    public void AttachIpods(IIpodWatcher watcher, Func<string, IpodPageViewModel> createPage)
    {
        if (_ipodWatcher is not null) throw new InvalidOperationException("iPod detection is already attached.");
        _ipodWatcher = watcher;
        _createIpodPage = createPage;
        _onWatcherChanged = (_, _) => _ui.Post(SyncDevices);
        watcher.Changed += _onWatcherChanged;
        _ui.Post(SyncDevices);
    }

    private static bool SameRoot(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool SameLabel(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.Ordinal);

    /// <summary>Makes the list match what the watcher sees. A drive whose volume label changed may hold a different
    /// iPod, so its page is made again (but never while it syncs: that happens once the sync has ended).</summary>
    private void SyncDevices()
    {
        if (_devicesDisposed || _ipodWatcher is null || _createIpodPage is null) return;
        var seen = _ipodWatcher.Current;
        var reselect = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // An ejected drive that Windows no longer reports has gone: the next time it's seen, it was plugged in again.
        _ejectedRoots.RemoveWhere(root => !seen.Any(s => SameRoot(s.Root, root)));

        foreach (var device in _devices.ToList())
        {
            var match = seen.FirstOrDefault(s => SameRoot(s.Root, device.Root));
            if (match is not null && (SameLabel(match.VolumeLabel, device.Label) || device.Page.IsSyncing)) continue;
            if (device.Page.IsSyncing)
            {
                // Stays until the sync has ended, so its result isn't lost; the page raises Finished.
                device.Page.MarkUnplugged();
                continue;
            }
            var wasSelected = ReferenceEquals(_selectedSource, device.Item);
            RemoveDevice(device);
            if (match is not null)
            {
                // Another iPod (or a renamed one) on the same drive: it is added again below.
                if (wasSelected) reselect.Add(device.Root);
                continue;
            }
            if (wasSelected && !device.Ejected) Activity = IpodPageText.Disconnected;
        }

        foreach (var drive in seen)
        {
            if (_devices.Any(d => SameRoot(d.Root, drive.Root)) || _ejectedRoots.Contains(drive.Root)) continue;
            var added = AddDevice(drive);
            if (reselect.Contains(drive.Root)) SelectedSource = added.Item;
            ClearEjectedMessage(drive.Root);
        }
    }

    /// <summary>The drive whose "ejected" message is on the status line, and that message (null when none).</summary>
    private (string Root, string Message)? _ejectedMessage;

    /// <summary>
    /// An ejected iPod was plugged in again: "It's safe to unplug it" no longer holds, so the status line is cleared,
    /// but only while it still shows that message for that drive (a newer message stays).
    /// </summary>
    private void ClearEjectedMessage(string root)
    {
        if (_ejectedMessage is not { } shown || !SameRoot(shown.Root, root)) return;
        _ejectedMessage = null;
        if (Activity == shown.Message) Activity = null;
    }

    private Device AddDevice(IpodDriveSeen drive)
    {
        var page = _createIpodPage!(drive.Root);
        var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "iPod" : drive.VolumeLabel.Trim();
        var device = new Device
        {
            Root = drive.Root,
            Label = drive.VolumeLabel,
            Item = new SourceItem(SourceKind.Ipod, label, deviceRoot: drive.Root),
            Page = page,
        };
        device.OnPageChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(IpodPageViewModel.Name)) device.Item.Name = page.Name;
            else if (e.PropertyName is nameof(IpodPageViewModel.ProgressValue) or nameof(IpodPageViewModel.ProgressIsIndeterminate)) UpdateTaskbar();
            else if (e.PropertyName == nameof(IpodPageViewModel.IsSyncing))
            {
                // A sync that ends with a failure shows red on the taskbar button for a short time.
                if (!page.IsSyncing && page.LastSyncFailed) _syncFailedAtUtc = UtcNow();
                UpdateTaskbar();
                OnPropertyChanged(nameof(IsSyncingAnyIpod));
                OnPropertyChanged(nameof(IsBusyWithDevices));
                // A label change seen during the sync is dealt with now (an unplugged page goes through Finished instead).
                if (!page.IsSyncing && !page.IsUnplugged) _ui.Post(SyncDevices);
            }
        };
        device.OnEjected = (_, message) =>
        {
            device.Ejected = true;
            Activity = message;
            _ejectedMessage = (device.Root, message);
            // An ejected iPod stays plugged in over USB with its disk gone, and Windows doesn't always say so: take it
            // out of the list now (after the page's eject has finished) and keep it out until it's plugged in again.
            _ejectedRoots.Add(device.Root);
            _ui.Post(() =>
            {
                if (!_devicesDisposed && _devices.Contains(device) && !device.Page.IsSyncing) RemoveDevice(device);
            });
            _ipodWatcher?.LookAgainSoon();
        };
        device.OnFinished = (_, _) => OnPageFinished(device);
        page.PropertyChanged += device.OnPageChanged;
        page.Ejected += device.OnEjected;
        page.Finished += device.OnFinished;

        _devices.Add(device);
        DeviceSources.Add(device.Item);
        _ = page.LoadAsync();
        return device;
    }

    /// <summary>Takes an iPod out of the list and disposes its page. If it was selected, Music is selected instead.</summary>
    private void RemoveDevice(Device device)
    {
        if (ReferenceEquals(_selectedSource, device.Item)) SelectedSource = MusicSource;
        device.Page.PropertyChanged -= device.OnPageChanged;
        device.Page.Ejected -= device.OnEjected;
        device.Page.Finished -= device.OnFinished;
        _devices.Remove(device);
        DeviceSources.Remove(device.Item);
        device.Page.Dispose();
        OnPropertyChanged(nameof(IsSyncingAnyIpod));
    }

    /// <summary>A sync that ended after its iPod was unplugged: the page can go now, and its result stays on the status line.</summary>
    private void OnPageFinished(Device device)
    {
        if (!_devices.Contains(device)) return;
        var text = device.Page.ResultText ?? IpodPageText.Disconnected;
        RemoveDevice(device);
        Activity = text;
        // The iPod may have been plugged back in while the sync was ending.
        SyncDevices();
    }

    /// <summary>Selecting an iPod shows its page (and lets it plan its preview); selecting anything else hides it.</summary>
    private void OnSelectedSourceChangedForDevices(SourceItem value)
    {
        var page = value.IsIpod ? _devices.FirstOrDefault(d => ReferenceEquals(d.Item, value))?.Page : null;
        foreach (var device in _devices)
            if (!ReferenceEquals(device.Page, page)) device.Page.IsActive = false;
        if (page is not null) page.IsActive = true;
        _currentIpodPage = page;
        OnPropertyChanged(nameof(CurrentIpodPage));
        OnPropertyChanged(nameof(IsIpodSource));
        OnSelectedSourceChangedForCds(value);
        OnPropertyChanged(nameof(ShowSongList));
        OnPropertyChanged(nameof(CanEditSelection));
        GetInfoCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(ShowCoverFlow));
        OnPropertyChanged(nameof(ShowBrowser));
    }

    /// <summary>Asks every syncing page to stop at its next safe point and waits until they have.</summary>
    public Task StopAllSyncsAsync()
    {
        var syncing = _devices.Where(d => d.Page.IsSyncing).Select(d => d.Page).ToList();
        foreach (var page in syncing) page.StopCommand.Execute(null);
        return Task.WhenAll(syncing.Select(p => WhenEndedAsync(p, nameof(IpodPageViewModel.IsSyncing), () => !p.IsSyncing)));
    }

    /// <summary>Closing Wheelhouse: with no sync and no CD import running, true. During one it asks "Stop the sync?" or
    /// "Stop the import?"; on yes it stops them all at the next safe point and gives true once they have, on no it gives
    /// false (the window stays open) and nothing is stopped. An import that Stop already ended is only waited for. A sync
    /// or import that was started during the wait is asked about in its turn.</summary>
    public async Task<bool> StopSyncsForCloseAsync()
    {
        // Every round waits until all that was running has ended, so only something newly started brings another one.
        while (IsBusyWithDevices)
        {
            var work = _devices.Where(d => d.Page.IsSyncing).Select(d => d.Page.Work).ToList();
            if (work.Contains(IpodWork.Sync)
                && !_ui.Confirm("Stop the sync?", "Wheelhouse is syncing your iPod. Stop at the next safe point and close Wheelhouse? Nothing half-written is left on the iPod."))
                return false;
            if (work.Contains(IpodWork.Remove)
                && !_ui.Confirm("Stop removing from your iPod?", "Wheelhouse is removing playlists or songs from your iPod. Stop at the next safe point and close Wheelhouse? Nothing half-written is left on the iPod."))
                return false;
            if (work.Contains(IpodWork.Restore)
                && !_ui.Confirm("Stop the restore?", "Wheelhouse is restoring your iPod's song list. Stop at the next safe point and close Wheelhouse? Nothing half-written is left on the iPod."))
                return false;
            if (work.Contains(IpodWork.Import)
                && !_ui.Confirm("Stop the import?", "Wheelhouse is importing from your iPod. Stop and close Wheelhouse? Songs already copied stay in your library."))
                return false;
            if (_cds.Any(c => c.Page.IsImporting && !c.Page.IsStopping)
                && !_ui.Confirm("Stop the import?", "Wheelhouse is importing a CD. Stop and close Wheelhouse? Songs already imported stay in your library. Songs that were already read may take a moment to finish."))
                return false;
            await Task.WhenAll(StopAllSyncsAsync(), StopAllImportsAsync()).ConfigureAwait(true);
        }
        return true;
    }

    /// <summary>Waits until a page's sync or import has ended.</summary>
    private static async Task WhenEndedAsync(INotifyPropertyChanged page, string property, Func<bool> hasEnded)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName == property && hasEnded()) ended.TrySetResult();
        };
        page.PropertyChanged += handler;
        try
        {
            if (hasEnded()) ended.TrySetResult();
            await ended.Task.ConfigureAwait(true);
        }
        finally { page.PropertyChanged -= handler; }
    }

    /// <summary>Stops listening and disposes the watcher and every page. Safe to call twice.</summary>
    private void DisposeDevices()
    {
        if (_devicesDisposed) return;
        _devicesDisposed = true;
        DisposeCds();
        if (_ipodWatcher is { } watcher)
        {
            if (_onWatcherChanged is not null) watcher.Changed -= _onWatcherChanged;
            watcher.Dispose();
        }
        foreach (var device in _devices.ToList()) device.Page.Dispose();
        _devices.Clear();
    }
}
