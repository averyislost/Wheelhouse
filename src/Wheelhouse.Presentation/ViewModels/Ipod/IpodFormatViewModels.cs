using Wheelhouse.Core.Formats;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One format in an override row's drop-down. <see cref="All"/> holds the only instances, so the drop-down can select by reference.</summary>
public sealed record IpodFormatChoiceOption(IpodFormatChoice Choice, string Label)
{
    public static IReadOnlyList<IpodFormatChoiceOption> All { get; } =
        IpodFormatChoices.Offered.Select(c => new IpodFormatChoiceOption(c, IpodFormatChoices.Label(c))).ToList();

    public static IpodFormatChoiceOption For(IpodFormatChoice choice) => All.First(o => o.Choice == choice);
}

/// <summary>Something "Different format for…" can be added for: a playlist or an album in the library.</summary>
public sealed record IpodFormatOverrideCandidate(long? PlaylistId, string? AlbumKey, string Label)
{
    /// <summary>"Playlist" or "Album", shown beside the name.</summary>
    public string KindText => PlaylistId is not null ? "Playlist" : "Album";

    public IpodFormatOverride ToOverride(IpodFormatChoice choice) =>
        new() { PlaylistId = PlaylistId, AlbumKey = AlbumKey, ConvertTo = IpodFormatChoices.Key(choice), Name = Label };
}

/// <summary>One row of "Different format for…": a playlist or album, its format, and Remove.</summary>
public sealed class IpodFormatOverrideRow : ObservableObject
{
    private readonly Action<IpodFormatOverrideRow> _changed;
    private IpodFormatChoice _choice;

    public IpodFormatOverrideRow(IpodFormatOverride target, string name, bool missing,
        Action<IpodFormatOverrideRow> changed, Action<IpodFormatOverrideRow> remove)
    {
        PlaylistId = target.PlaylistId;
        AlbumKey = target.AlbumKey;
        Name = name;
        Missing = missing;
        _choice = IpodFormatChoices.Parse(target.ConvertTo);
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    public long? PlaylistId { get; }
    public string? AlbumKey { get; }
    /// <summary>The playlist's name or "Artist – Album".</summary>
    public string Name { get; }
    /// <summary>The playlist or album is no longer in the library: shown greyed and ignored.</summary>
    public bool Missing { get; }
    /// <summary><see cref="Name"/>, plus "(not in library)" when <see cref="Missing"/>.</summary>
    public string DisplayName => Missing ? IpodPageText.MissingOverride(Name) : Name;
    public string KindText => PlaylistId is not null ? "Playlist" : "Album";

    public IReadOnlyList<IpodFormatChoiceOption> Choices => IpodFormatChoiceOption.All;

    public IpodFormatChoice Choice => _choice;

    /// <summary>The row's format (two-way with its drop-down). Null (sent while the drop-down rebuilds) is ignored.</summary>
    public IpodFormatChoiceOption? SelectedChoice
    {
        get => IpodFormatChoiceOption.For(_choice);
        set
        {
            if (value is null || value.Choice == _choice) return;
            _choice = value.Choice;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Choice));
            _changed(this);
        }
    }

    public RelayCommand RemoveCommand { get; }

    /// <summary>The override this row stands for, with the name it shows.</summary>
    public IpodFormatOverride ToOverride() =>
        new() { PlaylistId = PlaylistId, AlbumKey = AlbumKey, ConvertTo = IpodFormatChoices.Key(_choice), Name = Name };
}
