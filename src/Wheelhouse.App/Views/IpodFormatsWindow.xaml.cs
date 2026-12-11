using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>
/// The iPod's "Formats for albums and playlists" window (layout and mouse wiring only; the logic is in
/// IpodFormatsListViewModel). Close (or Esc) closes it.
/// </summary>
public partial class IpodFormatsWindow : Window
{
    private bool _closing;

    public IpodFormatsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            // The page went away before the window showed.
            if (DataContext is IpodFormatsListViewModel { IsClosed: true }) CloseSoon();
        };
        Closing += (_, _) => _closing = true;
    }

    /// <summary>The list stops when its page goes away (e.g. the iPod was unplugged): the window closes too.</summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is IpodFormatsListViewModel old) old.Closed -= OnListClosed;
        if (e.NewValue is IpodFormatsListViewModel list) list.Closed += OnListClosed;
    }

    private void OnListClosed(object? sender, EventArgs e) => CloseSoon();

    private void CloseSoon() => Dispatcher.BeginInvoke(() =>
    {
        if (!_closing) Close();
    });

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnListRightButtonDown(object sender, MouseButtonEventArgs e) =>
        IpodFormatListInput.HighlightOnRightClick(FormatsList, e);

    /// <summary>Right-click: the Format menu for the highlighted rows.</summary>
    private void OnListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not IpodFormatsListViewModel list)
        {
            e.Handled = true;
            return;
        }
        IpodFormatListInput.FillMenu(FormatsList, e, () => list.FormatMenuFor(FormatsList.SelectedItems.Cast<object?>()));
    }
}
