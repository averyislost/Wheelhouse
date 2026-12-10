using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Whether Wheelhouse may write to this iPod model. Checked by the page and again by the runner.</summary>
public static class IpodSyncEligibility
{
    /// <summary>Null = may sync; otherwise the reason, in plain words.</summary>
    public static string? WhyNot(IpodModelResult? model) => model?.Kind switch
    {
        IpodModelKind.Recognised when IpodModelCatalog.IsSupported(model.Model!.Generation) => null,
        IpodModelKind.Recognised => $"Syncing an {model.Model!.ShortName} isn't supported yet.",
        IpodModelKind.FamilyOnly when model.Candidates.Count > 0 && model.Candidates.All(IpodModelCatalog.IsSupported) => null,
        IpodModelKind.FamilyOnly => $"Syncing an {IpodModelCatalog.CommonName(model.Candidates)} isn't supported yet.",
        IpodModelKind.Conflicting => "This iPod's information doesn't agree with itself, so Wheelhouse won't change anything on it.",
        IpodModelKind.RecoveryMode => "This iPod is in recovery mode. Restore it first, then plug it in again.",
        _ => "Wheelhouse doesn't recognise this iPod, so it won't change anything on it.",
    };
}
