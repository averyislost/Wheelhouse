using System.Globalization;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The four lists of the Selected picker.</summary>
public enum IpodPickerList { Playlists, Artists, Genres, Albums }

/// <summary>One tick-box row in a picker list; artists and albums can also be a dash (partly chosen). Made off the UI thread; the page swaps whole lists.</summary>
public sealed class IpodPickerRowViewModel : ObservableObject, IIpodFormatRow
{
    private readonly Action<IpodPickerRowViewModel, bool> _tick;
    private readonly int _songs;
    private readonly long _bytes;
    private IpodTickInfo _info;
    private string? _syncsFrom;
    private string? _formatTag;

    public IpodPickerRowViewModel(IpodPickerList list, IpodPickerRow row, Action<IpodPickerRowViewModel, bool> tick,
        string? formatTag = null)
    {
        List = list;
        Key = row.Key;
        Label = row.Label;
        IsSmart = row.IsSmart;
        (_songs, _bytes) = (row.Songs, row.Bytes);
        _info = row.Tick;
        _tick = tick;
        FormatTarget = TargetOf(list, row);
        _formatTag = FormatTarget is null ? null : formatTag;
    }

    public IpodPickerList List { get; }
    /// <summary>Playlist id, artist name, genre or album key (as in <see cref="IpodSelection"/>).</summary>
    public string Key { get; }
    public string Label { get; }
    public bool IsSmart { get; }

    /// <summary>
    /// The line under the name: "12 songs · 48 MB"; for an artist "All albums, and new ones" or "1 of 4 albums"; for a
    /// partly chosen album "5 of 12 songs"; and what ticked playlists and genres still add to a row that isn't ticked.
    /// </summary>
    public string CountText
    {
        get
        {
            if (State == IpodTick.None && _syncsFrom is not null) return _syncsFrom;
            var line = List switch
            {
                IpodPickerList.Artists => IpodPageText.ArtistLine(_info, _songs, _bytes),
                IpodPickerList.Albums => IpodPageText.AlbumLine(_info, _songs, _bytes),
                _ => IpodPageText.RowCount(_songs, _bytes),
            };
            return State == IpodTick.Some && _syncsFrom is not null ? $"{line} · {_syncsFrom}" : line;
        }
    }

    public IpodTick State => _info.Tick;

    /// <summary>Fully ticked. Setting it asks the page to tick or untick the row, which may refuse.</summary>
    public bool IsTicked
    {
        get => State == IpodTick.All;
        set
        {
            if (value == IsTicked) return;
            _tick(this, value);
            if (value != IsTicked) RaiseTick();   // refused: put the box back
        }
    }

    /// <summary>Ticked or a dash.</summary>
    public bool IsChosen => State != IpodTick.None;

    /// <summary>What the row's box shows: true, false, or null for a dash.</summary>
    public bool? IsChecked => State switch { IpodTick.All => true, IpodTick.None => false, _ => null };

    /// <summary>The page changed the selection: shows the row's new tick.</summary>
    internal void Show(IpodTickInfo info)
    {
        if (_info == info) return;
        _info = info;
        RaiseTick();
    }

    private void RaiseTick()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsTicked));
        OnPropertyChanged(nameof(IsChosen));
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(TickStatus));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>"3 songs still sync from Recently Added", or null.</summary>
    internal string? SyncsFrom
    {
        get => _syncsFrom;
        set
        {
            if (Set(ref _syncsFrom, value)) OnPropertyChanged(nameof(CountText));
        }
    }

    /// <summary>"Ticked", "Partly ticked" or "Not ticked", for screen readers (the row's tick box itself can't take focus).</summary>
    public string TickStatus => State switch { IpodTick.All => "Ticked", IpodTick.Some => "Partly ticked", _ => "Not ticked" };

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
