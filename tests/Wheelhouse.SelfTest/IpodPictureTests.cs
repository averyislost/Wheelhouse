using Wheelhouse.IPod.Models;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>Which picture the iPod page draws for each model result.</summary>
internal static class IpodPictureTests
{
    public static void Run(Check t)
    {
        var expected = new Dictionary<IpodGeneration, IpodPictureShape>
        {
            [IpodGeneration.Ipod1] = IpodPictureShape.Scroll, [IpodGeneration.Ipod2] = IpodPictureShape.Scroll,
            [IpodGeneration.Ipod3] = IpodPictureShape.TouchButtons,
            [IpodGeneration.Ipod4] = IpodPictureShape.ClickWheel, [IpodGeneration.Ipod4Photo] = IpodPictureShape.ClickWheel,
            [IpodGeneration.Ipod4Color] = IpodPictureShape.ClickWheel,
            [IpodGeneration.Mini1] = IpodPictureShape.Mini, [IpodGeneration.Mini2] = IpodPictureShape.Mini,
            [IpodGeneration.Video5] = IpodPictureShape.Video, [IpodGeneration.Video55] = IpodPictureShape.Video,
            [IpodGeneration.Classic6] = IpodPictureShape.Classic, [IpodGeneration.Classic65] = IpodPictureShape.Classic,
            [IpodGeneration.Classic7] = IpodPictureShape.Classic,
            [IpodGeneration.Nano1] = IpodPictureShape.Nano12, [IpodGeneration.Nano2] = IpodPictureShape.Nano12,
            [IpodGeneration.Nano3] = IpodPictureShape.Nano3,
            [IpodGeneration.Nano4] = IpodPictureShape.Nano45, [IpodGeneration.Nano5] = IpodPictureShape.Nano45,
            [IpodGeneration.Nano6] = IpodPictureShape.Nano6,
            [IpodGeneration.Nano7] = IpodPictureShape.Nano7,
        };
        foreach (var g in Enum.GetValues<IpodGeneration>())
            t.True($"picture: {g} has its shape", expected.TryGetValue(g, out var want) && IpodPicture.ShapeOf(g) == want,
                $"got {IpodPicture.ShapeOf(g)}");
        t.True("picture: every shape but Generic is used by some generation",
            Enum.GetValues<IpodPictureShape>().Where(s => s != IpodPictureShape.Generic).All(s => expected.ContainsValue(s)));

        IpodModelResult Model(string number) => IpodIdentifier.Identify(new IpodEvidence(number, null, null));
        t.Equal("picture: a recognised iPod classic", IpodPictureShape.Classic, IpodPicture.ShapeFor(Model("MC297")));
        t.Equal("picture: a recognised iPod nano (4th generation)", IpodPictureShape.Nano45, IpodPicture.ShapeFor(Model("MB903")));
        t.Equal("picture: a recognised iPod mini", IpodPictureShape.Mini, IpodPicture.ShapeFor(Model("M9160")));

        IpodModelResult Family(params IpodGeneration[] gens) => new(IpodModelKind.FamilyOnly, null, gens, "USB id");
        t.Equal("picture: family only, all one shape",
            IpodPictureShape.Classic, IpodPicture.ShapeFor(Family(IpodGeneration.Classic6, IpodGeneration.Classic65, IpodGeneration.Classic7)));
        t.Equal("picture: family only, nano 4 and 5 share a shape",
            IpodPictureShape.Nano45, IpodPicture.ShapeFor(Family(IpodGeneration.Nano4, IpodGeneration.Nano5)));
        t.Equal("picture: family only, mixed shapes",
            IpodPictureShape.Generic, IpodPicture.ShapeFor(Family(IpodGeneration.Video5, IpodGeneration.Classic6)));
        t.Equal("picture: family only, no candidates", IpodPictureShape.Generic, IpodPicture.ShapeFor(Family()));

        t.Equal("picture: unknown", IpodPictureShape.Generic, IpodPicture.ShapeFor(IpodModelResult.Unknown));
        t.Equal("picture: conflicting", IpodPictureShape.Generic,
            IpodPicture.ShapeFor(new IpodModelResult(IpodModelKind.Conflicting, null, [], "")));
        t.Equal("picture: recovery mode", IpodPictureShape.Generic,
            IpodPicture.ShapeFor(new IpodModelResult(IpodModelKind.RecoveryMode, null, [IpodGeneration.Classic7], "")));
        t.Equal("picture: no result", IpodPictureShape.Generic, IpodPicture.ShapeFor(null));
    }
}
