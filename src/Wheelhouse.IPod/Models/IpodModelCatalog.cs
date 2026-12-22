// Lookups over iOpenPod's model list (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod)
// src/device_registry/data/catalog.py, and the serial-suffix lookup of registry.py (_profile_for_product_serial)
// with identifiers.py (normalize_serial, has_apple_serial_format), at a03fa8d44f1d90c7281723aa54321c08608937fe.
using System.Text.RegularExpressions;

namespace Wheelhouse.IPod.Models;

public static partial class IpodModelCatalog
{
    /// <summary>
    /// Indexes over the generated tables. A nested class, so they are built only after the generated tables in the
    /// other half of this partial class (the order of static fields across partial files isn't defined).
    /// </summary>
    private static class Index
    {
        public static readonly Dictionary<string, IpodModel> ByNumber =
            ModelRows.ToDictionary(m => m.ModelNumber, StringComparer.OrdinalIgnoreCase);

        public static readonly Dictionary<string, IpodModel> BySuffix =
            SerialSuffixes.ToDictionary(s => s.Suffix, s => ByNumber[s.ModelNumber], StringComparer.OrdinalIgnoreCase);

        /// <summary>Suffix lengths, longest first (iOpenPod: 4 characters, then 3).</summary>
        public static readonly int[] SuffixLengths = SerialSuffixes.Select(s => s.Suffix.Length).Distinct().OrderDescending().ToArray();

        /// <summary>The generated capability rows with <see cref="IpodCapabilities.Supported"/> filled in.</summary>
        public static readonly Dictionary<IpodGeneration, IpodCapabilities> ByGeneration =
            CapabilityRows.ToDictionary(kv => kv.Key, kv => kv.Value with { Supported = Supported.Contains(kv.Key) });
    }

    /// <summary>iOpenPod's _profile_capabilities: these 5th/5.5th generation models (and every 60 or 80 GB one) may
    /// have a 64 MiB database.</summary>
    private static readonly HashSet<string> HighMemoryModels = ["MA003", "MA147", "MA448", "MA450"];
    private const long LargeDatabaseLimit = 64L * 1024 * 1024;

    /// <summary>The generations Wheelhouse can sync. The 1st and 2nd generation iPods stay out: they connect only by FireWire
    /// and can't play Apple Lossless, Wheelhouse's usual format.</summary>
    private static readonly HashSet<IpodGeneration> Supported =
    [
        IpodGeneration.Classic6, IpodGeneration.Classic65, IpodGeneration.Classic7,
        IpodGeneration.Ipod3, IpodGeneration.Ipod4, IpodGeneration.Ipod4Photo, IpodGeneration.Ipod4Color, IpodGeneration.Video5, IpodGeneration.Video55,
        IpodGeneration.Mini1, IpodGeneration.Mini2, IpodGeneration.Nano1, IpodGeneration.Nano2, IpodGeneration.Nano3, IpodGeneration.Nano4,
        IpodGeneration.Nano5, IpodGeneration.Nano6, IpodGeneration.Nano7,
    ];

    /// <summary>Every model in iOpenPod's list, in its order.</summary>
    public static IReadOnlyList<IpodModel> Models => ModelRows;

    /// <summary>The model with this (already normalised) model number, e.g. "MC297".</summary>
    public static IpodModel? ByModelNumber(string? modelNumber) =>
        modelNumber is not null && Index.ByNumber.TryGetValue(modelNumber.Trim(), out var m) ? m : null;

    /// <summary>
    /// The model a product serial number's ending points to: 4 characters first, then 3 (iOpenPod's order). Only
    /// Apple-length serials (11 or 12 letters and digits) are looked up, as in iOpenPod.
    /// </summary>
    public static IpodModel? BySerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        var normalized = NormalizeSerial(serial);
        if (!AppleSerial().IsMatch(normalized)) return null;
        foreach (var length in Index.SuffixLengths)
        {
            if (normalized.Length < length) continue;
            if (Index.BySuffix.TryGetValue(normalized[^length..], out var model)) return model;
        }
        return null;
    }

    /// <summary>iOpenPod's normalize_serial: upper case, letters and digits only.</summary>
    public static string NormalizeSerial(string serial) =>
        new(serial.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    [GeneratedRegex("^[A-Z0-9]{11,12}$")]
    private static partial Regex AppleSerial();

    /// <summary>Generations a normal-mode USB product id can belong to; null if it isn't a known iPod id or is recovery mode.</summary>
    public static IReadOnlyList<IpodGeneration>? UsbGenerations(int productId)
    {
        foreach (var (pid, recovery, gens) in UsbProducts)
            if (pid == productId && !recovery) return gens;
        return null;
    }

    /// <summary>The generations any known USB product id (normal or recovery) can belong to; null if unknown.</summary>
    public static IReadOnlyList<IpodGeneration>? UsbCandidates(int productId)
    {
        foreach (var (pid, _, gens) in UsbProducts)
            if (pid == productId) return gens;
        return null;
    }

    public static bool IsRecoveryProduct(int productId) => UsbProducts.Any(u => u.ProductId == productId && u.Recovery);

    /// <summary>Whether iOpenPod's list has this Apple USB product id at all (normal or recovery mode).</summary>
    public static bool IsKnownProduct(int productId) => UsbProducts.Any(u => u.ProductId == productId);

    /// <summary>What a generation's iPods need (cover formats, signature, database limits) and whether Wheelhouse can write it.</summary>
    public static IpodCapabilities? Capabilities(IpodGeneration generation) =>
        Index.ByGeneration.TryGetValue(generation, out var c) ? c : null;

    /// <summary>As for its generation, plus iOpenPod's high-memory rule: a 5th/5.5th generation iPod that is 60 or 80 GB,
    /// or one of <see cref="HighMemoryModels"/>, gets a 64 MiB database limit.</summary>
    public static IpodCapabilities? Capabilities(IpodModel model)
    {
        var c = Capabilities(model.Generation);
        if (c is null || model.Generation is not (IpodGeneration.Video5 or IpodGeneration.Video55)) return c;
        var highMemory = model.CapacityGb is 60 or 80 || HighMemoryModels.Contains(model.ModelNumber);
        return highMemory ? c with { DatabaseLimitBytes = LargeDatabaseLimit } : c;
    }

    public static bool IsSupported(IpodGeneration generation) => Supported.Contains(generation);

    /// <summary>Whether Wheelhouse has synced a real iPod of this generation. The others are only checked against iOpenPod's results.</summary>
    public static bool IsTriedOnRealOne(IpodGeneration generation) => FamilyOf(generation) == IpodFamily.Classic;

    public static IpodFamily FamilyOf(IpodGeneration g) => g switch
    {
        IpodGeneration.Classic6 or IpodGeneration.Classic65 or IpodGeneration.Classic7 => IpodFamily.Classic,
        IpodGeneration.Mini1 or IpodGeneration.Mini2 => IpodFamily.Mini,
        >= IpodGeneration.Nano1 and <= IpodGeneration.Nano7 => IpodFamily.Nano,
        _ => IpodFamily.Ipod,
    };

    public static string FamilyName(IpodGeneration g) => FamilyOf(g) switch
    {
        IpodFamily.Classic => "iPod classic",
        IpodFamily.Mini => "iPod mini",
        IpodFamily.Nano => "iPod nano",
        _ => "iPod",
    };

    public static string GenerationName(IpodGeneration g) => g switch
    {
        IpodGeneration.Ipod1 or IpodGeneration.Mini1 or IpodGeneration.Nano1 => "1st generation",
        IpodGeneration.Ipod2 or IpodGeneration.Mini2 or IpodGeneration.Nano2 => "2nd generation",
        IpodGeneration.Ipod3 or IpodGeneration.Nano3 => "3rd generation",
        IpodGeneration.Ipod4 or IpodGeneration.Nano4 => "4th generation",
        IpodGeneration.Ipod4Photo => "4th generation, photo",
        IpodGeneration.Ipod4Color => "4th generation, colour",
        IpodGeneration.Video5 or IpodGeneration.Nano5 => "5th generation",
        IpodGeneration.Video55 => "5.5th generation",
        IpodGeneration.Classic6 or IpodGeneration.Nano6 => "6th generation",
        IpodGeneration.Classic65 => "6.5th generation",
        IpodGeneration.Classic7 or IpodGeneration.Nano7 => "7th generation",
        _ => "",
    };

    /// <summary>"iPod nano (4th generation)".</summary>
    public static string ShortName(IpodGeneration g) => $"{FamilyName(g)} ({GenerationName(g)})";

    /// <summary>"iPod classic", "iPod nano (4th generation)": what a set of possible generations has in common.</summary>
    public static string CommonName(IReadOnlyCollection<IpodGeneration> gens) =>
        gens.Distinct().Count() == 1 ? ShortName(gens.First())
        : gens.Select(FamilyOf).Distinct().Count() == 1 ? FamilyName(gens.First()) : "iPod";
}
