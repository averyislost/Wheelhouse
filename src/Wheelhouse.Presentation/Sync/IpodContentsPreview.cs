using System.Globalization;
using Wheelhouse.Core.Util;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// What an import or a removal started on the On This iPod tab will do, as the lines of its window: the playlists, then the songs
/// (artist → album → song). Pure.
/// </summary>
public static class IpodContentsPreview
{
    /// <param name="songs">The songs, in any order; <paramref name="forPlaylists"/> of them are there only because the playlists need them.</param>
    public static IReadOnlyList<IpodOverviewNode> Lines(IReadOnlyList<IpodListedPlaylist> playlists, IReadOnlyList<IpodOnlySong> songs, int forPlaylists, IpodPreviewKind kind)
    {
        var lines = new List<IpodOverviewNode>();
        if (playlists.Count > 0)
            lines.Add(new IpodOverviewNode("playlists", kind, $"Playlists ({playlists.Count:N0})", null, "", playlists
                .Select(p => new IpodOverviewNode("playlist:" + p.Id.ToString("X", CultureInfo.InvariantCulture), kind,
                    string.IsNullOrWhiteSpace(p.Name) ? "Untitled playlist" : p.Name, IpodPageText.PlaylistLine(p), "", [])).ToList()));
        if (songs.Count > 0)
            lines.Add(new IpodOverviewNode("songs", kind, $"Songs ({songs.Count:N0})",
                forPlaylists == 0 ? null : forPlaylists == songs.Count ? "Songs the playlists need" : $"{forPlaylists:N0} of them because the playlists need them",
                TimeFormat.Size(songs.Sum(s => (long)s.Song.Size)), IpodContentsTree.Make(songs, _ => true)));
        return lines;
    }
}
