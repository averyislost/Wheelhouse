using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>A song on the iPod that isn't in the library.</summary>
/// <param name="WhyNot">Why it can't be copied, or null.</param>
/// <param name="LooksLike">A library song it is probably the same as, with other tags; null = none.</param>
/// <param name="CopyOf">An earlier song of this list that it is another copy of (persistent id); 0 = none.</param>
public sealed record IpodOnlySong(IpodTrack Song, string? WhyNot, Track? LooksLike, ulong CopyOf)
{
    public ulong Id => Song.DbTrackId;
    public bool CanCopy => WhyNot is null;
    /// <summary>
    /// The library song to use for this one in an imported playlist. Alike isn't enough: two songs of an album can be equally
    /// long under different names, and nobody sees the swap. So only with the same title.
    /// </summary>
    public Track? StandIn => LooksLike is { } t && IpodLikelyDuplicates.SameTitle(Song, t) ? t : null;
    /// <summary>Ticked to begin with: it can be copied and isn't a likely duplicate.</summary>
    public bool StartsTicked => CanCopy && LooksLike is null && CopyOf == 0;
}

/// <summary>A playlist on the iPod.</summary>
/// <param name="Songs">Its songs (persistent ids) in order.</param>
/// <param name="LibraryPlaylist">The library playlist that goes with it: the linked one, else one with the same name.</param>
/// <param name="IsLinked">Synced with or imported into <paramref name="LibraryPlaylist"/>, not just the same name.</param>
/// <param name="Missing">How many of its songs aren't in the library.</param>
/// <param name="InFolder">Inside a playlist folder, which Wheelhouse can't edit.</param>
public sealed record IpodListedPlaylist(ulong Id, string Name, IpodPlaylistKind Kind, IReadOnlyList<ulong> Songs,
    Playlist? LibraryPlaylist, bool IsLinked, int Missing, bool InFolder)
{
    /// <summary>Wheelhouse could change this playlist on the iPod, so an imported copy can stay in step with it.</summary>
    public bool CanLink => Kind == IpodPlaylistKind.Ordinary && !InFolder;

    public string? WhyNotRemove => Kind switch
    {
        IpodPlaylistKind.Podcasts => "The iPod's Podcasts list can't be removed.",
        IpodPlaylistKind.Folder => "Playlist folders can't be removed.",
        IpodPlaylistKind.Genius => "Genius playlists can't be removed.",
        _ when InFolder => "Playlists inside a folder can't be removed.",
        _ => null,
    };

    public string? WhyNotImport => Kind switch
    {
        IpodPlaylistKind.Podcasts => "Podcasts aren't part of the music library.",
        IpodPlaylistKind.Folder => "Folders can't be imported; the playlists inside them can.",
        _ when IsLinked => "It is in Wheelhouse already.",
        _ => null,
    };
}

/// <summary>
/// What is on an iPod compared with the library: its playlists, and the music only it has. Pure. A song counts as in the library by
/// its link from an earlier sync or import, else by <see cref="IpodMatcher"/> (also when more than one library song fits).
/// </summary>
public sealed class IpodContents
{
    public static IpodContents Empty { get; } = new();

    public IReadOnlyList<IpodListedPlaylist> Playlists { get; private init; } = [];
    /// <summary>The iPod's order.</summary>
    public IReadOnlyList<IpodOnlySong> OnlyOnIpod { get; private init; } = [];
    /// <summary>Library playlists that are kept off this iPod and still exist.</summary>
    public IReadOnlyList<Playlist> KeptOff { get; private init; } = [];
    /// <summary>iPod song → its library song.</summary>
    public IReadOnlyDictionary<ulong, long> InLibrary { get; private init; } = new Dictionary<ulong, long>();

    public static IpodContents Make(IpodSnapshot snapshot, IReadOnlyList<Track> library, IReadOnlyList<Playlist> playlists, IpodDeviceRecord? record)
    {
        var db = snapshot.Database;
        var byId = library.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        var links = (record?.Songs ?? []).Where(l => byId.ContainsKey(l.LibraryTrackId))
            .GroupBy(l => l.IpodPersistentId).ToDictionary(g => g.Key, g => g.First().LibraryTrackId);

        var songs = db.Tracks.GroupBy(s => s.DbTrackId).Select(g => g.First()).ToList();
        var inLibrary = songs.Where(s => links.ContainsKey(s.DbTrackId)).ToDictionary(s => s.DbTrackId, s => links[s.DbTrackId]);
        // One library song can't be two iPod songs: what is linked is left out, as in a sync.
        var taken = inLibrary.Values.ToHashSet();
        var match = IpodMatcher.Match(library.Where(t => !taken.Contains(t.Id)).ToList(), songs.Where(s => !inLibrary.ContainsKey(s.DbTrackId)).ToList());
        foreach (var (song, track) in match.Linked) inLibrary[song.DbTrackId] = track.Id;
        foreach (var (song, candidates) in match.Ambiguous) inLibrary[song.DbTrackId] = candidates[0].Id;

        var missing = match.NotInLibrary.Where(IsMusic).ToList();
        var onIpod = songs.Where(s => inLibrary.ContainsKey(s.DbTrackId)).GroupBy(s => inLibrary[s.DbTrackId]).ToDictionary(g => g.Key, g => g.First());
        var alike = IpodLikelyDuplicates.Find(missing.Select(s => new IpodReviewItem(s, [])).ToList(), library, onIpod);
        var firsts = new Dictionary<int, List<IpodTrack>>();   // by IpodLikelyDuplicate.Group
        var only = new List<IpodOnlySong>(missing.Count);
        foreach (var song in missing)
        {
            var like = alike.GetValueOrDefault(song.DbTrackId);
            var why = WhyNotCopy(song);
            ulong copyOf = 0;
            // Of two equal songs the first one that can be copied is the one to have.
            if (like is { Kind: IpodLikeness.Twice } && why is null)
            {
                if (!firsts.TryGetValue(like.Group, out var group)) firsts[like.Group] = group = [];
                if (group.FirstOrDefault(f => IpodLikelyDuplicates.AreCopies(f, song)) is { } first) copyOf = first.DbTrackId;
                else group.Add(song);
            }
            only.Add(new IpodOnlySong(song, why, like?.Song, copyOf));
        }

        var linkedLists = (record?.Playlists ?? []).GroupBy(l => l.IpodPlaylistId).ToDictionary(g => g.Key, g => g.First().LibraryPlaylistId);
        var listById = playlists.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        var listByName = playlists.GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var elsewhere = linkedLists.Values.ToHashSet();
        var ids = songs.GroupBy(s => s.TrackId).ToDictionary(g => g.Key, g => g.First().DbTrackId);
        var dataset = db.Playlists.Any(p => p.Dataset == 3) ? 3 : 2;   // 3 is the one that says what is what (see ITunesDbDocument)
        var listed = new List<IpodListedPlaylist>();
        foreach (var p in db.Playlists.Where(p => p.Dataset == dataset && !p.IsMaster && !p.IsBuiltIn))
        {
            var members = p.Items.Where(i => !i.IsGroup && ids.ContainsKey(i.TrackId)).Select(i => ids[i.TrackId]).ToList();
            if (p.Kind == IpodPlaylistKind.Podcasts && members.All(inLibrary.ContainsKey)) continue;   // the podcasts Wheelhouse put there
            var linked = linkedLists.TryGetValue(p.PlaylistId, out var id) && listById.ContainsKey(id) ? listById[id] : null;
            // A playlist of the same name that belongs to another list on this iPod isn't this one's.
            var sameName = listByName.GetValueOrDefault((p.Name ?? "").Trim()) is { } n && !elsewhere.Contains(n.Id) ? n : null;
            listed.Add(new IpodListedPlaylist(p.PlaylistId, p.Name ?? "", p.Kind, members, linked ?? sameName, linked is not null,
                members.Count(m => !inLibrary.ContainsKey(m)), p.ParentFolderId != 0));
        }

        return new IpodContents
        {
            Playlists = listed, OnlyOnIpod = only, InLibrary = inLibrary,
            KeptOff = (record?.KeptOffPlaylists ?? []).Distinct().Where(listById.ContainsKey).Select(id => listById[id]).ToList(),
        };
    }

    /// <summary>Songs, not podcasts, audiobooks or films (mhit 0xD0: bit 0 = music; 0 = any kind, as old programs wrote it).</summary>
    private static bool IsMusic(IpodTrack s) => s.MediaType == 0 || (s.MediaType & 1) != 0;

    private static string? WhyNotCopy(IpodTrack s)
    {
        if (string.IsNullOrWhiteSpace(s.Location)) return "has no file on the iPod";
        var name = s.Location[(s.Location.LastIndexOf(':') + 1)..];
        if (name.EndsWith(".m4p", StringComparison.OrdinalIgnoreCase)) return "copy-protected";
        return FormatInfo.IsAudioFile(name) ? null : "not a kind of music file Wheelhouse plays";
    }

    /// <summary>
    /// The songs to copy before <paramref name="playlists"/> can be imported whole: not in the library, no song there can
    /// stand in for them, and of equal ones only the first.
    /// </summary>
    public IReadOnlyList<ulong> NeededFor(IEnumerable<IpodListedPlaylist> playlists)
    {
        var missing = OnlyOnIpod.ToDictionary(s => s.Id);
        return playlists.SelectMany(p => p.Songs).Where(id => missing.TryGetValue(id, out var s) && s.CanCopy && s.StandIn is null)
            .Select(id => missing[id].CopyOf is var first && first != 0 ? first : id).Distinct().ToList();
    }
}
