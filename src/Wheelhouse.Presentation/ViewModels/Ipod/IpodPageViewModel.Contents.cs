using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>What keeps an iPod's page busy.</summary>
public enum IpodWork { Sync, Import, RemovePlaylists }

/// <summary>
/// The On This iPod tab: when its lists are made again, and running what it starts (importing songs and playlists, removing
/// playlists). The lists and ticks are in <see cref="IpodContentsViewModel"/>. Like a sync, each of these sets
/// <see cref="IsSyncing"/>, so only one thing runs at a time and Stop, progress, unplugging and closing work the same.
/// </summary>
public sealed partial class IpodPageViewModel
{
    private bool _contentsStale = true;
    private int _contentsVersion;

    /// <summary>The On This iPod tab.</summary>
    public IpodContentsViewModel Contents { get; }

    private bool _showsContents;
    /// <summary>The On This iPod tab is in front.</summary>
    public bool ShowsContents
    {
        get => _showsContents;
        set
        {
            if (!Set(ref _showsContents, value)) return;
            OnPropertyChanged(nameof(ShowsSync));
            OnPropertyChanged(nameof(ShowsResult));
            if (value && _contentsStale) ScheduleContents();
        }
    }

    /// <summary>The Sync tab is in front.</summary>
    public bool ShowsSync { get => !_showsContents; set => ShowsContents = !value; }

    /// <summary>Compares the iPod with the library again, in the background; later, if the tab can't be seen now.</summary>
    private void ScheduleContents()
    {
        if (!_showsContents || !IsActive || IsSyncing || IsLoading || _look is not { } look)
        {
            _contentsStale = true;
            return;
        }
        _contentsStale = false;
        var version = Next(ref _contentsVersion);
        var record = _record;
        Contents.IsWorking = true;
        StartJob(Contents.IsReady ? Options.Debounce : TimeSpan.Zero, () => Is(ref _contentsVersion, version), () =>
        {
            var contents = IpodContents.Make(look.Snapshot, _library.Snapshot(), _library.Playlists, record);
            return () =>
            {
                Contents.IsWorking = false;
                Contents.Show(look.Snapshot, contents);
            };
        });
    }

    /// <summary>Why nothing can be copied from this iPod now, or null.</summary>
    internal string? WhyNotRead() =>
        _disposed || IsUnplugged ? IpodPageText.Disconnected
        : IsSyncing ? IpodPageText.BusyNow
        : IsEjected ? IpodPageText.Ejected
        : IsEjecting ? IpodPageText.Ejecting
        : LoadProblem ?? (IsLoading || _look is null ? IpodPageText.Reading : null);

    /// <summary>The snapshot is what was last read from the iPod.</summary>
    internal bool IsLatest(IpodSnapshot? snapshot) => snapshot is not null && ReferenceEquals(snapshot, _look?.Snapshot);

    /// <summary>Why playlists can't be removed from this iPod now, or null: what a sync needs, but not a library.</summary>
    internal string? WhyNotChange() => WhyNotRead() ?? (WhyNoOverview() is { } reason && reason != IpodPageText.LibraryEmpty ? reason : null);

    /// <summary>"Kept off this iPod: Gym. …" on the Sync tab, so a playlist that doesn't sync isn't a riddle.</summary>
    private string? KeptOffNotice()
    {
        if (_record is not { KeptOffPlaylists.Count: > 0 } record) return null;
        var names = _library.Playlists.Where(p => record.KeptOffPlaylists.Contains(p.Id)).Select(p => p.Name).ToList();
        return names.Count == 0 ? null : IpodPageText.KeptOff(names);
    }

    internal IpodImportRequest ImportRequest(IpodSnapshot snapshot, IpodContents contents, IReadOnlyList<ulong> songs,
        IReadOnlyList<IpodListedPlaylist> playlists, bool complete) =>
        new(snapshot, contents, songs, playlists, complete, ImportFolder, IpodImportSettings.Layout(Options.Settings), Options.Zone);

    internal string? ImportFolder => IpodImportSettings.Folder(Options.Settings, _library.WatchFolders);
    internal string? PickImportFolder() => _ui.PickFolder("Choose the folder to copy songs from your iPod to");

    /// <summary>Copies songs and makes playlists, then notes in the iPod's record what came from where.</summary>
    internal Task ImportAsync(IpodImportRequest request)
    {
        var identity = _identity;
        IpodImportNotes? notes = null;
        return RunWorkAsync(IpodWork.Import, "Starting the import…", (progress, ct) =>
        {
            var outcome = new IpodImporter(_library, _access).Run(request, progress, ct);
            notes = outcome.Notes;
            if (identity is null || !notes.Any) return outcome.Result;
            var noted = false;
            try { noted = _access.SaveImported(identity, notes); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            return noted ? outcome.Result : outcome.Result with { Problems = [.. outcome.Result.Problems, IpodPageText.NotNoted] };
        }, () => TakeInImported(notes));
    }

    /// <summary>The choices on screen get the same ticks as the record: "Selected music" keeps what was imported.</summary>
    private void TakeInImported(IpodImportNotes? notes)
    {
        if (notes is not { Any: true } || !_choicesLoaded) return;
        if (_selection.FollowIpod)
        {
            // The ticks are what is on the iPod: the reload that follows works them out again.
            _followStart = _followStart.Clone();
            notes.Tick(_followStart);
            _choicesLoaded = false;
            return;
        }
        var selection = _selection.Clone();
        notes.Tick(selection);
        _selection = selection;
        _selectionVersion++;
    }

    /// <summary>Asks, then takes playlists off the iPod right away.</summary>
    internal Task RemovePlaylistsAsync(IReadOnlyList<IpodListedPlaylist> playlists)
    {
        if (playlists.Count == 0 || WhyNotChange() is not null || _identity is not { } identity) return Task.CompletedTask;
        if (!_ui.Confirm(IpodPageText.RemovePlaylistsTitle(playlists), IpodPageText.RemovePlaylistsQuestion(playlists))) return Task.CompletedTask;
        // The question is modal, but an unplug can still close this page while it is open.
        if (WhyNotChange() is not null) return Task.CompletedTask;
        var remove = playlists.Select(p => new IpodPlaylistToRemove(p.Id, p.Name, p.LibraryPlaylist?.Id)).ToList();
        return RunWorkAsync(IpodWork.RemovePlaylists, "Removing from your iPod…", (progress, ct) => _access.RemovePlaylists(Root, identity, remove, progress, ct));
    }

    /// <summary>A playlist that was kept off the iPod may be synced again.</summary>
    internal async Task AllowPlaylistAsync(Playlist playlist)
    {
        if (WhyNotRead() is not null || _identity is not { } identity) return;
        string? error = null;
        await FlushChoicesAsync().ConfigureAwait(true);
        var allow = Task.Run(() =>
        {
            try { if (!_access.AllowPlaylist(identity, playlist.Id)) error = IpodPageText.SyncFirst; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { error = e.Message; }
        });
        Track(allow);
        await allow.ConfigureAwait(true);
        if (_disposed || IsSyncing) return;   // a sync started meanwhile reads the record itself, and the reload after it
        ShowResult(error ?? IpodPageText.Allowed(playlist.Name), problem: error is not null, ofContents: true);
        Problems = [];
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Runs one import or removal like a sync, shows how it ended and reads the iPod again.</summary>
    private async Task RunWorkAsync(IpodWork kind, string step, Func<IProgress<IpodSyncProgress>, CancellationToken, IpodWorkResult> work, Action? whenDone = null)
    {
        if (WhyNotRead() is not null) return;
        var cts = StartWork(kind, step);
        IpodWorkResult result;
        try
        {
            await FlushChoicesAsync().ConfigureAwait(true);
            var progress = new CoalescingProgress(this);
            result = await Task.Run(() => work(progress, cts.Token)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            result = new IpodWorkResult(false, IpodPageText.WorkStopped(e.Message), []);
        }
        Task? load = null;
        lock (_applyGate)
        {
            _syncCts = null;
            IsStopping = false;
            if (!_disposed)
            {
                var failed = !result.Done && !cts.IsCancellationRequested;
                LastSyncFailed = failed;
                ShowResult(result.Message, problem: failed, ofContents: true);
                Problems = result.Problems;
                whenDone?.Invoke();
                _contentsStale = true;
                if (!IsUnplugged) load = LoadAsync();
            }
            IsSyncing = false;
        }
        if (_disposed) return;
        if (IsUnplugged) Finished?.Invoke(this, EventArgs.Empty);
        else if (load is not null) await load.ConfigureAwait(true);
    }
}
