using System.Globalization;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Services;

/// <summary>
/// The songs of an audio CD that is played without importing it. Each is a <see cref="Track"/> that is in no library: its
/// id is below 0 (unique while Wheelhouse runs) and its path is <c>cd:D:\#3</c> (drive and song number), never a file.
/// </summary>
public static class CdTracks
{
    private const string Prefix = "cd:";
    private static long _lastId;

    public static long NewId() => Interlocked.Decrement(ref _lastId);

    /// <summary>The id is a CD song's, not one of the library's.</summary>
    public static bool IsCd(long id) => id < 0;

    /// <summary>Both are songs of the CD in the same drive.</summary>
    public static bool SameCd(Track a, Track b) => IsCd(a.Id) && IsCd(b.Id)
        && TryParse(a.Path, out var rootA, out _) && TryParse(b.Path, out var rootB, out _)
        && string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase);

    public static string PathFor(string root, int number) => Prefix + root + "#" + number.ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string path, out string root, out int number)
    {
        (root, number) = ("", 0);
        if (!path.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var mark = path.LastIndexOf('#');
        if (mark <= Prefix.Length || !int.TryParse(path.AsSpan(mark + 1), NumberStyles.None, CultureInfo.InvariantCulture, out number)) return false;
        root = path[Prefix.Length..mark];
        return true;
    }
}
