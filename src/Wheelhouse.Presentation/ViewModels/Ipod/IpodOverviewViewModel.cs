using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One visible line of the Sync Overview. It keeps showing the same line when the plan is made again.</summary>
public sealed class IpodOverviewRowViewModel : ObservableObject
{
    private readonly IpodOverviewViewModel _owner;

    internal IpodOverviewRowViewModel(IpodOverviewViewModel owner, IpodOverviewNode node, int depth, bool expanded)
    {
        _owner = owner;
        _node = node;
        Depth = depth;
        _isExpanded = expanded;
        _shownTicked = node.Ticked;
    }

    private IpodOverviewNode _node;
    internal IpodOverviewNode Node => _node;

    /// <summary>0 = what happens (Add, Remove…), then one more for each level under it.</summary>
    public int Depth { get; }
    public bool IsTop => Depth == 0;
    public IpodPreviewKind Kind => _node.Kind;
    public string Title => _node.Title;
    public string? Detail => _node.Detail;
    public string SizeText => _node.SizeText;
    public bool HasChildren => _node.Children.Count > 0;
    /// <summary>The line has a tick box.</summary>
    public bool CanUntick => _node.Tickable > 0;
    /// <summary>Shows the "Review…" button.</summary>
    public bool IsReview => IsTop && Kind is IpodPreviewKind.Review or IpodPreviewKind.KeptOnIpod;

    private bool? _shownTicked;
    /// <summary>
    /// True, false or null (a dash: some). Setting it (a click) ticks everything under the line, or unticks it all when
    /// it was fully ticked; the value set doesn't matter.
    /// </summary>
    public bool? IsTicked
    {
        get => _shownTicked;
        set
        {
            if (CanUntick) _owner.Tick(this, on: _shownTicked != true);
            // The box has already changed its own look: bring it back to what is true.
            OnPropertyChanged();
        }
    }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (HasChildren && Set(ref _isExpanded, value)) _owner.ExpandedChanged(this);
        }
    }

    internal void RefreshTick() => Set(ref _shownTicked, _node.Ticked, nameof(IsTicked));

    /// <summary>The same line of a new plan.</summary>
    internal void Show(IpodOverviewNode node)
    {
        if (ReferenceEquals(node, _node)) return;
        var old = _node;
        _node = node;
        if (old.Title != node.Title) OnPropertyChanged(nameof(Title));
        if (old.Detail != node.Detail) OnPropertyChanged(nameof(Detail));
        if (old.SizeText != node.SizeText) OnPropertyChanged(nameof(SizeText));
        if (old.Children.Count > 0 != node.Children.Count > 0) OnPropertyChanged(nameof(HasChildren));
        if (old.Tickable > 0 != node.Tickable > 0) OnPropertyChanged(nameof(CanUntick));
        RefreshTick();
    }
}

/// <summary>
/// The Sync Overview window (spec "Sync Overview"): everything the next sync does on one screen, each line opening to its
/// albums and songs. It shows the page's plan and follows it while it is open; ticks go to the page, which plans again.
/// Nothing on the iPod changes until Sync now, which accepts exactly the plan on screen. UI thread only.
/// </summary>
public sealed class IpodOverviewViewModel : ObservableObject
{
    /// <summary>Up to this many lines are put in (or taken out) one by one, so the list doesn't blink.</summary>
    private const int OneByOne = 200;

    private readonly RowList _rows = [];
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);

    public IpodOverviewViewModel(IpodPageViewModel page)
    {
        Page = page;
        SyncNowCommand = new RelayCommand(SyncNow, () => CanSyncNow);
        page.PropertyChanged += OnPageChanged;
        ShowLines();
    }

    /// <summary>For the capacity bar, its labels and Review.</summary>
    public IpodPageViewModel Page { get; }

    public string Title => $"Sync {Page.Name}";

    /// <summary>The lines on show: what happens, and under an open line its albums and songs (one flat, virtualised list).</summary>
    public IReadOnlyList<IpodOverviewRowViewModel> Rows => _rows;

    /// <summary>"58.3 GB free now, 52.4 GB free after".</summary>
    public string FreeText => IpodPageText.FreeNowAndAfter(Page.Capacity);

    /// <summary>A big removal, little room left, songs below their own format; empty when there is nothing to warn about.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            var list = new List<string>();
            if (Page.Plan is { IsBigRemoval: true } plan) list.Add(IpodPageText.BigRemoval(plan.Remove.Count(r => !r.Item.Unticked)));
            if (Page.Plan?.Warning is { } warning) list.Add(warning);
            if (Page.WontFitText is { } wontFit) list.Add(wontFit);
            if (Page.BelowOwnFormatText is { } below) list.Add(below);
            return list;
        }
    }

    /// <summary>The plan on screen is up to date and can be synced.</summary>
    public bool CanSyncNow => !IsClosed && Page.CanSync;

    /// <summary>Why Sync now is off ("Not enough space: …"); null while it is on or the preview is being worked out.</summary>
    public string? SyncOffReason => CanSyncNow || Page.IsPlanning ? null : Page.SyncOffReason;

    public RelayCommand SyncNowCommand { get; }

    /// <summary>The plan that was on screen when Sync now was pressed; null = Cancel.</summary>
    public IpodSyncPlan? Accepted { get; private set; }

    public bool IsClosed { get; private set; }
    /// <summary>The window should close: Sync now was pressed, or the page went away (the iPod was unplugged).</summary>
    public event EventHandler? Closed;

    private void SyncNow()
    {
        if (!CanSyncNow) return;
        Accepted = Page.Plan;
        Close();
    }

    /// <summary>Stops following the page; the window closes.</summary>
    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        Page.PropertyChanged -= OnPageChanged;
        SyncNowCommand.RaiseCanExecuteChanged();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IpodPageViewModel.OverviewLines):
                ShowLines();
                break;
            case nameof(IpodPageViewModel.Capacity):
                OnPropertyChanged(nameof(FreeText));
                break;
            case nameof(IpodPageViewModel.Plan):
            case nameof(IpodPageViewModel.WontFitText):
            case nameof(IpodPageViewModel.BelowOwnFormatText):
                OnPropertyChanged(nameof(Warnings));
                break;
            case nameof(IpodPageViewModel.IsPlanning):
                RefreshSyncNow();
                break;
            case nameof(IpodPageViewModel.CanSync):
                RefreshSyncNow();
                break;
        }
    }

    private void RefreshSyncNow()
    {
        OnPropertyChanged(nameof(CanSyncNow));
        OnPropertyChanged(nameof(SyncOffReason));
        SyncNowCommand.RaiseCanExecuteChanged();
    }

    // ---------- The lines ----------

    /// <summary>
    /// Shows the page's lines with the same ones open as before. When they are the same lines (the usual case after a tick)
    /// each takes its new texts in place, so the list keeps its scroll position.
    /// </summary>
    private void ShowLines()
    {
        var wanted = new List<(IpodOverviewNode Node, int Depth)>();
        void Walk(IReadOnlyList<IpodOverviewNode> nodes, int depth)
        {
            foreach (var node in nodes)
            {
                wanted.Add((node, depth));
                if (_open.Contains(node.Id)) Walk(node.Children, depth + 1);
            }
        }
        Walk(Page.OverviewLines, 0);

        if (wanted.Count == _rows.Count && !wanted.Where((w, i) => w.Node.Id != _rows[i].Node.Id).Any())
        {
            for (var i = 0; i < wanted.Count; i++) _rows[i].Show(wanted[i].Node);
            return;
        }
        var old = new Dictionary<string, IpodOverviewRowViewModel>(_rows.Count, StringComparer.Ordinal);
        foreach (var row in _rows) old.TryAdd(row.Node.Id, row);
        _rows.ReplaceAll(wanted.Select(w =>
        {
            if (!old.Remove(w.Node.Id, out var row)) return MakeRow(w.Node, w.Depth);
            row.Show(w.Node);
            return row;
        }).ToList());
    }

    private IpodOverviewRowViewModel MakeRow(IpodOverviewNode node, int depth) => new(this, node, depth, _open.Contains(node.Id));

    /// <summary>A line was opened or closed: its albums or songs come in under it, or go.</summary>
    internal void ExpandedChanged(IpodOverviewRowViewModel row)
    {
        if (row.IsExpanded) _open.Add(row.Node.Id);
        else _open.Remove(row.Node.Id);
        var at = _rows.IndexOf(row);
        if (at < 0) return;
        if (row.IsExpanded)
        {
            var under = new List<IpodOverviewRowViewModel>();
            void Walk(IpodOverviewNode node, int depth)
            {
                foreach (var child in node.Children)
                {
                    under.Add(MakeRow(child, depth));
                    if (_open.Contains(child.Id)) Walk(child, depth + 1);
                }
            }
            Walk(row.Node, row.Depth + 1);
            if (under.Count <= OneByOne)
                for (var i = 0; i < under.Count; i++) _rows.Insert(at + 1 + i, under[i]);
            else _rows.ReplaceAll([.. _rows.Take(at + 1), .. under, .. _rows.Skip(at + 1)]);
            return;
        }
        var end = at + 1;
        while (end < _rows.Count && _rows[end].Depth > row.Depth) end++;
        if (end - at - 1 <= OneByOne)
            for (var i = end - 1; i > at; i--) _rows.RemoveAt(i);
        else _rows.ReplaceAll([.. _rows.Take(at + 1), .. _rows.Skip(end)]);
    }

    /// <summary>Ticks or unticks everything under a line for the next sync; the page plans again.</summary>
    internal void Tick(IpodOverviewRowViewModel row, bool on)
    {
        if (IsClosed || !Page.TickOverview(row.Node, on)) return;
        foreach (var r in _rows) r.RefreshTick();
    }

    /// <summary>A collection that can take a whole new list as one change.</summary>
    private sealed class RowList : ObservableCollection<IpodOverviewRowViewModel>
    {
        public void ReplaceAll(IReadOnlyList<IpodOverviewRowViewModel> rows)
        {
            Items.Clear();
            foreach (var row in rows) Items.Add(row);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
