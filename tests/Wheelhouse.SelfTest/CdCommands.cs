using Wheelhouse.Cd;
using Wheelhouse.Cd.Windows;

namespace Wheelhouse.SelfTest;

/// <summary>Hand checks on a real CD drive.</summary>
internal static class CdCommands
{
    /// <summary><c>--cd-toc &lt;X:&gt;</c>: the drive's vendor, model and revision, the CD's tracks and its disc ids. Only
    /// reads; no network, no serial number. Returns the exit code.</summary>
    /// <param name="open">Opens the drive; the checks pass a fake, so that no drive is opened.</param>
    public static int Toc(string? drive, TextWriter output, Func<string?, ICdDrive>? open = null)
    {
        if (open is null)
        {
            if (!OperatingSystem.IsWindows())
            {
                output.WriteLine("--cd-toc only works on Windows.");
                return 1;
            }
            open = WindowsCdDrive.Open;
        }
        ICdDrive? cd = null;
        try
        {
            cd = open(drive);
            var id = cd.Identity;
            output.WriteLine(id == DriveIdentity.Unknown ? "Drive: it didn't say what it is" : $"Drive: {id.Vendor} {id.Model}, revision {id.Revision}");
            Print(cd.ReadToc(), output);
            PrintNames(cd.ReadCdText(), output);
            return 0;
        }
        catch (ArgumentException e)
        {
            output.WriteLine(e.Message);
            output.WriteLine("Use: --cd-toc <CD drive>, for example --cd-toc D:");
        }
        // A drive that can't be opened says why itself: "access denied" isn't "not connected".
        catch (CdReadException e)
        {
            output.WriteLine(cd is not null && e.Kind == CdReadErrorKind.NoDisc ? "There isn't a CD in the drive (or it isn't ready yet)." : e.Message);
        }
        finally { (cd as IDisposable)?.Dispose(); }
        return 1;
    }

    private static void PrintNames(CdText? text, TextWriter output)
    {
        if (text is null)
        {
            output.WriteLine("CD-Text: none (or this drive can't read it)");
            return;
        }
        output.WriteLine($"CD-Text: {text.Album} / {text.Artist}");
        foreach (var (number, track) in text.Tracks.OrderBy(x => x.Key)) output.WriteLine($"  {number,2}  {track.Title} / {track.Artist}");
    }

    internal static void Print(CdToc toc, TextWriter output)
    {
        output.WriteLine($"{toc.Tracks.Count} tracks, lead-out at sector {toc.LeadOutLba}{(toc.IsEnhanced ? " (enhanced CD)" : "")}");
        foreach (var track in toc.Tracks)
        {
            var length = toc.LengthSectors(track.Number);
            output.WriteLine($"  {track.Number,2}  {(track.IsAudio ? "audio" : "data ")}  starts at {track.StartLba,6}  {length,6} sectors  {length / 75 / 60}:{length / 75 % 60:00}");
        }
        if (toc.FirstAudio is null)
        {
            output.WriteLine("This disc has no audio tracks, so it has no disc ids.");
            return;
        }
        var (id1, id2, songs) = DiscIds.AccurateRip(toc);
        output.WriteLine($"MusicBrainz disc id: {DiscIds.MusicBrainz(toc)}");
        output.WriteLine($"CDDB id: {DiscIds.Cddb(toc):x8}");
        output.WriteLine($"AccurateRip: {songs} songs, ids {id1:x8} {id2:x8}");
    }
}
