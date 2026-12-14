using System.Text;
using Wheelhouse.Core.Conversion;

namespace Wheelhouse.Cd;

/// <summary>What a ripped song's file is named after. <paramref name="Compilation"/> puts it under "Compilations".</summary>
public sealed record RipTrackInfo(string AlbumArtist, string Album, string Title, int TrackNumber, int DiscNumber = 1, int DiscCount = 1,
    bool Compilation = false);

/// <summary>
/// File and folder names for ripped songs: <c>root\Album Artist\Album\01 Title.ext</c> ("Compilations" for
/// various-artist albums, <c>1-01 Title</c> on multi-disc sets). Characters Windows forbids become "_", trailing dots
/// and spaces go, reserved names (CON, NUL, COM1…) get a "_" added, empty names become "Unknown Artist" /
/// "Unknown Album" / "Track 01", and the parts are shortened so the whole path stays within <see cref="MaxPath"/>.
/// </summary>
public static class RipNaming
{
    public const int MaxPath = 240;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <exception cref="PathTooLongException">The root folder leaves no room for a name.</exception>
    public static string PathFor(string root, RipTrackInfo info, RipFormat format)
    {
        var number = info.TrackNumber.ToString("00");
        var prefix = (info.DiscCount > 1 ? $"{Math.Max(info.DiscNumber, 1)}-{number}" : number) + " ";
        var artist = info.Compilation ? "Compilations" : info.AlbumArtist;
        var artistFallback = "Unknown Artist";
        var albumFallback = "Unknown Album";
        var titleFallback = "Track " + number;

        // The longest cap on each part's length that keeps the whole path within MaxPath.
        var longest = Math.Max(Math.Max(Clean(artist, artistFallback, int.MaxValue).Length, Clean(info.Album, albumFallback, int.MaxValue).Length),
            Clean(info.Title, titleFallback, int.MaxValue).Length);
        for (var cap = longest; cap >= 1; cap--)
        {
            var path = Path.Combine(root,
                Folder(Clean(artist, artistFallback, cap)),
                Folder(Clean(info.Album, albumFallback, cap)),
                prefix + Clean(info.Title, titleFallback, cap) + format.Extension);
            if (path.Length <= MaxPath) return path;
        }
        throw new PathTooLongException($"The folder \"{root}\" is too deep to save songs in (paths must stay within {MaxPath} characters).");
    }

    /// <summary>The path itself if nothing is there, else the first free "name (2).ext", "name (3).ext"… (the name is
    /// shortened if needed to stay within <see cref="MaxPath"/>). An existing file is never overwritten.</summary>
    /// <exception cref="PathTooLongException">There is no room for a free name within <see cref="MaxPath"/>.</exception>
    public static string MakeUnique(string path, Func<string, bool> exists)
    {
        if (!exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var n = 2; n < 10000; n++)
        {
            var suffix = $" ({n})";
            var room = MaxPath - (Path.Combine(dir, "x").Length - 1) - suffix.Length - ext.Length;
            var s = stem.Length > room ? TrimEnd(Cut(stem, Math.Max(room, 0))) : stem;
            if (s.Length == 0)
                throw new PathTooLongException($"The folder \"{dir}\" is too deep for another copy of \"{stem}{ext}\" (paths must stay within {MaxPath} characters).");
            var candidate = Path.Combine(dir, s + suffix + ext);
            if (candidate.Length > MaxPath)
                throw new PathTooLongException($"No free name for \"{path}\" within {MaxPath} characters.");
            if (!exists(candidate)) return candidate;
        }
        throw new IOException($"Couldn't find a free name for \"{path}\".");
    }

    /// <summary>Forbidden characters → "_", trimmed, at most <paramref name="cap"/> characters, fallback when empty.</summary>
    internal static string Clean(string? text, string fallback, int cap)
    {
        var b = new StringBuilder(text?.Length ?? 0);
        foreach (var ch in text ?? "")
            b.Append(ch < 32 || ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : ch);
        var s = TrimEnd(b.ToString().TrimStart(' '));
        if (s.Length == 0) s = fallback;
        if (s.Length > cap) s = TrimEnd(Cut(s, cap));
        return s.Length == 0 ? "_" : s;
    }

    /// <summary>A folder name Windows accepts: a reserved device name (also with an extension, "COM1.txt") gets "_".</summary>
    private static string Folder(string name)
    {
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        return Reserved.Contains(stem) ? (dot < 0 ? stem + "_" : stem + "_" + name[dot..]) : name;
    }

    private static string TrimEnd(string s) => s.TrimEnd('.', ' ');

    /// <summary>The first <paramref name="length"/> characters, without splitting a surrogate pair.</summary>
    private static string Cut(string s, int length)
    {
        if (s.Length <= length) return s;
        if (length > 0 && char.IsHighSurrogate(s[length - 1])) length--;
        return s[..length];
    }
}
