namespace Wheelhouse.Cd;

/// <summary>Which drive this is: vendor, model and firmware revision from SCSI INQUIRY. The serial number is never
/// read or stored. <see cref="Key"/> names the drive in saved settings (its read offset).</summary>
public sealed record DriveIdentity(string Vendor, string Model, string Revision)
{
    public string Key => $"{Vendor.Trim()}|{Model.Trim()}|{Revision.Trim()}";

    /// <summary>A drive that wouldn't say what it is. Every such drive has the same <see cref="Key"/>, so nothing may be
    /// saved or looked up under it: another drive's read offset would be used.</summary>
    public static DriveIdentity Unknown { get; } = new("", "", "");
}

/// <summary>A CD drive with a disc in it. The tests use a fake; <c>WindowsCdDrive</c> is the real one.</summary>
public interface ICdDrive
{
    DriveIdentity Identity { get; }

    CdToc ReadToc();

    /// <summary>The names on the disc itself (CD-Text), or null: most discs have none, and not every drive can read them.
    /// Never throws for the disc or the drive; <see cref="ReadToc"/> tells whether they are there.</summary>
    CdText? ReadCdText();

    /// <summary>Reads <paramref name="count"/> raw audio sectors (2352 bytes each, at most 26 per call) starting at
    /// <paramref name="lba"/> into <paramref name="into"/>. Throws <see cref="CdReadException"/> if the drive can't.</summary>
    void ReadSectors(int lba, int count, Span<byte> into);

    void Eject();

    /// <summary>Asks the drive to read at about <paramref name="times"/> × playing speed, which is quieter; null = full speed
    /// again. False = it refused (or can't be asked) and runs at its own speed. Never throws for the disc or the drive, and
    /// writes nothing to the disc.</summary>
    bool TrySetSpeed(int? times) => false;
}

/// <summary>Why a read failed.</summary>
public enum CdReadErrorKind
{
    /// <summary>These sectors couldn't be read (a scratch, a bad burn): the reader retries, then fills them with silence.</summary>
    SectorError,
    /// <summary>The disc was taken out (or the tray opened): reading stops.</summary>
    NoDisc,
    /// <summary>The drive itself went away (unplugged): reading stops.</summary>
    DriveGone,
}

/// <summary>The drive couldn't read a sector (<see cref="CdReadErrorKind.SectorError"/>), or the disc or drive is gone.</summary>
public class CdReadException : IOException
{
    /// <summary>The sector, or −1 when it isn't about one (opening the drive, the table of contents, ejecting).</summary>
    public int Lba { get; }
    public CdReadErrorKind Kind { get; }

    public CdReadException(int lba, string message, CdReadErrorKind kind = CdReadErrorKind.SectorError, Exception? inner = null)
        : base(lba < 0 ? message : $"{message} (sector {lba})", inner)
    {
        Lba = lba;
        Kind = kind;
    }
}
