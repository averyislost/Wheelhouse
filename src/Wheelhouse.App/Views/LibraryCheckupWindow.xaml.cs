using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>The Library Checkup window (layout and the chosen lines only; the logic is in LibraryCheckupViewModel). Closing it stops a check.</summary>
public partial class LibraryCheckupWindow : Window
{
    private bool _filling;

    public LibraryCheckupWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LibraryCheckupViewModel old) old.RowsReplaced -= OnRowsReplaced;
            if (e.NewValue is not LibraryCheckupViewModel vm) return;
            vm.RowsReplaced += OnRowsReplaced;
            Fill(vm);
        };
        Closed += (_, _) =>
        {
            if (DataContext is LibraryCheckupViewModel vm) vm.RowsReplaced -= OnRowsReplaced;
        };
    }

    private void OnRowsReplaced(object? sender, EventArgs e) => Fill((LibraryCheckupViewModel)sender!);

    private void Fill(LibraryCheckupViewModel vm)
    {
        // Emptying the list must not be taken for the person choosing nothing.
        _filling = true;
        try
        {
            Found.ItemsSource = vm.Rows;
            foreach (var row in vm.RowsToSelect) Found.SelectedItems.Add(row);
        }
        finally { _filling = false; }
        if (vm.RowsToSelect.Count > 0) Found.ScrollIntoView(vm.RowsToSelect[0]);
        else if (vm.Rows.Count > 0) Found.ScrollIntoView(vm.Rows[0]);
    }

    private void OnFoundSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && DataContext is LibraryCheckupViewModel vm) vm.Select(Found.SelectedItems.OfType<CheckupRow>());
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
