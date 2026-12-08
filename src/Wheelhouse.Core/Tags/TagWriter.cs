using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Tags;

public static class TagWriter
{
    /// <summary>Writes the track's tag fields into its file and refreshes its size/modified time.</summary>
    public static void Write(Track t)
    {
        using (var file = TagLib.File.Create(t.Path))
        {
            var tag = file.Tag;
            tag.Title = NullIfEmpty(t.Title);
            tag.Performers = ToArray(t.Artist);
            tag.AlbumArtists = ToArray(t.AlbumArtist);
            tag.Album = NullIfEmpty(t.Album);
            tag.Genres = ToArray(t.Genre);
            tag.Composers = ToArray(t.Composer);
            tag.Year = (uint)Math.Max(0, t.Year);
            tag.Track = (uint)Math.Max(0, t.TrackNumber);
            tag.TrackCount = (uint)Math.Max(0, t.TrackCount);
            tag.Disc = (uint)Math.Max(0, t.DiscNumber);
            tag.DiscCount = (uint)Math.Max(0, t.DiscCount);
            tag.TitleSort = NullIfEmpty(t.SortTitle);
            tag.PerformersSort = ToArray(t.SortArtist);
            tag.AlbumArtistsSort = ToArray(t.SortAlbumArtist);
            tag.AlbumSort = NullIfEmpty(t.SortAlbum);
            CompilationFlag.Write(file, t.Compilation);
            file.Save();
        }

        var info = new FileInfo(t.Path);
        t.FileSize = info.Length;
        t.FileModifiedUtc = info.LastWriteTimeUtc;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string[] ToArray(string s) => string.IsNullOrWhiteSpace(s) ? Array.Empty<string>() : new[] { s.Trim() };
}
