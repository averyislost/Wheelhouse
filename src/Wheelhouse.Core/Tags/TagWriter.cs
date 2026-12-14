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

    /// <summary>
    /// Writes an imported CD song's tags: names, numbers, year, genre, compilation, the front cover (if any) and the
    /// MusicBrainz ids (if any). Used on the freshly converted file before it is moved into the library.
    /// </summary>
    public static void WriteImported(string path, ImportTags t)
    {
        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
        tag.Title = NullIfEmpty(t.Title);
        tag.Performers = ToArray(t.Artist);
        tag.AlbumArtists = ToArray(t.AlbumArtist);
        tag.Album = NullIfEmpty(t.Album);
        tag.Genres = ToArray(t.Genre);
        tag.Year = (uint)Math.Max(0, t.Year);
        tag.Track = (uint)Math.Max(0, t.TrackNumber);
        tag.TrackCount = (uint)Math.Max(0, t.TrackCount);
        tag.Disc = (uint)Math.Max(0, t.DiscNumber);
        tag.DiscCount = (uint)Math.Max(0, t.DiscCount);
        CompilationFlag.Write(file, t.Compilation);
        if (t.Cover is { Length: > 0 } cover)
        {
            var png = cover.Length > 3 && cover[0] == 0x89 && cover[1] == (byte)'P';
            tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(cover))
            {
                Type = TagLib.PictureType.FrontCover,
                MimeType = png ? "image/png" : "image/jpeg",
            }];
        }
        if (t.MusicBrainzReleaseId is { } release) tag.MusicBrainzReleaseId = release;
        if (t.MusicBrainzReleaseGroupId is { } group) tag.MusicBrainzReleaseGroupId = group;
        if (t.MusicBrainzAlbumArtistId is { } albumArtist) tag.MusicBrainzReleaseArtistId = albumArtist;
        if (t.MusicBrainzArtistId is { } artist) tag.MusicBrainzArtistId = artist;
        if (t.MusicBrainzRecordingId is { } recording) tag.MusicBrainzTrackId = recording;
        if (t.MusicBrainzDiscId is { } disc) tag.MusicBrainzDiscId = disc;
        file.Save();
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
