using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The Backups tab: reading the list, and running what its buttons start. Backing up and restoring set <see cref="IsSyncing"/>,
/// like a sync.</summary>
public sealed partial class IpodPageViewModel
{
    private bool _backupsStale = true;
    private int _backupsVersion;

    public IpodBackupsViewModel Backups { get; }

    /// <summary>The tab is offered.</summary>
    public bool HasBackups => _access.Backups is not null;

    /// <summary>The Backups tab is in front.</summary>
    public bool ShowsBackups
    {
        get => _tab == IpodPageTab.Backups;
        set { if (value) Show(IpodPageTab.Backups); else if (ShowsBackups) Show(IpodPageTab.Sync); }
    }

    public bool ShowsBackupsButtons => ShowsBackups && !IsSyncing;

    /// <summary>Reads the backups folder again, in the background; later, if the tab can't be seen now.</summary>
    private void ScheduleBackups()
    {
        if (_access.Backups is not { } backups) return;
        if (!ShowsBackups || !IsActive || IsSyncing || IsLoading || _look is null)
        {
            _backupsStale = true;
            return;
        }
        _backupsStale = false;
        var version = Next(ref _backupsVersion);
        var (identity, model) = (_identity, BackupModel());
        StartJob(TimeSpan.Zero, () => Is(ref _backupsVersion, version), () =>
        {
            var all = backups.List(Root, identity, model);
            return () => Backups.Show(all, identity);
        });
    }

    private string? BackupModel() => _look?.Model is { Model: not null } m ? m.DisplayName : null;

    /// <summary>Why no backup can be made now, or null. It only reads the iPod, so any model will do.</summary>
    internal string? WhyNoBackup() => WhyNotRead() ?? (_identity is null ? _look?.IdentityProblem ?? IpodPageText.NoIdentity : null);

    internal string? WhyNotRestore() => WhyNotChange() ?? IpodRestore.WhyNot(_look?.Model?.Capabilities);

    internal Task BackUpNowAsync()
    {
        if (WhyNoBackup() is not null || _access.Backups is not { } backups || _identity is not { } identity) return Task.CompletedTask;
        return RunWorkAsync(IpodWork.BackUp, "Backing up your iPod's song list", (progress, _) => backups.BackUpNow(Root, identity, progress));
    }

    /// <summary>Compares the backup with the iPod, shows what a restore will do, and restores after Restore now.</summary>
    internal async Task RestoreAsync(IpodBackupInfo backup)
    {
        if (Backups.IsWorking || WhyNotRestore() is not null || _access.Backups is not { } backups || _identity is not { } identity) return;
        var preview = await WhileWorking(() => backups.LookAtRestore(Root, identity, backup)).ConfigureAwait(true);
        if (_disposed) return;
        if (preview.Plan is not { } plan)
        {
            ShowResult(preview.Problem, problem: true, only: IpodPageTab.Backups);
            Problems = [];
            return;
        }
        if (WhyNotRestore() is not null) return;
        if (!AskWithWindow(IpodContentsActionViewModel.ForRestore(Name, backup, plan, preview.FilesToDelete ?? new HashSet<ulong>(), IsEntireLibrary)) || WhyNotRestore() is not null) return;
        await RunWorkAsync(IpodWork.Restore, "Restoring the song list", (progress, ct) => backups.Restore(Root, identity, preview, progress, ct)).ConfigureAwait(true);
    }

    internal async Task DeleteBackupsAsync(IReadOnlyList<IpodBackupInfo> chosen)
    {
        if (chosen.Count == 0 || Backups.IsWorking || IsSyncing || _access.Backups is null) return;
        if (!_ui.Confirm(chosen.Count == 1 ? "Delete Backup" : "Delete Backups", IpodBackupText.DeleteQuestion(chosen)) || _disposed) return;
        await DeleteNowAsync(chosen).ConfigureAwait(true);
    }

    private async Task DeleteNowAsync(IReadOnlyList<IpodBackupInfo> chosen)
    {
        var done = await WhileWorking(() => _access.Backups!.Delete(chosen)).ConfigureAwait(true);
        if (_disposed) return;
        ShowResult(done.Count > 0 ? IpodBackupText.Deleted(done) : null, problem: false, only: IpodPageTab.Backups);
        if (done.Count == 0 && done.Problems.Count > 0) ShowResult("Nothing was deleted.", problem: true, only: IpodPageTab.Backups);
        Problems = done.Problems;
        ScheduleBackups();
    }

    private async Task<T> WhileWorking<T>(Func<T> work)
    {
        Backups.IsWorking = true;
        try
        {
            var task = Task.Run(work);
            Track(task);
            return await task.ConfigureAwait(true);
        }
        finally { Backups.IsWorking = false; }
    }

    internal async Task KeepBackupAsync(IpodBackupRowViewModel row, bool kept)
    {
        string? error = null;
        var save = Task.Run(() =>
        {
            try { _access.Backups!.SetKept(row.Info.Folder, kept); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { error = e.Message; }
        });
        Track(save);
        await save.ConfigureAwait(true);
        if (_disposed) return;
        if (error is null) row.Info.Label.Kept = kept;      // the delete question asks about it
        else
        {
            row.ShowKept(!kept);
            ShowResult("That couldn't be saved: " + error, problem: true, only: IpodPageTab.Backups);
        }
    }

    /// <summary>File Explorer opens the folder a path is in.</summary>
    internal void ShowBackup(IpodBackupInfo backup) => _ui.RevealInExplorer(Path.Combine(backup.Folder, "iPod_Control"));

    // ---------- Cleaning up ----------

    internal async Task SetCleanUpAsync(bool on)
    {
        if (!on) SaveCleanUp(false);
        else if (!await CleanUpAsync(ask: true).ConfigureAwait(true)) SaveCleanUp(false);
        else SaveCleanUp(true);
        Backups.CleansUpChanged();
    }

    private void SaveCleanUp(bool on)
    {
        Options.Settings.IpodBackupCleanup = on;
        Options.SaveSettings();
        Backups.CleansUpChanged();
    }

    /// <summary>After a sync that worked: deletes old backups of this iPod if that is on, and asks the first time there are any.</summary>
    private async Task CleanUpAfterSyncAsync()
    {
        if (Options.Settings.IpodBackupCleanup is false) return;
        var first = Options.Settings.IpodBackupCleanup is null;
        var old = await OldBackupsAsync().ConfigureAwait(true);
        if (_disposed || old.Count == 0) return;
        if (first)
        {
            var yes = _ui.Confirm(IpodBackupText.CleanUpTitle, IpodBackupText.CleanUpQuestion(old));
            SaveCleanUp(yes);
            if (!yes || _disposed) return;
        }
        // Quietly: the sync's own result stays on screen. What couldn't be deleted is tried again next time.
        await WhileWorking(() => _access.Backups!.Delete(old)).ConfigureAwait(true);
        if (!_disposed) ScheduleBackups();
    }

    /// <summary>False = the person said no.</summary>
    private async Task<bool> CleanUpAsync(bool ask)
    {
        var old = await OldBackupsAsync().ConfigureAwait(true);
        if (_disposed) return false;
        if (old.Count == 0) return true;
        if (ask && !_ui.Confirm(IpodBackupText.CleanUpTitle, IpodBackupText.CleanUpQuestion(old)) || _disposed) return false;
        await DeleteNowAsync(old).ConfigureAwait(true);
        return true;
    }

    private async Task<IReadOnlyList<IpodBackupInfo>> OldBackupsAsync()
    {
        if (_access.Backups is not { } backups || _identity is not { } identity || Backups.IsWorking) return [];
        var model = BackupModel();
        return await WhileWorking(() =>
        {
            try { return IpodBackupStore.ToCleanUp(backups.List(Root, identity, model), identity); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }).ConfigureAwait(true);
    }
}
