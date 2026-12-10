// Ported from iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod) src/device_registry/metadata.py
// (parse_sysinfo, parse_sysinfo_extended) and identifiers.py (normalize_model_number, normalize_serial)
// at a03fa8d44f1d90c7281723aa54321c08608937fe.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Wheelhouse.IPod.Models;

/// <summary>
/// What the iPod says about itself. SysInfo and SysInfoExtended rank the same (iOpenPod: both are device metadata),
/// so a second model number or serial from the other file goes in <see cref="OtherModelNumbers"/> /
/// <see cref="OtherSerials"/> and the identifier weighs them all equally. <see cref="UsbProductId"/> is the live USB
/// product id Windows reports (it outranks any USB id written in the files, <see cref="MetadataUsbProductIds"/>).
/// <see cref="LiveModelNumbers"/> / <see cref="LiveSerials"/> come from the iPod's own description (read by
/// <c>IpodDescriptionReader</c>); they outrank the files (iOpenPod: current hardware outranks device metadata).
/// The serial number is personal: never show, log or store it (<see cref="ToString"/> leaves it out).
/// </summary>
public sealed partial record IpodEvidence(string? ModelNumber, string? Serial, int? UsbProductId)
{
    private const int AppleVendorId = 0x05AC;
    private const long LargestFile = 1024 * 1024;

    /// <summary>Model numbers from the other device file (normalised), weighed the same as <see cref="ModelNumber"/>.</summary>
    public IReadOnlyList<string> OtherModelNumbers { get; init; } = [];
    /// <summary>Serial numbers from the other device file, weighed the same as <see cref="Serial"/>. Personal.</summary>
    public IReadOnlyList<string> OtherSerials { get; init; } = [];
    /// <summary>Apple USB product ids written in SysInfo / SysInfoExtended. Used only when Windows reports none.</summary>
    public IReadOnlyList<int> MetadataUsbProductIds { get; init; } = [];

    /// <summary>Model numbers from the iPod's own description (normalised). Outrank the files.</summary>
    public IReadOnlyList<string> LiveModelNumbers { get; init; } = [];
    /// <summary>Serial numbers from the iPod's own description. Outrank the files. Personal.</summary>
    public IReadOnlyList<string> LiveSerials { get; init; } = [];

    /// <summary>Adds the iPod's own description (SysInfoExtended plist bytes read from the device), if any.</summary>
    public IpodEvidence WithDescription(byte[]? description)
    {
        if (description is null || description.Length == 0) return this;
        var live = ParseSysInfoExtended(Encoding.UTF8.GetString(description));
        return this with
        {
            LiveModelNumbers = live.Model is null ? [] : [live.Model],
            LiveSerials = live.Serial is null ? [] : [live.Serial],
        };
    }

    /// <summary>Every model number given, <see cref="ModelNumber"/> first.</summary>
    public IEnumerable<string> AllModelNumbers => (ModelNumber is null ? Array.Empty<string>() : [ModelNumber]).Concat(OtherModelNumbers);
    /// <summary>Every serial number given, <see cref="Serial"/> first. Personal.</summary>
    public IEnumerable<string> AllSerials => (Serial is null ? Array.Empty<string>() : [Serial]).Concat(OtherSerials);

    /// <summary>Reads iPod_Control\Device\SysInfo and SysInfoExtended (either may be missing). Read-only.</summary>
    public static IpodEvidence Read(string ipodRoot, int? usbProductId)
    {
        var dir = Path.Combine(ipodRoot, "iPod_Control", "Device");
        return FromFiles(ReadIfExists(Path.Combine(dir, "SysInfo")), ReadIfExists(Path.Combine(dir, "SysInfoExtended")), usbProductId);
    }

    public static IpodEvidence FromFiles(string? sysInfo, string? sysInfoExtended, int? usbProductId)
    {
        var plain = ParseSysInfo(sysInfo);
        var ext = ParseSysInfoExtended(sysInfoExtended);
        // iOpenPod: SysInfoExtended and SysInfo are both device metadata (same rank); the identifier compares them.
        // SysInfoExtended's values are listed first only so that they are the ones a caller sees first.
        var models = new[] { ext.Model, plain.Model }.OfType<string>().ToList();
        var serials = new[] { ext.Serial, plain.Serial }.OfType<string>().ToList();
        return new IpodEvidence(models.FirstOrDefault(), serials.FirstOrDefault(), usbProductId)
        {
            OtherModelNumbers = models.Skip(1).ToList(),
            OtherSerials = serials.Skip(1).ToList(),
            MetadataUsbProductIds = new[] { ext.UsbProductId, plain.UsbProductId }.OfType<int>().ToList(),
        };
    }

    /// <summary>
    /// iOpenPod's normalize_model_number: "xC297" / "PC297" → "MC297", "MC297LL/A" → "MC297", the HP order numbers
    /// PW753AA / PX762AA → MP5001 / MP5002. Anything else is returned as given (trimmed, upper case). Blank → null.
    /// </summary>
    public static string? NormalizeModelNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim().ToUpperInvariant();
        var hash = text.IndexOf('#');
        if (HpMiniOrderNumbers.TryGetValue(hash >= 0 ? text[..hash] : text, out var hp)) return hp;
        if (text.Length >= 2 && text[0] is 'X' or 'P') text = "M" + text[1..];
        var hpMatch = HpModelNumber().Match(text);
        if (hpMatch.Success) return hpMatch.Value;
        var match = ModelNumberPattern().Match(text);
        return match.Success ? match.Value : text;
    }

    /// <summary>HP order numbers name the same models as the six-character numbers (iOpenPod).</summary>
    private static readonly Dictionary<string, string> HpMiniOrderNumbers = new() { ["PW753AA"] = "MP5001", ["PX762AA"] = "MP5002" };

    [GeneratedRegex("^M[A-Z0-9]{4}")]
    private static partial Regex ModelNumberPattern();

    [GeneratedRegex("^MP[0-9]{4}(?=$|[^A-Z0-9])")]
    private static partial Regex HpModelNumber();

    private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private static (string? Model, string? Serial, int? UsbProductId) ParseSysInfo(string? text)
    {
        if (text is null) return (null, null, null);
        var values = new Dictionary<string, string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var key = line[..colon].Trim();
            if (key.Length > 0) values[key] = line[(colon + 1)..].Trim();
        }
        return (NormalizeModelNumber(values.GetValueOrDefault("ModelNumStr")),
            NonEmpty(IpodModelCatalog.NormalizeSerial(values.GetValueOrDefault("pszSerialNumber", ""))),
            ParseUsbProductId(values.GetValueOrDefault("USBProductID", "")));
    }

    private static (string? Model, string? Serial, int? UsbProductId) ParseSysInfoExtended(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return (null, null, null);
        var values = LoadPlist(content);
        string Text(string key) => values.TryGetValue(key, out var v) && v is string s ? s.Trim() : "";
        var serial = Text("SerialNumber");
        if (serial.StartsWith("RAND", StringComparison.OrdinalIgnoreCase)) serial = "";
        int? usbProductId = null;
        var vendor = Integer(values, "usb_vid");
        if (vendor is null or AppleVendorId)   // another vendor's id never matches an iPod in iOpenPod's list
            usbProductId = Integer(values, "usb_pid") ?? Integer(values, "USBProductID");
        return (NormalizeModelNumber(Text("ModelNumStr")), NonEmpty(IpodModelCatalog.NormalizeSerial(serial)), usbProductId);
    }

    /// <summary>
    /// The top-level dictionary of a plist (iOpenPod's _load_plist_mapping): starts at the first "&lt;?xml" or
    /// "&lt;plist", trailing NULs dropped; a cut-off plist is closed and tried again; failing that, scalar key/value
    /// pairs are picked out with a pattern. Values: strings, integers (long) and true/false.
    /// </summary>
    private static Dictionary<string, object> LoadPlist(string content)
    {
        var starts = new[] { content.IndexOf("<?xml", StringComparison.Ordinal), content.IndexOf("<plist", StringComparison.Ordinal) }
            .Where(i => i >= 0).ToList();
        var raw = (starts.Count > 0 ? content[starts.Min()..] : content).TrimEnd('\0');
        var candidates = new List<string> { raw };
        if (raw.Contains("<plist") && !raw.Contains("</plist>")) candidates.Add(raw + "\n</dict>\n</plist>");
        foreach (var candidate in candidates)
            if (ParsePlistXml(candidate) is { } parsed) return parsed;
        return ParsePlistScalars(raw);
    }

    private static Dictionary<string, object>? ParsePlistXml(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var dict = XDocument.Load(reader).Root is { Name.LocalName: "plist" } root ? root.Elements("dict").FirstOrDefault() : null;
            if (dict is null) return null;
            var result = new Dictionary<string, object>();
            string? key = null;
            foreach (var e in dict.Elements())
            {
                if (e.Name.LocalName == "key") { key = e.Value; continue; }
                if (key is null) continue;
                object? value = e.Name.LocalName switch
                {
                    "string" => e.Value,
                    "integer" => ParseInteger(e.Value),
                    "true" => true,
                    "false" => false,
                    _ => null,
                };
                if (value is not null) result[key] = value;
                key = null;
            }
            return result;
        }
        catch (XmlException) { return null; }
    }

    private static Dictionary<string, object> ParsePlistScalars(string text)
    {
        var result = new Dictionary<string, object>();
        foreach (Match m in PlistScalar().Matches(text))
        {
            var key = m.Groups[1].Value.Trim();
            if (key.Length == 0) continue;
            if (m.Groups[2].Success) result[key] = m.Groups[2].Value.Trim();
            else if (m.Groups[3].Success) result[key] = ParseInteger(m.Groups[3].Value) is { } n ? n : m.Groups[3].Value.Trim();
            else result[key] = m.Groups[4].Success;
        }
        return result;
    }

    [GeneratedRegex(@"<key>([^<]+)</key>\s*(?:(?:<string>(.*?)</string>)|(?:<integer>(.*?)</integer>)|(<true\s*/>)|(<false\s*/>))", RegexOptions.Singleline)]
    private static partial Regex PlistScalar();

    private static int? Integer(Dictionary<string, object> values, string key) => values.GetValueOrDefault(key) switch
    {
        long n when n is >= 0 and <= int.MaxValue => (int)n,
        string s => ParseInteger(s) is { } n && n <= int.MaxValue ? (int)n : null,
        _ => null,
    };

    /// <summary>iOpenPod's parse_unsigned_integer: the first word, decimal or 0x hexadecimal (Python int(token, 0)).</summary>
    private static long? ParseInteger(string value)
    {
        var token = value.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (token is null) return null;
        token = token.Replace("_", "");
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(token[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        return token.All(char.IsAsciiDigit) && (token == "0" || token[0] != '0') && long.TryParse(token, CultureInfo.InvariantCulture, out var dec) ? dec : null;
    }

    /// <summary>iOpenPod's _parse_usb_product_id: four characters without "0x" are hexadecimal ("1261").</summary>
    private static int? ParseUsbProductId(string value)
    {
        var text = value.Trim();
        if (text.Length == 0) return null;
        if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && text.Length == 4)
            return int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var pid) ? pid : null;
        return ParseInteger(text) is { } n && n <= int.MaxValue ? (int)n : null;
    }

    private static string? ReadIfExists(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= LargestFile ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Leaves the serial numbers out, so the evidence can't end up in a log or on screen by accident.</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"ModelNumber = {ModelNumber}, Serial = {(Serial is null ? "none" : "(hidden)")}, UsbProductId = {UsbProductId}, ");
        builder.Append($"OtherModelNumbers = [{string.Join(", ", OtherModelNumbers)}], OtherSerials = {OtherSerials.Count} hidden, ");
        builder.Append($"MetadataUsbProductIds = [{string.Join(", ", MetadataUsbProductIds)}], ");
        builder.Append($"LiveModelNumbers = [{string.Join(", ", LiveModelNumbers)}], LiveSerials = {LiveSerials.Count} hidden");
        return true;
    }
}
