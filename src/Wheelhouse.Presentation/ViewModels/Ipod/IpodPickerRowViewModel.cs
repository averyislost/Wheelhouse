using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The four lists of the Selected picker.</summary>
public enum IpodPickerList { Playlists, Artists, Genres, Albums }

/// <summary>One tick-box row in a picker list. Made off the UI thread; the page swaps whole lists.</summary>
public sealed class IpodPickerRowViewModel : ObservableObject
{
    private readonly Action<IpodPickerRowViewModel> _tickedChanged;
    private bool _isTicked;

    public IpodPickerRowViewModel(IpodPickerList list, IpodPickerRow row, Action<IpodPickerRowViewModel> tickedChanged)
    {
        List = list;
        Key = row.Key;
        Label = row.Label;
        IsSmart = row.IsSmart;
        CountText = IpodPageText.RowCount(row.Songs, row.Bytes);
        _isTicked = row.Ticked;
        _tickedChanged = tickedChanged;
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
            if (Set(ref _isTicked, value)) _tickedChanged(this);
        }
    }

    /// <summary>Changes the tick on screen without telling the page (used to undo a tick the page refused).</summary>
    internal void ShowTicked(bool ticked) => Set(ref _isTicked, ticked, nameof(IsTicked));
}
