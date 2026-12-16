using System.Buffers.Binary;
using System.Text;
using Wheelhouse.Cd;
using Wheelhouse.Cd.Windows;

namespace Wheelhouse.SelfTest;

/// <summary>
/// CD ripping, Task 7: what can be checked of the Windows drive without opening one. The drive-letter rules, the byte
/// parsing (table of contents, INQUIRY), the error mapping, the IOCTL codes and struct sizes, and --cd-toc's refusals.
/// Nothing here opens a drive.
/// </summary>
internal static class CdDriveTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("CD drive (byte parsing only, no drive is opened):");
        Letters(t);
        Codes(t);
        Tocs(t);
        Inquiry(t);
        Errors(t);
        Command(t);
    }

    private static string? Refusal(Action run)
    {
        try { run(); return null; }
        catch (ArgumentException e) { return e.Message; }
    }

    private static void Letters(Check t)
    {
        foreach (var text in new[] { "D", "d", "D:", "d:", @"D:\" })
            t.Equal($"drive letter: \"{text}\"", 'D', CdDriveData.DriveLetter(text, _ => DriveType.CDRom));
        var asked = 0;
        foreach (var text in new[] { null, "", " ", ":", "1:", "DD", @"D:\x", "D:/", @"\\.\D:", @"\\server\share", "É:", "D:D" })
            t.True($"drive letter: \"{text}\" is refused without asking Windows about it",
                Refusal(() => CdDriveData.DriveLetter(text, _ => { asked++; return DriveType.CDRom; })) is not null && asked == 0);
        foreach (var type in Enum.GetValues<DriveType>().Where(x => x != DriveType.CDRom))
            t.True($"drive letter: a {type} drive is refused", Refusal(() => CdDriveData.DriveLetter("D", _ => type))?.Contains("D:") == true);
    }

    private static void Codes(Check t)
    {
        // CTL_CODE(device type, function, method, access) as in the Windows SDK's winioctl.h / ntddcdrm.h / ntddscsi.h.
        static uint Ctl(uint device, uint function, uint method, uint access) => device << 16 | access << 14 | function << 2 | method;
        t.Equal("IOCTL_CDROM_READ_TOC_EX", Ctl(2, 0x15, 0, 1), NativeCd.IoctlCdromReadTocEx);
        t.Equal("IOCTL_CDROM_RAW_READ", Ctl(2, 0x0F, 2, 1), NativeCd.IoctlCdromRawRead);
        t.Equal("IOCTL_CDROM_SET_SPEED", Ctl(2, 0x18, 0, 1), NativeCd.IoctlCdromSetSpeed);
        t.Equal("IOCTL_STORAGE_EJECT_MEDIA", Ctl(0x2D, 0x202, 0, 1), NativeCd.IoctlStorageEjectMedia);
        t.Equal("IOCTL_SCSI_PASS_THROUGH_DIRECT", Ctl(4, 0x405, 0, 3), NativeCd.IoctlScsiPassThroughDirect);
        var (toc, raw, speed, scsi, buffer) = NativeCd.StructSizes;
        t.True("struct sizes as Windows has them", toc == 4 && raw == 16 && speed == 12 && scsi == (IntPtr.Size == 8 ? 56 : 44) && buffer == (IntPtr.Size == 8 ? 24 : 20), $"{toc} {raw} {speed} {scsi} {buffer}");
        foreach (var (times, kBps) in new (int?, int)[] { (1, 176), (8, 1411), (48, 8467), (null, 0xFFFF), (0, 176), (-5, 176), (400, 0xFFFF), (int.MaxValue, 0xFFFF), (int.MinValue, 176) })
            t.Equal($"reading speed: {times?.ToString() ?? "full"}x in kB/s", kBps, CdDriveData.SpeedKBps(times));
        ICdDrive simple = new CdTests.FakeCdDrive(new CdToc([new CdTrack(1, 0, true)], 1000));
        t.True("reading speed: a drive that can't be asked refuses", !simple.TrySetSpeed(8) && !simple.TrySetSpeed(null));
        t.True("INQUIRY asks for the standard page only, 36 bytes (the bytes after them can hold a serial number)",
            CdDriveData.InquiryCdb.SequenceEqual(new byte[] { 0x12, 0, 0, 0, 36, 0 }));
    }

    /// <summary>A READ TOC answer (format 0, LBA addresses): (number, control, start) per track, 0xAA = the lead-out.</summary>
    private static byte[] TocBytes(int first, int last, params (int Number, int Control, int Start)[] entries)
    {
        var b = new byte[4 + entries.Length * 8];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)(b.Length - 2));
        (b[2], b[3]) = ((byte)first, (byte)last);
        for (var i = 0; i < entries.Length; i++)
        {
            var d = b.AsSpan(4 + i * 8, 8);
            d[1] = (byte)(0x10 | entries[i].Control);
            d[2] = (byte)entries[i].Number;
            BinaryPrimitives.WriteInt32BigEndian(d[4..], entries[i].Start);
        }
        return b;
    }

    private static void Tocs(Check t)
    {
        var plain = CdDriveData.ParseToc(TocBytes(1, 3, (1, 0, 0), (2, 2, 15213), (3, 1, 32164), (0xAA, 0, 46442)));
        t.True("toc: a plain audio CD", plain.Tracks.SequenceEqual([new(1, 0, true), new(2, 15213, true), new(3, 32164, true)]) && plain.LeadOutLba == 46442 && !plain.IsEnhanced);
        var withSpare = TocBytes(1, 1, (1, 0, 33), (0xAA, 0, 5000)).Concat(new byte[700]).ToArray();
        t.True("toc: unused bytes after it are ignored, a first track after sector 0 is kept", CdDriveData.ParseToc(withSpare) is { LeadOutLba: 5000, Tracks: [{ StartLba: 33 }] });
        var enhanced = CdDriveData.ParseToc(TocBytes(1, 3, (1, 0, 0), (2, 0, 20000), (3, 4, 51400), (0xAA, 4, 70000)));
        t.True("toc: an enhanced CD", enhanced is { IsEnhanced: true, AudioLeadOutLba: 40000 } && !enhanced.Tracks[2].IsAudio && enhanced.LengthSectors(2) == 20000);
        var mixed = CdDriveData.ParseToc(TocBytes(1, 2, (1, 4, 0), (2, 0, 20000), (0xAA, 0, 30000)));
        t.True("toc: a data track first (mixed mode)", !mixed.IsEnhanced && mixed.FirstAudio!.Number == 2);

        var good = TocBytes(1, 2, (1, 0, 0), (2, 0, 500), (0xAA, 0, 1000));
        var longHeader = good.ToArray();
        longHeader[1] = 200;
        foreach (var (name, bytes) in new (string, byte[])[]
                 {
                     ("nothing", []),
                     ("a cut-off header", [0, 10, 1]),
                     ("cut off in the tracks", good[..^3]),
                     ("longer than what came", longHeader),
                     ("only a header", [0, 2, 1, 1]),
                     ("no lead-out", TocBytes(1, 2, (1, 0, 0), (2, 0, 500))),
                     ("only a lead-out", TocBytes(1, 1, (0xAA, 0, 500))),
                     ("a missing track", TocBytes(1, 3, (1, 0, 0), (3, 0, 500), (0xAA, 0, 1000))),
                     ("fewer tracks than it says", TocBytes(1, 3, (1, 0, 0), (2, 0, 500), (0xAA, 0, 1000))),
                     ("track number 0", TocBytes(0, 1, (0, 0, 0), (1, 0, 500), (0xAA, 0, 1000))),
                     ("starts that go back", TocBytes(1, 2, (1, 0, 500), (2, 0, 400), (0xAA, 0, 1000))),
                     ("a lead-out before the last track", TocBytes(1, 2, (1, 0, 0), (2, 0, 500), (0xAA, 0, 500))),
                     ("a negative start", TocBytes(1, 1, (1, 0, -150), (0xAA, 0, 1000))),
                     ("a data track too close for a second session", TocBytes(1, 2, (1, 0, 0), (2, 4, 5000), (0xAA, 4, 9000))),
                 })
        {
            var refused = false;
            try { CdDriveData.ParseToc(bytes); }
            catch (FormatException) { refused = true; }
            t.True($"toc: {name} is refused", refused);
        }
    }

    private static void Inquiry(Check t)
    {
        var b = new byte[36];
        b[0] = 5;   // a CD/DVD drive
        Encoding.ASCII.GetBytes("HL-DT-STDVDRAM GP65NB60 RF00").CopyTo(b, 8);
        t.Equal("inquiry: vendor, model and revision", new DriveIdentity("HL-DT-ST", "DVDRAM GP65NB60", "RF00"), CdDriveData.ParseInquiry(b));
        var odd = b.ToArray();
        (odd[20], odd[33]) = (0, 0xFF);
        t.True("inquiry: bytes that aren't plain text become spaces", CdDriveData.ParseInquiry(odd) is { } o && o.Key.All(c => c is >= ' ' and < (char)127));
        t.Equal("inquiry: an empty answer = an unknown drive", DriveIdentity.Unknown, CdDriveData.ParseInquiry(new byte[36]));
        t.Equal("inquiry: a short answer = an unknown drive", DriveIdentity.Unknown, CdDriveData.ParseInquiry(b.AsSpan(0, 20)));
    }

    private static void Errors(Check t)
    {
        foreach (var (kind, codes) in new[]
                 {
                     (CdReadErrorKind.SectorError, new[] { 23, 27, 121, 483, 1117, 87, 99999 }),
                     (CdReadErrorKind.NoDisc, new[] { 21, 34, 1006, 1110, 1112, 1785 }),
                     (CdReadErrorKind.DriveGone, new[] { 2, 3, 5, 6, 15, 20, 22, 55, 433, 1167, 1617 }),
                 })
            foreach (var code in codes)
                t.Equal($"Windows error {code}", kind, CdDriveData.KindOf(code));

        static bool Refused(int lba, int count, int bytes)
        {
            try { CdDriveData.CheckRead(lba, count, bytes); return false; }
            catch (ArgumentException) { return true; }
        }
        t.True("reads: 1 to 26 sectors into a buffer that holds them", !Refused(0, 1, 2352) && !Refused(1000, 26, 26 * 2352) && !Refused(5, 2, 3 * 2352));
        t.True("reads: anything else is refused before Windows is asked", Refused(0, 0, 2352) && Refused(0, 27, 27 * 2352) && Refused(0, 2, 2 * 2352 - 1) && Refused(-1, 1, 2352));
    }

    private static void Command(Check t)
    {
        foreach (var argument in new[] { null, "", "nonsense", @"D:\folder" })
        {
            var output = new StringWriter();
            t.True($"--cd-toc \"{argument}\": refused with how to use it", CdCommands.Toc(argument, output) == 1 && output.ToString().Contains("--cd-toc"), output.ToString());
        }
        var printed = new StringWriter();
        CdCommands.Print(CdDriveData.ParseToc(TocBytes(1, 6, (1, 0, 0), (2, 0, 15213), (3, 0, 32164), (4, 0, 46442), (5, 0, 63264), (6, 0, 80339), (0xAA, 0, 95312))), printed);
        t.True("--cd-toc: prints the tracks and the disc ids (MusicBrainz's worked example)",
            printed.ToString().Contains("49HHV7Eb8UKF3aQiNmu1GR8vKTY-") && printed.ToString().Contains("6 tracks"), printed.ToString());
        var data = new StringWriter();
        CdCommands.Print(CdDriveData.ParseToc(TocBytes(1, 1, (1, 4, 0), (0xAA, 4, 5000))), data);
        t.True("--cd-toc: a data disc has no ids", data.ToString().Contains("no audio"), data.ToString());

        var denied = new StringWriter();
        CdCommands.Toc("D:", denied, _ => throw new CdReadException(-1, "The CD drive D: couldn't be opened (Windows error 5)", CdReadErrorKind.DriveGone));
        t.True("--cd-toc: a drive that can't be opened says why, not \"isn't connected\"", denied.ToString().Trim() == "The CD drive D: couldn't be opened (Windows error 5)", denied.ToString());
        var empty = new EmptyDrive();
        var noDisc = new StringWriter();
        CdCommands.Toc("D:", noDisc, _ => empty);
        t.True("--cd-toc: an open drive without a disc says so, and is closed", noDisc.ToString().Contains("There isn't a CD in the drive") && empty.Closed, noDisc.ToString());

        foreach (var (text, expected) in new[] { (null, "CD-Text: none"), (CdTextTests.Text("Album", "Band", ("One", "Guest")), "CD-Text: Album / Band") })
        {
            var named = new StringWriter();
            CdCommands.Toc("D:", named, _ => new CdRipperTests.DiscDrive(new CdTests.OffsetDisc([600]), 0) { Text = text });
            t.True($"--cd-toc: {expected}", named.ToString().Contains(expected) && (text is null || named.ToString().Contains("One / Guest")), named.ToString());
        }
    }

    private sealed class EmptyDrive : ICdDrive, IDisposable
    {
        public bool Closed;
        public DriveIdentity Identity => DriveIdentity.Unknown;
        public CdToc ReadToc() => throw new CdReadException(-1, "not ready", CdReadErrorKind.NoDisc);
        public CdText? ReadCdText() => null;
        public void ReadSectors(int lba, int count, Span<byte> into) => throw new NotSupportedException();
        public void Eject() { }
        public void Dispose() => Closed = true;
    }
}
