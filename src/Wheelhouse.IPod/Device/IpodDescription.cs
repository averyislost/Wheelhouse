// Ported from iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod) src/storage/scsi_vpd.py
// (collect_scsi_vpd, _planned_payload_pages), src/storage/platform/windows.py (_scsi_inquiry) and the page plan
// _IPOD_SYSINFO_VPD_PLAN in src/iOpenPod/app/services/device_coordinator.py at a03fa8d44f1d90c7281723aa54321c08608937fe.
using System.Text;

namespace Wheelhouse.IPod.Device;

/// <summary>Sends one EVPD INQUIRY for a page and returns the whole answer (4-byte header + payload), or null.</summary>
public interface IScsiInquiry
{
    byte[]? Inquire(byte page);
}

/// <summary>The iPod's own description (its SysInfoExtended plist, as bytes) for an iPod root, or null.</summary>
public interface IIpodDescriptionSource
{
    byte[]? Read(string ipodRoot);
}

/// <summary>
/// How an iPod's description is read: INQUIRY page 0xC0 lists the pages that hold it (0xC2–0xFF); each page's payload
/// is a piece of the plist. Read-only: the only request ever built is INQUIRY (<see cref="InquiryCdb"/>).
/// </summary>
public static class IpodDescription
{
    public const byte IndexPage = 0xC0;
    public const byte FirstDataPage = 0xC2;
    public const byte LastDataPage = 0xFF;
    public const int AllocationLength = 255;
    public const int MaxBytes = 1024 * 1024;

    /// <summary>The 6-byte command: INQUIRY (0x12), EVPD = 1, the page, 255 bytes. The only command Wheelhouse sends.</summary>
    public static byte[] InquiryCdb(byte page) => [0x12, 0x01, page, 0x00, AllocationLength, 0x00];

    /// <summary>Reading stops after this many failed pages in a row (a device that times out isn't asked 62 times).</summary>
    public const int MaxFailedPagesInARow = 3;
    /// <summary>The whole read gives up after about this long (each page may take up to the device's own timeout).</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The description, or null when 0xC0 doesn't answer, nothing looks like a plist, it passes maxBytes, or the read
    /// takes longer than <see cref="Deadline"/>. A failed page is skipped; after <see cref="MaxFailedPagesInARow"/>
    /// failures in a row the read stops and keeps what it has.
    /// </summary>
    /// <param name="elapsed">Time since the read started; tests pass a fake clock. Null = a real stopwatch.</param>
    public static byte[]? Collect(IScsiInquiry inquiry, int maxBytes = MaxBytes, Func<TimeSpan>? elapsed = null)
    {
        if (elapsed is null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            elapsed = () => watch.Elapsed;
        }
        var index = Payload(inquiry.Inquire(IndexPage));
        if (index is null) return null;
        var pages = index.Where(p => p is >= FirstDataPage and <= LastDataPage).Distinct().ToList();
        if (pages.Count == 0)   // iOpenPod: scan_range_when_index_empty
            pages = Enumerable.Range(FirstDataPage, LastDataPage - FirstDataPage + 1).Select(p => (byte)p).ToList();

        var joined = new List<byte>();
        var failedInARow = 0;
        foreach (var page in pages)
        {
            if (elapsed() > Deadline) return null;
            if (Payload(inquiry.Inquire(page)) is not { Length: > 0 } payload)
            {
                // May cut the description short on purpose (a slow device isn't asked 62 times); the files still decide then.
                if (++failedInARow >= MaxFailedPagesInARow) break;
                continue;
            }
            failedInARow = 0;
            joined.AddRange(payload);
            if (joined.Count > maxBytes) return null;
        }
        if (elapsed() > Deadline) return null;
        var end = joined.Count;
        while (end > 0 && joined[end - 1] == 0) end--;
        var bytes = joined.GetRange(0, end).ToArray();
        return Encoding.UTF8.GetString(bytes).Contains("<plist", StringComparison.Ordinal) ? bytes : null;
    }

    /// <summary>The payload after the 4-byte header (its length is bytes 2–3, big-endian, capped to what came back).</summary>
    private static byte[]? Payload(byte[]? answer)
    {
        if (answer is null || answer.Length < 4) return null;
        var length = Math.Min((answer[2] << 8) | answer[3], answer.Length - 4);
        return answer[4..(4 + length)];
    }
}
