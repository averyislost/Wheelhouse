using Wheelhouse.IPod.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>The outline picture the iPod page draws beside the iPod's name. Our own simple shapes, not Apple artwork.</summary>
public enum IpodPictureShape
{
    Generic, Scroll, TouchButtons, ClickWheel, Mini, Video, Classic, Nano12, Nano3, Nano45, Nano6, Nano7,
}

public static class IpodPicture
{
    /// <summary>The picture for a model result: the model's shape; for family-only, the shape every candidate shares;
    /// otherwise (unknown, conflicting, recovery mode, mixed shapes, none) the generic picture.</summary>
    public static IpodPictureShape ShapeFor(IpodModelResult? result) => result?.Kind switch
    {
        IpodModelKind.Recognised when result.Model is { } m => ShapeOf(m.Generation),
        IpodModelKind.FamilyOnly when result.Candidates.Count > 0
            && result.Candidates.Select(ShapeOf).Distinct().Count() == 1 => ShapeOf(result.Candidates[0]),
        _ => IpodPictureShape.Generic,
    };

    public static IpodPictureShape ShapeOf(IpodGeneration generation) => generation switch
    {
        IpodGeneration.Ipod1 or IpodGeneration.Ipod2 => IpodPictureShape.Scroll,
        IpodGeneration.Ipod3 => IpodPictureShape.TouchButtons,
        IpodGeneration.Ipod4 or IpodGeneration.Ipod4Photo or IpodGeneration.Ipod4Color => IpodPictureShape.ClickWheel,
        IpodGeneration.Mini1 or IpodGeneration.Mini2 => IpodPictureShape.Mini,
        IpodGeneration.Video5 or IpodGeneration.Video55 => IpodPictureShape.Video,
        IpodGeneration.Classic6 or IpodGeneration.Classic65 or IpodGeneration.Classic7 => IpodPictureShape.Classic,
        IpodGeneration.Nano1 or IpodGeneration.Nano2 => IpodPictureShape.Nano12,
        IpodGeneration.Nano3 => IpodPictureShape.Nano3,
        IpodGeneration.Nano4 or IpodGeneration.Nano5 => IpodPictureShape.Nano45,
        IpodGeneration.Nano6 => IpodPictureShape.Nano6,
        IpodGeneration.Nano7 => IpodPictureShape.Nano7,
        _ => IpodPictureShape.Generic,
    };
}
