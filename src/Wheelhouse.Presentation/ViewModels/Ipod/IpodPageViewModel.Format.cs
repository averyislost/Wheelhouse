using System.Collections.ObjectModel;
using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The format setting (spec "The format setting"): "Convert lossless songs to" with sizes and a recommendation, the
/// won't-fit warning, "Shrink larger MP3 and AAC files" and "Different format for…" (overrides with an Add popup).
/// Changes are saved with the other choices and planned again; the sizes come with each plan (off the UI thread).
/// </summary>
public sealed partial class IpodPageViewModel
{
    // The person's format choices (UI thread only; the override list is replaced, never changed in place).
    private IpodFormatChoice _convertTo = IpodFormatChoice.Alac;
    private bool _shrinkLossy;
    private IReadOnlyList<IpodFormatOverride> _overrides = [];
    private int _overrideRowsVersion;
    private int _candidatesVersion;
    private int _candidateFilterVersion;
    private IReadOnlyList<IpodFormatOverrideCandidate> _allCandidates = [];

    /// <summary>The format settings as they are on screen (copies).</summary>
    private IpodFormatSettings CurrentFormat() =>
        new(IpodFormatChoices.Key(_convertTo), _shrinkLossy, _overrides.Select(o => o.Clone()).ToList());

    private IReadOnlyList<IpodFormatOption> _formatOptions = IpodFormatAdvisor.Unsized();
    /// <summary>The drop-down's lines: each format with the size of this iPod's music in it, one marked recommended.</summary>
    public IReadOnlyList<IpodFormatOption> FormatOptions
    {
        get => _formatOptions;
        private set
        {
            if (!Set(ref _formatOptions, value)) return;
            // The drop-down selects by value (FormatChoice), so the choice survives its lines being replaced.
            OnPropertyChanged(nameof(SelectedFormat));
            OnPropertyChanged(nameof(FormatChoice));
            OnPropertyChanged(nameof(SameSizeText));
            RefreshWontFit();
        }
    }

    /// <summary>The chosen format's line. Null is ignored.</summary>
    public IpodFormatOption? SelectedFormat
    {
        get => _formatOptions.FirstOrDefault(o => o.Choice == _convertTo);
        set
        {
            if (value is not null) ChooseFormat(value.Choice);
        }
    }

    /// <summary>
    /// The chosen format, which the drop-down binds as its SelectedValue (its lines' <c>Choice</c>), so it shows the
    /// choice before the sizes are known and keeps it when the lines are replaced. Null (sent while the lines are
    /// replaced) is ignored.
    /// </summary>
    public IpodFormatChoice? FormatChoice
    {
        get => _convertTo;
        set
        {
            if (value is { } choice) ChooseFormat(choice);
        }
    }

    private void ChooseFormat(IpodFormatChoice choice)
    {
        if (choice == _convertTo) return;
        _convertTo = choice;
        OnPropertyChanged(nameof(SelectedFormat));
        OnPropertyChanged(nameof(FormatChoice));
        OnPropertyChanged(nameof(ConvertTo));
        OnPropertyChanged(nameof(CanShrink));
        RefreshWontFit();
        FormatChanged();
    }

    /// <summary>The chosen lossless format (for tests and the debug page).</summary>
    public IpodFormatChoice ConvertTo => _convertTo;

    /// <summary>"Shrink larger MP3 and AAC files to this format".</summary>
    public bool ShrinkLossy
    {
        get => _shrinkLossy;
        set
        {
            if (!Set(ref _shrinkLossy, value)) return;
            FormatChanged();
        }
    }

    /// <summary>Shrinking can do something: the main format or an override is AAC or MP3 (ALAC never shrinks anything).</summary>
    public bool CanShrink => IpodFormatChoices.IsLossy(_convertTo)
        || _overrides.Any(o => IpodFormatChoices.IsLossy(IpodFormatChoices.Parse(o.ConvertTo)));

    /// <summary>Back to labels only (another iPod: its sizes aren't known yet).</summary>
    private void ResetFormatSizes() => FormatOptions = IpodFormatAdvisor.Unsized();

    private string? _wontFitText;
    /// <summary>"Leaves too little room: about 12 GB over the 10% your iPod should keep free. AAC 256 kbps would fit.", or null.</summary>
    public string? WontFitText { get => _wontFitText; private set => Set(ref _wontFitText, value); }

    private void RefreshWontFit() => WontFitText = IpodFormatAdvisor.WontFitText(_formatOptions, _convertTo);

    /// <summary>Why every format shows the same size (nothing this sync sends depends on it), or null.</summary>
    public string? SameSizeText => IpodFormatAdvisor.SameSizeText(_formatOptions);

    /// <summary>Why songs that need converting are skipped (ffmpeg missing), or null.</summary>
    public string? ConverterMissingText => Options.CanConvert ? null : IpodPageText.ConverterMissing;

    private readonly ObservableCollection<IpodFormatOverrideRow> _formatOverrides = [];
    /// <summary>"Different format for…": one row per playlist or album with its own format.</summary>
    public ObservableCollection<IpodFormatOverrideRow> FormatOverrides => _formatOverrides;

    public bool HasFormatOverrides => _formatOverrides.Count > 0;

    /// <summary>A format choice changed: save it with the other choices and plan again.</summary>
    private void FormatChanged()
    {
        _choicesTouched = true;
        ScheduleSaveChoices();
        ScheduleReplan();
    }

    /// <summary>Takes the format settings from a record without saving them back.</summary>
    private void SetFormatChoices(IpodFormatSettings settings)
    {
        _convertTo = IpodFormatChoices.Parse(settings.ConvertTo);
        _shrinkLossy = settings.ShrinkLossy;
        _overrides = settings.Overrides.Select(o => o.Clone()).ToList();
        OnPropertyChanged(nameof(SelectedFormat));
        OnPropertyChanged(nameof(FormatChoice));
        OnPropertyChanged(nameof(ConvertTo));
        OnPropertyChanged(nameof(ShrinkLossy));
        OnPropertyChanged(nameof(CanShrink));
        RefreshWontFit();
        ScheduleOverrideRows();
    }

    // ---------- Override rows ----------

    /// <summary>
    /// Rebuilds the override rows in the background: each playlist's name, or "Artist – Album", and whether it is still
    /// in the library (after load and after library changes).
    /// </summary>
    private void ScheduleOverrideRows()
    {
        var version = Next(ref _overrideRowsVersion);
        var overrides = _overrides;
        if (overrides.Count == 0)
        {
            ShowOverrideRows([]);
            return;
        }
        StartJob(TimeSpan.Zero, () => Is(ref _overrideRowsVersion, version), () =>
        {
            var playlists = _library.Playlists.ToDictionary(p => p.Id, p => p.Name);
            var wanted = overrides.Where(o => o.AlbumKey is not null).Select(o => o.AlbumKey!).ToHashSet(StringComparer.Ordinal);
            var albums = new Dictionary<string, string>(StringComparer.Ordinal);
            if (wanted.Count > 0)
                foreach (var t in _library.Snapshot())
                    if (wanted.Contains(t.AlbumKey) && !albums.ContainsKey(t.AlbumKey))
                        albums[t.AlbumKey] = IpodPageText.AlbumName(t.EffectiveAlbumArtist, t.Album);
            var rows = overrides.Select(o =>
            {
                string? found = o.PlaylistId is { } id ? playlists.GetValueOrDefault(id)
                    : o.AlbumKey is { } key ? albums.GetValueOrDefault(key) : null;
                return MakeOverrideRow(o, found ?? o.Name ?? (o.PlaylistId is not null ? "A playlist" : "An album"), found is null);
            }).ToList();
            return () =>
            {
                // Rows made for an older list (an add or remove landed meanwhile) are thrown away.
                if (ReferenceEquals(overrides, _overrides)) ShowOverrideRows(rows);
            };
        });
    }

    private IpodFormatOverrideRow MakeOverrideRow(IpodFormatOverride o, string name, bool missing) =>
        new(o, name, missing, OnOverrideChoiceChanged, RemoveOverride);

    private void ShowOverrideRows(IReadOnlyList<IpodFormatOverrideRow> rows)
    {
        _formatOverrides.Clear();
        foreach (var row in rows) _formatOverrides.Add(row);
        OnPropertyChanged(nameof(HasFormatOverrides));
    }

    /// <summary>
    /// <see cref="_overrides"/> is the truth; the rows only show it (they may be from before a rebuild, or still
    /// being made). After a change the rows are rebuilt, and the change is saved and planned.
    /// </summary>
    private void OverridesChanged(IReadOnlyList<IpodFormatOverride> overrides)
    {
        _overrides = overrides;
        OnPropertyChanged(nameof(CanShrink));
        ScheduleOverrideRows();
        FormatChanged();
    }

    private void OnOverrideChoiceChanged(IpodFormatOverrideRow row)
    {
        var target = row.ToOverride();
        if (!_overrides.Any(o => o.SameTarget(target))) return;   // a row left over from an older list
        OverridesChanged(_overrides.Select(o =>
        {
            if (!o.SameTarget(target)) return o;
            var changed = o.Clone();
            changed.ConvertTo = target.ConvertTo;
            return changed;
        }).ToList());
    }

    private void RemoveOverride(IpodFormatOverrideRow row)
    {
        _formatOverrides.Remove(row);
        OnPropertyChanged(nameof(HasFormatOverrides));
        var target = row.ToOverride();
        if (!_overrides.Any(o => o.SameTarget(target))) return;
        OverridesChanged(_overrides.Where(o => !o.SameTarget(target)).ToList());
    }

    // ---------- Add… popup ----------

    private bool _isAddOverrideOpen;
    /// <summary>The Add… popup is open; opening it lists the library's playlists and albums (in the background).</summary>
    public bool IsAddOverrideOpen
    {
        get => _isAddOverrideOpen;
        set
        {
            if (!Set(ref _isAddOverrideOpen, value)) return;
            if (value) ScheduleOverrideCandidates();
        }
    }

    private string _overrideSearch = "";
    /// <summary>Filters the Add… list (part of the name, any case).</summary>
    public string OverrideSearch
    {
        get => _overrideSearch;
        set
        {
            if (Set(ref _overrideSearch, value ?? "")) ScheduleCandidateFilter();
        }
    }

    private IReadOnlyList<IpodFormatOverrideCandidate> _overrideCandidates = [];
    /// <summary>Playlists, then albums, that don't have their own format yet (filtered by <see cref="OverrideSearch"/>).</summary>
    public IReadOnlyList<IpodFormatOverrideCandidate> OverrideCandidates
    {
        get => _overrideCandidates;
        private set => Set(ref _overrideCandidates, value);
    }

    private RelayCommand? _addOverrideCommand;
    /// <summary>Adds the candidate passed as the parameter (with the main format to start with) and closes the popup.</summary>
    public RelayCommand AddOverrideCommand => _addOverrideCommand ??= new RelayCommand(p =>
    {
        if (p is IpodFormatOverrideCandidate candidate) AddOverride(candidate);
    }, p => p is IpodFormatOverrideCandidate);

    /// <summary>Adds an override for <paramref name="candidate"/> (ignored if it already has one).</summary>
    public void AddOverride(IpodFormatOverrideCandidate candidate)
    {
        var o = candidate.ToOverride(_convertTo);
        if (_overrides.Any(x => x.SameTarget(o))) return;
        IsAddOverrideOpen = false;
        OverrideSearch = "";
        OverridesChanged([.. _overrides, o]);
    }

    /// <summary>Lists the library's playlists then albums (sorted by name) in the background, leaving out ones already in the list.</summary>
    private void ScheduleOverrideCandidates()
    {
        var version = Next(ref _candidatesVersion);
        var taken = _overrides;
        var search = _overrideSearch;
        StartJob(TimeSpan.Zero, () => Is(ref _candidatesVersion, version), () =>
        {
            var all = Candidates(_library, taken);
            var shown = FilterCandidates(all, search);
            return () =>
            {
                _allCandidates = all;
                Next(ref _candidateFilterVersion);
                if (search == _overrideSearch) OverrideCandidates = shown;
                else ScheduleCandidateFilter();
            };
        });
    }

    private static IReadOnlyList<IpodFormatOverrideCandidate> Candidates(MusicLibrary library, IReadOnlyList<IpodFormatOverride> taken)
    {
        var playlistIds = taken.Where(o => o.PlaylistId is not null).Select(o => o.PlaylistId!.Value).ToHashSet();
        var albumKeys = taken.Where(o => o.AlbumKey is not null).Select(o => o.AlbumKey!).ToHashSet(StringComparer.Ordinal);
        var playlists = library.Playlists.Where(p => !playlistIds.Contains(p.Id))
            .Select(p => new IpodFormatOverrideCandidate(p.Id, null, p.Name))
            .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase);
        var albums = library.Snapshot().GroupBy(t => t.AlbumKey, StringComparer.Ordinal)
            .Where(g => !albumKeys.Contains(g.Key))
            .Select(g => new IpodFormatOverrideCandidate(null, g.Key, IpodPageText.AlbumName(g.First().EffectiveAlbumArtist, g.First().Album)))
            .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase);
        return playlists.Concat(albums).ToList();
    }

    private void ScheduleCandidateFilter()
    {
        var version = Next(ref _candidateFilterVersion);
        var (all, search) = (_allCandidates, _overrideSearch);
        StartJob(TimeSpan.Zero, () => Is(ref _candidateFilterVersion, version), () =>
        {
            var shown = FilterCandidates(all, search);
            return () => OverrideCandidates = shown;
        });
    }

    private static IReadOnlyList<IpodFormatOverrideCandidate> FilterCandidates(IReadOnlyList<IpodFormatOverrideCandidate> all, string search)
    {
        var text = search.Trim();
        return text.Length == 0 ? all : all.Where(c => c.Label.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    // ---------- Planning with the setting ----------

    /// <summary>
    /// The rules for a plan (off the UI thread): the settings plus the songs of each playlist that has its own format
    /// (synced or not; smart playlists evaluated with the same seed as the sync).
    /// </summary>
    private IpodFormatRules RulesFor(IpodFormatSettings format, IReadOnlyDictionary<long, IReadOnlyList<long>> synced)
    {
        var members = new Dictionary<long, IReadOnlyList<long>>();
        var existing = _library.Playlists.Select(p => p.Id).ToHashSet();
        foreach (var o in format.Overrides)
            if (o.PlaylistId is { } id && existing.Contains(id) && !members.ContainsKey(id))
                members[id] = synced.TryGetValue(id, out var list) ? list
                    : _library.GetPlaylistTracks(id, new Random((int)id)).Select(t => t.Id).ToList();
        return IpodFormatRules.For(format, members);
    }

    /// <summary>The drop-down's sizes for a plan (off the UI thread).</summary>
    private static IReadOnlyList<IpodFormatOption> OptionsFor(IpodSyncPlan plan, IReadOnlyList<Core.Models.Track> library,
        IpodLook look, IpodFormatRules rules, IpodDeviceRecord? record, IReadOnlySet<string> unticked)
    {
        var (songs, other) = IpodFormatAdvisor.AfterSync(plan, library, look.Snapshot, record, unticked);
        return IpodFormatAdvisor.Options(songs, rules, look.Snapshot.CapacityBytes, other);
    }
}
