using System.Text.RegularExpressions;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Core.Tags;

/// <summary>What renaming an artist or an album changes in each of their songs.</summary>
public static class NameChange
{
    /// <summary>
    /// For the songs under an artist (grouped by album artist): the album artist where the file has one, and the song's own artist
    /// where it is the old name, alone or followed by feat./ft./featuring (the guest stays). Any other credit stays.
    /// A sort field belongs to the name it was written for, so it is emptied with it.
    /// </summary>
    public static Dictionary<long, TagEdit> Artist(IEnumerable<Track> songs, string newName)
    {
        newName = newName.Trim();
        var edits = new Dictionary<long, TagEdit>();
        foreach (var t in songs)
        {
            var old = t.EffectiveAlbumArtist.Trim();
            var edit = new TagEdit();
            // Without an album artist the song's artist decides; a compilation without one is under "Various Artists".
            var byAlbumArtist = !string.IsNullOrWhiteSpace(t.AlbumArtist) || t.Compilation;
            if (byAlbumArtist && t.AlbumArtist.Trim() != newName) (edit.AlbumArtist, edit.SortAlbumArtist) = (newName, "");
            if (InCredit(t.Artist, old, newName) is { } credit && credit != t.Artist) (edit.Artist, edit.SortArtist) = (credit, "");
            if (!edit.IsEmpty) edits[t.Id] = edit;
        }
        return edits;
    }

    public static Dictionary<long, TagEdit> Album(IEnumerable<Track> songs, string newName) =>
        songs.Where(t => t.Album != newName.Trim()).ToDictionary(t => t.Id, _ => new TagEdit { Album = newName.Trim(), SortAlbum = "" });

    /// <summary>The credit with the new name in it, or null when it isn't the old name's.</summary>
    public static string? InCredit(string credit, string old, string newName)
    {
        if (string.Equals(credit.Trim(), old, StringComparison.OrdinalIgnoreCase)) return newName;
        if (old.Length == 0) return null;
        var start = Regex.Match(credit, @"^\s*" + Regex.Escape(old) + @"(?=(\s+|\s*[\(\[]\s*)(feat|ft|featuring)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return start.Success ? newName + credit[start.Length..] : null;
    }
}
