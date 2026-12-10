using System.Globalization;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The Selected picker: four tick-box lists, one search box, "Show selected only" and the total.</summary>
public sealed partial class IpodPageViewModel
{
    private static readonly IReadOnlyList<IpodPickerRowViewModel> NoRows = [];

    /// <summary>Every row of each list (indexed by <see cref="IpodPickerList"/>), before search.</summary>
    private IReadOnlyList<IpodPickerRowViewModel>[] _allRows = [NoRows, NoRows, NoRows, NoRows];
    private IReadOnlyList<IpodPickerRowViewModel>[] _shownRows = [NoRows, NoRows, NoRows, NoRows];
    private int[] _tickedCounts = new int[4];
    private int _rowsVersion;
    private int _filterVersion;
    private int _totalVersion;
    /// <summary>Goes up with every selection change, so a rows build made from an older selection is redone.</summary>
    private int _selectionVersion;
    private bool _rowsStale;

    public IReadOnlyList<IpodPickerRowViewModel> Playlists => _shownRows[(int)IpodPickerList.Playlists];
    public IReadOnlyList<IpodPickerRowViewModel> Artists => _shownRows[(int)IpodPickerList.Artists];
    public IReadOnlyList<IpodPickerRowViewModel> Genres => _shownRows[(int)IpodPickerList.Genres];
    public IReadOnlyList<IpodPickerRowViewModel> Albums => _shownRows[(int)IpodPickerList.Albums];

    /// <summary>"Select all" above a list; the parameter is the <see cref="IpodPickerList"/>.</summary>
    public RelayCommand TickAllCommand { get; }
    /// <summary>"Unselect all" above a list; the parameter is the <see cref="IpodPickerList"/>.</summary>
    public RelayCommand UntickAllCommand { get; }

    public string PlaylistsHeader => Header("Playlists", IpodPickerList.Playlists);
    public string ArtistsHeader => Header("Artists", IpodPickerList.Artists);
    public string GenresHeader => Header("Genres", IpodPickerList.Genres);
    public string AlbumsHeader => Header("Albums", IpodPickerList.Albums);

    /// <summary>"Playlists (3 of 11 selected)".</summary>
    private string Header(string name, IpodPickerList list)
    {
        var culture = CultureInfo.CurrentCulture;
        return $"{name} ({_tickedCounts[(int)list].ToString("N0", culture)} of {_allRows[(int)list].Count.ToString("N0", culture)} selected)";
    }

    private string _pickerSearch = "";
    /// <summary>One box filters all four lists (part of the label, any case).</summary>
    public string PickerSearch
    {
        get => _pickerSearch;
        set
        {
            if (Set(ref _pickerSearch, value ?? "")) ScheduleFilter();
        }
    }

    private bool _showSelectedOnly;
    public bool ShowSelectedOnly
    {
        get => _showSelectedOnly;
        set
        {
            if (Set(ref _showSelectedOnly, value)) ScheduleFilter();
        }
    }

    private string _pickerTotalText = "";
    /// <summary>"1,204 songs · 5.1 GB · fits".</summary>
    public string PickerTotalText { get => _pickerTotalText; private set => Set(ref _pickerTotalText, value); }

    private bool _pickerFits = true;
    public bool PickerFits { get => _pickerFits; private set => Set(ref _pickerFits, value); }

    /// <summary>Builds every row in the background from the library and the current selection (debounced).</summary>
    private void ScheduleRowsBuild()
    {
        if (_look is null) return;
        _rowsStale = false;
        var version = Next(ref _rowsVersion);
        var selection = _selection.Clone();
        var selectionVersion = _selectionVersion;
        var (search, selectedOnly) = (_pickerSearch, _showSelectedOnly);
        StartJob(Options.Debounce, () => Is(ref _rowsVersion, version), () =>
        {
            var rows = IpodSyncSelection.PickerRows(_library, selection);
            IReadOnlyList<IpodPickerRowViewModel>[] all =
            [
                MakeRows(IpodPickerList.Playlists, rows.Playlists), MakeRows(IpodPickerList.Artists, rows.Artists),
                MakeRows(IpodPickerList.Genres, rows.Genres), MakeRows(IpodPickerList.Albums, rows.Albums),
            ];
            var counts = all.Select(list => list.Count(r => r.IsTicked)).ToArray();
            var shown = Filter(all, search, selectedOnly);
            return () =>
            {
                // A tick made while this was being built isn't in these rows: build them again.
                if (selectionVersion != _selectionVersion)
                {
                    ScheduleRowsBuild();
                    return;
                }
                _allRows = all;
                _tickedCounts = counts;
                Next(ref _filterVersion);
                if (search == _pickerSearch && selectedOnly == _showSelectedOnly) ShowRows(shown);
                else ScheduleFilter();
                RaiseHeaders();
            };
        });
    }

    private IReadOnlyList<IpodPickerRowViewModel> MakeRows(IpodPickerList list, IReadOnlyList<IpodPickerRow> rows) =>
        rows.Select(r => new IpodPickerRowViewModel(list, r, OnPickerRowTicked)).ToList();

    /// <summary>Applies the search and "Show selected only" in the background (latest wins). Rows stay the same objects.</summary>
    private void ScheduleFilter()
    {
        var version = Next(ref _filterVersion);
        var (all, search, selectedOnly) = (_allRows, _pickerSearch, _showSelectedOnly);
        StartJob(TimeSpan.Zero, () => Is(ref _filterVersion, version), () =>
        {
            Options.BeforeFilter?.Invoke(search);
            var shown = Filter(all, search, selectedOnly);
            return () => ShowRows(shown);
        });
    }

    private static IReadOnlyList<IpodPickerRowViewModel>[] Filter(IReadOnlyList<IpodPickerRowViewModel>[] all, string search, bool selectedOnly)
    {
        var text = search.Trim();
        if (text.Length == 0 && !selectedOnly) return all;
        return all.Select(list => (IReadOnlyList<IpodPickerRowViewModel>)list
            .Where(r => (!selectedOnly || r.IsTicked) && (text.Length == 0 || r.Label.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
            .ToList()).ToArray();
    }

    private void ShowRows(IReadOnlyList<IpodPickerRowViewModel>[] shown)
    {
        _shownRows = shown;
        OnPropertyChanged(nameof(Playlists));
        OnPropertyChanged(nameof(Artists));
        OnPropertyChanged(nameof(Genres));
        OnPropertyChanged(nameof(Albums));
        ScheduleShownCounts();
    }

    // ---------- Tick all / Untick all under each list ----------

    /// <summary>How many of each list's shown rows are ticked (worked out in the background), for the buttons' on/off.</summary>
    private int[] _shownTicked = new int[4];
    private int _countsVersion;

    /// <summary>Counts the ticked shown rows off the UI thread (latest wins), then updates the buttons.</summary>
    private void ScheduleShownCounts()
    {
        var version = Next(ref _countsVersion);
        var shown = _shownRows;
        StartJob(TimeSpan.Zero, () => Is(ref _countsVersion, version), () =>
        {
            var counts = shown.Select(list => list.Count(r => r.IsTicked)).ToArray();
            return () =>
            {
                if (!ReferenceEquals(shown, _shownRows)) return;
                _shownTicked = counts;
                RaiseListTickCommands();
            };
        });
    }

    private void RaiseListTickCommands()
    {
        TickAllCommand.RaiseCanExecuteChanged();
        UntickAllCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(PlaylistsAllSelected));
        OnPropertyChanged(nameof(ArtistsAllSelected));
        OnPropertyChanged(nameof(GenresAllSelected));
        OnPropertyChanged(nameof(AlbumsAllSelected));
    }

    // ---------- The check box beside each list heading ----------

    /// <summary>
    /// The heading check box for one list: true when every shown row is selected, false when none is (or the list
    /// shows nothing), null (a dash) when some are. Setting true selects every shown row, false unselects them.
    /// </summary>
    public bool? PlaylistsAllSelected { get => AllSelected(IpodPickerList.Playlists); set => SetAllSelected(IpodPickerList.Playlists, value); }
    /// <inheritdoc cref="PlaylistsAllSelected"/>
    public bool? ArtistsAllSelected { get => AllSelected(IpodPickerList.Artists); set => SetAllSelected(IpodPickerList.Artists, value); }
    /// <inheritdoc cref="PlaylistsAllSelected"/>
    public bool? GenresAllSelected { get => AllSelected(IpodPickerList.Genres); set => SetAllSelected(IpodPickerList.Genres, value); }
    /// <inheritdoc cref="PlaylistsAllSelected"/>
    public bool? AlbumsAllSelected { get => AllSelected(IpodPickerList.Albums); set => SetAllSelected(IpodPickerList.Albums, value); }

    private bool? AllSelected(IpodPickerList list)
    {
        var i = (int)list;
        var (ticked, shown) = (_shownTicked[i], _shownRows[i].Count);
        if (shown == 0 || ticked == 0) return false;
        return ticked >= shown ? true : null;
    }

    private void SetAllSelected(IpodPickerList list, bool? value)
    {
        // A check box with no third state only ever sends true or false; treat anything else as "select all".
        SetListTicked(list, value != false);
        RaiseListTickCommands();
    }

    private static IpodPickerList? ListOf(object? parameter) => parameter switch
    {
        IpodPickerList list => list,
        string text when Enum.TryParse<IpodPickerList>(text, out var list) => list,
        _ => null,
    };

    /// <summary>Tick all is on while some shown row is unticked; Untick all while some shown row is ticked. Both off during a sync.</summary>
    private bool CanSetListTicked(object? parameter, bool on)
    {
        if (IsSyncing || ListOf(parameter) is not { } list) return false;
        var i = (int)list;
        return on ? _shownTicked[i] < _shownRows[i].Count : _shownTicked[i] > 0;
    }

    /// <summary>
    /// "Tick all" / "Untick all" under one list: changes only the rows that list shows now (after search and "Show
    /// selected only"), as one selection change, then one total, one re-plan and one choices save.
    /// </summary>
    private void SetListTicked(object? parameter, bool on)
    {
        if (IsSyncing || ListOf(parameter) is not { } list) return;
        var changed = _shownRows[(int)list].Where(r => r.IsTicked != on).ToList();
        if (changed.Count == 0) return;
        var selection = _selection.Clone();
        if (list == IpodPickerList.Playlists)
        {
            var ids = new HashSet<long>();
            foreach (var row in changed.ToList())
            {
                if (long.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) ids.Add(id);
                else changed.Remove(row);   // not a playlist Wheelhouse can sync: leave it unticked
            }
            selection.PlaylistIds.RemoveAll(ids.Contains);
            if (on) selection.PlaylistIds.AddRange(ids);
        }
        else
        {
            var keys = list switch
            {
                IpodPickerList.Artists => selection.Artists,
                IpodPickerList.Genres => selection.Genres,
                _ => selection.AlbumKeys,
            };
            var changing = new HashSet<string>(changed.Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
            keys.RemoveAll(changing.Contains);
            if (on) keys.AddRange(changed.Select(r => r.Key));
        }
        if (changed.Count == 0) return;
        foreach (var row in changed) row.ShowTicked(on);
        _selection = selection;
        _selectionVersion++;
        _choicesTouched = true;
        _tickedCounts[(int)list] = Math.Max(0, _tickedCounts[(int)list] + (on ? changed.Count : -changed.Count));
        RaiseHeaders();
        ScheduleShownCounts();
        ScheduleTotal();
        ScheduleReplan();
        ScheduleSaveChoices();
    }

    private void RaiseHeaders()
    {
        OnPropertyChanged(nameof(PlaylistsHeader));
        OnPropertyChanged(nameof(ArtistsHeader));
        OnPropertyChanged(nameof(GenresHeader));
        OnPropertyChanged(nameof(AlbumsHeader));
    }

    /// <summary>A row was ticked or unticked: a new selection with that key added or removed, then total, plan and save.</summary>
    private void OnPickerRowTicked(IpodPickerRowViewModel row)
    {
        var selection = _selection.Clone();
        var on = row.IsTicked;
        switch (row.List)
        {
            case IpodPickerList.Playlists:
                if (!long.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                {
                    row.ShowTicked(false);   // not a playlist Wheelhouse can sync: don't leave the box looking ticked
                    return;
                }
                selection.PlaylistIds.RemoveAll(x => x == id);
                if (on) selection.PlaylistIds.Add(id);
                break;
            case IpodPickerList.Artists: Toggle(selection.Artists, row.Key, on); break;
            case IpodPickerList.Genres: Toggle(selection.Genres, row.Key, on); break;
            case IpodPickerList.Albums: Toggle(selection.AlbumKeys, row.Key, on); break;
        }
        _selection = selection;
        _selectionVersion++;
        _choicesTouched = true;
        _tickedCounts[(int)row.List] = Math.Max(0, _tickedCounts[(int)row.List] + (on ? 1 : -1));
        RaiseHeaders();
        ScheduleShownCounts();
        ScheduleTotal();
        ScheduleReplan();
        ScheduleSaveChoices();
    }

    private static void Toggle(List<string> keys, string key, bool on)
    {
        keys.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (on) keys.Add(key);
    }

    /// <summary>Works out the picker total in the background: ticked songs counted once, and whether they fit.</summary>
    private void ScheduleTotal()
    {
        if (_look is null) return;
        var version = Next(ref _totalVersion);
        var selection = _selection.Clone();
        var capacity = _baseCapacity;
        StartJob(Options.Debounce, () => Is(ref _totalVersion, version), () =>
        {
            var chosen = IpodSyncSelection.Chosen(_library, IpodSyncMode.Selected, selection);
            var (songs, bytes) = IpodSyncSelection.Totals(_library, chosen);
            var fits = capacity.SelectionFits(bytes);
            var text = IpodPageText.PickerTotal(songs, bytes, fits);
            return () =>
            {
                PickerTotalText = text;
                PickerFits = fits;
            };
        });
    }
}
