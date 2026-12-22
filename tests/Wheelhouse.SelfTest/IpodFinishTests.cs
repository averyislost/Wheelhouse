using Wheelhouse.IPod.Models;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>The iPod picture's colours: every model in the list has its own, visible in both themes; anything unsure has none.</summary>
internal static class IpodFinishTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("iPod finishes:");
        var finishes = IpodModelCatalog.Models.Select(m => (m.Generation, m.Color)).Distinct().ToList();
        foreach (var (generation, finish) in finishes)
        {
            var c = IpodFinish.For(generation, finish);
            t.True($"{generation} {finish}: has colours", c is not null);
            if (c is null) continue;
            foreach (var (page, theme) in new[] { ("#FFFFFF", "Light"), ("#181B1F", "Dark") })
            {
                var seen = Math.Max(AccentPalette.Contrast(c.Body, page), AccentPalette.Contrast(c.Edge, page));
                t.True($"{generation} {finish}: stands out from the {theme} page ({seen:0.00})", seen >= 1.5);
            }
            t.True($"{generation} {finish}: the wheel and the screen show on the body",
                Math.Max(AccentPalette.Contrast(c.Wheel, c.Body), AccentPalette.Contrast(c.Edge, c.Body)) >= 1.3
                && Math.Max(AccentPalette.Contrast(c.Screen, c.Body), AccentPalette.Contrast(c.Edge, c.Body)) >= 1.3, c.ToString());
        }
        foreach (var g in finishes.GroupBy(f => f.Generation))
            t.True($"{g.Key}: every finish is another colour", g.Select(f => IpodFinish.For(f.Generation, f.Color)).Distinct().Count() == g.Count());

        t.Equal("the U2 iPod: a red wheel", "#C4161C", IpodFinish.For(IpodGeneration.Video5, "U2")?.Wheel);
        t.True("the same name differs by generation", IpodFinish.For(IpodGeneration.Nano3, "Blue") != IpodFinish.For(IpodGeneration.Nano5, "Blue"));
        t.True("an unknown finish: the usual greys", IpodFinish.For(IpodGeneration.Nano5, "Plaid") is null && IpodFinish.For(IpodGeneration.Nano5, null) is null);
        t.True("a recognised model", IpodFinish.For(IpodIdentifier.Identify(new IpodEvidence("MC293", null, null))) == IpodFinish.For(IpodGeneration.Classic7, "Silver"));
        t.True("only the family known: the usual greys", IpodFinish.For(new IpodModelResult(IpodModelKind.FamilyOnly, null, [IpodGeneration.Classic7], "")) is null);
        t.True("unknown or nothing: the usual greys", IpodFinish.For(IpodModelResult.Unknown) is null && IpodFinish.For(null) is null);
    }
}
