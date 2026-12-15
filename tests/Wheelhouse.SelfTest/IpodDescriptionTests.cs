// Checks for reading the iPod's own description, ported from iOpenPod (GPL-3.0-or-later,
// https://github.com/TheRealSavi/iOpenPod) src/storage/scsi_vpd.py and src/device_registry/registry.py
// at a03fa8d44f1d90c7281723aa54321c08608937fe. Fake INQUIRY answers and synthetic serials only.
using System.Text;
using Wheelhouse.IPod.Device;

namespace Wheelhouse.SelfTest;

/// <summary>Reading the iPod's own description (fake INQUIRY answers only; never a real drive).</summary>
public static class IpodDescriptionTests
{
    /// <summary>Answers EVPD INQUIRY pages from a dictionary, like an iPod would; records the pages asked for.</summary>
    public sealed class FakeInquiry(Dictionary<byte, byte[]> pages) : IScsiInquiry
    {
        public List<byte> Asked { get; } = [];
        public byte[]? Inquire(byte page)
        {
            Asked.Add(page);
            if (!pages.TryGetValue(page, out var payload)) return null;
            var answer = new byte[4 + payload.Length];
            answer[1] = page;
            answer[2] = (byte)(payload.Length >> 8);
            answer[3] = (byte)payload.Length;
            payload.CopyTo(answer, 4);
            return answer;
        }
    }

    /// <summary>A made-up description split into chunks of at most 200 bytes on pages 0xC2, 0xC3, …; 0xC0 lists them.</summary>
    public static Dictionary<byte, byte[]> Pages(string plist, bool listInIndex = true)
    {
        var bytes = Encoding.UTF8.GetBytes(plist);
        var pages = new Dictionary<byte, byte[]>();
        byte page = 0xC2;
        for (var i = 0; i < bytes.Length; i += 200, page++)
            pages[page] = bytes[i..Math.Min(i + 200, bytes.Length)];
        pages[0xC0] = listInIndex ? [0xC0, .. pages.Keys.Where(p => p != 0xC0).OrderBy(p => p)] : [];
        return pages;
    }

    public static string Plist(string? serial = null, string? modelNumber = null) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\">\n<dict>\n"
        + "<key>FamilyID</key><integer>11</integer>\n"
        + (serial is null ? "" : $"<key>SerialNumber</key><string>{serial}</string>\n")
        + (modelNumber is null ? "" : $"<key>ModelNumStr</key><string>{modelNumber}</string>\n")
        + "<key>Padding</key><string>" + new string('x', 450) + "</string>\n</dict>\n</plist>\n";

    public static void Run(Check t)
    {
        Collect(t);
        Reader(t);
        Evidence(t);
        Identify(t);
        Device(t);
    }

    private static void Collect(Check t)
    {
        t.Equal("description: the request is always INQUIRY with EVPD for that page, 255 bytes", "12-01-C5-00-FF-00",
            BitConverter.ToString(IpodDescription.InquiryCdb(0xC5)));

        var plist = Plist(IpodModelTests.TestSerial("9ZS"));
        var fake = new FakeInquiry(Pages(plist));
        var bytes = IpodDescription.Collect(fake);
        t.Equal("description: pages listed by 0xC0 are joined in order (headers stripped)", plist,
            bytes is null ? null : Encoding.UTF8.GetString(bytes));
        t.True("description: 0xC0 is asked first, then only the listed pages", fake.Asked[0] == 0xC0
            && fake.Asked.Skip(1).SequenceEqual(Pages(plist).Keys.Where(p => p != 0xC0).OrderBy(p => p)));

        var scan = new FakeInquiry(Pages(plist, listInIndex: false));
        t.Equal("description: an empty index means every page 0xC2–0xFF is tried", plist,
            IpodDescription.Collect(scan) is { } s ? Encoding.UTF8.GetString(s) : null);
        var dataPages = Pages(plist).Count - 1;
        t.Equal("description: …stopping after 3 failed pages in a row once the description has ended",
            1 + dataPages + IpodDescription.MaxFailedPagesInARow, scan.Asked.Count);

        var dead = new FakeInquiry(new Dictionary<byte, byte[]> { [0xC0] = [] });   // answers the index, then nothing
        t.True("description: a device that fails every page gives nothing…", IpodDescription.Collect(dead) is null);
        t.Equal("description: …and is asked only 3 pages after 0xC0, not 62", 1 + IpodDescription.MaxFailedPagesInARow, dead.Asked.Count);

        var slow = new FakeInquiry(Pages(plist));
        var now = TimeSpan.Zero;
        var clocked = new ClockedInquiry(slow, () => now += TimeSpan.FromSeconds(6));
        t.True("description: a read that takes longer than 15 s in all gives nothing",
            IpodDescription.Collect(clocked, elapsed: () => now) is null);
        t.Equal("description: …and stops asking once the time is up", 3, slow.Asked.Count);

        var pages = Pages(plist);
        var withGap = new Dictionary<byte, byte[]>(pages) { [0xC0] = [.. pages[0xC0], 0xF0] };   // 0xF0 listed but fails
        t.Equal("description: a page that fails is skipped", plist,
            IpodDescription.Collect(new FakeInquiry(withGap)) is { } g ? Encoding.UTF8.GetString(g) : null);

        var padded = new Dictionary<byte, byte[]>(pages);
        var last = padded.Keys.Where(p => p != 0xC0).Max();
        padded[last] = [.. padded[last], 0, 0, 0];
        t.Equal("description: trailing zero bytes are trimmed", plist,
            IpodDescription.Collect(new FakeInquiry(padded)) is { } z ? Encoding.UTF8.GetString(z) : null);

        t.True("description: no answer to 0xC0 gives nothing", IpodDescription.Collect(new FakeInquiry([])) is null);
        t.True("description: an answer that isn't a description gives nothing",
            IpodDescription.Collect(new FakeInquiry(Pages("hello, not a plist"))) is null);
        t.True("description: a total over the limit gives nothing (counted while reading)",
            IpodDescription.Collect(new BigInquiry(), maxBytes: 1000) is null);
        t.True("description: …while the same answers under the limit are kept",
            IpodDescription.Collect(new BigInquiry()) is not null);
    }

    /// <summary>Passes each request on and moves a fake clock forward.</summary>
    private sealed class ClockedInquiry(IScsiInquiry inner, Action tick) : IScsiInquiry
    {
        public byte[]? Inquire(byte page) { tick(); return inner.Inquire(page); }
    }

    /// <summary>Every page answers 251 bytes: "&lt;plist&gt;" then zero filler; with maxBytes 1000 the limit is hit on page 4.</summary>
    private sealed class BigInquiry : IScsiInquiry
    {
        public byte[]? Inquire(byte page)
        {
            var answer = new byte[255];
            answer[1] = page; answer[3] = 251;
            if (page == 0xC0) { answer[3] = 62; for (var i = 0; i < 62; i++) answer[4 + i] = (byte)(0xC2 + i); return answer[..66]; }
            Encoding.ASCII.GetBytes("<plist>").CopyTo(answer, 4);
            return answer;
        }
    }

    private static void Reader(Check t)
    {
        t.True("finding iPods: a CD drive is never looked at (that would wake it, or disturb an import)", !IpodDevice.MayBeIpod(DriveType.CDRom));
        t.True("finding iPods: … drives that can be an iPod are", IpodDevice.MayBeIpod(DriveType.Removable) && IpodDevice.MayBeIpod(DriveType.Fixed));
        t.Equal("reader: a removable drive root may be asked", "E",
            IpodDescriptionReader.DriveLetterToAsk(@"E:\", DriveType.Removable));
        t.Equal("reader: …also without the backslash", "F", IpodDescriptionReader.DriveLetterToAsk("F:", DriveType.Removable));
        t.True("reader: a fixed drive (C:) is never asked", IpodDescriptionReader.DriveLetterToAsk(@"C:\", DriveType.Fixed) is null);
        t.True("reader: a folder (a backup or a test iPod) is never asked",
            IpodDescriptionReader.DriveLetterToAsk(@"E:\Backups\iPod", DriveType.Removable) is null);
        t.True("reader: a network path is never asked", IpodDescriptionReader.DriveLetterToAsk(@"\\server\share\", DriveType.Network) is null);
        t.True("reader: a temp folder is never asked", new IpodDescriptionReader().Read(Path.GetTempPath()) is null);

        // Fakes only: the drive type and the opener are both made up, so no real drive is looked at.
        var opened = 0;
        var clock = TimeSpan.Zero;
        var failing = new IpodDescriptionReader(_ => { opened++; return new FakeInquiry([]); }, _ => DriveType.Removable, () => clock);
        t.True("reader: a failed read gives nothing", failing.Read(@"Q:\", "guid-a") is null);
        clock += TimeSpan.FromSeconds(30);
        t.True("reader: …and a cached failure isn't asked again for a while", failing.Read(@"Q:\", "guid-a") is null && opened == 1);
        t.True("reader: another iPod (another id) on that drive is asked", failing.Read(@"Q:\", "guid-b") is null && opened == 2);
        clock += TimeSpan.FromSeconds(31);
        t.True("reader: a failure expires after 60 s and the iPod is asked again", failing.Read(@"Q:\", "guid-a") is null && opened == 3);

        // No id: nothing is kept, so two iPods on the same letter each get their own answer.
        var answers = new Queue<string>([IpodModelTests.TestSerial("9ZS"), IpodModelTests.TestSerial("9ZU")]);
        var noId = new IpodDescriptionReader(_ => new FakeInquiry(Pages(Plist(answers.Dequeue()))), _ => DriveType.Removable);
        var firstIpod = noId.Read(@"R:\");
        var secondIpod = noId.Read(@"R:\");
        t.True("reader: with no id each read asks and gets its own answer",
            answers.Count == 0 && firstIpod is not null && secondIpod is not null
            && Encoding.UTF8.GetString(firstIpod).Contains(IpodModelTests.TestSerial("9ZS"))
            && Encoding.UTF8.GetString(secondIpod).Contains(IpodModelTests.TestSerial("9ZU")));

        var asks = 0;
        var answer = Pages(Plist(IpodModelTests.TestSerial("9ZS")));
        var good = new IpodDescriptionReader(_ => { asks++; return new FakeInquiry(answer); }, _ => DriveType.Removable);
        var first = good.Read(@"Q:\", "guid-a");
        t.True("reader: a good answer is kept and given again without asking",
            first is not null && good.Read(@"Q:\", "guid-a") == first && asks == 1);
        t.True("reader: a fixed drive is never opened, even with a fake opener",
            new IpodDescriptionReader(_ => { asks++; return null; }, _ => DriveType.Fixed).Read(@"Q:\") is null && asks == 1);
    }

    private static void Evidence(Check t)
    {
        var serial = IpodModelTests.TestSerial("9ZS");
        var files = Wheelhouse.IPod.Models.IpodEvidence.FromFiles("pszSerialNumber: WXYZ-QQQQQQQQ\n", null, 0x1261);
        var e = files.WithDescription(Encoding.UTF8.GetBytes(Plist(serial, "xC293")));
        t.True("evidence: the iPod's serial is kept as its own value", e.LiveSerials.SequenceEqual([serial]));
        t.True("evidence: the iPod's model number is normalised", e.LiveModelNumbers.SequenceEqual(["MC293"]));
        t.True("evidence: the files' values are unchanged", e.Serial == files.Serial && e.ModelNumber == files.ModelNumber
            && e.AllSerials.SequenceEqual(files.AllSerials) && e.UsbProductId == files.UsbProductId);
        t.True("evidence: the iPod's serial is never printed", !e.ToString().Contains(serial));
        t.True("evidence: no description changes nothing",
            Wheelhouse.IPod.Models.IpodEvidence.FromFiles(null, null, null).WithDescription(null).LiveSerials.Count == 0);
        t.True("evidence: a RAND serial from the iPod is ignored",
            Wheelhouse.IPod.Models.IpodEvidence.FromFiles(null, null, null).WithDescription(Encoding.UTF8.GetBytes(Plist("RAND0000001"))).LiveSerials.Count == 0);
    }

    private static void Identify(Check t)
    {
        static Wheelhouse.IPod.Models.IpodModelResult Id(Wheelhouse.IPod.Models.IpodEvidence e) => Wheelhouse.IPod.Models.IpodIdentifier.Identify(e);
        static Wheelhouse.IPod.Models.IpodEvidence Files(string? sysInfo, int? usb = 0x1261) => Wheelhouse.IPod.Models.IpodEvidence.FromFiles(sysInfo, null, usb);
        static byte[] Desc(string? serial = null, string? model = null) => Encoding.UTF8.GetBytes(Plist(serial, model));
        var K = Wheelhouse.IPod.Models.IpodModelKind.Recognised;

        // averyislost's case (synthetic values): the file serial isn't Apple's format, USB says "a classic", the iPod says MC293.
        var user = Id(Files("pszSerialNumber: WXYZ-QQQQQQQQ\n").WithDescription(Desc(IpodModelTests.TestSerial("9ZS"))));
        t.Equal("identify: the iPod's own serial names the exact model", "MC293", user.Model?.ModelNumber);
        t.Equal("identify: …as Recognised", K, user.Kind);
        t.True("identify: …and says it came from the iPod", user.Sources.Contains("from the iPod"));

        var beatsFile = Id(Files("ModelNumStr: xC297\n").WithDescription(Desc(IpodModelTests.TestSerial("9ZS"))));
        t.Equal("identify: the iPod's answer outranks a different model number in the files", "MC293", beatsFile.Model?.ModelNumber);
        t.Equal("identify: …which is not a conflict", K, beatsFile.Kind);
        t.True("identify: …and the sources say the files disagreed", beatsFile.Sources.Contains("files disagree"));

        var liveConflict = Id(Files(null).WithDescription(Desc(IpodModelTests.TestSerial("9ZS"), "MB903")));
        t.Equal("identify: two answers from the iPod that disagree → Conflicting", Wheelhouse.IPod.Models.IpodModelKind.Conflicting, liveConflict.Kind);

        var nanoVsUsb = Id(Files(null).WithDescription(Desc(null, "MB903")));
        t.Equal("identify: the live USB id still has to agree with the iPod's answer", Wheelhouse.IPod.Models.IpodModelKind.Conflicting, nanoVsUsb.Kind);

        var none = Id(Files("pszSerialNumber: WXYZ-QQQQQQQQ\n").WithDescription(null));
        t.Equal("identify: no answer from the iPod gives today's result (classic family from USB)",
            Wheelhouse.IPod.Models.IpodModelKind.FamilyOnly, none.Kind);

        var same = Id(Files("ModelNumStr: xC293\n").WithDescription(Desc(IpodModelTests.TestSerial("9ZS"))));
        t.True("identify: files that agree with the iPod are listed as sources too",
            same.Kind == K && same.Sources.Contains("model number") && !same.Sources.Contains("disagree"));
    }

    private sealed class FakeSource(byte[]? answer) : IIpodDescriptionSource
    {
        public int Calls { get; private set; }
        public byte[]? Read(string ipodRoot) { Calls++; return answer; }
    }

    private static void Device(Check t)
    {
        var root = Path.Combine(Path.GetTempPath(), "wh-desc-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes"));
            Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Device"));
            File.WriteAllBytes(Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB"), []);
            File.WriteAllText(Path.Combine(root, "iPod_Control", "Device", "SysInfo"), "pszSerialNumber: WXYZ-QQQQQQQQ\n");
            var device = IpodDevice.TryOpen(root)!;
            var source = new FakeSource(Encoding.UTF8.GetBytes(Plist(IpodModelTests.TestSerial("9ZS"))));
            t.Equal("device: IdentifyModel uses the iPod's own description", "MC293", device.IdentifyModel(source).Model?.ModelNumber);
            t.Equal("device: …asking once", 1, source.Calls);
            t.True("device: a source that has no answer falls back to the files",
                device.IdentifyModel(new FakeSource(null)).Model is null);
            t.True("device: the default never asks a temp folder (not a removable drive root)",
                device.IdentifyModel().Sources.Contains("from the iPod") == false);
        }
        finally { Directory.Delete(root, true); }
    }
}
