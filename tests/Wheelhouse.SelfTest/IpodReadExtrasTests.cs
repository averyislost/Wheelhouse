using System.Security.Cryptography;
using System.Text;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.SelfTest;

/// <summary>The lyrics flag the reader exposes, the Mac-time → Unix conversion, and how an iPod is identified.</summary>
public static class IpodReadExtrasTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod read extras:");

        var plain = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        var lyrics = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.update-lyrics-flag.itdb")));
        t.True("no song in mm-style has lyrics", plain.Tracks.All(x => !x.HasLyrics));
        t.Equal("the lyrics fixture has exactly one song with lyrics", 1, lyrics.Tracks.Count(x => x.HasLyrics));
        var withPlays = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.add-with-plays.itdb")));
        t.Equal("the plays fixture has one song with lyrics", 1, withPlays.Tracks.Count(x => x.HasLyrics));

        // Mac time → Unix is the inverse of ITunesDbDocument.UnixToMac.
        TimeZoneInfo? ny = null;
        foreach (var id in new[] { "America/New_York", "Eastern Standard Time" })
        {
            try { ny = TimeZoneInfo.FindSystemTimeZoneById(id); break; } catch (TimeZoneNotFoundException) { }
        }
        t.True("the New York time zone is available", ny is not null);
        static long U(int y, int mo, int d, int h, int mi) => new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var instants = new long[]
        {
            86400,                   // 1970-01-02
            978307200,               // 2001-01-01
            U(2026, 3, 8, 6, 30),    // 01:30 EST, just before the spring jump
            U(2026, 3, 8, 7, 30),    // 03:30 EDT, just after it
            U(2026, 11, 1, 5, 30),   // 01:30 EDT (first pass of the repeated hour)
            U(2026, 11, 1, 6, 30),   // 01:30 EST (second pass)
            U(2038, 1, 19, 3, 14),
        };
        t.Equal("Mac time 0 is Unix 0", 0L, MacTime.ToUnix(0, ny, TimeSpan.Zero));
        foreach (var (label, zone, fallback) in new (string, TimeZoneInfo?, TimeSpan)[]
        {
            ("no zone, UTC", null, TimeSpan.Zero), ("no zone, -5 h", null, TimeSpan.FromHours(-5)), ("New York", ny, TimeSpan.Zero),
        })
        {
            t.Equal($"{label}: 0 stays 0 both ways", 0u, ITunesDbDocument.UnixToMac(0, zone, fallback));
            var raws = instants.Select(i => ITunesDbDocument.UnixToMac(i, zone, fallback)).ToArray();
            t.True($"{label}: every raw value converts back to a raw value that stores the same",
                raws.All(r => ITunesDbDocument.UnixToMac(MacTime.ToUnix(r, zone, fallback), zone, fallback) == r));
            // The repeated hour has two instants for one raw value; every other instant comes back exactly.
            var ambiguous = zone is not null ? new[] { instants[5] } : [];
            t.True($"{label}: instants convert back exactly (except the second pass of a repeated hour)",
                instants.Where(i => !ambiguous.Contains(i)).All(i => MacTime.ToUnix(ITunesDbDocument.UnixToMac(i, zone, fallback), zone, fallback) == i));
        }
        var nyZone = ny!;
        t.Equal("a repeated hour reads as the earlier instant", U(2026, 11, 1, 5, 30),
            MacTime.ToUnix(ITunesDbDocument.UnixToMac(U(2026, 11, 1, 6, 30), nyZone, TimeSpan.Zero), nyZone, TimeSpan.Zero));
        var skipped = MacTime.FromDateTime(new DateTime(2026, 3, 8, 2, 30, 0));
        t.Equal("a skipped hour uses the offset from before the jump", U(2026, 3, 8, 7, 30), MacTime.ToUnix(skipped, nyZone, TimeSpan.Zero));

        var header = ITunesDbDocument.Load(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        t.Equal("a header offset of zero reads as zero", TimeSpan.Zero, header.HeaderTimeZoneOffset);
        foreach (var (seconds, expected) in new[] { (-18000, TimeSpan.FromHours(-5)), (19800, TimeSpan.FromHours(5.5)), (90000, TimeSpan.Zero) })
        {
            var edited = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(edited.AsSpan(0x6C), seconds);
            t.Equal($"a header offset of {seconds} s reads as {expected} (implausible values count as UTC)", expected,
                ITunesDbDocument.Load(edited).HeaderTimeZoneOffset);
        }

        // iPod identity.
        t.Equal("a GUID names the iPod", "guid:000a27001234abcd", IpodIdentity.For("000A27001234ABCD", "1A2B3C4D"));
        t.Equal("a GUID in any case is the same iPod", IpodIdentity.For("000a27001234abcd", null), IpodIdentity.For("000A27001234ABCD", null));
        t.Equal("without a GUID the volume serial names the iPod", "volume:1A2B3C4D", IpodIdentity.For(null, "1A2B3C4D"));
        t.Equal("a blank GUID falls back to the serial", "volume:1A2B3C4D", IpodIdentity.For("  ", "1A2B3C4D"));
        string? refusal = null;
        try { IpodIdentity.For(null, ""); } catch (InvalidOperationException e) { refusal = e.Message; }
        t.Equal("no GUID and no serial is refused plainly",
            "Wheelhouse can't tell which iPod this is (no FireWire GUID or volume serial). Nothing was changed.", refusal);
        var key = IpodIdentity.FileKey("guid:000a27001234abcd");
        t.True("the file key is 64 lowercase hex characters", key.Length == 64 && key.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'));
        t.Equal("the file key is stable", key, IpodIdentity.FileKey("guid:000a27001234abcd"));
        t.Equal("the file key is the SHA-256 the writer lock always used",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("guid:000a27001234abcd"))).ToLowerInvariant(), key);
        if (OperatingSystem.IsWindows())
        {
            var serial = IpodIdentity.VolumeSerial(@"C:\");
            t.True("the system drive has a volume serial (8 hex digits)",
                serial is { Length: 8 } && serial.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'));
        }
    }
}
