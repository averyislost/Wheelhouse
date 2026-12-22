namespace Wheelhouse.Core.Tags;

public static class ArtworkExtractor
{
    private static readonly string[] FolderImageNames =
    {
        "cover.jpg", "cover.jpeg", "cover.png", "folder.jpg", "folder.jpeg", "folder.png", "front.jpg", "front.png", "albumart.jpg", "album.jpg",
    };

    /// <summary>A file of this name beside the songs is used as their cover.</summary>
    public static bool IsFolderImage(string fileName) => FolderImageNames.Contains(fileName, StringComparer.OrdinalIgnoreCase)
        || (fileName.StartsWith("AlbumArt", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the album cover for a track: embedded front cover first, then an image in the same folder.</summary>
    public static byte[]? TryGetImageBytes(string trackPath)
    {
        try
        {
            using var file = TagLib.File.Create(trackPath, TagLib.ReadStyle.None);
            var pictures = file.Tag.Pictures;
            if (pictures is { Length: > 0 })
            {
                var best = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures[0];
                var data = best.Data?.Data;
                if (data is { Length: > 0 }) return data;
            }
        }
        catch
        {
            // Fall through to folder images.
        }

        try
        {
            var dir = Path.GetDirectoryName(trackPath);
            if (dir is null || !Directory.Exists(dir)) return null;
            foreach (var name in FolderImageNames)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return File.ReadAllBytes(candidate);
            }
            var anyAlbumArt = Directory.EnumerateFiles(dir, "AlbumArt*.jpg").FirstOrDefault();
            return anyAlbumArt is null ? null : File.ReadAllBytes(anyAlbumArt);
        }
        catch
        {
            return null;
        }
    }
}
