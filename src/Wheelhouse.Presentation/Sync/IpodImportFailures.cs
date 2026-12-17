using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>Why a song couldn't be copied, for one song and for several ("its file is…", "their files are…").</summary>
public sealed record IpodCopyFailure(string One, string Many)
{
    public IpodCopyFailure(string both) : this(both, both) { }
}

/// <summary>The songs an import couldn't copy as lines for the page: one per album and reason, so a lost album isn't a page of text. Pure.</summary>
public static class IpodImportFailures
{
    private const int MostNames = 5;

    /// <param name="wanted">All songs that were to be copied: an album that only partly failed names the songs it lacks.</param>
    public static IReadOnlyList<string> Lines(IReadOnlyList<(IpodTrack Song, IpodCopyFailure Why)> failed, IReadOnlyList<IpodTrack> wanted)
    {
        var asked = wanted.GroupBy(Key).ToDictionary(g => g.Key, g => g.Count());
        return failed.GroupBy(f => (Album: Key(f.Song), f.Why)).Select(g =>
        {
            var songs = g.Select(f => f.Song).ToList();
            if (songs.Count == 1) return $"\"{NameOf(songs[0])}\" wasn't copied: {g.Key.Why.One}.";
            var album = $"\"{IpodContentsTree.AlbumOf(songs[0])}\" by {IpodContentsTree.ArtistOf(songs[0])}";
            var all = asked.GetValueOrDefault(g.Key.Album);
            if (songs.Count >= all) return $"{songs.Count:N0} songs from {album} weren't copied: {g.Key.Why.Many}.";
            var names = string.Join(", ", songs.Take(MostNames).Select(s => $"\"{NameOf(s)}\""));
            if (songs.Count > MostNames) names += $" and {songs.Count - MostNames:N0} more";
            return $"{songs.Count:N0} of {all:N0} songs from {album} weren't copied ({names}): {g.Key.Why.Many}.";
        }).ToList();
    }

    public static string NameOf(IpodTrack s) => string.IsNullOrWhiteSpace(s.Title) ? "Untitled song" : s.Title;

    private static (string Artist, string Album) Key(IpodTrack s) =>
        (IpodContentsTree.ArtistOf(s).ToUpperInvariant(), IpodContentsTree.AlbumOf(s).ToUpperInvariant());
}
