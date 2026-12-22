using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The window that Import… and Remove from iPod… on the On This iPod tab and Restore… on the Backups tab open, like the Sync Overview: what will be imported or
/// removed, each line opening to what it holds. Nothing happens until Import now or Remove now. The ticks are on the tab, so the
/// lines here have none. UI thread only.
/// </summary>
public sealed class IpodContentsActionViewModel : IpodLinesViewModel
{
    private IpodContentsActionViewModel(bool isRemove, string title, string question, IReadOnlyList<IpodOverviewNode> lines,
        IReadOnlyList<string> notes, IReadOnlyList<string> warnings, string? confirm = null)
    {
        (IsRemove, Title, Question, Notes) = (isRemove, title, question, notes);
        Warnings = warnings;
        ConfirmText = confirm ?? (isRemove ? "Remove now" : "Import now");
        ConfirmCommand = new RelayCommand(Confirm, () => !IsClosed);
        ShowLines(lines);
    }

    /// <param name="songs">Every song to copy, also <paramref name="forPlaylists"/> that only the playlists need.</param>
    public static IpodContentsActionViewModel ForImport(string ipodName, IReadOnlyList<IpodListedPlaylist> playlists, IReadOnlyList<IpodOnlySong> songs,
        int forPlaylists, string? folder, string? lacking) =>
        new(false, "Import from " + ipodName, IpodPageText.ImportQuestion(playlists.Count, songs),
            IpodContentsPreview.Lines(playlists, songs, forPlaylists, IpodPreviewKind.Add), IpodPageText.ImportNotes(songs.Count, folder, lacking), []);

    public static IpodContentsActionViewModel ForRemove(string ipodName, IReadOnlyList<IpodListedPlaylist> playlists, IReadOnlyList<IpodOnlySong> songs) =>
        new(true, "Remove from " + ipodName, IpodPageText.RemoveTitle(playlists, songs),
            IpodContentsPreview.Lines(playlists, songs, 0, IpodPreviewKind.Remove), IpodPageText.RemoveNotes(playlists, songs),
            IpodPageText.RemoveWarning(songs.Count) is { } warning ? [warning] : []);

    /// <summary>Restore… on the Backups tab.</summary>
    public static IpodContentsActionViewModel ForRestore(string ipodName, IpodBackupInfo backup, IpodRestorePlan plan, IReadOnlySet<ulong> filesDeleted, bool entireLibrary) =>
        new(false, "Restore " + ipodName, IpodBackupText.RestoreQuestion(backup, plan), IpodBackupText.RestoreLines(plan, filesDeleted),
            IpodBackupText.RestoreNotes(entireLibrary), IpodBackupText.RestoreWarnings(plan, filesDeleted), "Restore now");

    /// <summary>A removal, else an import.</summary>
    public bool IsRemove { get; }
    public string Title { get; }
    /// <summary>"Import 1 playlist and 3 songs (12 MB) to Wheelhouse?"</summary>
    public string Question { get; }
    public IReadOnlyList<string> Notes { get; }
    /// <summary>Said in the notice box: songs that will be gone for good.</summary>
    public IReadOnlyList<string> Warnings { get; }
    public string ConfirmText { get; }

    public RelayCommand ConfirmCommand { get; }
    /// <summary>Import now, Remove now or Restore now was pressed; false = Cancel.</summary>
    public bool Accepted { get; private set; }

    public bool IsClosed { get; private set; }
    /// <summary>The window should close: the button was pressed, or the page went away (the iPod was unplugged).</summary>
    public event EventHandler? Closed;

    private void Confirm()
    {
        if (IsClosed) return;
        Accepted = true;
        Close();
    }

    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        ConfirmCommand.RaiseCanExecuteChanged();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    protected override bool TickNode(IpodOverviewNode node, bool on) => false;
}
