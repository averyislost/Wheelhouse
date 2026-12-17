using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One visible line of such a list. It keeps showing the same line when the lines are made again.</summary>
public sealed class IpodOverviewRowViewModel : ObservableObject
{
    private readonly IpodLinesViewModel _owner;

    internal IpodOverviewRowViewModel(IpodLinesViewModel owner, IpodOverviewNode node, int depth, bool expanded)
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
/// A list whose lines open to the lines under them (one flat, virtualised list), with tick boxes: the Sync Overview, and the songs
/// only an iPod has. UI thread only.
/// </summary>
public abstract class IpodLinesViewModel : ObservableObject
{
    /// <summary>Up to this many lines are put in (or taken out) one by one, so the list doesn't blink.</summary>
    private const int OneByOne = 200;

    private readonly RowList _rows = [];
    private HashSet<string> _open = new(StringComparer.Ordinal);

    /// <summary>The lines on show, and under an open line the ones it holds.</summary>
    public IReadOnlyList<IpodOverviewRowViewModel> Rows => _rows;

    /// <summary>The ids of the open lines. After setting it, show the lines again.</summary>
    protected IReadOnlySet<string> OpenLines { get => _open; set => _open = new HashSet<string>(value, StringComparer.Ordinal); }


    /// <summary>
    /// Shows <paramref name="lines"/> with the same ones open as before. When they are the same lines (the usual case after a tick)
    /// each takes its new texts in place, so the list keeps its scroll position.
    /// </summary>
    protected void ShowLines(IReadOnlyList<IpodOverviewNode> lines)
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
        Walk(lines, 0);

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

    /// <summary>Ticks or unticks everything under a line; the lines above follow.</summary>
    internal void Tick(IpodOverviewRowViewModel row, bool on)
    {
        if (!TickNode(row.Node, on)) return;
        foreach (var r in _rows) r.RefreshTick();
    }

    /// <summary>Ticks or unticks the songs under <paramref name="node"/>; false when that isn't possible now.</summary>
    protected abstract bool TickNode(IpodOverviewNode node, bool on);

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
