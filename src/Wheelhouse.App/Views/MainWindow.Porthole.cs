using System.Windows;

namespace Wheelhouse.App.Views;

/// <summary>The big porthole in full screen (<see cref="Presentation.ViewModels.MainViewModel.IsPortholeFullScreen"/>): a window of its own
/// on this window's screen. Meanwhile the porthole in this window stops drawing.</summary>
public partial class MainWindow
{
    private PortholeWindow? _fullScreen;

    private void ApplyPortholeFullScreen()
    {
        if (!_vm.IsPortholeFullScreen)
        {
            _fullScreen?.Close();
            return;
        }
        if (_fullScreen is not null || _closed) return;

        var area = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        var window = new PortholeWindow(_vm) { Owner = this, Width = 400, Height = 300 };
        (window.Left, window.Top) = (area.Left + area.Width / 2 - 200, area.Top + area.Height / 2 - 150);
        window.Closed += (_, _) =>
        {
            _fullScreen = null;
            PortholeInPage.Visibility = Visibility.Visible;
            _vm.IsPortholeFullScreen = false;
            if (_closed) return;
            Activate();
            FocusPorthole();
        };
        _fullScreen = window;
        PortholeInPage.Visibility = Visibility.Hidden;
        window.Show();
        window.Activate();
    }
}
