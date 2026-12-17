using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The iPod's Sync Overview window (layout, mouse and keyboard wiring only; the logic is in IpodOverviewViewModel). Cancel,
/// Esc or the window's X closes it and syncs nothing.
/// </summary>
public partial class IpodOverviewWindow : Window
{
    private bool _closing;

    public IpodOverviewWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            // The page went away before the window showed.
            if (DataContext is IpodOverviewViewModel { IsClosed: true }) CloseSoon();
        };
        Closing += (_, _) => _closing = true;
    }

    /// <summary>The view model closes on Sync now and when its page goes away (the iPod was unplugged): the window closes too.</summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is IpodOverviewViewModel old) old.Closed -= OnOverviewClosed;
        if (e.NewValue is IpodOverviewViewModel overview) overview.Closed += OnOverviewClosed;
    }

    private void OnOverviewClosed(object? sender, EventArgs e) => CloseSoon();

    private void CloseSoon() => Dispatcher.BeginInvoke(() =>
    {
        if (!_closing) Close();
    });

    /// <summary>A click anywhere on a line but its tick box or button (they handle theirs) opens or closes it.</summary>
    private void OnLineClick(object sender, MouseButtonEventArgs e)
    {
        if (IpodFormatListInput.ItemAt(Lines, e.OriginalSource)?.DataContext is IpodOverviewRowViewModel row) row.IsExpanded = !row.IsExpanded;
    }

    /// <summary>Right opens, Left closes, Space ticks or unticks the focused line.</summary>
    private void OnLineKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None
            || IpodFormatListInput.ItemAt(Lines, e.OriginalSource)?.DataContext is not IpodOverviewRowViewModel row) return;
        // The "Review…" button in a line keeps its own Space.
        if (e.OriginalSource is Button) return;
        switch (e.Key)
        {
            case Key.Right: row.IsExpanded = true; break;
            case Key.Left: row.IsExpanded = false; break;
            case Key.Space: row.IsTicked = null; break;
            default: return;
        }
        e.Handled = true;
    }
}
