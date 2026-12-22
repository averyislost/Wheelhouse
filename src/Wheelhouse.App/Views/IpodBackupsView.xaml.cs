using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Views;

/// <summary>The iPod page's Backups tab: layout and keyboard wiring only (the logic is in IpodBackupsViewModel).</summary>
public partial class IpodBackupsView : UserControl
{
    public IpodBackupsView() => InitializeComponent();

    /// <summary>Delete deletes the chosen backups (it asks first); Space marks the focused one Keep, or not.</summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Delete && DataContext is IpodBackupsViewModel backups)
        {
            if (backups.DeleteCommand.CanExecute(null)) backups.DeleteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && (e.OriginalSource as ListBoxItem)?.DataContext is IpodBackupRowViewModel row)
        {
            row.IsKept = !row.IsKept;
            e.Handled = true;
        }
    }
}
