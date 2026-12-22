namespace Wheelhouse.Presentation.Services;

/// <summary>The mini player's size and where it opens (View ▸ Mini Player).</summary>
public static class MiniPlayerLayout
{
    public const double Width = 560;
    public const double Height = 78;
    /// <summary>Its distance from the main screen's top-right corner when it has no usable saved spot.</summary>
    public const double Margin = 24;

    /// <summary>
    /// The saved spot when the window's middle is on a screen, moved fully onto that screen (<see cref="WindowPlacement"/>);
    /// otherwise (nothing saved, a nonsense value, a screen that's gone) near the top-right of the main screen.
    /// </summary>
    public static (double Left, double Top) Place(double? left, double? top, IReadOnlyList<ScreenArea> screens, ScreenArea main) =>
        WindowPlacement.Place(left, top, Width, Height, screens) ?? (main.Right - Width - Margin, main.Top + Margin);
}

/// <summary>The keys the mini player knows (the window maps WPF's keys onto these).</summary>
public enum MiniPlayerKey { Other, Escape, M, Space, Left, Right, F11 }

[Flags]
public enum MiniPlayerModifiers { None = 0, Control = 1, Shift = 2, Alt = 4, Windows = 8 }

/// <summary>What a key does in the mini player. <see cref="Swallow"/>: handled, nothing happens (a held arrow key).</summary>
public enum MiniPlayerAction { None, FullWindow, PlayPause, Back, Forward, Swallow, PortholeFullScreen }

/// <summary>The mini player's keys: Esc and Ctrl+Shift+M go back to the full window; Space, Left, Right and F11 as in the main window.</summary>
public static class MiniPlayerKeys
{
    /// <summary>Left and Right jump this far, as in the main window.</summary>
    public const double JumpSeconds = 10;

    /// <param name="onSlider">A slider (the volume) has the keyboard focus: Left and Right are its own.</param>
    public static MiniPlayerAction ActionFor(MiniPlayerKey key, MiniPlayerModifiers modifiers, bool isRepeat, bool hasSong, bool onSlider = false) => key switch
    {
        MiniPlayerKey.Left or MiniPlayerKey.Right when onSlider => MiniPlayerAction.None,
        MiniPlayerKey.Escape when modifiers == MiniPlayerModifiers.None => MiniPlayerAction.FullWindow,
        MiniPlayerKey.M when modifiers == (MiniPlayerModifiers.Control | MiniPlayerModifiers.Shift) => MiniPlayerAction.FullWindow,
        MiniPlayerKey.Space when modifiers == MiniPlayerModifiers.None => MiniPlayerAction.PlayPause,
        // One press is one jump: the repeats of a held key would run through the whole song in a second.
        MiniPlayerKey.Left or MiniPlayerKey.Right when modifiers == MiniPlayerModifiers.None && hasSong =>
            isRepeat ? MiniPlayerAction.Swallow : key == MiniPlayerKey.Left ? MiniPlayerAction.Back : MiniPlayerAction.Forward,
        MiniPlayerKey.F11 when modifiers == MiniPlayerModifiers.None => isRepeat ? MiniPlayerAction.Swallow : MiniPlayerAction.PortholeFullScreen,
        _ => MiniPlayerAction.None,
    };
}
