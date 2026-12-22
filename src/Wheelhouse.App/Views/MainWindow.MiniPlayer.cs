using System.Windows;
using System.Windows.Interop;

namespace Wheelhouse.App.Views;

/// <summary>
/// Switching between this window and the mini player (<see cref="Presentation.ViewModels.MainViewModel.IsMiniPlayer"/>).
/// This window is only hidden, never closed: its handle stays, so Windows' media controls and media keys keep working, and
/// closing the mini player closes this window (which quits Wheelhouse).
/// </summary>
public partial class MainWindow
{
    private MiniPlayerWindow? _mini;
    private bool _closed;
    /// <summary>Windows of this one (the Equalizer) hidden with it while the mini player shows; shown again with it.</summary>
    private readonly List<Window> _hiddenWithMe = [];

    /// <summary>True while the Closing event runs: WPF refuses to show a window then.</summary>
    public bool IsClosing { get; private set; }

    /// <summary>
    /// The first showing: this window, or the mini player when the last run ended in it. Either way this window gets its
    /// handle now (media controls, the Recycle Bin's owner). If the mini player can't be shown, the full window is.
    /// </summary>
    public void ShowAtStart()
    {
        if (_vm.IsMiniPlayer)
        {
            try
            {
                new WindowInteropHelper(this).EnsureHandle();
                ApplyMiniPlayer();
                return;
            }
            catch (Exception ex)
            {
                Services.Log.Error("Starting in the mini player", ex);
                try
                {
                    if (_mini is { } broken)
                    {
                        broken.TaskbarItemInfo = null;
                        broken.CloseForExit();
                    }
                }
                catch (InvalidOperationException) { }
                _mini = null;
                _vm.SetMiniPlayer(false);   // saved, so the next start is in the full window too (raises ApplyMiniPlayer)
            }
        }
        if (!IsVisible) Show();
    }

    private void ApplyMiniPlayer()
    {
        if (_closed) return;
        if (IsClosing)
        {
            // Not during Closing (WPF refuses Show then): once it's over, unless the window really closed.
            Dispatcher.BeginInvoke(() => { if (!_closed && !IsClosing) ApplyMiniPlayer(); });
            return;
        }
        if (_vm.IsMiniPlayer)
        {
            if (_mini is { IsVisible: true } && !IsVisible) return;
            _mini ??= new MiniPlayerWindow(_vm);
            // The taskbar's Previous / Play-Pause / Next and progress go with the button that is on the taskbar.
            TaskbarItemInfo = null;
            _mini.TaskbarItemInfo = _taskbar;
            _mini.PlaceOnScreen();   // a screen may have gone since it was last shown
            _mini.Show();
            if (_mini.WindowState == WindowState.Minimized) _mini.WindowState = WindowState.Normal;
            _mini.Activate();
            _hiddenWithMe.Clear();
            foreach (var owned in OwnedWindows.OfType<Window>().Where(w => w.IsVisible).ToList())
            {
                _hiddenWithMe.Add(owned);
                owned.Hide();
            }
            Hide();
        }
        else
        {
            if (_mini is { } mini)
            {
                mini.SavePosition();
                mini.TaskbarItemInfo = null;
            }
            TaskbarItemInfo = _taskbar;
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            foreach (var owned in _hiddenWithMe.Where(w => w.IsLoaded && ReferenceEquals(w.Owner, this))) owned.Show();
            _hiddenWithMe.Clear();
            _mini?.Hide();
        }
    }
}
