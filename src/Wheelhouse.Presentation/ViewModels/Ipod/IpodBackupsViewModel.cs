using System.Collections.ObjectModel;
using Wheelhouse.Core.Util;
using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One backup in the list.</summary>
public sealed class IpodBackupRowViewModel : ObservableObject
{
    private readonly IpodBackupsViewModel _owner;

    internal IpodBackupRowViewModel(IpodBackupsViewModel owner, IpodBackupInfo info, bool isMine, string? heading)
    {
        (_owner, Info, IsMine, Heading) = (owner, info, isMine, heading);
        _isKept = info.Label.Kept;
    }

    public IpodBackupInfo Info { get; }
    /// <summary>Of the iPod this page is about.</summary>
    public bool IsMine { get; }
    /// <summary>"From an unknown iPod" above the first of a group, else null.</summary>
    public string? Heading { get; }
    public string DateText => IpodBackupText.When(Info.Made);
    public string SongsText => IpodBackupText.Holds(Info.Label);
    public string PlaylistsText => Info.Label.Playlists is { } n ? TimeFormat.Count(n, "playlist", "playlists") : "";
    public string SizeText => TimeFormat.Size(Info.Bytes);
    public string ReasonText => IpodBackupText.Reason(Info.Label.Reason);
    /// <summary>For screen readers.</summary>
    public string Spoken => string.Join(", ", new[] { DateText, SongsText, PlaylistsText, SizeText, ReasonText, Heading ?? "" }.Where(s => s.Length > 0));

    private bool _isKept;
    public bool IsKept
    {
        get => _isKept;
        set
        {
            if (_isKept == value) return;
            _isKept = value;
            OnPropertyChanged();
            _owner.Keep(this, value);
        }
    }

    /// <summary>The label couldn't be saved: shows what is true.</summary>
    internal void ShowKept(bool kept)
    {
        _isKept = kept;
        OnPropertyChanged(nameof(IsKept));
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set { if (Set(ref _isSelected, value)) _owner.SelectionChanged(); }
    }
}

/// <summary>The iPod page's Backups tab: the list and its buttons. What they do runs in <see cref="IpodPageViewModel"/>.</summary>
public sealed class IpodBackupsViewModel : ObservableObject
{
    private readonly IpodPageViewModel _page;

    internal IpodBackupsViewModel(IpodPageViewModel page)
    {
        _page = page;
        BackUpCommand = new RelayCommand(() => _ = page.BackUpNowAsync(), () => BackUpOffReason is null);
        RestoreCommand = new RelayCommand(() => _ = page.RestoreAsync(Selected[0].Info), () => RestoreOffReason is null);
        DeleteCommand = new RelayCommand(() => _ = page.DeleteBackupsAsync(Selected.Select(r => r.Info).ToList()), () => CanChange && Selected.Count > 0);
        ShowCommand = new RelayCommand(() => page.ShowBackup(Selected[0].Info), () => Selected.Count == 1);
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IpodPageViewModel.CanSync) or nameof(IpodPageViewModel.IsSyncing) or nameof(IpodPageViewModel.IsLoading)) Raise();
        };
    }

    public ObservableCollection<IpodBackupRowViewModel> Rows { get; } = [];
    internal IReadOnlyList<IpodBackupRowViewModel> Selected => Rows.Where(r => r.IsSelected).ToList();

    public string About => IpodBackupText.About;
    public string Rule => IpodBackupText.Rule;

    private string _totalText = "";
    public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }

    private bool _isReady;
    /// <summary>The list has been read.</summary>
    public bool IsReady { get => _isReady; private set => Set(ref _isReady, value); }

    private bool _isWorking;
    /// <summary>A backup is being compared with the iPod, or backups are being deleted.</summary>
    public bool IsWorking
    {
        get => _isWorking;
        internal set { if (Set(ref _isWorking, value)) Raise(); }
    }

    private bool CanChange => !_isWorking && !_page.IsSyncing;

    public RelayCommand BackUpCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ShowCommand { get; }

    public string? BackUpOffReason => _isWorking ? IpodPageText.BusyNow : _page.WhyNoBackup();

    public string? RestoreOffReason => _isWorking ? IpodPageText.BusyNow
        : _page.WhyNotRestore() ?? (Selected.Count != 1 ? IpodBackupText.ChooseOne : Selected[0].IsMine ? null : IpodBackupText.NotThisIpod);

    /// <summary>"Delete old backups automatically". Turning it on asks first, when there is something to delete.</summary>
    public bool CleansUp
    {
        get => _page.Options.Settings.IpodBackupCleanup == true;
        set
        {
            if (value == CleansUp) return;
            _ = _page.SetCleanUpAsync(value);
            OnPropertyChanged();
        }
    }

    internal void CleansUpChanged() => OnPropertyChanged(nameof(CleansUp));

    internal void Show(IReadOnlyList<IpodBackupInfo> all, string? identity)
    {
        var chosen = Selected.Select(r => r.Info.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Rows.Clear();
        // This iPod's first, then another iPod's, then the unknown ones; each newest first.
        int Group(IpodBackupInfo b) => IIpodBackups.IsOf(b, identity) ? 0 : b.Label.Owner is not null ? 1 : 2;
        var last = 0;
        foreach (var b in all.OrderBy(Group))
        {
            var group = Group(b);
            Rows.Add(new IpodBackupRowViewModel(this, b, group == 0, group == last ? null : group == 1 ? IpodBackupText.Other : IpodBackupText.Unknown)
            { IsSelected = chosen.Contains(b.Folder) });
            last = group;
        }
        TotalText = IpodBackupText.Total(all);
        IsReady = true;
        SelectionChanged();
    }

    internal void Keep(IpodBackupRowViewModel row, bool kept) => _ = _page.KeepBackupAsync(row, kept);

    internal void SelectionChanged() => Raise();

    private void Raise()
    {
        OnPropertyChanged(nameof(BackUpOffReason));
        OnPropertyChanged(nameof(RestoreOffReason));
        foreach (var c in new[] { BackUpCommand, RestoreCommand, DeleteCommand, ShowCommand }) c.RaiseCanExecuteChanged();
    }
}
