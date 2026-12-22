using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>Where an iPod keeps its song list and the plays made on it: the names differ between models.</summary>
public static class IpodSongList
{
    public const string Folder = "iPod_Control/iTunes";
    public const string Plain = Folder + "/iTunesDB";
    /// <summary>The iPod nano 5th to 7th generation's. Their iTunesDB is there too, but empty.</summary>
    public const string Packed = Folder + "/iTunesCDB";

    private static bool HasContent(string root, string relative) =>
        new FileInfo(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))) is { Exists: true, Length: > 0 };

    /// <summary>The song list to read: the packed one only when there's nothing in the plain one.</summary>
    public static string Locate(string ipodRoot) => !HasContent(ipodRoot, Plain) && HasContent(ipodRoot, Packed) ? Packed : Plain;

    public static string PathOn(string ipodRoot) => Path.Combine(ipodRoot, Locate(ipodRoot).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The file with the plays made on the iPod since its last sync, or null.</summary>
    public static (string Name, byte[] Data)? ReadPlays(string itunesFolder)
    {
        foreach (var name in new[] { PlayCountsFile.FileName, PlayCountsPlist.FileName })
            if (Path.Combine(itunesFolder, name) is var path && File.Exists(path)) return (name, File.ReadAllBytes(path));
        return null;
    }
}
