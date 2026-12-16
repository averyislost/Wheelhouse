using System.Windows;
using System.Windows.Controls;

namespace Wheelhouse.App.Controls;

/// <summary>
/// Minimize, maximize or close on the main window's own top bar. Windows treats its area as the real title bar button (so
/// Windows 11 shows its snap layouts over maximize), which means the mouse never reaches WPF there: MainWindow.TitleBar
/// sets <see cref="IsOver"/> and <see cref="IsDown"/> and raises the click. Screen readers press it like any button.
/// </summary>
public sealed class CaptionButton : Button
{
    public static readonly DependencyProperty IsOverProperty = DependencyProperty.Register(
        nameof(IsOver), typeof(bool), typeof(CaptionButton), new PropertyMetadata(false));
    public static readonly DependencyProperty IsDownProperty = DependencyProperty.Register(
        nameof(IsDown), typeof(bool), typeof(CaptionButton), new PropertyMetadata(false));

    public bool IsOver { get => (bool)GetValue(IsOverProperty); set => SetValue(IsOverProperty, value); }
    public bool IsDown { get => (bool)GetValue(IsDownProperty); set => SetValue(IsDownProperty, value); }

    public void Press() => OnClick();
}
