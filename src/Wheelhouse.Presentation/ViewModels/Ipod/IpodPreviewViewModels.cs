using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One line in an expanded preview section. Made off the UI thread with the rest of the plan.</summary>
public sealed class IpodPreviewLineViewModel : ObservableObject
{
    private readonly Action<IpodPreviewLineViewModel>? _tickedChanged;
    private bool _isTicked;

    public IpodPreviewLineViewModel(IpodPreviewLine line, Action<IpodPreviewLineViewModel>? tickedChanged)
    {
        Key = line.Key;
        Label = line.Label;
        Detail = line.Detail;
        SizeText = line.Bytes == 0 ? "" : TimeFormat.Size(line.Bytes);
        _isTicked = line.Ticked;
        _tickedChanged = tickedChanged;
    }

    /// <summary>The plan item key, or null for a line that can't be unticked.</summary>
    public string? Key { get; }
    public string Label { get; }
    public string? Detail { get; }
    /// <summary>"" when the line has no size.</summary>
    public string SizeText { get; }
    public bool CanUntick => Key is not null;

    /// <summary>Unticking leaves the song out of the next sync; the page plans again.</summary>
    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (!CanUntick) return;
            if (Set(ref _isTicked, value)) _tickedChanged?.Invoke(this);
        }
    }

    /// <summary>Shows a tick changed by "Tick all"/"Untick all" without asking the page again.</summary>
    internal void ShowTicked(bool ticked) => Set(ref _isTicked, ticked, nameof(IsTicked));
}

/// <summary>One section of the "Next sync" preview (Add, Update, Remove, Review…).</summary>
public sealed class IpodPreviewSectionViewModel : ObservableObject
{
    private readonly Action<IpodPreviewKind, bool> _expandedChanged;
    private bool _isExpanded;

    /// <param name="setAll">Called by "Tick all" (true) and "Untick all" (false).</param>
    /// <param name="expandedChanged">Lets the page keep <see cref="IsExpanded"/> per kind across re-plans.</param>
    public IpodPreviewSectionViewModel(IpodPreviewSection section, IReadOnlyList<IpodPreviewLineViewModel> lines,
        Action<IpodPreviewSectionViewModel, bool> setAll, Action<IpodPreviewKind, bool> expandedChanged)
    {
        Kind = section.Kind;
        _title = section.Title;
        CanUntick = section.CanUntick;
        _lines = lines;
        _expandedChanged = expandedChanged;
        UntickAllCommand = new RelayCommand(() => setAll(this, false), () => CanUntick);
        TickAllCommand = new RelayCommand(() => setAll(this, true), () => CanUntick);
    }

    public IpodPreviewKind Kind { get; }

    private string _title;
    public string Title { get => _title; private set => Set(ref _title, value); }

    public bool CanUntick { get; }
    /// <summary>Shows the "Review…" button.</summary>
    public bool IsReview => Kind == IpodPreviewKind.Review;

    private IReadOnlyList<IpodPreviewLineViewModel> _lines;
    public IReadOnlyList<IpodPreviewLineViewModel> Lines { get => _lines; private set => Set(ref _lines, value); }

    /// <summary>
    /// Takes a re-plan's version of this section without making the view start again: the title always, and the
    /// lines' ticks when the lines are the same songs in the same order (the usual case after a tick), so the list
    /// keeps its scroll position. Only a different set of lines replaces the list.
    /// </summary>
    internal void UpdateFrom(IpodPreviewSectionViewModel fresh)
    {
        Title = fresh.Title;
        if (SameLines(Lines, fresh.Lines))
        {
            for (var i = 0; i < Lines.Count; i++) Lines[i].ShowTicked(fresh.Lines[i].IsTicked);
        }
        else Lines = fresh.Lines;
    }

    private static bool SameLines(IReadOnlyList<IpodPreviewLineViewModel> a, IReadOnlyList<IpodPreviewLineViewModel> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Key != b[i].Key || a[i].Label != b[i].Label || a[i].Detail != b[i].Detail || a[i].SizeText != b[i].SizeText
                || a[i].CanUntick != b[i].CanUntick)
                return false;
        }
        return true;
    }
    public RelayCommand UntickAllCommand { get; }
    public RelayCommand TickAllCommand { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (Set(ref _isExpanded, value)) _expandedChanged(Kind, value);
        }
    }

    /// <summary>Opens or closes the section as the page remembers it, without telling the page again.</summary>
    internal void ShowExpanded(bool expanded) => Set(ref _isExpanded, expanded, nameof(IsExpanded));
}
