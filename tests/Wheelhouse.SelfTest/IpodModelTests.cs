using Wheelhouse.IPod.ArtworkDb;
using Wheelhouse.IPod.Models;

namespace Wheelhouse.SelfTest;

/// <summary>
/// iPod model list, identification and sync eligibility. Synthetic serials only: a made-up "ZZ000…" start plus a real
/// model suffix, padded to the 11 characters iOpenPod requires of an Apple serial number.
/// </summary>
public static class IpodModelTests
{
    /// <summary>A made-up 11-character serial number ending in a model suffix from iOpenPod's list.</summary>
    public static string TestSerial(string suffix) => "ZZ" + new string('0', 9 - suffix.Length) + suffix;

    public static void Run(Check t)
    {
        Catalog(t);
        Evidence(t);
        Identify(t);
        Usb(t);
        Eligibility(t);
        SupportedAndLimits(t);
    }

    private static void SupportedAndLimits(Check t)
    {
        t.True("capabilities: the supported mark follows the one list",
            Enum.GetValues<IpodGeneration>().All(g => IpodModelCatalog.Capabilities(g) is not { } c || c.Supported == IpodModelCatalog.IsSupported(g))
            && IpodModelCatalog.Capabilities(IpodGeneration.Classic7)!.Supported && !IpodModelCatalog.Capabilities(IpodGeneration.Ipod2)!.Supported);
        const long mib = 1024 * 1024;
        long Limit(string number) => IpodModelCatalog.Capabilities(IpodModelCatalog.ByModelNumber(number)!)!.DatabaseLimitBytes;
        t.Equal("capabilities: a 60 GB 5th generation iPod gets the 64 MiB database limit (iOpenPod's high-memory rule)", 64 * mib, Limit("MA003"));
        t.Equal("capabilities: an 80 GB 5.5th generation iPod too", 64 * mib, Limit("MA450"));
        t.Equal("capabilities: a 30 GB 5th generation iPod keeps 32 MiB", 32 * mib, Limit("MA452"));
        t.Equal("capabilities: the classic's limit is unchanged by the rule", IpodModelCatalog.Capabilities(IpodGeneration.Classic7)!.DatabaseLimitBytes, Limit("MC297"));
    }

    private static void Eligibility(Check t)
    {
        static string? WhyNot(IpodModelResult? m) => Wheelhouse.Presentation.Sync.IpodSyncEligibility.WhyNot(m);
        var classic = IpodIdentifier.Identify(new IpodEvidence("MC297", null, null));
        t.Equal("eligible: recognised classic", null, WhyNot(classic));
        var family = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1261));
        t.Equal("eligible: classic family by USB", null, WhyNot(family));
        var nano = IpodIdentifier.Identify(new IpodEvidence("MB903", null, null));
        t.Equal("eligible: nano 4th gen", null, WhyNot(nano));
        static string? Note(IpodModelResult? m) => Wheelhouse.Presentation.Sync.IpodSyncEligibility.UntriedNote(m);
        t.True("eligible: …with a note that it's untried; none for the classic", Note(nano)!.Contains("real iPod nano (4th generation) yet") && Note(classic) is null && Note(family) is null);
        foreach (var (number, name) in new[] { ("MC027", "iPod nano (5th generation)"), ("MC525", "iPod nano (6th generation)"), ("MD475", "iPod nano (7th generation)") })
        {
            var late = IpodIdentifier.Identify(new IpodEvidence(number, null, null));
            t.True($"eligible: {name}, with the stronger note", WhyNot(late) is null && Note(late) is { } note && note.Contains($"real {name} yet")
                && note.Contains("wouldn't start") && note.Contains("erases it"));
        }
        t.True("eligible: the stronger note is only for those", !Note(nano)!.Contains("wouldn't start"));
        t.Equal("eligible: the oldest iPods can't sync", "Wheelhouse can't sync an iPod (2nd generation): it can't play Apple Lossless songs and connects only by FireWire.", WhyNot(IpodIdentifier.Identify(new IpodEvidence("M8737", null, null))));
        var shared = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1206));
        t.True("eligible: a USB id several different iPods share is never guessed at", WhyNot(shared) is not null && Note(shared) is null
            && WhyNot(new IpodModelResult(IpodModelKind.FamilyOnly, null, [IpodGeneration.Nano2, IpodGeneration.Nano3], ""))!.Contains("can't tell exactly which"));
        var nanoUsb = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1263));
        t.Equal("eligible: nano 4th gen by USB", null, WhyNot(nanoUsb));
        t.True("eligible: unknown blocked", WhyNot(IpodModelResult.Unknown)
            == "Wheelhouse doesn't recognise this iPod, so it won't change anything on it.");
        t.True("eligible: no result blocked", WhyNot(null) == WhyNot(IpodModelResult.Unknown));
        t.True("eligible: a family with no candidates is blocked", WhyNot(
            new IpodModelResult(IpodModelKind.FamilyOnly, null, [], "")) is not null);
        t.True("eligible: conflicting blocked", WhyNot(
            new IpodModelResult(IpodModelKind.Conflicting, null, [], "")) is { } c && c.Contains("doesn't agree with itself"));
        t.True("eligible: recovery blocked", WhyNot(
            new IpodModelResult(IpodModelKind.RecoveryMode, null, [], "")) is { } rm && rm.Contains("recovery mode"));
        t.True("eligible: no message says iTunes", !new[] { shared, IpodModelResult.Unknown }
            .Select(WhyNot).Any(m => m!.Contains("iTunes")));
    }

    private static void Usb(Check t)
    {
        const string guid = "000A27001C3D4E5F";   // made-up GUID
        var ids = new[] { @"USB\VID_05AC&PID_1261\000A27001C3D4E5F", @"USB\VID_05AC&PID_1263\FFFFFFFFFFFFFFFF", @"USB\VID_046D&PID_C52B\5&1" };
        t.Equal("usb: product id of the iPod with this GUID", 0x1261, Wheelhouse.IPod.Device.IpodDevice.UsbProductId(ids, guid));
        t.Equal("usb: two iPods, GUID unknown → none", null, Wheelhouse.IPod.Device.IpodDevice.UsbProductId(ids, null));
        t.Equal("usb: one iPod, GUID not in its id (made-up id after re-plug) → that iPod's",
            0x1261, Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_1261\8&2F1A&0&3"], guid));
        t.Equal("usb: no Apple device", null, Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_046D&PID_C52B\5&1"], guid));
        t.Equal("usb: an Apple device that isn't an iPod doesn't count", 0x1261,
            Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_12A8\8&1&0&1", @"USB\VID_05AC&PID_1261\8&2F1A&0&3"], null));
        t.Equal("usb: an interface entry of a composite device doesn't count", null,
            Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_1261&MI_00\7&1&0&0000"], null));
        t.Equal("usb: the only iPod's id is a different GUID → it's another iPod, none", null,
            Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_1261\FFFFFFFFFFFFFFFF"], guid));
        t.Equal("usb: the only iPod with a real GUID id counts when this iPod's GUID is unknown", 0x1261,
            Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_1261\FFFFFFFFFFFFFFFF"], null));
        t.Equal("usb: the only Apple 0x12xx device is passed on even if it isn't in the list", 0x12AB,
            Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_12AB\8&1&0&1"], guid));
        // What production then does with it: a live id outranks ids in the files, even one not in the list.
        var live = Wheelhouse.IPod.Device.IpodDevice.UsbProductId([@"USB\VID_05AC&PID_12AB\8&1&0&1"], guid);
        t.Equal("usb: an unknown live id from Windows suppresses the file ids", IpodModelKind.Unknown,
            IpodIdentifier.Identify(new IpodEvidence(null, null, live) { MetadataUsbProductIds = [0x1261] }).Kind);
    }

    private static void Identify(Check t)
    {
        var r = IpodIdentifier.Identify(new IpodEvidence(null, ClassicSerial, 0x1261));
        t.Equal("identify: serial + USB → recognised", IpodModelKind.Recognised, r.Kind);
        t.Equal("identify: serial + USB → classic 7th gen", IpodGeneration.Classic7, r.Model?.Generation);
        t.Equal("identify: sources named", "serial number, USB id", r.Sources);
        t.Equal("identify: recognised classic's capabilities", IpodModelCatalog.Capabilities(IpodGeneration.Classic7), r.Capabilities);

        r = IpodIdentifier.Identify(new IpodEvidence(null, ClassicSerial, null));
        t.Equal("identify: serial alone → recognised", IpodModelKind.Recognised, r.Kind);

        r = IpodIdentifier.Identify(new IpodEvidence("MC297", null, null));
        t.Equal("identify: model number alone → recognised", "MC297", r.Model?.ModelNumber);

        r = IpodIdentifier.Identify(new IpodEvidence("MC297", ClassicSerial, 0x1261));
        t.Equal("identify: model number + serial + USB agree", ("MC297", "model number, serial number, USB id"), (r.Model?.ModelNumber, r.Sources));

        r = IpodIdentifier.Identify(new IpodEvidence("MC297", NanoSerial, null));
        t.Equal("identify: model number vs serial disagree → conflicting", IpodModelKind.Conflicting, r.Kind);

        r = IpodIdentifier.Identify(new IpodEvidence(null, NanoSerial, 0x1261));
        t.Equal("identify: USB contradicts serial → conflicting", IpodModelKind.Conflicting, r.Kind);

        r = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1261));
        t.Equal("identify: USB alone → family only", IpodModelKind.FamilyOnly, r.Kind);
        t.True("identify: family only lists the classics", r.Candidates.Count == 3 && r.Candidates.All(g => IpodModelCatalog.FamilyOf(g) == IpodFamily.Classic));
        t.Equal("identify: family only name", "iPod classic", r.DisplayName);
        t.True("identify: the classic family's shared capabilities", r.Capabilities is { MusicFolders: 50, Checksum: IpodChecksum.Hash58 });

        r = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1263));
        t.Equal("identify: a one-generation USB id is still family only (iOpenPod)", (IpodModelKind.FamilyOnly, "iPod nano (4th generation)"), (r.Kind, r.DisplayName));

        r = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1206));
        t.True("identify: a USB id shared by many full-size iPods has no single set of capabilities", r.Kind == IpodModelKind.FamilyOnly && r.Capabilities is null);

        r = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x1240));
        t.Equal("identify: recovery USB id", IpodModelKind.RecoveryMode, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence("MC297", null, 0x1247));
        t.Equal("identify: recovery wins over a model number", IpodModelKind.RecoveryMode, r.Kind);

        r = IpodIdentifier.Identify(new IpodEvidence(null, null, null));
        t.Equal("identify: nothing → unknown", IpodModelKind.Unknown, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence("MZ999", TestSerial("QQQ"), null));
        t.Equal("identify: unknown number + serial → unknown", IpodModelKind.Unknown, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence("MC297", null, 0x12AB));
        t.Equal("identify: a USB id not in the list is ignored", (IpodModelKind.Recognised, "model number"), (r.Kind, r.Sources));
        r = IpodIdentifier.Identify(new IpodEvidence(null, null, 0x12AB) { MetadataUsbProductIds = [0x1261] });
        t.Equal("identify: a live USB id, even an unknown one, outranks ids in the files", IpodModelKind.Unknown, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence(null, null, null) { MetadataUsbProductIds = [0x1261] });
        t.Equal("identify: a USB id from the files counts when Windows reports none", IpodModelKind.FamilyOnly, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence(null, NanoSerial, null) { MetadataUsbProductIds = [0x1261] });
        t.Equal("identify: a USB id from the files doesn't overrule the serial", IpodGeneration.Nano4, r.Model?.Generation);

        r = IpodIdentifier.Identify(new IpodEvidence("MC297", null, null) { OtherModelNumbers = ["MB903"] });
        t.Equal("identify: SysInfo vs SysInfoExtended disagree → conflicting", IpodModelKind.Conflicting, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence("MC297", null, null) { OtherModelNumbers = ["MZ999"] });
        t.Equal("identify: a model number not in the list is no claim", IpodModelKind.Recognised, r.Kind);
        r = IpodIdentifier.Identify(new IpodEvidence(null, ClassicSerial, null) { OtherSerials = [NanoSerial] });
        t.Equal("identify: two serials that disagree → conflicting", IpodModelKind.Conflicting, r.Kind);
        r = IpodIdentifier.Identify(IpodEvidence.FromFiles($"pszSerialNumber: {ClassicSerial}\n", null, 0x1261));
        t.Equal("identify: averyislost-style serial-only SysInfo + USB 0x1261", (IpodModelKind.Recognised, "MC297"), (r.Kind, r.Model?.ModelNumber));

        r = IpodIdentifier.Identify(new IpodEvidence(null, NanoSerial, 0x1263));
        t.Equal("identify: nano 4th gen recognised", IpodGeneration.Nano4, r.Model?.Generation);
        t.True("identify: the result never contains the serial", !r.ToString().Contains("ZZ0000"));
    }

    private static readonly string ClassicSerial = TestSerial("9ZU");   // MC297, iPod classic 7th gen
    private static readonly string NanoSerial = TestSerial("5B7");      // MB903, iPod nano 4th gen

    private static void Evidence(Check t)
    {
        t.Equal("evidence: X prefix → M", "MC297", IpodEvidence.NormalizeModelNumber("xC297"));
        t.Equal("evidence: P prefix → M", "MC297", IpodEvidence.NormalizeModelNumber("PC297"));
        t.Equal("evidence: region suffix dropped", "MC297", IpodEvidence.NormalizeModelNumber("MC297LL/A"));
        t.Equal("evidence: blank → null", null, IpodEvidence.NormalizeModelNumber("  "));
        t.Equal("evidence: HP order number PW753AA → MP5001", "MP5001", IpodEvidence.NormalizeModelNumber("PW753AA#ABA"));
        t.Equal("evidence: HP order number PX762AA → MP5002", "MP5002", IpodEvidence.NormalizeModelNumber("px762aa"));
        t.Equal("evidence: HP model number kept whole", "MP5002", IpodEvidence.NormalizeModelNumber("MP5002"));
        t.Equal("evidence: HP model number with a region", "MP5001", IpodEvidence.NormalizeModelNumber("MP5001/A"));
        t.Equal("evidence: something else is kept as given", "ABC", IpodEvidence.NormalizeModelNumber(" abc "));

        var sysInfo = $"BoardHwName: iPod Q98\npszSerialNumber: {ClassicSerial}\nModelNumStr: xC297\nFirewireGuid: 0x0000000000000000\n";
        var e = IpodEvidence.FromFiles(sysInfo, null, usbProductId: 0x1261);
        t.Equal("evidence: model number from SysInfo", "MC297", e.ModelNumber);
        t.Equal("evidence: serial from SysInfo", ClassicSerial, e.Serial);
        t.Equal("evidence: USB product id kept", 0x1261, e.UsbProductId);
        t.True("evidence: ToString hides the serial", !e.ToString().Contains(ClassicSerial) && e.ToString().Contains("MC297"));

        var ext = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n"
                + "<plist version=\"1.0\"><dict><key>SerialNumber</key><string>RAND1234</string>"
                + "<key>ModelNumStr</key><string>MB565</string><key>usb_pid</key><integer>4705</integer></dict></plist>\0\0";
        var e2 = IpodEvidence.FromFiles(null, ext, null);
        t.Equal("evidence: model number from SysInfoExtended (with a DOCTYPE)", "MB565", e2.ModelNumber);
        t.Equal("evidence: RAND serial ignored", null, e2.Serial);
        t.True("evidence: USB id written in SysInfoExtended", e2.MetadataUsbProductIds.SequenceEqual([0x1261]));

        var cut = "junk<plist version=\"1.0\"><dict><key>ModelNumStr</key><string>xB903</string>";
        t.Equal("evidence: a cut-off SysInfoExtended still gives its model number", "MB903", IpodEvidence.FromFiles(null, cut, null).ModelNumber);

        // averyislost's iPod has a SysInfo with only the serial (no ModelNumStr).
        var e3 = IpodEvidence.FromFiles($"pszSerialNumber: {ClassicSerial}\n", null, null);
        t.Equal("evidence: serial-only SysInfo", (null, ClassicSerial), (e3.ModelNumber, e3.Serial));

        var both = IpodEvidence.FromFiles("ModelNumStr: MC297\nUSBProductID: 1261\n", "<plist><dict><key>ModelNumStr</key><string>MB903</string></dict></plist>", null);
        t.True("evidence: both files' model numbers are kept", both.AllModelNumbers.Order().SequenceEqual(["MB903", "MC297"]));
        t.True("evidence: SysInfo's USBProductID is hexadecimal", both.MetadataUsbProductIds.SequenceEqual([0x1261]));
        t.Equal("evidence: no files → nothing", (null, null, 0), (IpodEvidence.FromFiles(null, null, null).ModelNumber,
            IpodEvidence.FromFiles(null, null, null).Serial, IpodEvidence.FromFiles(null, null, null).MetadataUsbProductIds.Count));
    }

    private static void Catalog(Check t)
    {
        var classic = IpodModelCatalog.ByModelNumber("MC297");
        t.Equal("catalog: MC297 is a 7th-gen classic", IpodGeneration.Classic7, classic?.Generation);
        t.Equal("catalog: MC297 is 160 GB", 160, classic?.CapacityGb);
        t.Equal("catalog: MC297 is Black", "Black", classic?.Color);
        t.Equal("catalog: display name", "iPod classic 160 GB (7th generation), Black", classic?.DisplayName);
        t.Equal("catalog: family of MC297", IpodFamily.Classic, classic?.Family);
        t.Equal("catalog: MB029 is a 6th-gen classic", IpodGeneration.Classic6, IpodModelCatalog.ByModelNumber("MB029")?.Generation);
        t.Equal("catalog: MB562 is a 6.5th-gen classic", IpodGeneration.Classic65, IpodModelCatalog.ByModelNumber("MB562")?.Generation);
        t.Equal("catalog: M8513 is a 1st-gen iPod", IpodGeneration.Ipod1, IpodModelCatalog.ByModelNumber("M8513")?.Generation);
        t.Equal("catalog: M9268 is a 4th-gen (mono) iPod", IpodGeneration.Ipod4, IpodModelCatalog.ByModelNumber("M9268")?.Generation);
        t.Equal("catalog: M9585 is a 4th-gen photo iPod", IpodGeneration.Ipod4Photo, IpodModelCatalog.ByModelNumber("M9585")?.Generation);
        t.Equal("catalog: MA079 is a 4th-gen colour iPod", IpodGeneration.Ipod4Color, IpodModelCatalog.ByModelNumber("MA079")?.Generation);
        t.Equal("catalog: MA002 is a 5th-gen iPod", IpodGeneration.Video5, IpodModelCatalog.ByModelNumber("MA002")?.Generation);
        t.Equal("catalog: MA444 is a 5.5th-gen iPod", IpodGeneration.Video55, IpodModelCatalog.ByModelNumber("MA444")?.Generation);
        t.Equal("catalog: M9160 is a mini 1st gen", IpodGeneration.Mini1, IpodModelCatalog.ByModelNumber("M9160")?.Generation);
        t.Equal("catalog: MP5001 (HP) is a mini 2nd gen", IpodGeneration.Mini2, IpodModelCatalog.ByModelNumber("MP5001")?.Generation);
        t.Equal("catalog: MA350 is a nano 1st gen", IpodGeneration.Nano1, IpodModelCatalog.ByModelNumber("MA350")?.Generation);
        t.Equal("catalog: MA477 is a nano 2nd gen", IpodGeneration.Nano2, IpodModelCatalog.ByModelNumber("MA477")?.Generation);
        t.Equal("catalog: MA978 is a nano 3rd gen", IpodGeneration.Nano3, IpodModelCatalog.ByModelNumber("MA978")?.Generation);
        t.Equal("catalog: MB903 is a nano 4th gen", IpodGeneration.Nano4, IpodModelCatalog.ByModelNumber("MB903")?.Generation);
        t.Equal("catalog: MC027 is a nano 5th gen", IpodGeneration.Nano5, IpodModelCatalog.ByModelNumber("MC027")?.Generation);
        t.Equal("catalog: MC525 is a nano 6th gen", IpodGeneration.Nano6, IpodModelCatalog.ByModelNumber("MC525")?.Generation);
        t.Equal("catalog: MD475 is a nano 7th gen", IpodGeneration.Nano7, IpodModelCatalog.ByModelNumber("MD475")?.Generation);
        t.Equal("catalog: nano display name", "iPod nano 16 GB (4th generation), Silver", IpodModelCatalog.ByModelNumber("MB903")?.DisplayName);
        t.Equal("catalog: short name", "iPod nano (4th generation)", IpodModelCatalog.ByModelNumber("MB903")?.ShortName);
        t.True("catalog: unknown model number", IpodModelCatalog.ByModelNumber("MZ999") is null);
        t.True("catalog: lookup ignores case", IpodModelCatalog.ByModelNumber("mc297") is not null);

        // Serial suffixes: 4 characters first (nano 6th/7th gen), then 3. Only Apple-length serials (11–12) count.
        t.Equal("catalog: serial suffix 9ZU → MC297", "MC297", IpodModelCatalog.BySerial(TestSerial("9ZU"))?.ModelNumber);
        t.Equal("catalog: serial suffix 5B7 → MB903", "MB903", IpodModelCatalog.BySerial(TestSerial("5B7"))?.ModelNumber);
        t.Equal("catalog: 4-character suffix DCMN → nano 6th gen", "MC525", IpodModelCatalog.BySerial(TestSerial("DCMN"))?.ModelNumber);
        t.Equal("catalog: 4-character suffix F0GD → nano 7th gen", "MD475", IpodModelCatalog.BySerial(TestSerial("F0GD"))?.ModelNumber);
        t.Equal("catalog: 4-character suffix GK65 → MKN72", "MKN72", IpodModelCatalog.BySerial(TestSerial("GK65"))?.ModelNumber);
        t.True("catalog: too-short serial isn't looked up", IpodModelCatalog.BySerial("ZZ0009ZU") is null);
        t.True("catalog: unknown suffix", IpodModelCatalog.BySerial(TestSerial("QQQ")) is null);

        t.True("catalog: USB 0x1261 is the classic family",
            IpodModelCatalog.UsbGenerations(0x1261)!.Order().SequenceEqual([IpodGeneration.Classic6, IpodGeneration.Classic65, IpodGeneration.Classic7]));
        t.Equal("catalog: USB 0x1263 is nano 4th gen", IpodGeneration.Nano4, IpodModelCatalog.UsbGenerations(0x1263)!.Single());
        t.True("catalog: USB 0x1240 is recovery mode", IpodModelCatalog.IsRecoveryProduct(0x1240));
        t.True("catalog: USB 0x1240 has no normal generations", IpodModelCatalog.UsbGenerations(0x1240) is null);
        t.True("catalog: USB 0x9999 unknown", IpodModelCatalog.UsbGenerations(0x9999) is null && !IpodModelCatalog.IsKnownProduct(0x9999));
        int[] normal = [0x1201, 0x1202, 0x1203, 0x1204, 0x1205, 0x1206, 0x1207, 0x1208, 0x1209, 0x120A, 0x1260, 0x1261, 0x1262, 0x1263, 0x1265, 0x1266, 0x1267];
        int[] recovery = [0x1220, 0x1223, 0x1224, 0x1225, 0x1231, 0x1232, 0x1234, 0x1240, 0x1241, 0x1242, 0x1243, 0x1245, 0x1246, 0x1247, 0x1248, 0x1249, 0x124A, 0x1255];
        t.True("catalog: every normal USB id is known", normal.All(p => IpodModelCatalog.UsbGenerations(p) is { Count: > 0 } && !IpodModelCatalog.IsRecoveryProduct(p)));
        t.True("catalog: every recovery USB id is known", recovery.All(IpodModelCatalog.IsRecoveryProduct));

        // Every generation has capabilities, and the tables point only at known models.
        foreach (var g in Enum.GetValues<IpodGeneration>())
            t.True($"catalog: capabilities for {g}", IpodModelCatalog.Capabilities(g) is not null);
        t.True("catalog: every generation has at least one model", Enum.GetValues<IpodGeneration>().All(g => IpodModelCatalog.Models.Any(m => m.Generation == g)));
        t.True("catalog: model numbers are unique", IpodModelCatalog.Models.Select(m => m.ModelNumber).Distinct().Count() == IpodModelCatalog.Models.Count);

        // The classic's capabilities are exactly today's built-in values (writes stay byte-identical).
        var caps = IpodModelCatalog.Capabilities(IpodGeneration.Classic7)!;
        t.Equal("catalog: classic checksum", IpodChecksum.Hash58, caps.Checksum);
        t.Equal("catalog: classic database version", 0x30, caps.DatabaseVersion);
        t.Equal("catalog: classic music folders", 50, caps.MusicFolders);
        t.Equal("catalog: classic cover formats = CoverArt.ClassicFormats",
            string.Join(",", CoverArt.ClassicFormats), string.Join(",", caps.CoverFormats));
        t.True("catalog: classic cover formats equal by value", caps.CoverFormats.SequenceEqual(CoverArt.ClassicFormats));
        t.True("catalog: classic family shares one set of values", IpodModelCatalog.Capabilities(IpodGeneration.Classic6) == IpodModelCatalog.Capabilities(IpodGeneration.Classic65)
            && IpodModelCatalog.Capabilities(IpodGeneration.Classic65) == caps);
        t.True("catalog: nano 5th gen uses the compressed database", IpodModelCatalog.Capabilities(IpodGeneration.Nano5)!.UsesCompressedDatabase);
        t.Equal("catalog: nano 7th gen's own F1013 size", 50, IpodModelCatalog.Capabilities(IpodGeneration.Nano7)!.CoverFormats.Single(f => f.FormatId == 1013).Width);
        t.True("catalog: classic is supported", IpodModelCatalog.IsSupported(IpodGeneration.Classic6)
            && IpodModelCatalog.IsSupported(IpodGeneration.Classic65) && IpodModelCatalog.IsSupported(IpodGeneration.Classic7));
        t.True("catalog: nano 4th gen is supported", IpodModelCatalog.IsSupported(IpodGeneration.Nano4));
        t.True("catalog: 5th gen is supported", IpodModelCatalog.IsSupported(IpodGeneration.Video5));
        t.Equal("catalog: common name of the classic family", "iPod classic",
            IpodModelCatalog.CommonName([IpodGeneration.Classic6, IpodGeneration.Classic65, IpodGeneration.Classic7]));
        t.Equal("catalog: common name of mixed families", "iPod", IpodModelCatalog.CommonName([IpodGeneration.Ipod3, IpodGeneration.Mini1]));
    }
}
