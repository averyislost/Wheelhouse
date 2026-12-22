using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Whether Wheelhouse may write to this iPod model. Checked by the page and again by the runner.</summary>
public static class IpodSyncEligibility
{
    /// <summary>Null = may sync; otherwise the reason, in plain words.</summary>
    public static string? WhyNot(IpodModelResult? model) => model?.Kind switch
    {
        IpodModelKind.Recognised when IpodModelCatalog.IsSupported(model.Model!.Generation) => null,
        IpodModelKind.Recognised when model.Model!.Generation is IpodGeneration.Ipod1 or IpodGeneration.Ipod2 =>
            $"Wheelhouse can't sync an {model.Model.ShortName}: it can't play Apple Lossless songs and connects only by FireWire.",
        IpodModelKind.Recognised => $"Syncing an {model.Model!.ShortName} isn't supported yet.",
        IpodModelKind.FamilyOnly when model.Candidates.Count > 0 && model.Candidates.All(IpodModelCatalog.IsSupported) =>
            // Several models share some USB ids, and each needs its own kind of song list: a guess could leave it showing no music.
            model.Capabilities is not null ? null : "Wheelhouse can't tell exactly which iPod this is, so it won't change anything on it.",
        IpodModelKind.FamilyOnly => $"Syncing an {IpodModelCatalog.CommonName(model.Candidates)} isn't supported yet.",
        IpodModelKind.Conflicting => "This iPod's information doesn't agree with itself, so Wheelhouse won't change anything on it.",
        IpodModelKind.RecoveryMode => "This iPod is in recovery mode. Restore it first, then plug it in again.",
        _ => "Wheelhouse doesn't recognise this iPod, so it won't change anything on it.",
    };

    /// <summary>A note for models that may sync but that nobody has tried with Wheelhouse on a real iPod yet; null for the others.</summary>
    public static string? UntriedNote(IpodModelResult? model)
    {
        if (WhyNot(model) is not null) return null;
        var generations = model!.Model is { } known ? [known.Generation] : model.Candidates;
        if (generations.All(IpodModelCatalog.IsTriedOnRealOne)) return null;
        var untried = $"Wheelhouse hasn't been tried on a real {IpodModelCatalog.CommonName(generations)} yet.";
        // iOpenPod's ADR-0147: some 6th generation nanos didn't start after a sync. Its fix is ported, but nobody has confirmed it on a real one.
        return generations.Any(g => g is IpodGeneration.Nano5 or IpodGeneration.Nano6 or IpodGeneration.Nano7)
            ? untried + " Take care: some iPod nanos (6th generation) wouldn't start after a sync with an earlier version of the program this part of Wheelhouse "
                + "is based on. If that happens, the iPod may have to be restored, which erases it. Only sync it if you have everything on it somewhere else too."
            : untried + " It backs up the iPod's song list to this PC before every sync.";
    }
}
