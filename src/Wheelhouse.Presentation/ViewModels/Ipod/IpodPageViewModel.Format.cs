using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The format setting (spec "The format setting"): "Target format" with sizes and a recommendation, the line
/// about what it converts, the won't-fit warning, and playlists and albums with their own format (the
/// right-click Format menu on picker rows and in the Formats window, the tags on rows, and the summary line).
/// Changes are saved with the other choices and planned again; the sizes come with each plan (off the UI thread).
/// </summary>
public sealed partial class IpodPageViewModel
{
    // The person's format choices (UI thread only; the override list is replaced, never changed in place).
    private IpodFormatChoice _convertTo = IpodFormatChoice.Alac;
    private IReadOnlyList<IpodFormatOverride> _overrides = [];
    /// <summary>"Choose target format" is on; off, the target format is always ALAC (the best one).</summary>
    private bool _choosesOwnFormat;
    /// <summary>The Formats window's list while that window is open, else null.</summary>
    private IpodFormatsListViewModel? _formatsList;

    /// <summary>The format settings as they are on screen (copies).</summary>
    private IpodFormatSettings CurrentFormat() =>
        new(IpodFormatChoices.Key(_convertTo), _overrides.Select(o => o.Clone()).ToList(), _choosesOwnFormat);

    /// <summary>
    /// "Choose target format": on shows the Target format setting. Turning it off goes back to ALAC, the best format
    /// (what Wheelhouse uses by itself); albums and playlists keep their own formats. Saved with the other choices.
    /// </summary>
    public bool ChoosesOwnFormat
    {
        get => _choosesOwnFormat;
        set
        {
            if (_disposed || IsSyncing || value == _choosesOwnFormat) return;
            _choosesOwnFormat = value;
            OnPropertyChanged();
            RefreshWontFit();
            if (!value && _convertTo != IpodFormatChoice.Alac) ChooseFormat(IpodFormatChoice.Alac);   // saves and plans
            else FormatChanged();
        }
    }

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
        // A format other than the one Wheelhouse uses by itself is the person's own choice.
        if (choice != IpodFormatChoice.Alac && !_choosesOwnFormat)
        {
            _choosesOwnFormat = true;
            OnPropertyChanged(nameof(ChoosesOwnFormat));
        }
        OnPropertyChanged(nameof(SelectedFormat));
        OnPropertyChanged(nameof(FormatChoice));
        OnPropertyChanged(nameof(ConvertTo));
        _staying = 0;   // counted again with the next plan
        OnPropertyChanged(nameof(TargetLineText));
        RefreshWontFit();
        FormatChanged();
    }

    /// <summary>How many chosen MP3 and AAC songs stay as they are under the target format (0 until a plan has counted them).</summary>
    private int _staying;

    /// <summary>The line under the drop-down: what is converted, and how many songs aren't.</summary>
    public string TargetLineText => IpodPageText.TargetLine(_convertTo, _staying);

    private void SetStaying(int count)
    {
        Set(ref _staying, count, nameof(TargetLineText));
    }

    /// <summary>The chosen target format (for tests and the debug page).</summary>
    public IpodFormatChoice ConvertTo => _convertTo;

    /// <summary>Back to labels only (another iPod: its sizes aren't known yet).</summary>
    private void ResetFormatSizes() => FormatOptions = IpodFormatAdvisor.Unsized();

    private string? _wontFitText;
    /// <summary>"Leaves too little room: about 12 GB over the 10% your iPod should keep free. AAC 256 kbps would fit.", or null.</summary>
    public string? WontFitText { get => _wontFitText; private set => Set(ref _wontFitText, value); }

    /// <summary>The warning, with how to pick a smaller format while "Choose target format" is off.</summary>
    private void RefreshWontFit()
    {
        var text = IpodFormatAdvisor.WontFitText(_formatOptions, _convertTo);
        WontFitText = text is not null && !_choosesOwnFormat ? $"{text} {IpodPageText.ChooseFormatToFit}" : text;
    }

    /// <summary>Why every format shows the same size (nothing this sync sends depends on it), or null.</summary>
    public string? SameSizeText => IpodFormatAdvisor.SameSizeText(_formatOptions);

    /// <summary>Why songs that need converting are skipped (ffmpeg missing), or null.</summary>
    public string? ConverterMissingText => Options.CanConvert ? null : IpodPageText.ConverterMissing;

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
        // Off, the target is ALAC whatever an older record says.
        _choosesOwnFormat = settings.ChooseFormat;
        if (!_choosesOwnFormat) _convertTo = IpodFormatChoice.Alac;
        OnPropertyChanged(nameof(ChoosesOwnFormat));
        OnPropertyChanged(nameof(SelectedFormat));
        OnPropertyChanged(nameof(FormatChoice));
        OnPropertyChanged(nameof(ConvertTo));
        OnPropertyChanged(nameof(TargetLineText));
        RefreshWontFit();
        ShowOverrides(settings.Overrides.Select(o => o.Clone()).ToList());
    }

    // ---------- Playlists and albums with their own format ----------

    /// <summary>The formats in <paramref name="overrides"/> by target (<see cref="IpodFormatTarget.Key"/>); a repeat is ignored.</summary>
    private static Dictionary<string, IpodFormatChoice> ChoicesByTarget(IReadOnlyList<IpodFormatOverride> overrides)
    {
        var map = new Dictionary<string, IpodFormatChoice>(overrides.Count, StringComparer.Ordinal);
        foreach (var o in overrides) map.TryAdd(IpodFormatTarget.KeyOf(o), IpodFormatChoices.Parse(o.ConvertTo));
        return map;
    }

    /// <summary>
    /// Gives each target in <paramref name="targets"/> the format <paramref name="choice"/>, or with null ("Use the
    /// default format") takes their own format away. One change: one save and one new plan; nothing happens when
    /// every target already is that way. Does nothing during a sync or after the page has closed.
    /// </summary>
    public void SetFormat(IReadOnlyList<IpodFormatTarget> targets, IpodFormatChoice? choice)
    {
        if (_disposed || IsSyncing || targets.Count == 0) return;
        if (WithFormat(targets, choice) is not { } list) return;
        OverridesChanged(list);
        if (choice is { } c) Track(WarnBelowAsync(targets, c));
    }

    /// <summary>
    /// After a format was chosen for albums or playlists: says once which of them have songs below it. The format stays set;
    /// those songs are copied as they are (spec "Target format"). Counted off the UI thread.
    /// </summary>
    private async Task WarnBelowAsync(IReadOnlyList<IpodFormatTarget> targets, IpodFormatChoice choice)
    {
        var overrides = targets.Select(t => t.ToOverride(choice)).ToList();
        var below = await Task.Run(() => IpodKeptSongs.BelowOwnFormat(overrides, _library.Snapshot(),
            id => _library.GetPlaylistTracks(id, new Random((int)id)).Select(t => t.Id).ToList())).ConfigureAwait(false);
        if (below.Count == 0) return;
        _ui.Post(() =>
        {
            if (_disposed) return;
            if (below.Count == 1) _ui.ShowError(IpodPageText.BelowFormatTitle, IpodPageText.BelowFormat(below));
            else _ui.ShowMessageWithList(IpodPageText.BelowFormatTitle, IpodPageText.BelowFormat(below), "Show them", below.Select(IpodPageText.BelowFormatLine).ToList());
        });
    }

    /// <summary>
    /// A format chosen from a picker row's Format menu: like <see cref="SetFormat"/>, and every target row not ticked
    /// yet is ticked too (playlists Wheelhouse can't sync stay unticked). Formats and ticks are one change: one save
    /// and one new plan.
    /// </summary>
    public void SetFormatAndTick(IReadOnlyList<IpodFormatTarget> targets, IpodFormatChoice choice)
    {
        if (_disposed || IsSyncing || targets.Count == 0) return;
        var list = WithFormat(targets, choice);
        if (list is not null) ShowOverrides(list);
        var ticked = false;
        foreach (var group in targets
                     .Select(t => _rowsByTarget.TryGetValue(t.Key, out var row) ? row : null)
                     .OfType<IpodPickerRowViewModel>()
                     .Where(r => !r.IsTicked)
                     .GroupBy(r => r.List))
            ticked |= ApplyTicks(group.Key, group.ToList(), on: true, out _);
        if (ticked) SelectionChanged();          // saves and plans with the new formats too
        else if (list is not null) FormatChanged();
        if (list is not null) Track(WarnBelowAsync(targets, choice));
    }

    /// <summary>
    /// The override list with <paramref name="targets"/> given <paramref name="choice"/> (null takes their own format
    /// away), or null when every target already is that way.
    /// </summary>
    private List<IpodFormatOverride>? WithFormat(IReadOnlyList<IpodFormatTarget> targets, IpodFormatChoice? choice)
    {
        var list = _overrides.ToList();
        // Where each target's override is in the list (the first one; keys are built once, not per compare).
        var index = new Dictionary<string, int>(list.Count, StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++) index.TryAdd(IpodFormatTarget.KeyOf(list[i]), i);
        var remove = new HashSet<string>(StringComparer.Ordinal);
        var changed = false;
        foreach (var target in targets)
        {
            var key = target.Key;
            if (choice is not { } c)
            {
                if (index.ContainsKey(key)) remove.Add(key);
                continue;
            }
            if (!index.TryGetValue(key, out var at))
            {
                index[key] = list.Count;
                list.Add(target.ToOverride(c));
                changed = true;
            }
            else if (IpodFormatChoices.Parse(list[at].ConvertTo) != c)
            {
                // The name it was remembered under stays (it is only shown if it leaves the library).
                var updated = list[at].Clone();
                updated.ConvertTo = IpodFormatChoices.Key(c);
                list[at] = updated;
                changed = true;
            }
        }
        // Repeats of a removed target go too.
        if (remove.Count > 0) changed |= list.RemoveAll(o => remove.Contains(IpodFormatTarget.KeyOf(o))) > 0;
        return changed ? list : null;
    }

    /// <summary>
    /// The Format menu for some rows (the Formats window's highlighted rows), or null when none of them can have a
    /// format (artists, genres) or a sync is running. A format is marked when every target has it.
    /// </summary>
    public IpodFormatMenu? FormatMenuFor(IEnumerable<object?> rows) =>
        MenuFor(rows.OfType<IIpodFormatRow>().Select(r => r.FormatTarget).OfType<IpodFormatTarget>()
            .DistinctBy(t => t.Key).ToList(), IpodPageText.FormatMenu);

    /// <summary>
    /// The Format menu for a right-clicked picker row: for every ticked row of its list when it is ticked ("_Format
    /// (5 albums)"), else for just that row. Null for rows that can't have a format, or during a sync.
    /// </summary>
    public IpodFormatMenu? PickerFormatMenuFor(IpodPickerRowViewModel clicked)
    {
        var targets = FormatTargetsFor(clicked);
        var header = clicked.IsTicked && targets.Count > 0
            ? IpodPageText.FormatMenuFor(targets.Count, clicked.List == IpodPickerList.Playlists)
            : IpodPageText.FormatMenu;
        // A format chosen here also ticks the rows; "Use the default format" leaves the ticks alone.
        return MenuFor(targets, header, c => SetFormatAndTick(targets, c));
    }

    /// <summary>
    /// Who the Format menu on a picker row is for: a ticked row stands for every ticked row of its list (found from the
    /// selection and the row lookup, not by walking the list), an unticked row for itself only; nothing for artists,
    /// genres and playlists Wheelhouse can't sync.
    /// </summary>
    public IReadOnlyList<IpodFormatTarget> FormatTargetsFor(IpodPickerRowViewModel clicked)
    {
        if (clicked.FormatTarget is not { } own) return [];
        if (!clicked.IsTicked) return [own];
        var keys = clicked.List == IpodPickerList.Playlists
            ? _selection.PlaylistIds.Select(id => new IpodFormatTarget(id, null, "").Key)
            : _selection.AlbumKeys.Concat(_selection.Artists.SelectMany(a => _tree.AlbumsOf(a)).Select(a => a.Key))
                .Select(k => new IpodFormatTarget(null, k, "").Key);
        var targets = new List<IpodFormatTarget>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
            if (_rowsByTarget.TryGetValue(key, out var row) && row.FormatTarget is { } target && seen.Add(target.Key))
                targets.Add(target);
        if (seen.Add(own.Key)) targets.Add(own);   // the clicked row always counts
        return targets;
    }

    /// <summary>
    /// The Format menu for <paramref name="targets"/>; a format choice runs <paramref name="choose"/> (default:
    /// <see cref="SetFormat"/>), "Use the default format" always runs <see cref="SetFormat"/> with null.
    /// </summary>
    private IpodFormatMenu? MenuFor(IReadOnlyList<IpodFormatTarget> targets, string header,
        Action<IpodFormatChoice>? choose = null)
    {
        if (IsSyncing || _disposed || targets.Count == 0) return null;
        choose ??= c => SetFormat(targets, c);
        var map = ChoicesByTarget(_overrides);
        var current = targets.Select(t => map.TryGetValue(t.Key, out var c) ? c : (IpodFormatChoice?)null).ToList();
        var shared = current[0] is { } first && current.All(c => c == first) ? first : (IpodFormatChoice?)null;
        var choices = IpodFormatChoiceOption.All
            .Select(o => new IpodFormatMenuChoice(o, o.Choice == shared, () => choose(o.Choice)))
            .ToList();
        return new IpodFormatMenu(targets, choices, IpodPageText.UseDefaultFormat(_convertTo),
            current.Any(c => c is not null), () => SetFormat(targets, null), header);
    }

    /// <summary>
    /// <see cref="_overrides"/> is the truth; the tags, the summary line and the Formats window only show it. After a
    /// change those are brought up to date, and the change is saved and planned.
    /// </summary>
    private void OverridesChanged(IReadOnlyList<IpodFormatOverride> overrides)
    {
        ShowOverrides(overrides);
        FormatChanged();
    }

    /// <summary>Takes a new override list and updates what shows it (no save, no plan).</summary>
    private void ShowOverrides(IReadOnlyList<IpodFormatOverride> overrides)
    {
        var before = _overrides;
        _overrides = overrides;
        RefreshFormatExceptions();
        RefreshPickerTags(before, overrides);
        _formatsList?.Rebuild();
    }

    private string _formatExceptionsText = IpodPageText.FormatExceptions(0, 0);
    /// <summary>"2 albums and 1 playlist use their own format", or "Albums and playlists can have their own format".</summary>
    public string FormatExceptionsText { get => _formatExceptionsText; private set => Set(ref _formatExceptionsText, value); }

    private bool _hasFormatExceptions;
    /// <summary>Some playlist or album has its own format (missing ones count too).</summary>
    public bool HasFormatExceptions
    {
        get => _hasFormatExceptions;
        private set
        {
            if (Set(ref _hasFormatExceptions, value)) OnPropertyChanged(nameof(FormatExceptionsLinkText));
        }
    }

    /// <summary>The link after the summary line: "Show…" or "Choose…" (both open the Formats window).</summary>
    public string FormatExceptionsLinkText => IpodPageText.FormatExceptionsLink(_hasFormatExceptions);

    private void RefreshFormatExceptions()
    {
        var map = ChoicesByTarget(_overrides);
        var playlists = map.Keys.Count(k => k.StartsWith("p:", StringComparison.Ordinal));
        FormatExceptionsText = IpodPageText.FormatExceptions(map.Count - playlists, playlists);
        HasFormatExceptions = map.Count > 0;
    }

    /// <summary>
    /// Updates the tags of the picker rows whose format differs between <paramref name="before"/> and
    /// <paramref name="after"/> (found through the lookup made with the rows; no walk over whole lists).
    /// </summary>
    private void RefreshPickerTags(IReadOnlyList<IpodFormatOverride> before, IReadOnlyList<IpodFormatOverride> after)
    {
        if (ReferenceEquals(before, after) || _rowsByTarget.Count == 0) return;
        var old = ChoicesByTarget(before);
        var now = ChoicesByTarget(after);
        foreach (var key in old.Keys.Union(now.Keys))
        {
            IpodFormatChoice? had = old.TryGetValue(key, out var a) ? a : null;
            IpodFormatChoice? has = now.TryGetValue(key, out var b) ? b : null;
            if (had == has || !_rowsByTarget.TryGetValue(key, out var row)) continue;
            row.FormatTag = has is { } c ? IpodPageText.FormatTag(c) : null;
        }
    }

    // ---------- The Formats window ----------

    private RelayCommand? _showFormatsCommand;
    /// <summary>"Show…" / "Choose…": opens the Formats window (every playlist and album, with the Format menu).</summary>
    public RelayCommand ShowFormatsCommand => _showFormatsCommand ??= new RelayCommand(ShowFormats);

    private void ShowFormats()
    {
        if (IsSyncing || _disposed) return;
        var list = OpenFormatsList();
        try { _ui.ShowIpodFormats(list); }
        finally { CloseFormatsList(list); }
    }

    /// <summary>Starts the Formats window's list (built in the background) and keeps it up to date until it is closed.</summary>
    public IpodFormatsListViewModel OpenFormatsList()
    {
        _formatsList?.Close();
        var list = new IpodFormatsListViewModel(this);
        _formatsList = list;
        list.Rebuild();
        return list;
    }

    /// <summary>The Formats window closed: its list stops following changes.</summary>
    public void CloseFormatsList(IpodFormatsListViewModel list)
    {
        list.Close();
        if (ReferenceEquals(_formatsList, list)) _formatsList = null;
    }

    /// <summary>For the Formats window's list: the override list now (UI thread).</summary>
    internal IReadOnlyList<IpodFormatOverride> Overrides => _overrides;

    /// <summary>For the Formats window's list: the library it lists.</summary>
    internal MusicLibrary Library => _library;

    /// <summary>For the Formats window's list: runs work in the background like the page's own jobs (tracked, latest wins).</summary>
    internal void RunListJob(Func<bool> isCurrent, Func<Action?> work) => StartJob(TimeSpan.Zero, isCurrent, work);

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
