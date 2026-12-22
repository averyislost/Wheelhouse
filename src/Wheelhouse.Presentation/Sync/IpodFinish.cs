using Wheelhouse.IPod.Models;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.Sync;

/// <summary>The colours of the picture on the iPod page (<c>#RRGGBB</c>), the same in both themes: it is a real thing.</summary>
/// <param name="Edge">The outline. It keeps a white iPod visible on a white page and a black one on a dark page.</param>
public sealed record IpodPictureColors(string Body, string Edge, string Screen, string Wheel, string WheelCenter);

/// <summary>
/// The finish an iPod's model number stands for, as colours. The same name is another shade on another generation. They are
/// our own approximations by eye. Only for an exactly recognised model: otherwise null, and the picture keeps the theme's greys.
/// </summary>
public static class IpodFinish
{
    private const string ColourScreen = "#CFE0F5", GreyScreen = "#C5CCC0";
    private const string PaleWheel = "#E3E5E8", WhiteWheel = "#FAFAFB", BlackWheel = "#3A3C40";

    // The Light theme's own iPod picture: averyislost found it closer to silver than a real mid-grey (Dec 22 2026).
    private const string SilverBody = "#F4F5F7", SilverEdge = "#B7C0CB", SilverCentre = "#E9ECF0";

    public static IpodPictureColors? For(IpodModelResult? result) =>
        result is { Kind: IpodModelKind.Recognised, Model: { } m } ? For(m.Generation, m.Color) : null;

    public static IpodPictureColors? For(IpodGeneration generation, string? finish)
    {
        if (Body(generation, finish) is not { } body) return null;
        var screen = generation is IpodGeneration.Ipod1 or IpodGeneration.Ipod2 or IpodGeneration.Ipod3 or IpodGeneration.Ipod4
            or IpodGeneration.Mini1 or IpodGeneration.Mini2 ? GreyScreen : ColourScreen;
        if (finish == "Silver") return new(body, SilverEdge, screen, "#FFFFFF", SilverCentre);
        var dark = AccentPalette.Contrast(body, "#FFFFFF") > 6;
        var edge = dark ? AccentPalette.Mix(body, "#FFFFFF", 0.35) : AccentPalette.Mix(body, "#000000", 0.28);
        var (wheel, centre) = finish switch
        {
            "U2" => ("#C4161C", body),                                 // the red wheel on the black iPod
            "Black" or "Slate" or "Space Gray" or "Graphite" => (BlackWheel, body),
            "White" => (PaleWheel, body),
            _ => (WhiteWheel, body),                                   // coloured metal: a white wheel, the button in the body's colour
        };
        return new(body, edge, screen, wheel, centre);
    }

    private static string? Body(IpodGeneration generation, string? finish) => (generation, finish) switch
    {
        (_, "White") => "#F7F7F8",
        (_, "U2") => "#1E1F21",
        (IpodGeneration.Classic6 or IpodGeneration.Classic65 or IpodGeneration.Classic7, "Black") => "#2F3134",   // dark grey metal
        (_, "Black") => "#1E1F21",
        (_, "Silver") => SilverBody,

        (IpodGeneration.Mini1 or IpodGeneration.Mini2, "Gold") => "#D3C08A",
        (IpodGeneration.Mini1, "Blue") => "#9DB9D3",
        (IpodGeneration.Mini1, "Pink") => "#DDA9BC",
        (IpodGeneration.Mini1, "Green") => "#B5CC9A",
        (IpodGeneration.Mini2, "Blue") => "#6FA3D0",                   // the second mini's colours are stronger
        (IpodGeneration.Mini2, "Pink") => "#E088AB",
        (IpodGeneration.Mini2, "Green") => "#A4CC62",

        (IpodGeneration.Nano2, "Blue") => "#3FA3CF",
        (IpodGeneration.Nano2, "Green") => "#95C23D",
        (IpodGeneration.Nano2, "Pink") => "#DF5C93",
        (IpodGeneration.Nano2, "Red") => "#C2202E",

        (IpodGeneration.Nano3, "Blue") => "#92CCD6",                   // pale turquoise and mint
        (IpodGeneration.Nano3, "Green") => "#A9D8B4",
        (IpodGeneration.Nano3, "Pink") => "#EBA3BD",
        (IpodGeneration.Nano3, "Red") => "#B51F35",

        (IpodGeneration.Nano4, "Blue") => "#2B8FCB",
        (IpodGeneration.Nano4, "Green") => "#7DB72F",
        (IpodGeneration.Nano4, "Pink") => "#E0479A",
        (IpodGeneration.Nano4, "Purple") => "#7A4FA8",
        (IpodGeneration.Nano4, "Orange") => "#EE8A1D",
        (IpodGeneration.Nano4, "Yellow") => "#EBCB1E",
        (IpodGeneration.Nano4, "Red") => "#C21F30",

        (IpodGeneration.Nano5, "Blue") => "#1C62AE",                   // polished and deeper
        (IpodGeneration.Nano5, "Green") => "#3F9A3C",
        (IpodGeneration.Nano5, "Pink") => "#E3478C",
        (IpodGeneration.Nano5, "Purple") => "#5E3A94",
        (IpodGeneration.Nano5, "Orange") => "#EC6F1E",
        (IpodGeneration.Nano5, "Yellow") => "#E6BD12",
        (IpodGeneration.Nano5, "Red") => "#B7172A",

        (IpodGeneration.Nano6, "Graphite") => "#54575C",
        (IpodGeneration.Nano6, "Blue") => "#4C86B4",
        (IpodGeneration.Nano6, "Green") => "#8DB04A",
        (IpodGeneration.Nano6, "Orange") => "#D9823B",
        (IpodGeneration.Nano6, "Pink") => "#D9668F",
        (IpodGeneration.Nano6, "Red") => "#C0263A",

        (IpodGeneration.Nano7, "Slate") => "#3D4148",
        (IpodGeneration.Nano7, "Space Gray") => "#63666B",
        (IpodGeneration.Nano7, "Blue") => "#4DA9CF",
        (IpodGeneration.Nano7, "Green") => "#8CCB79",
        (IpodGeneration.Nano7, "Pink") => "#F0708A",
        (IpodGeneration.Nano7, "Purple") => "#A583BE",
        (IpodGeneration.Nano7, "Yellow") => "#DDCF45",
        (IpodGeneration.Nano7, "Gold") => "#DCC7A4",
        (IpodGeneration.Nano7, "Red") => "#D0263C",
        _ => null,
    };
}
