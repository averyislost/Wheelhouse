using System.Globalization;
using Wheelhouse.Core.Formats;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One format the Format menu offers. <see cref="All"/> holds the only instances, in the drop-down's order.</summary>
public sealed record IpodFormatChoiceOption(IpodFormatChoice Choice, string Label)
{
    public static IReadOnlyList<IpodFormatChoiceOption> All { get; } =
        IpodFormatChoices.Offered.Select(c => new IpodFormatChoiceOption(c, IpodFormatChoices.Label(c))).ToList();

    public static IpodFormatChoiceOption For(IpodFormatChoice choice) => All.First(o => o.Choice == choice);
}

/// <summary>
/// Something that can have its own format: a playlist (<see cref="PlaylistId"/>) or an album (<see cref="AlbumKey"/>,
/// <c>Track.AlbumKey</c>). <see cref="Name"/> is what is remembered with a new override, for when it leaves the library.
/// </summary>
public sealed record IpodFormatTarget(long? PlaylistId, string? AlbumKey, string Name)
{
    public bool IsPlaylist => PlaylistId is not null;

    /// <summary>"Playlist" or "Album".</summary>
    public string KindText => IsPlaylist ? "Playlist" : "Album";

    /// <summary>Which playlist or album this is, as text ("p:12" / "a:key"); the same for an override of it.</summary>
    internal string Key => KeyOf(PlaylistId, AlbumKey);

    internal static string KeyOf(IpodFormatOverride o) => KeyOf(o.PlaylistId, o.AlbumKey);

    private static string KeyOf(long? playlistId, string? albumKey) =>
        playlistId is { } id ? "p:" + id.ToString(CultureInfo.InvariantCulture) : "a:" + albumKey;

    /// <summary>A new override for this target in <paramref name="choice"/>.</summary>
    internal IpodFormatOverride ToOverride(IpodFormatChoice choice) =>
        new() { PlaylistId = PlaylistId, AlbumKey = AlbumKey, ConvertTo = IpodFormatChoices.Key(choice), Name = Name };
}

/// <summary>A row the Format menu can act on (a picker row or a row of the Formats window).</summary>
public interface IIpodFormatRow
{
    /// <summary>The playlist or album the row stands for, or null when it can't have a format (artists, genres).</summary>
    IpodFormatTarget? FormatTarget { get; }
}

/// <summary>One format line of the Format menu: its label, whether every target has it now, and the command that sets it.</summary>
public sealed class IpodFormatMenuChoice
{
    internal IpodFormatMenuChoice(IpodFormatChoiceOption option, bool isCurrent, Action set)
    {
        Choice = option.Choice;
        Label = option.Label;
        IsCurrent = isCurrent;
        Command = new RelayCommand(set);
    }

    public IpodFormatChoice Choice { get; }
    /// <summary>"AAC 256 kbps".</summary>
    public string Label { get; }
    /// <summary>Every target has its own format and it is this one (the menu marks it).</summary>
    public bool IsCurrent { get; }
    public RelayCommand Command { get; }
}

/// <summary>
/// The right-click Format menu for some rows: one line per format, then "Use the default format (X)".
/// Made fresh each time the menu opens (the WPF layer turns it into menu items), so it is never out of date.
/// </summary>
public sealed class IpodFormatMenu
{
    internal IpodFormatMenu(IReadOnlyList<IpodFormatTarget> targets, IReadOnlyList<IpodFormatMenuChoice> choices,
        string useDefaultText, bool canUseDefault, Action useDefault, string header = IpodPageText.FormatMenu)
    {
        Header = header;
        Targets = targets;
        Choices = choices;
        UseDefaultText = useDefaultText;
        CanUseDefault = canUseDefault;
        UseDefaultCommand = new RelayCommand(useDefault, () => CanUseDefault);
    }

    /// <summary>The menu's own line, with its access key: "_Format", or "_Format (5 albums)" for every ticked row.</summary>
    public string Header { get; }
    /// <summary>The playlists and albums the menu acts on.</summary>
    public IReadOnlyList<IpodFormatTarget> Targets { get; }
    public IReadOnlyList<IpodFormatMenuChoice> Choices { get; }
    /// <summary>"Use the default format (AAC 256 kbps)".</summary>
    public string UseDefaultText { get; }
    /// <summary>Some target has its own format (otherwise the line is greyed out).</summary>
    public bool CanUseDefault { get; }
    public RelayCommand UseDefaultCommand { get; }
}

/// <summary>
/// One row of the Formats window: a playlist or album, what it is, and its own format if it has one. Rows don't change;
/// the list is built again after each change. Which rows are highlighted is the list's own business.
/// </summary>
public sealed class IpodFormatsListRow : IIpodFormatRow
{
    internal IpodFormatsListRow(IpodFormatTarget target, bool missing, string? formatTag)
    {
        Target = target;
        Missing = missing;
        FormatTag = formatTag;
    }

    public IpodFormatTarget Target { get; }
    IpodFormatTarget? IIpodFormatRow.FormatTarget => Target;
    /// <summary>The playlist's name or "Artist – Album".</summary>
    public string Name => Target.Name;
    /// <summary>The playlist or album is no longer in the library: shown greyed (its format is kept but does nothing).</summary>
    public bool Missing { get; }
    /// <summary><see cref="Name"/>, plus "(not in library)" when <see cref="Missing"/>.</summary>
    public string DisplayName => Missing ? IpodPageText.MissingOverride(Name) : Name;
    /// <summary>"Playlist" or "Album".</summary>
    public string KindText => Target.KindText;
    /// <summary>"AAC 256" when it has its own format, else null.</summary>
    public string? FormatTag { get; }
    public bool HasFormatTag => FormatTag is not null;
}
