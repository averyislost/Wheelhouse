using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The taskbar button (UI polish, Dec 2026): Previous / Play-Pause / Next under its thumbnail, and its progress bar
/// (<see cref="MainViewModel.Taskbar"/>: an iPod sync, a big scan, red after a failed sync). The icons are Wheelhouse's
/// own drawings (the toolbar's), not Apple's.
/// </summary>
public partial class MainWindow
{
    private ThumbButtonInfo _thumbPrevious = null!, _thumbPlayPause = null!, _thumbNext = null!;
    private ImageSource _iconPlay = null!, _iconPause = null!;
    /// <summary>The thumbnail buttons and progress: on this window's taskbar button, or the mini player's while it shows.</summary>
    private TaskbarItemInfo? _taskbar;

    private void SetUpTaskbar()
    {
        _thumbPrevious = new ThumbButtonInfo { Description = "Previous" };
        _thumbPlayPause = new ThumbButtonInfo { Description = "Play" };
        _thumbNext = new ThumbButtonInfo { Description = "Next" };
        _thumbPrevious.Click += (_, _) => _vm.Previous();
        _thumbPlayPause.Click += (_, _) => _vm.PlayPause();
        _thumbNext.Click += (_, _) => _vm.Next();
        DrawThumbIcons();
        _taskbar = new TaskbarItemInfo
        {
            ThumbButtonInfos = new ThumbButtonInfoCollection { _thumbPrevious, _thumbPlayPause, _thumbNext },
        };
        TaskbarItemInfo = _taskbar;   // moves to the mini player while that is shown (MainWindow.ApplyMiniPlayer)
        UpdateThumbButtons();
        UpdateTaskbarProgress();
        // Windows' light/dark setting can change while Wheelhouse runs: redraw the icons in the new colour.
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    /// <summary>Draws the icons in the taskbar's colours (not the app theme): dark icons on a light taskbar.</summary>
    private void DrawThumbIcons()
    {
        var ink = TaskbarIsLight() ? Color.FromRgb(0x30, 0x30, 0x30) : Colors.White;
        _iconPlay = TaskbarIcon("IconPlay", ink);
        _iconPause = TaskbarIcon("IconPause", ink);
        _thumbPrevious.ImageSource = TaskbarIcon("IconPrevious", ink);
        _thumbNext.ImageSource = TaskbarIcon("IconNext", ink);
        _thumbPlayPause.ImageSource = _vm.IsPlaying ? _iconPause : _iconPlay;
    }

    /// <summary>Raised on a system thread; the light/dark switch comes as the General category.</summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_taskbar is null) return;
            DrawThumbIcons();
        });
    }

    /// <summary>Play or Pause by the state; greyed when they can't act (the same rules as the Controls menu).</summary>
    private void UpdateThumbButtons()
    {
        if (_taskbar is null) return;
        _thumbPlayPause.ImageSource = _vm.IsPlaying ? _iconPause : _iconPlay;
        _thumbPlayPause.Description = _vm.PlayPauseLabel;
        _thumbPlayPause.IsEnabled = _vm.CanPlayPause;
        _thumbPrevious.IsEnabled = _thumbNext.IsEnabled = _vm.HasNowPlaying;
    }

    private void UpdateTaskbarProgress()
    {
        if (_taskbar is not { } info) return;
        var state = _vm.Taskbar;
        info.ProgressState = state.Kind switch
        {
            TaskbarProgressKind.Normal => TaskbarItemProgressState.Normal,
            TaskbarProgressKind.Indeterminate => TaskbarItemProgressState.Indeterminate,
            TaskbarProgressKind.Error => TaskbarItemProgressState.Error,
            _ => TaskbarItemProgressState.None,
        };
        info.ProgressValue = state.Value;
    }

    /// <summary>One of the toolbar's icon shapes (24×24 drawings) as a picture for a thumbnail button.</summary>
    private ImageSource TaskbarIcon(string key, Color ink)
    {
        var shape = (Geometry)FindResource(key);
        var group = new DrawingGroup();
        // A clear 24×24 square keeps every icon the same size and centred, as on the toolbar.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        var brush = new SolidColorBrush(ink);
        brush.Freeze();
        group.Children.Add(new GeometryDrawing(brush, null, shape));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>Whether the Windows taskbar uses the light look (Settings › Personalisation › Colours). Dark if unknown.</summary>
    private static bool TaskbarIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }
}
