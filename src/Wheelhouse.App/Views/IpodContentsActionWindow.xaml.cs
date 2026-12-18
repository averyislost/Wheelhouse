using System.Windows;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// What Import… or Remove from iPod… will do (layout, mouse and keyboard wiring only; the logic is in IpodContentsActionViewModel).
/// Cancel, Esc or the window's X closes it and nothing happens.
/// </summary>
public partial class IpodContentsActionWindow : Window
{
    private bool _closing;

    public IpodContentsActionWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            // The page went away before the window showed.
            if (DataContext is IpodContentsActionViewModel { IsClosed: true }) CloseSoon();
        };
        Closing += (_, _) => _closing = true;
    }

    /// <summary>The view model closes on Import now / Remove now and when its page goes away: the window closes too.</summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is IpodContentsActionViewModel old) old.Closed -= OnActionClosed;
        if (e.NewValue is IpodContentsActionViewModel action) action.Closed += OnActionClosed;
    }

    private void OnActionClosed(object? sender, EventArgs e) => CloseSoon();

    private void CloseSoon() => Dispatcher.BeginInvoke(() =>
    {
        if (!_closing) Close();
    });

    /// <summary>A click on a line opens or closes it.</summary>
    private void OnLineClick(object sender, MouseButtonEventArgs e)
    {
        if (IpodFormatListInput.ItemAt(Lines, e.OriginalSource)?.DataContext is IpodOverviewRowViewModel row) row.IsExpanded = !row.IsExpanded;
    }

    /// <summary>Right opens, Left closes the focused line.</summary>
    private void OnLineKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None
            || IpodFormatListInput.ItemAt(Lines, e.OriginalSource)?.DataContext is not IpodOverviewRowViewModel row) return;
        switch (e.Key)
        {
            case Key.Right: row.IsExpanded = true; break;
            case Key.Left: row.IsExpanded = false; break;
            default: return;
        }
        e.Handled = true;
    }
}
