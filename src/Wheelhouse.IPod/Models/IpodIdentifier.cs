// Identification rules ported from iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod)
// src/device_registry/registry.py (identify, _resolve_exact_claims, _intersect_usb_candidates)
// at a03fa8d44f1d90c7281723aa54321c08608937fe.
// Wheelhouse has no live SCSI evidence (it needs admin on Windows), so the exact claims are the model numbers and the
// serial suffixes from SysInfo / SysInfoExtended, all device metadata (same rank). The live USB product id only
// narrows down or confirms; USB ids written in those files count only when Windows reports none.
namespace Wheelhouse.IPod.Models;

public enum IpodModelKind { Recognised, FamilyOnly, Conflicting, RecoveryMode, Unknown }

/// <param name="Model">Set when <see cref="Kind"/> is Recognised.</param>
/// <param name="Candidates">FamilyOnly (and RecoveryMode, when known): the generations the USB id allows. Empty otherwise.</param>
/// <param name="Sources">Which evidence agreed, e.g. "serial number, USB id" (names only, never values).</param>
public sealed record IpodModelResult(IpodModelKind Kind, IpodModel? Model, IReadOnlyList<IpodGeneration> Candidates, string Sources)
{
    public static IpodModelResult Unknown { get; } = new(IpodModelKind.Unknown, null, [], "");

    /// <summary>Capabilities when they're certain: the model's, or the shared ones of a FamilyOnly set.</summary>
    public IpodCapabilities? Capabilities => Kind switch
    {
        IpodModelKind.Recognised => IpodModelCatalog.Capabilities(Model!),
        IpodModelKind.FamilyOnly when Candidates.Count > 0 && Candidates.Select(IpodModelCatalog.Capabilities).Distinct().Count() == 1
            => IpodModelCatalog.Capabilities(Candidates[0]),
        _ => null,
    };

    /// <summary>For the page header: the full model name, or what the family-only set has in common.</summary>
    public string? DisplayName => Kind switch
    {
        IpodModelKind.Recognised => Model!.DisplayName,
        IpodModelKind.FamilyOnly => IpodModelCatalog.CommonName(Candidates),
        _ => null,
    };
}

public static class IpodIdentifier
{
    public static IpodModelResult Identify(IpodEvidence e)
    {
        // Exact claims: every model number and serial suffix that names a model in the list.
        var claims = new List<(IpodModel Model, string Source)>();
        foreach (var number in e.AllModelNumbers)
            if (IpodModelCatalog.ByModelNumber(number) is { } m) claims.Add((m, "model number"));
        foreach (var serial in e.AllSerials)
            if (IpodModelCatalog.BySerial(serial) is { } m) claims.Add((m, "serial number"));

        // USB: the live id outranks ids written in the device files; ids not in the list are ignored.
        var hasLiveUsb = e.UsbProductId is not null;
        var liveUsb = e.UsbProductId is { } live && IpodModelCatalog.IsKnownProduct(live) ? [live] : Array.Empty<int>();
        var usbIds = hasLiveUsb ? liveUsb : e.MetadataUsbProductIds.Where(IpodModelCatalog.IsKnownProduct).Distinct().ToArray();
        var recovery = liveUsb.Any(IpodModelCatalog.IsRecoveryProduct);

        // 1. Exact claims that disagree.
        if (claims.Select(c => c.Model.ModelNumber).Distinct().Count() > 1)
            return new IpodModelResult(IpodModelKind.Conflicting, null, [], Sources(claims.Select(c => c.Source)));
        var exact = claims.FirstOrDefault().Model;

        // 2. What the USB ids allow (their common generations). Ids that share none disagree.
        IReadOnlyList<IpodGeneration> usbCandidates = [];
        var usbConflict = false;
        if (usbIds.Length > 0)
        {
            var sets = usbIds.Select(p => IpodModelCatalog.UsbCandidates(p)!).ToList();
            usbCandidates = sets.Skip(1).Aggregate((IEnumerable<IpodGeneration>)sets[0], (all, s) => all.Intersect(s)).Distinct().ToList();
            usbConflict = usbCandidates.Count == 0;
        }

        // 3. Recovery mode, then USB ids that disagree with each other.
        if (recovery)
            return new IpodModelResult(IpodModelKind.RecoveryMode, null, usbCandidates, "USB id");
        if (usbConflict)
            return new IpodModelResult(IpodModelKind.Conflicting, null, [], "USB id");

        // 4. One exact model: the live USB id may only confirm it.
        if (exact is not null)
        {
            if (liveUsb.Length > 0 && !usbCandidates.Contains(exact.Generation))
                return new IpodModelResult(IpodModelKind.Conflicting, null, [], Sources(claims.Select(c => c.Source).Append("USB id")));
            var sources = claims.Select(c => c.Source).ToList();
            if (liveUsb.Length > 0) sources.Add("USB id");
            return new IpodModelResult(IpodModelKind.Recognised, exact, [], Sources(sources));
        }

        // 5. iOpenPod: USB alone never names an exact model (AMBIGUOUS with a candidate list), even for a one-generation id.
        if (usbCandidates.Count > 0)
            return new IpodModelResult(IpodModelKind.FamilyOnly, null, usbCandidates, "USB id");
        return IpodModelResult.Unknown;
    }

    private static string Sources(IEnumerable<string> sources) => string.Join(", ", sources.Distinct());
}
