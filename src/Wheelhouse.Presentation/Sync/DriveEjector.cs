using System.Text.RegularExpressions;

namespace Wheelhouse.Presentation.Sync;

/// <summary>One opened volume. Each step returns 0 when it worked, or the Windows error number.</summary>
public interface IEjectVolume : IDisposable
{
    int Flush();
    int Lock();
    int Dismount();
    int AllowRemoval();
    int Eject();
}

/// <summary>
/// The order of steps that ejects a drive the way Windows' "Eject" does for a USB disk, and the plain messages when
/// a step fails. The Windows calls themselves live behind <see cref="IEjectVolume"/> (the App's DriveEject).
/// </summary>
public sealed partial class DriveEjector
{
    public const string NotADrive = "That isn't a drive Wheelhouse can eject.";
    public const string InUse = "Something is still using the iPod (a File Explorer window or another app). Close it and press Eject again.";

    private const int LockTries = 10;
    private static readonly TimeSpan LockPause = TimeSpan.FromMilliseconds(250);

    private readonly Func<string, (IEjectVolume? Volume, int Error)> _open;
    private readonly Action<TimeSpan> _sleep;
    private readonly char _systemDrive;
    private readonly Func<IEnumerable<string>>? _protectedPaths;

    public const string HoldsYourFiles = "Wheelhouse can't eject this drive because your music library or Wheelhouse's own files are on it.";

    /// <summary>Drive letters of the folders that must never be ejected from under the app (data folder, music folders).</summary>
    private bool HoldsProtectedFolder(char drive)
    {
        if (_protectedPaths is null) return false;
        try
        {
            return _protectedPaths().Any(p => p is { Length: >= 2 } && p[1] == ':' && char.ToUpperInvariant(p[0]) == drive);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { return false; }
    }

    /// <param name="open">Opens the volume at a path like <c>\\.\E:</c>; gives the volume, or the Windows error number.</param>
    /// <param name="sleep">Pauses between lock tries (tests pass a recorder).</param>
    /// <param name="systemDrive">The drive Windows runs from, which is never ejected (default: from the system folder).</param>
    public DriveEjector(Func<string, (IEjectVolume? Volume, int Error)> open, Action<TimeSpan>? sleep = null, string? systemDrive = null,
        Func<IEnumerable<string>>? protectedPaths = null)
    {
        _protectedPaths = protectedPaths;
        _open = open;
        _sleep = sleep ?? Thread.Sleep;
        var system = systemDrive ?? Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        _systemDrive = char.ToUpperInvariant(system.Length > 0 ? system[0] : 'C');
    }

    public static string Failed(int error) =>
        $"Windows wouldn't eject the iPod (error {error}). Close any windows showing its files and try again.";

    [GeneratedRegex(@"^[A-Za-z]:\\?$")]
    private static partial Regex DriveRoot();

    /// <summary>Ejects the drive at <paramref name="root"/> ("E:\"). Null = done; otherwise a plain message.</summary>
    public string? Eject(string root)
    {
        if (!DriveRoot().IsMatch(root ?? "") || char.ToUpperInvariant(root![0]) == _systemDrive) return NotADrive;
        if (HoldsProtectedFolder(char.ToUpperInvariant(root[0]))) return HoldsYourFiles;
        var (volume, openError) = _open($@"\\.\{char.ToUpperInvariant(root[0])}:");
        if (volume is null) return Failed(openError);
        using (volume)
        {
            var error = volume.Flush();
            if (error != 0) return Failed(error);

            // Something may hold the drive for a moment (a File Explorer window, a virus scanner): try a few times.
            for (var attempt = 1; ; attempt++)
            {
                error = volume.Lock();
                if (error == 0) break;
                if (attempt >= LockTries) return InUse;
                _sleep(LockPause);
            }

            if ((error = volume.Dismount()) != 0) return Failed(error);
            if ((error = volume.AllowRemoval()) != 0) return Failed(error);
            if ((error = volume.Eject()) != 0) return Failed(error);
        }
        return null;
    }
}
