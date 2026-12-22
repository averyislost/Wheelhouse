using System.Diagnostics;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>What the checkup's buttons open. LookUpCover null = there is no online look-up.</summary>
public sealed record CheckupTools(Func<IReadOnlyList<Track>, Task> GetInfo, Func<IReadOnlyList<Track>, Task>? LookUpCover,
    Func<IReadOnlyList<Track>, Task> ChooseCover, Func<IReadOnlyList<Track>, Task> Remove);

/// <summary>One check in the list on the left.</summary>
public sealed class CheckupCheck(CheckupKind kind, string name, string about) : ObservableObject
{
    public CheckupKind Kind { get; } = kind;
    public string Name { get; } = name;
    public string About { get; } = about;

    private string _countText = "…";
    /// <summary>How many it found, without the ignored ones; "…" until it is done.</summary>
    public string CountText
    {
        get => _countText;
        internal set { if (Set(ref _countText, value)) OnPropertyChanged(nameof(Spoken)); }
    }

    /// <summary>For screen readers.</summary>
    public string Spoken => _countText == "…" ? Name : $"{Name}, {_countText}";
}

/// <summary>One line on the right. A duplicate is a heading (<see cref="IsHeading"/>) with its copies under it.</summary>
public sealed class CheckupRow
{
    internal CheckupRow(CheckupFinding finding, bool isIgnored)
    {
        (Finding, IsIgnored, Songs) = (finding, isIgnored, finding.Songs);
        (Title, Subtitle, Note) = (finding.Title, finding.Subtitle, finding.Note);
        IsHeading = finding.Kind == CheckupKind.Duplicates;
    }

    internal CheckupRow(CheckupFinding finding, Track copy, bool isIgnored)
    {
        (Finding, IsIgnored, Songs, IsCopy) = (finding, isIgnored, [copy], true);
        (Title, Subtitle) = (string.IsNullOrWhiteSpace(copy.Album) ? "No album" : copy.Album.Trim(), copy.Path);
        Note = $"{FormatInfo.Describe(copy)} · {TimeFormat.Clock(copy.Duration)}";
    }

    public CheckupFinding Finding { get; }
    public IReadOnlyList<Track> Songs { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Note { get; }
    /// <summary>The song's name above its copies: can't be chosen itself.</summary>
    public bool IsHeading { get; }
    public bool IsCopy { get; }
    public bool IsIgnored { get; }
    /// <summary>For screen readers.</summary>
    public string Spoken => string.Join(", ", new[] { Title, Note, Subtitle, IsIgnored ? "ignored" : "" }.Where(s => s.Length > 0));

    /// <summary>The same line after another check.</summary>
    internal (string, long) Key => (Finding.Keys[0], IsCopy ? Songs[0].Id : IsHeading ? -1 : 0);
}

/// <summary>
/// The Library Checkup window. It changes nothing by itself: the buttons open the usual tools, and what they change is checked again.
/// The checks and the lines are made off the UI thread; everything else here is for the UI thread only.
/// </summary>
public sealed class LibraryCheckupViewModel : ObservableObject, IDisposable
{
    /// <summary>More chosen lines than this aren't chosen again after a check.</summary>
    private const int ChooseAgainUpTo = 500;

    private sealed record View(IReadOnlyList<CheckupRow> Rows, int Found, int Ignored);

    private readonly MusicLibrary _library;
    private readonly IUiServices _ui;
    private readonly CheckupIgnored _ignored;
    private readonly CheckupTools _tools;
    private readonly CheckupFolders _folders;
    private readonly Func<bool> _isScanning;
    private readonly TimeSpan _delay;
    private readonly Timer _timer;
    private readonly object _changesLock = new();
    private readonly HashSet<long> _changed = [];
    private bool _foldersChanged;

    private CancellationTokenSource _stop = new();
    private readonly Dictionary<CheckupKind, IReadOnlyList<CheckupFinding>> _findings = [];
    private IReadOnlyDictionary<CheckupKind, View> _views = new Dictionary<CheckupKind, View>();
    private int _viewVersion;
    private bool _disposed;

    /// <param name="folders">Tests: made-up folders.</param>
    /// <param name="isScanning">A music folder check is running: Remove waits. Call <see cref="ScanningChanged"/> when it changes.</param>
    /// <param name="delay">How long after a change of the library its lines are checked again.</param>
    public LibraryCheckupViewModel(MusicLibrary library, IUiServices ui, CheckupIgnored ignored, CheckupTools tools, CheckupFolders? folders = null,
        Func<bool>? isScanning = null, TimeSpan? delay = null)
    {
        (_library, _ui, _ignored, _tools) = (library, ui, ignored, tools);
        _folders = folders ?? new CheckupFolders();
        _isScanning = isScanning ?? (() => false);
        _delay = delay ?? TimeSpan.FromMilliseconds(300);
        _check = Checks[0];
        LookUpCoverCommand = new RelayCommand(() => Use(_tools.LookUpCover!), () => OneAlbum && _tools.LookUpCover is not null);
        ChooseCoverCommand = new RelayCommand(() => Use(_tools.ChooseCover), () => OneAlbum);
        GetInfoCommand = new RelayCommand(() => Use(_tools.GetInfo), () => !_isWorking && _selected.Count > 0);
        ShowCommand = new RelayCommand(() => Use(ShowAsync), () => !_isWorking && _selected is [{ Finding.NotConnected: false }]);
        RemoveCommand = new RelayCommand(() => Use(_tools.Remove), () => !_isWorking && _selected.Count > 0 && RemoveOffReason is null);
        IgnoreCommand = new RelayCommand(Ignore, () => !_isWorking && _selected.Count > 0);
        CheckAgainCommand = new RelayCommand(() => _ = CheckAgainAsync(), () => !_isWorking && !_isChecking);
        _timer = new Timer(_ => _ui.Post(() => _ = CheckChangesAsync()), null, Timeout.Infinite, Timeout.Infinite);
        _library.Changed += OnLibraryChanged;
    }

    public IReadOnlyList<CheckupCheck> Checks { get; } =
    [
        new(CheckupKind.MissingCovers, "Missing covers", "Albums without a picture in their files or folder."),
        new(CheckupKind.AlbumGaps, "Gaps in albums", "Albums with track numbers missing. Only wanted a few of the songs? Choose Ignore."),
        new(CheckupKind.MissingDetails, "Missing details", "Songs without a title, artist, album, track number, year or genre."),
        new(CheckupKind.MissingFiles, "Missing files", "Songs in your library whose file can't be found."),
        new(CheckupKind.Duplicates, "Possible duplicates", "Songs with the same artist and title and about the same length. A song that is on an album and on a best-of is listed too."),
        new(CheckupKind.LowQuality, "Low quality", "MP3 and WMA under 192 kbps, AAC and Ogg under 128, Opus under 96."),
    ];

    private CheckupCheck _check;
    public CheckupCheck SelectedCheck
    {
        get => _check;
        set
        {
            if (value is null || !Set(ref _check, value)) return;
            foreach (var name in new[] { nameof(ShowsCoverButtons), nameof(ShowsLookUp), nameof(ShowsGetInfo), nameof(ShowsShow), nameof(ShowsRemove) }) OnPropertyChanged(name);
            ShowRows([]);
        }
    }

    // ---------- What is shown ----------

    public IReadOnlyList<CheckupRow> Rows { get; private set; } = [];

    /// <summary>The list was filled again; the view chooses <see cref="Selected"/> in it.</summary>
    public event EventHandler? RowsReplaced;

    private IReadOnlyList<CheckupRow> _selected = [];
    internal IReadOnlyList<CheckupRow> Selected => _selected;
    public IReadOnlyList<CheckupRow> RowsToSelect => _selected;

    /// <summary>The lines chosen in the view (headings don't count).</summary>
    public void Select(IEnumerable<CheckupRow> rows)
    {
        _selected = rows.Where(r => !r.IsHeading).ToList();
        SelectionChanged();
    }

    private bool _showIgnored;
    public bool ShowIgnored
    {
        get => _showIgnored;
        set { if (Set(ref _showIgnored, value)) _ = RefreshAsync(); }
    }

    /// <summary>In place of an empty list.</summary>
    public string EmptyText => Rows.Count > 0 ? ""
        : !_views.TryGetValue(_check.Kind, out var view) ? "Checking…"
        : view.Ignored > 0 ? $"Nothing found, apart from {view.Ignored:N0} you chose to ignore." : "Nothing found.";

    private string? _progress;
    /// <summary>What it is doing, or why Remove is off.</summary>
    public string StatusText => _progress ?? (_isChecking ? "Checking…" : ShowsRemove && _selected.Count > 0 ? RemoveOffReason ?? "" : "");

    private bool _isChecking;
    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (!Set(ref _isChecking, value)) return;
            _progress = null;
            OnPropertyChanged(nameof(StatusText));
            CheckAgainCommand.RaiseCanExecuteChanged();
        }
    }

    // ---------- Buttons ----------

    public bool ShowsCoverButtons => _check.Kind == CheckupKind.MissingCovers;
    public bool ShowsLookUp => ShowsCoverButtons && _tools.LookUpCover is not null;
    public bool ShowsGetInfo => _check.Kind is CheckupKind.AlbumGaps or CheckupKind.MissingDetails or CheckupKind.Duplicates;
    public bool ShowsShow => _check.Kind is CheckupKind.AlbumGaps or CheckupKind.MissingFiles or CheckupKind.Duplicates or CheckupKind.LowQuality;
    public bool ShowsRemove => _check.Kind is CheckupKind.MissingFiles or CheckupKind.Duplicates;

    public RelayCommand LookUpCoverCommand { get; }
    public RelayCommand ChooseCoverCommand { get; }
    public RelayCommand GetInfoCommand { get; }
    public RelayCommand ShowCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand IgnoreCommand { get; }
    public RelayCommand CheckAgainCommand { get; }

    public string IgnoreText => _selected.Count > 0 && _selected.All(r => r.IsIgnored) ? "Stop Ignoring" : "Ignore";

    private bool OneAlbum => !_isWorking && _selected.Count == 1;

    public string? RemoveOffReason =>
        _selected.Any(r => r.Finding.NotConnected) ? "Connect the drive or folder and choose Check Again. To remove a folder for good, use File > Music Folders."
        : _isScanning() ? LibraryRemoval.WaitForScan
        : _selected.Where(r => r.IsCopy).GroupBy(r => r.Finding).Any(g => g.Count() >= g.Key.Songs.Count) ? "Leave at least one copy of each song unselected."
        : null;

    private bool _isWorking;
    /// <summary>A tool is open or saving.</summary>
    public bool IsWorking
    {
        get => _isWorking;
        private set { if (Set(ref _isWorking, value)) SelectionChanged(); }
    }

    /// <summary>For the tests: the last thing a button started, and the last check.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;
    internal Task LastCheck { get; private set; } = Task.CompletedTask;
    internal Task LastRefresh { get; private set; } = Task.CompletedTask;

    private void Use(Func<IReadOnlyList<Track>, Task> tool) => Work = UseAsync(tool);

    private async Task UseAsync(Func<IReadOnlyList<Track>, Task> tool)
    {
        IsWorking = true;
        try { await tool(_selected.SelectMany(r => r.Songs).Distinct().ToList()); }
        finally { IsWorking = false; }
    }

    /// <summary>The first song's file; for a missing one, what is left of its folder.</summary>
    private async Task ShowAsync(IReadOnlyList<Track> songs)
    {
        var path = songs[0].Path;
        var show = await Task.Run(() =>
        {
            if (File.Exists(path)) return path;
            var folder = Path.GetDirectoryName(path);
            while (folder is not null && !Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
            return folder is null ? null : Path.Combine(folder, Path.GetFileName(path));
        });
        if (show is not null) _ui.RevealInExplorer(show);
        else _ui.ShowError("Couldn't open the folder", "The folder and the drive it was on can't be found.");
    }

    private void Ignore()
    {
        var ignore = !_selected.All(r => r.IsIgnored);
        if (!_ignored.Set(_selected.Select(r => r.Finding).Distinct(), ignore))
            _ui.ShowError("Couldn't save that", "Wheelhouse will remember it until you close it, but couldn't save it for the next time.");
        _ = RefreshAsync();
    }

    public void ScanningChanged() => SelectionChanged();

    private void SelectionChanged()
    {
        foreach (var name in new[] { nameof(StatusText), nameof(RemoveOffReason), nameof(IgnoreText) }) OnPropertyChanged(name);
        foreach (var c in new[] { LookUpCoverCommand, ChooseCoverCommand, GetInfoCommand, ShowCommand, RemoveCommand, IgnoreCommand, CheckAgainCommand }) c.RaiseCanExecuteChanged();
    }

    // ---------- Checking ----------

    /// <summary>Checks everything, the disk too.</summary>
    public Task CheckAgainAsync() => LastCheck = CheckAsync(LastCheck, _folders.ForgetAll);

    /// <summary>After a change of the library: only the folders of the changed songs are read again.</summary>
    private Task CheckChangesAsync()
    {
        if (_disposed) return Task.CompletedTask;
        long[] ids;
        bool all;
        lock (_changesLock)
        {
            (ids, all) = ([.. _changed], _foldersChanged);
            _changed.Clear();
            _foldersChanged = false;
        }
        return LastCheck = CheckAsync(LastCheck, () =>
        {
            if (all) _folders.ForgetAll();
            else _folders.Forget(ids.Select(_library.Get).OfType<Track>().Select(CheckupFolders.FolderOf));
        });
    }

    private async Task CheckAsync(Task before, Action forget)
    {
        if (_disposed) return;
        _stop.Cancel();
        var stop = _stop = new CancellationTokenSource();
        var ct = stop.Token;
        IsChecking = true;
        try
        {
            await before;   // stopped above; one at a time looks at the disk
            // Also when this one is stopped as well: what it was told to forget is out of date for the next one too.
            await Task.Run(forget, CancellationToken.None);
            var albums = await Task.Run(() => LibraryQuery.Albums(LibraryQuery.OfKind(_library.Snapshot(), MediaKind.Music)), ct);
            await FoundAsync(await Task.Run(() => new[]
            {
                (CheckupKind.AlbumGaps, LibraryCheckup.AlbumGaps(albums, ct)), (CheckupKind.MissingDetails, LibraryCheckup.MissingDetails(albums, ct)),
                (CheckupKind.Duplicates, LibraryCheckup.Duplicates(albums, ct)), (CheckupKind.LowQuality, LibraryCheckup.LowQuality(albums, ct)),
            }, ct), ct);
            var watched = _library.WatchFolders;
            await FoundAsync(await Task.Run(() =>
            {
                var said = Stopwatch.StartNew();
                _folders.LookAtAll(albums.SelectMany(a => a.Tracks), (done, of) =>
                {
                    if (said.ElapsedMilliseconds < 150) return;
                    said.Restart();
                    _ui.Post(() => { if (!ct.IsCancellationRequested) Say($"Looking at your music files: folder {done:N0} of {of:N0}…"); });
                }, ct);
                return new[]
                {
                    (CheckupKind.MissingCovers, LibraryCheckup.MissingCovers(albums, _folders, ct)), (CheckupKind.MissingFiles, LibraryCheckup.MissingFiles(albums, watched, _folders, ct)),
                };
            }, ct), ct);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_stop, stop)) IsChecking = false;
        }
    }

    private void Say(string text)
    {
        if (!_isChecking) return;
        _progress = text;
        OnPropertyChanged(nameof(StatusText));
    }

    private async Task FoundAsync((CheckupKind Kind, List<CheckupFinding> Findings)[] results, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var (kind, findings) in results) _findings[kind] = findings;
        await RefreshAsync();
    }

    /// <summary>Makes the lines of every check again; only the newest are shown.</summary>
    private Task RefreshAsync() => LastRefresh = RefreshNowAsync();

    private async Task RefreshNowAsync()
    {
        var version = ++_viewVersion;
        var findings = _findings.ToList();
        var withIgnored = _showIgnored;
        var views = await Task.Run(() => findings.ToDictionary(f => f.Key, f => Make(f.Value, withIgnored)));
        if (version != _viewVersion || _disposed) return;
        _views = views;
        foreach (var check in Checks)
            if (views.TryGetValue(check.Kind, out var view)) check.CountText = view.Found.ToString("N0");
        ShowRows(_selected);
    }

    private View Make(IReadOnlyList<CheckupFinding> findings, bool withIgnored)
    {
        var rows = new List<CheckupRow>(findings.Count);
        var ignored = 0;
        foreach (var finding in findings)
        {
            var isIgnored = _ignored.Has(finding);
            if (isIgnored) ignored++;
            if (isIgnored && !withIgnored) continue;
            rows.Add(new CheckupRow(finding, isIgnored));
            if (finding.Kind == CheckupKind.Duplicates) rows.AddRange(finding.Songs.Select(s => new CheckupRow(finding, s, isIgnored)));
        }
        return new View(rows, findings.Count - ignored, ignored);
    }

    /// <summary>Shows the chosen check's lines. <paramref name="before"/> stay chosen; when they are gone, the line that took their place is.</summary>
    private void ShowRows(IReadOnlyList<CheckupRow> before)
    {
        var at = before.Count == 0 ? -1 : Rows.TakeWhile(r => !ReferenceEquals(r, before[0])).Count();
        Rows = _views.TryGetValue(_check.Kind, out var view) ? view.Rows : [];
        if (before.Count is 0 or > ChooseAgainUpTo) _selected = [];
        else
        {
            var keys = before.Select(r => r.Key).ToHashSet();
            _selected = Rows.Where(r => !r.IsHeading && keys.Contains(r.Key)).ToList();
            if (_selected.Count == 0 && (Rows.Skip(at).FirstOrDefault(r => !r.IsHeading) ?? Rows.LastOrDefault()) is { } next) _selected = [next];
        }
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(EmptyText));
        RowsReplaced?.Invoke(this, EventArgs.Empty);
        SelectionChanged();
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        // Plays and ratings change nothing here, nor do playlists.
        if (_disposed || e.Kind is LibraryChangeKind.StatsUpdated or LibraryChangeKind.PlaylistsChanged) return;
        lock (_changesLock)
        {
            _changed.UnionWith(e.TrackIds);
            _foldersChanged |= e.Kind is LibraryChangeKind.WatchFoldersChanged or LibraryChangeKind.Reloaded;
        }
        try { _timer.Change(_delay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }     // the window just closed
    }

    /// <summary>The window closed: a check that is running stops.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _library.Changed -= OnLibraryChanged;
        _stop.Cancel();
        _timer.Dispose();
    }
}
