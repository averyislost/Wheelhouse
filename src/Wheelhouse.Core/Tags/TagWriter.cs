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
            _ = FileTagExtras.WriteRating(file, t.Rating);
            file.Save();
        }

        Refresh(t);
    }

    /// <summary>Writes only the star rating into the file (other tags and the audio are left alone) and refreshes size/modified time.</summary>
    public static void WriteRating(Track t)
    {
        using (var file = TagLib.File.Create(t.Path))
        {
            if (FileTagExtras.WriteRating(file, t.Rating)) file.Save();   // nothing to save if the file already has it
        }

        Refresh(t);
    }

    private static void Refresh(Track t)
    {
        var info = new FileInfo(t.Path);
        t.FileSize = info.Length;
        t.FileModifiedUtc = info.LastWriteTimeUtc;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string[] ToArray(string s) => string.IsNullOrWhiteSpace(s) ? Array.Empty<string>() : new[] { s.Trim() };
}
