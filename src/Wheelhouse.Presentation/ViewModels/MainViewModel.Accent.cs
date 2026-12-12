using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One row of View ▸ Accent Colour: the name, its colour dot and a tick on the current one.</summary>
public sealed class AccentMenuItem : ObservableObject
{
    private bool _isChecked;

    public AccentMenuItem(string name, Action<string> choose)
    {
        Name = name;
        Label = AccentPalette.MenuLabel(name);
        SwatchHex = AccentPalette.Get(name, dark: false).Accent;
        ChooseCommand = new RelayCommand(() => choose(name));
    }

    public string Name { get; }

    /// <summary>The menu text with "_" before its access key ("Gr_een"); the keys are all different.</summary>
    public string Label { get; }

    /// <summary>Chooses this accent (the menu item's command; same as <see cref="MainViewModel.SetAccentCommand"/>).</summary>
    public RelayCommand ChooseCommand { get; }

    /// <summary>The dot's colour (<c>#RRGGBB</c>): the accent as it looks in the Light theme.</summary>
    public string SwatchHex { get; }

    public bool IsChecked
    {
        get => _isChecked;
        internal set => Set(ref _isChecked, value);
    }
}

public sealed partial class MainViewModel
{
    // ================= Accent colour (View ▸ Accent Colour) =================

    /// <summary>The accent in use: the saved name, or Blue when none (or an unknown one) is saved.</summary>
    public string Accent => AccentPalette.Normalize(_settings.Accent);

    /// <summary>The menu's eight accents, in order; exactly one is ticked.</summary>
    public IReadOnlyList<AccentMenuItem> AccentItems { get; private set; } = [];

    /// <summary>Chooses an accent (parameter = its name; unknown = Blue), saves it and raises <see cref="AccentChanged"/>.</summary>
    public RelayCommand SetAccentCommand { get; private set; } = null!;

    /// <summary>The App repaints with the accent named (the same path as <see cref="ThemeChanged"/>).</summary>
    public event EventHandler<string>? AccentChanged;

    private void CreateAccentCommands()
    {
        AccentItems = AccentPalette.Names.Select(n => new AccentMenuItem(n, SetAccent)).ToArray();
        TickAccent();
        SetAccentCommand = new RelayCommand(p => SetAccent(p as string));
    }

    private void SetAccent(string? name)
    {
        var accent = AccentPalette.Normalize(name);
        if (accent == Accent && _settings.Accent == accent) return;
        _settings.Accent = accent;
        SaveSettings();
        TickAccent();
        OnPropertyChanged(nameof(Accent));
        AccentChanged?.Invoke(this, accent);
    }

    private void TickAccent()
    {
        var current = Accent;
        foreach (var item in AccentItems) item.IsChecked = item.Name == current;
    }
}
