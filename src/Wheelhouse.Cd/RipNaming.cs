using System.Text;
using Wheelhouse.Core.Conversion;

namespace Wheelhouse.Cd;

/// <summary>What a ripped song's file is named after. <paramref name="Compilation"/> puts it under "Compilations" (in
/// one folder per album: "Various Artists - Album"). <paramref name="Year"/> 0 = not known.</summary>
public sealed record RipTrackInfo(string AlbumArtist, string Album, string Title, int TrackNumber, int DiscNumber = 1, int DiscCount = 1,
    bool Compilation = false, int Year = 0);

/// <summary>The folders that imported songs go in, inside the import folder.</summary>
public enum RipFolderLayout
{
    /// <summary>Artist\Album (the default).</summary>
    ArtistAlbum,
    /// <summary>One folder, "Artist - Album".</summary>
    ArtistDashAlbum,
    /// <summary>Artist\Year - Album; just the album when the year isn't known.</summary>
    ArtistYearAlbum,
    /// <summary>Only the album: albums with the same name share a folder (existing files are never overwritten without asking).</summary>
    Album,
}

/// <summary>
/// File and folder names for ripped songs: <c>root\Album Artist\Album\01 Title.ext</c> ("Compilations" for
/// various-artist albums, <c>1-01 Title</c> on multi-disc sets), or other folders (<see cref="RipFolderLayout"/>).
/// Characters Windows forbids become "_", trailing dots and spaces go, reserved names (CON, NUL, COM1…) get a "_"
/// added, empty names become "Unknown Artist" / "Unknown Album" / "Track 01", and the parts are shortened so the whole
/// path stays within <see cref="MaxPath"/>, the folders the same for every song of an album.
/// </summary>
public static class RipNaming
{
    public const int MaxPath = 240;

    /// <summary>What the album's folders leave for the file name: "10-01 ", a title of 29 characters and ".flac".</summary>
    private const int FileRoom = 40;
    /// <summary>… and at the very least: "10-01 ", two characters and ".flac".</summary>
    private const int SmallestFileRoom = 13;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <exception cref="PathTooLongException">The root folder leaves no room for a name.</exception>
    public static string PathFor(string root, RipTrackInfo info, RipFormat format, RipFolderLayout layout = RipFolderLayout.ArtistAlbum) =>
        PathFor(root, info, format.Extension, layout);

    /// <summary>The same for a file that keeps its type (<paramref name="extension"/>, with the dot). A song without a track
    /// number is named by its title alone.</summary>
    public static string PathFor(string root, RipTrackInfo info, string extension, RipFolderLayout layout)
    {
        var number = info.TrackNumber.ToString("00");
        var prefix = info.TrackNumber <= 0 ? "" : (info.DiscCount > 1 ? $"{Math.Max(info.DiscNumber, 1)}-{number}" : number) + " ";
        var dir = Path.Combine(root, AlbumFolders(root, info, layout));
        // The title gets all the room that is left.
        var room = RoomIn(dir) - prefix.Length - extension.Length;
        if (room < 1)
            throw new PathTooLongException($"The folder \"{root}\" is too deep to save songs in (paths must stay within {MaxPath} characters).");
        var title = Clean(info.Title, info.TrackNumber > 0 ? "Track " + number : "Unknown Title", room);
        return Path.Combine(dir, prefix + (prefix.Length > 0 ? title : Folder(title)) + extension);
    }

    /// <summary>The characters left for what comes inside a folder.</summary>
    private static int RoomIn(string folder) => MaxPath - (Path.Combine(folder, "x").Length - 1);

    /// <summary>
    /// The album's folder(s) inside the root. They depend only on the root, the layout and the album, never on the song or
    /// the format, so that an album's songs always share one folder. The names are shortened (by one cap for all) only as
    /// far as needed to leave <see cref="FileRoom"/> for the file name; in a very deep root that is half of what is left,
    /// and at the end each name keeps one character.
    /// </summary>
    private static string AlbumFolders(string root, RipTrackInfo info, RipFolderLayout layout)
    {
        var room = RoomIn(root);
        var forFile = Math.Clamp(room / 2, SmallestFileRoom, FileRoom);
        for (var cap = MaxPath; cap > 1; cap--)
        {
            var folders = Folders(info, layout, cap);
            if (folders.Length + 1 + forFile <= room) return folders;
        }
        return Folders(info, layout, 1);
    }

    /// <summary>The song's folder(s) inside the root, with each name in them at most <paramref name="cap"/> characters.</summary>
    private static string Folders(RipTrackInfo info, RipFolderLayout layout, int cap)
    {
        var album = Clean(info.Album, "Unknown Album", cap);
        string Artist(string compilation, bool inside = false) => Clean(info.Compilation ? compilation : info.AlbumArtist, "Unknown Artist", cap, inside);
        return layout switch
        {
            RipFolderLayout.Album => Folder(album),
            RipFolderLayout.ArtistDashAlbum => Folder($"{Artist("Various Artists", inside: true)} - {album}"),
            RipFolderLayout.ArtistYearAlbum when info.Year > 0 => Path.Combine(Folder(Artist("Compilations")), $"{info.Year} - {album}"),
            _ => Path.Combine(Folder(Artist("Compilations")), Folder(album)),
        };
    }

    /// <summary><see cref="PathFor"/> without the root folder in front ("Artist\Album\01 Title.ext"), or null when the root
    /// is too deep. With an empty root nothing is shortened for it.</summary>
    public static string? PathInside(string root, RipTrackInfo info, RipFormat format, RipFolderLayout layout) =>
        PathInside(root, info, format.Extension, layout);

    public static string? PathInside(string root, RipTrackInfo info, string extension, RipFolderLayout layout)
    {
        try { return PathFor(root, info, extension, layout)[root.Length..].TrimStart('\\', '/'); }
        catch (PathTooLongException) { return null; }
    }

    /// <summary>The path itself if nothing is there, else the first free "name (2).ext", "name (3).ext"… (the name is
    /// shortened if needed to stay within <see cref="MaxPath"/>). Nothing is overwritten.</summary>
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
            var room = RoomIn(dir) - suffix.Length - ext.Length;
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
    /// <param name="inside">More follows in the same file or folder name, so dots at the end may stay ("Dinosaur Jr. - Bug").</param>
    internal static string Clean(string? text, string fallback, int cap, bool inside = false)
    {
        var b = new StringBuilder(text?.Length ?? 0);
        foreach (var ch in text ?? "")
            b.Append(ch < 32 || ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : ch);
        var s = b.ToString().Trim(' ');
        if (TrimEnd(s).Length == 0) s = fallback;
        else if (!inside) s = TrimEnd(s);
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
