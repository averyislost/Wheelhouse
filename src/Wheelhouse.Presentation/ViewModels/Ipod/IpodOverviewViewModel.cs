using System.ComponentModel;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The Sync Overview window (spec "Sync Overview"): everything the next sync does on one screen, each line opening to its
/// albums and songs. It shows the page's plan and follows it while it is open; ticks go to the page, which plans again.
/// Nothing on the iPod changes until Sync now, which accepts exactly the plan on screen. UI thread only.
/// </summary>
public sealed class IpodOverviewViewModel : IpodLinesViewModel
{
    public IpodOverviewViewModel(IpodPageViewModel page)
    {
        Page = page;
        SyncNowCommand = new RelayCommand(SyncNow, () => CanSyncNow);
        page.PropertyChanged += OnPageChanged;
        ShowLines();
    }

    /// <summary>For the capacity bar, its labels and Review.</summary>
    public IpodPageViewModel Page { get; }

    public string Title => $"Sync {Page.Name}";

    /// <summary>"58.3 GB free now, 52.4 GB free after".</summary>
    public string FreeText => IpodPageText.FreeNowAndAfter(Page.Capacity);

    /// <summary>A big removal, little room left, songs below their own format; empty when there is nothing to warn about.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            var list = new List<string>();
            if (Page.Plan is { IsBigRemoval: true } plan) list.Add(IpodPageText.BigRemoval(plan.Remove.Count(r => !r.Item.Unticked)));
            if (Page.Plan?.Warning is { } warning) list.Add(warning);
            if (Page.WontFitText is { } wontFit) list.Add(wontFit);
            if (Page.BelowOwnFormatText is { } below) list.Add(below);
            return list;
        }
    }

    /// <summary>The plan on screen is up to date and can be synced.</summary>
    public bool CanSyncNow => !IsClosed && Page.CanSync;

    /// <summary>Why Sync now is off ("Not enough space: …"); null while it is on or the preview is being worked out.</summary>
    public string? SyncOffReason => CanSyncNow || Page.IsPlanning ? null : Page.SyncOffReason;

    public RelayCommand SyncNowCommand { get; }

    /// <summary>The plan that was on screen when Sync now was pressed; null = Cancel.</summary>
    public IpodSyncPlan? Accepted { get; private set; }

    public bool IsClosed { get; private set; }
    /// <summary>The window should close: Sync now was pressed, or the page went away (the iPod was unplugged).</summary>
    public event EventHandler? Closed;

    private void SyncNow()
    {
        if (!CanSyncNow) return;
        Accepted = Page.Plan;
        Close();
    }

    /// <summary>Stops following the page; the window closes.</summary>
    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        Page.PropertyChanged -= OnPageChanged;
        SyncNowCommand.RaiseCanExecuteChanged();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IpodPageViewModel.OverviewLines):
                ShowLines();
                break;
            case nameof(IpodPageViewModel.Capacity):
                OnPropertyChanged(nameof(FreeText));
                break;
            case nameof(IpodPageViewModel.Plan):
            case nameof(IpodPageViewModel.WontFitText):
            case nameof(IpodPageViewModel.BelowOwnFormatText):
                OnPropertyChanged(nameof(Warnings));
                break;
            case nameof(IpodPageViewModel.IsPlanning):
                RefreshSyncNow();
                break;
            case nameof(IpodPageViewModel.CanSync):
                RefreshSyncNow();
                break;
        }
    }

    private void RefreshSyncNow()
    {
        OnPropertyChanged(nameof(CanSyncNow));
        OnPropertyChanged(nameof(SyncOffReason));
        SyncNowCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Ticks or unticks everything under a line for the next sync; the page plans again.</summary>
    protected override bool TickNode(IpodOverviewNode node, bool on) => !IsClosed && Page.TickOverview(node, on);

    private void ShowLines() => ShowLines(Page.OverviewLines);
}
