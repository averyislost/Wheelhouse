using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Pure helpers that describe a song the way the sync compares it: match key, tag hash, audio key.</summary>
public static class IpodSongFacts
{
    private const char Separator = '\u001f';

    /// <summary>
    /// Title, artist and album folded so harmless differences (case, spacing, full-width letters) don't matter:
    /// each part NFKC-normalised, lower-cased, whitespace collapsed and trimmed. Null counts as empty.
    /// </summary>
    public static string MatchKey(string? title, string? artist, string? album) =>
        string.Join(Separator, Fold(title), Fold(artist), Fold(album));

    /// <summary>The match key of a library song (display title, artist, album).</summary>
    public static string MatchKey(Track t) => MatchKey(t.DisplayTitle, t.Artist, t.Album);

    /// <summary>The match key of a song on the iPod.</summary>
    public static string MatchKey(IpodTrack t) => MatchKey(t.Title, t.Artist, t.Album);

    internal static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var normal = s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        return string.Join(' ', normal.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// A fingerprint of every tag value Wheelhouse sends to the iPod (the fields <see cref="IpodTrackMapper.ToIpodSong"/>
    /// fills, plus Sound Check). Changing any of them changes the hash; nothing else does.
    /// </summary>
    public static string TagHash(Track t)
    {
        var fields = new[]
        {
            t.DisplayTitle, t.Artist, t.Album, t.AlbumArtist, IpodGenre(t.Genre), t.Composer,
            t.SortTitle, t.SortArtist, t.SortAlbum, t.SortAlbumArtist,
            Num(t.Year), Num(t.TrackNumber), Num(t.TrackCount), Num(t.DiscNumber), Num(t.DiscCount),
            t.Compilation ? "1" : "0",
            t.SoundCheckDb?.ToString("R", CultureInfo.InvariantCulture) ?? "",
        };
        if (!t.IsMusic) fields = [.. fields, t.Kind.ToString()];   // only then, so music sent by older versions keeps its hash
        // Length-prefixed so a value containing the separator can't make two different tag sets look the same.
        var text = string.Join(Separator, fields.Select(f => $"{f.Length}:{f}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string Num(int v) => Math.Max(0, v).ToString(CultureInfo.InvariantCulture);

    /// <summary>What the audio file looks like: format|sampleRate|bitrate|durationSeconds. A change means the file itself changed.</summary>
    public static string AudioKey(Track t) => $"{t.Format}|{t.SampleRate}|{t.Bitrate}|{t.DurationMs / 1000}";

    /// <summary>An update that sets every tag field Wheelhouse sends (for "update in place").</summary>
    /// <remarks>
    /// Album artist and the four sort tags are left alone on the iPod when the library's are blank (decision: "keep the
    /// iPod's value"), so values another app filled in, like "CunninLynguists, The", aren't wiped.
    /// </remarks>
    public static IpodTrackUpdate ToUpdate(Track t, uint trackId)
    {
        static uint U(int v) => (uint)Math.Max(0, v);
        return new IpodTrackUpdate(trackId)
        {
            Title = t.DisplayTitle,
            Artist = t.Artist,
            Album = t.Album,
            AlbumArtist = KeepIpodIfBlank(t.AlbumArtist),
            Genre = IpodGenre(t.Genre),
            Composer = t.Composer,
            SortTitle = KeepIpodIfBlank(t.SortTitle),
            SortArtist = KeepIpodIfBlank(t.SortArtist),
            SortAlbum = KeepIpodIfBlank(t.SortAlbum),
            SortAlbumArtist = KeepIpodIfBlank(t.SortAlbumArtist),
            Year = U(t.Year),
            TrackNumber = U(t.TrackNumber),
            TotalTracks = U(t.TrackCount),
            DiscNumber = U(t.DiscNumber),
            TotalDiscs = U(t.DiscCount),
            Compilation = t.Compilation,
            NormalizationGainDb = t.SoundCheckDb,
            ClearNormalization = t.SoundCheckDb is null,
            Kind = IpodTrackMapper.KindOf(t),
            Show = t.Kind == MediaKind.Podcast ? t.Album : null,
        };
    }

    /// <summary>Null ("leave the iPod's value as it is") when the library's tag is blank.</summary>
    public static string? KeepIpodIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// The genre the iPod gets: only the first of several ("Hip hop; Reggae; Rock" → "Hip hop"), so the iPod's Genres
    /// menu doesn't fill up with combinations (averyislost's choice; the library keeps them all).
    /// </summary>
    public static string IpodGenre(string? genre) => GenreText.First(genre);
}
