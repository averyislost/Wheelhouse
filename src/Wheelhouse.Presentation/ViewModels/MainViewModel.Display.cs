using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One row of View ▸ Display Colour: the name, its colour dot and a tick on the current one; or the line above
/// "Match Accent Colour" (<see cref="IsSeparator"/>).</summary>
public sealed class DisplayMenuItem : ObservableObject
{
    private bool _isChecked;
    private string _swatchHex = "";

    public DisplayMenuItem(string name, string? accent, Action<string> choose)
    {
        Name = name;
        Label = DisplayPalette.MenuLabel(name);
        _swatchHex = DisplayPalette.Dot(name, accent);
        ChooseCommand = new RelayCommand(() => choose(name));
    }

    private DisplayMenuItem() => IsSeparator = true;

    internal static DisplayMenuItem Separator() => new();

    public bool IsSeparator { get; }
    public string Name { get; } = "";
    /// <summary>The menu text with "_" before its access key; the keys are all different.</summary>
    public string Label { get; } = "";
    /// <summary>What a screen reader says.</summary>
    public string SpokenName => Label.Replace("_", "");
    public RelayCommand? ChooseCommand { get; }

    /// <summary>The dot's colour (<c>#RRGGBB</c>); "Match Accent Colour" has the accent's, so it changes with it.</summary>
    public string SwatchHex
    {
        get => _swatchHex;
        internal set => Set(ref _swatchHex, value);
    }

    public bool IsChecked
    {
        get => _isChecked;
        internal set => Set(ref _isChecked, value);
    }
}

public sealed partial class MainViewModel
{
    // ================= Display colour (View ▸ Display Colour) =================

    /// <summary>The Now Playing display's colour: the saved name, or Original when none (or an unknown one) is saved.</summary>
    public string DisplayColour => DisplayPalette.Normalize(_settings.DisplayColour);

    /// <summary>The menu, in order; exactly one is ticked.</summary>
    public IReadOnlyList<DisplayMenuItem> DisplayItems { get; private set; } = [];

    /// <summary>The App repaints the display with the colour named. An accent change repaints it too, without this.</summary>
    public event EventHandler<string>? DisplayColourChanged;

    private void CreateDisplayCommands()
    {
        var items = DisplayPalette.Names.Select(n => new DisplayMenuItem(n, Accent, SetDisplayColour)).ToList();
        items.Insert(items.Count - 1, DisplayMenuItem.Separator());
        DisplayItems = items;
        TickDisplayColour();
        AccentChanged += (_, accent) => DisplayItems.First(i => i.Name == DisplayPalette.Match).SwatchHex = DisplayPalette.Dot(DisplayPalette.Match, accent);
    }

    private void SetDisplayColour(string name)
    {
        var colour = DisplayPalette.Normalize(name);
        if (colour == DisplayColour) return;
        _settings.DisplayColour = colour;
        SaveSettings();
        TickDisplayColour();
        OnPropertyChanged(nameof(DisplayColour));
        DisplayColourChanged?.Invoke(this, colour);
    }

    private void TickDisplayColour()
    {
        var current = DisplayColour;
        foreach (var item in DisplayItems) item.IsChecked = item.Name == current;
    }
}
