using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>A library song offered for "Pair with". <see cref="IsTaken"/>: another row in the dialog is already paired with it.</summary>
public sealed record IpodPairCandidate(Track Song, string Label, bool IsPossibleMatch, bool IsTaken);

/// <summary>One iPod song in the Review dialog: Keep (the default), Remove, or paired with a library song.</summary>
public sealed class IpodReviewRowViewModel : ObservableObject
{
    private readonly Action<IpodReviewRowViewModel, long?> _pairChanged;
    private bool _isKeep = true;
    private bool _isRemove;
    private Track? _paired;

    internal IpodReviewRowViewModel(IpodReviewItem item, Action<IpodReviewRowViewModel, long?> pairChanged)
    {
        var song = item.OnIpod;
        PersistentId = song.DbTrackId;
        Title = string.IsNullOrWhiteSpace(song.Title) ? "(untitled)" : song.Title.Trim();
        Artist = song.Artist?.Trim() ?? "";
        Album = song.Album?.Trim() ?? "";
        LengthText = song.LengthMs == 0 ? "" : TimeFormat.Clock(TimeSpan.FromMilliseconds(song.LengthMs));
        Reason = IpodPageText.ReviewReason(item.Candidates.Count);
        Candidates = item.Candidates;
        _pairChanged = pairChanged;
    }

    public ulong PersistentId { get; }
    public string Title { get; }
    public string Artist { get; }
    public string Album { get; }
    public string LengthText { get; }
    /// <summary>"Not in your library" or "2 possible matches in your library".</summary>
    public string Reason { get; }
    public IReadOnlyList<Track> Candidates { get; }

    /// <summary>Radio: keep the song on the iPod. Choosing it clears a pairing. Setting false does nothing (choose another option instead).</summary>
    public bool IsKeep
    {
        get => _isKeep;
        set
        {
            if (value) Choose(keep: true, remove: false, paired: null);
        }
    }

    /// <summary>Radio: remove the song from the iPod. Choosing it clears a pairing.</summary>
    public bool IsRemove
    {
        get => _isRemove;
        set
        {
            if (value) Choose(keep: false, remove: true, paired: null);
        }
    }

    public bool IsPaired => _paired is not null;

    /// <summary>"Paired with: Song - Artist", or null.</summary>
    public string? PairedLabel => _paired is { } song ? "Paired with: " + IpodSyncPlanner.Label(song) : null;

    internal long? PairedSongId => _paired?.Id;

    internal ReviewChoice Choice => _isRemove ? ReviewChoice.Remove : _paired is not null ? ReviewChoice.PairWith : ReviewChoice.Keep;

    internal void PairWith(Track song) => Choose(keep: false, remove: false, paired: song);

    /// <summary>Sets the state while the dialog is being built (no callbacks).</summary>
    internal void Restore(ReviewChoice choice, Track? paired)
    {
        if (choice == ReviewChoice.Remove) (_isKeep, _isRemove) = (false, true);
        else if (choice == ReviewChoice.PairWith && paired is not null) (_isKeep, _paired) = (false, paired);
    }

    private void Choose(bool keep, bool remove, Track? paired)
    {
        var old = _paired?.Id;
        if (_isKeep == keep && _isRemove == remove && old == paired?.Id) return;
        _isKeep = keep;
        _isRemove = remove;
        _paired = paired;
        OnPropertyChanged(nameof(IsKeep));
        OnPropertyChanged(nameof(IsRemove));
        if (old != paired?.Id)
        {
            OnPropertyChanged(nameof(IsPaired));
            OnPropertyChanged(nameof(PairedLabel));
            _pairChanged(this, old);
        }
    }
}

/// <summary>
/// The Review dialog (spec "Review dialog"): iPod songs Wheelhouse can't place. Each can be kept, removed or paired
/// with a library song. A library song can be paired with only one row, so duplicates are never made by hand.
/// </summary>
public sealed class IpodReviewViewModel : ObservableObject
{
    private const int MaxSearchResults = 100;

    private readonly MusicLibrary _library;
    /// <summary>Where search results are applied (the UI thread in the app; null in tests, where they apply directly).</summary>
    private readonly SynchronizationContext? _context;
    /// <summary>Library song id → the row paired with it (UI thread only).</summary>
    private readonly Dictionary<long, IpodReviewRowViewModel> _pairedBy = [];
    /// <summary>Library songs paired earlier with iPod songs that aren't rows here (paired songs leave Review). They
    /// stay taken, so one library song is never paired with two iPod songs.</summary>
    private readonly HashSet<long> _takenOutside = [];
    private readonly object _searchGate = new();
    private int _searchVersion;
    private Task _search = Task.CompletedTask;
    private IReadOnlyList<Track> _searchResults = [];

    private IpodReviewViewModel(MusicLibrary library, SynchronizationContext? context)
    {
        _library = library;
        _context = context;
        KeepAllCommand = new RelayCommand(() => { foreach (var row in Rows) row.IsKeep = true; });
        RemoveAllCommand = new RelayCommand(() => { foreach (var row in Rows) row.IsRemove = true; });
        PairCommand = new RelayCommand(p => SelectedRow!.PairWith(((IpodPairCandidate)p!).Song), CanPair);
        ClearPairCommand = new RelayCommand(() => SelectedRow!.IsKeep = true, () => SelectedRow is { IsPaired: true });
    }

    /// <summary>Builds the rows off the UI thread (a first sync can list thousands). Call it on the UI thread.</summary>
    public static Task<IpodReviewViewModel> CreateAsync(IReadOnlyList<IpodReviewItem> items,
        IReadOnlyDictionary<ulong, ReviewChoice> choices, IReadOnlyDictionary<ulong, long> pairs, MusicLibrary library)
    {
        var context = SynchronizationContext.Current;
        return Task.Run(() =>
        {
            var vm = new IpodReviewViewModel(library, context) { BuiltOnThread = Environment.CurrentManagedThreadId };
            var rows = new List<IpodReviewRowViewModel>(items.Count);
            var rowIds = items.Select(i => i.OnIpod.DbTrackId).ToHashSet();
            foreach (var (pid, songId) in pairs)
                if (!rowIds.Contains(pid) && (!choices.TryGetValue(pid, out var c) || c == ReviewChoice.PairWith)) vm._takenOutside.Add(songId);
            foreach (var item in items)
            {
                var row = new IpodReviewRowViewModel(item, vm.OnPairChanged);
                if (choices.TryGetValue(row.PersistentId, out var choice))
                {
                    Track? paired = null;
                    if (choice == ReviewChoice.PairWith && pairs.TryGetValue(row.PersistentId, out var id)
                        && !vm._pairedBy.ContainsKey(id) && !vm._takenOutside.Contains(id)) paired = library.Get(id);
                    row.Restore(choice, paired);
                    if (row.PairedSongId is { } pairedId) vm._pairedBy[pairedId] = row;
                }
                rows.Add(row);
            }
            vm.Rows = rows;
            vm.Summary = IpodPageText.ReviewSummary(rows.Count);
            return vm;
        });
    }

    /// <summary>Tests only: the thread the rows were built on.</summary>
    internal int BuiltOnThread { get; private init; }

    public string Summary { get; private set; } = "";
    public IReadOnlyList<IpodReviewRowViewModel> Rows { get; private set; } = [];

    private IpodReviewRowViewModel? _selectedRow;
    public IpodReviewRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!Set(ref _selectedRow, value)) return;
            RebuildResults();
            ClearPairCommand.RaiseCanExecuteChanged();
        }
    }

    private string _pairSearch = "";
    /// <summary>Searches the library in the background (first 100 matches; the latest search wins).</summary>
    public string PairSearch
    {
        get => _pairSearch;
        set
        {
            if (Set(ref _pairSearch, value ?? "")) StartSearch(_pairSearch);
        }
    }

    private IReadOnlyList<IpodPairCandidate> _pairResults = [];
    /// <summary>The selected row's possible matches first, then the search results.</summary>
    public IReadOnlyList<IpodPairCandidate> PairResults { get => _pairResults; private set => Set(ref _pairResults, value); }

    public RelayCommand KeepAllCommand { get; }
    public RelayCommand RemoveAllCommand { get; }
    /// <summary>Parameter: an <see cref="IpodPairCandidate"/> that isn't taken.</summary>
    public RelayCommand PairCommand { get; }
    /// <summary>Back to Keep.</summary>
    public RelayCommand ClearPairCommand { get; }

    /// <summary>Every row's choice (Keep included).</summary>
    public IReadOnlyDictionary<ulong, ReviewChoice> Choices
    {
        get
        {
            var choices = new Dictionary<ulong, ReviewChoice>(Rows.Count);
            foreach (var row in Rows) choices[row.PersistentId] = row.Choice;
            return choices;
        }
    }

    /// <summary>iPod persistent id → library song id, for the paired rows.</summary>
    public IReadOnlyDictionary<ulong, long> Pairs
    {
        get
        {
            var pairs = new Dictionary<ulong, long>();
            foreach (var row in Rows)
                if (row.PairedSongId is { } id) pairs[row.PersistentId] = id;
            return pairs;
        }
    }

    /// <summary>Waits for the latest search (and any started while waiting).</summary>
    public async Task WhenSearchDoneAsync()
    {
        while (true)
        {
            Task search;
            lock (_searchGate) search = _search;
            await search.ConfigureAwait(false);
            lock (_searchGate)
                if (ReferenceEquals(search, _search)) return;
        }
    }

    private bool IsTakenFor(long songId, IpodReviewRowViewModel? row) =>
        _takenOutside.Contains(songId) || (_pairedBy.TryGetValue(songId, out var owner) && !ReferenceEquals(owner, row));

    private bool CanPair(object? parameter) =>
        parameter is IpodPairCandidate c && SelectedRow is { } row && !c.IsTaken && !IsTakenFor(c.Song.Id, row);

    private void OnPairChanged(IpodReviewRowViewModel row, long? oldId)
    {
        if (oldId is { } old && _pairedBy.TryGetValue(old, out var owner) && ReferenceEquals(owner, row)) _pairedBy.Remove(old);
        if (row.PairedSongId is { } id) _pairedBy[id] = row;
        RebuildResults();
        ClearPairCommand.RaiseCanExecuteChanged();
    }

    /// <summary>At most the selected row's candidates plus 100 search results: cheap enough for the UI thread.</summary>
    private void RebuildResults()
    {
        var row = SelectedRow;
        var list = new List<IpodPairCandidate>();
        var seen = new HashSet<long>();
        if (row is not null)
            foreach (var song in row.Candidates)
                if (seen.Add(song.Id)) list.Add(Candidate(song, true, row));
        foreach (var song in _searchResults)
            if (seen.Add(song.Id)) list.Add(Candidate(song, false, row));
        PairResults = list;
        PairCommand.RaiseCanExecuteChanged();
    }

    private IpodPairCandidate Candidate(Track song, bool possibleMatch, IpodReviewRowViewModel? row) =>
        new(song, IpodSyncPlanner.Label(song) + (string.IsNullOrWhiteSpace(song.Album) ? "" : " · " + song.Album), possibleMatch,
            IsTakenFor(song.Id, row));

    private void StartSearch(string text)
    {
        var version = Interlocked.Increment(ref _searchVersion);
        var task = Task.Run(async () =>
        {
            IReadOnlyList<Track> found = string.IsNullOrWhiteSpace(text)
                ? []
                : LibraryQuery.Search(_library.Snapshot(), text).Take(MaxSearchResults).ToList();
            if (Volatile.Read(ref _searchVersion) != version) return;
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Apply()
            {
                try
                {
                    if (Volatile.Read(ref _searchVersion) != version) return;
                    _searchResults = found;
                    RebuildResults();
                }
                finally { applied.TrySetResult(); }
            }
            if (_context is { } context) context.Post(_ => Apply(), null);
            else Apply();
            await applied.Task.ConfigureAwait(false);
        });
        lock (_searchGate) _search = task;
    }
}
