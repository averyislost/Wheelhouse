using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Tags;

/// <summary>A picture inside a music file. <paramref name="Type"/> is the number all tag formats share (3 = front cover).</summary>
public sealed record SongPicture(byte[] Data, int Type, string Mime, string Description);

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
            tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(cover))
            {
                Type = TagLib.PictureType.FrontCover,
                MimeType = MimeOf(cover),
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

    /// <summary>
    /// Changes the pictures inside a song's file and refreshes its size/modified time. Returns the pictures it had. A picture can
    /// move everything after it in the file, so a copy is changed and then swapped in: a crash never leaves a damaged song.
    /// </summary>
    public static IReadOnlyList<SongPicture> ChangePictures(Track t, Func<IReadOnlyList<SongPicture>, IReadOnlyList<SongPicture>> change)
    {
        // In use or read-only: said here, before anything is copied.
        WaitUntilFree(t.Path);
        var temp = t.Path + TempEnding;   // not a music file's ending, so the folder watcher leaves it alone
        try
        {
            File.Copy(t.Path, temp, overwrite: true);
            IReadOnlyList<SongPicture> before;
            using (var file = TagLib.File.Create(temp, "taglib/" + Path.GetExtension(t.Path).TrimStart('.').ToLowerInvariant(), TagLib.ReadStyle.None))
            {
                before = file.Tag.Pictures.Select(p => new SongPicture(p.Data.Data, (int)p.Type, p.MimeType ?? "", p.Description ?? "")).ToList();
                file.Tag.Pictures = change(before).Select(TagLib.IPicture (p) => new TagLib.Picture(new TagLib.ByteVector(p.Data))
                {
                    Type = (TagLib.PictureType)p.Type, MimeType = p.Mime, Description = p.Description,
                }).ToArray();
                file.Save();
            }
            AtomicFile.Swap(temp, t.Path);
            Refresh(t);
            return before;
        }
        finally
        {
            try { File.Delete(temp); }   // gone already when all went well
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Something that only looks at the file (a cover being shown, a virus scanner) is done in a moment. The player isn't: throws.</summary>
    private static void WaitUntilFree(string path)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return;
            }
            catch (IOException e) when (tries < 5 && e is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(60); }
        }
    }

    internal const string TempEnding = ".wheelhouse-tmp";

    /// <summary>The pictures with this as the front cover: first, in place of the old one (and of pictures of no stated kind, which
    /// are old covers too). A back cover, a booklet page or a photo of the artist stays.</summary>
    public static IReadOnlyList<SongPicture> WithFrontCover(IReadOnlyList<SongPicture> pictures, byte[] cover) =>
    [
        new SongPicture(cover, (int)TagLib.PictureType.FrontCover, MimeOf(cover), ""),
        .. pictures.Where(p => p.Type is not ((int)TagLib.PictureType.FrontCover or (int)TagLib.PictureType.Other)),
    ];

    private static string MimeOf(byte[] picture) =>
        picture.Length > 3 && picture[0] == 0x89 && picture[1] == (byte)'P' ? "image/png" : "image/jpeg";

    private static void Refresh(Track t)
    {
        var info = new FileInfo(t.Path);
        t.FileSize = info.Length;
        t.FileModifiedUtc = info.LastWriteTimeUtc;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string[] ToArray(string s) => string.IsNullOrWhiteSpace(s) ? Array.Empty<string>() : new[] { s.Trim() };
}
