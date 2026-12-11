using System.Globalization;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The four lists of the Selected picker.</summary>
public enum IpodPickerList { Playlists, Artists, Genres, Albums }

/// <summary>One tick-box row in a picker list. Made off the UI thread; the page swaps whole lists.</summary>
public sealed class IpodPickerRowViewModel : ObservableObject, IIpodFormatRow
{
    private readonly Action<IpodPickerRowViewModel> _tickedChanged;
    private bool _isTicked;
    private string? _formatTag;

    public IpodPickerRowViewModel(IpodPickerList list, IpodPickerRow row, Action<IpodPickerRowViewModel> tickedChanged,
        string? formatTag = null)
    {
        List = list;
        Key = row.Key;
        Label = row.Label;
        IsSmart = row.IsSmart;
        CountText = IpodPageText.RowCount(row.Songs, row.Bytes);
        _isTicked = row.Ticked;
        _tickedChanged = tickedChanged;
        FormatTarget = TargetOf(list, row);
        _formatTag = FormatTarget is null ? null : formatTag;
    }

    public IpodPickerList List { get; }
    /// <summary>Playlist id, artist name, genre or album key (as in <see cref="IpodSelection"/>).</summary>
    public string Key { get; }
    public string Label { get; }
    public bool IsSmart { get; }
    /// <summary>"12 songs · 48 MB".</summary>
    public string CountText { get; }

    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (!Set(ref _isTicked, value)) return;
            OnPropertyChanged(nameof(TickStatus));
            _tickedChanged(this);
        }
    }

    /// <summary>Changes the tick on screen without telling the page (used to undo a tick the page refused).</summary>
    internal void ShowTicked(bool ticked)
    {
        if (Set(ref _isTicked, ticked, nameof(IsTicked))) OnPropertyChanged(nameof(TickStatus));
    }

    /// <summary>"Ticked" or "Not ticked", for screen readers (the row's tick box itself can't take focus).</summary>
    public string TickStatus => _isTicked ? "Ticked" : "Not ticked";

    /// <summary>The playlist or album this row stands for; null for artists, genres and playlists Wheelhouse can't sync.</summary>
    public IpodFormatTarget? FormatTarget { get; }

    /// <summary>The row can have its own format (only playlists and albums can): it gets the Format menu.</summary>
    public bool CanHaveFormat => FormatTarget is not null;

    /// <summary>"AAC 256" when the playlist or album has its own format, else null.</summary>
    public string? FormatTag
    {
        get => _formatTag;
        internal set
        {
            if (Set(ref _formatTag, value)) OnPropertyChanged(nameof(HasFormatTag));
        }
    }

    public bool HasFormatTag => _formatTag is not null;

    private static IpodFormatTarget? TargetOf(IpodPickerList list, IpodPickerRow row) => list switch
    {
        IpodPickerList.Playlists when long.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            => new IpodFormatTarget(id, null, row.FormatName ?? row.Label),
        IpodPickerList.Albums => new IpodFormatTarget(null, row.Key, row.FormatName ?? row.Label),
        _ => null,
    };
}
