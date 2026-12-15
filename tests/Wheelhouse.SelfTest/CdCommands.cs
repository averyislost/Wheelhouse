using Wheelhouse.Cd;
using Wheelhouse.Cd.Windows;

namespace Wheelhouse.SelfTest;

/// <summary>Hand checks on a real CD drive.</summary>
internal static class CdCommands
{
    /// <summary><c>--cd-toc &lt;X:&gt;</c>: the drive's vendor, model and revision, the CD's tracks and its disc ids. Only
    /// reads; no network, no serial number. Returns the exit code.</summary>
    public static int Toc(string? drive, TextWriter output)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                output.WriteLine("--cd-toc only works on Windows.");
                return 1;
            }
            using var cd = WindowsCdDrive.Open(drive);
            var id = cd.Identity;
            output.WriteLine(id == DriveIdentity.Unknown ? "Drive: it didn't say what it is" : $"Drive: {id.Vendor} {id.Model}, revision {id.Revision}");
            Print(cd.ReadToc(), output);
            return 0;
        }
        catch (ArgumentException e)
        {
            output.WriteLine(e.Message);
            output.WriteLine("Use: --cd-toc <CD drive>, for example --cd-toc D:");
        }
        catch (CdReadException e)
        {
            output.WriteLine(e.Kind switch
            {
                CdReadErrorKind.NoDisc => "There isn't a CD in the drive (or it isn't ready yet).",
                CdReadErrorKind.DriveGone => "The CD drive isn't connected.",
                _ => e.Message,
            });
        }
        return 1;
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
