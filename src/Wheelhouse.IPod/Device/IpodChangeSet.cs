// Follows iOpenPod's Library save flow (src/iOpenPod/app/services/library_resources.py: one write carrying track
// removals, edits, new media and playlist changes), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// A new audio file for a song already on the iPod (re-ripped, or carrying new lyrics). The save fills in
/// <see cref="IpodTrackUpdate.Location"/> (a fresh name keeping the new file's extension) and
/// <see cref="IpodTrackUpdate.SizeBytes"/> (the new file's size); give <see cref="IpodTrackUpdate.Encoding"/>.
/// The old file is deleted only once the new database is in place.
/// </summary>
/// <param name="Update">Everything that changes for this song, tag changes included: a song can't also appear in
/// <see cref="IpodChangeSet.Update"/>.</param>
public sealed record IpodReplaceAudio(string SourceFile, IpodTrackUpdate Update)
{
    /// <summary>See <see cref="IpodSongToAdd.ReadLyrics"/>.</summary>
    public Func<string?>? ReadLyrics { get; init; }
}

/// <summary>A change to one of Wheelhouse's ordinary playlists on the iPod.</summary>
public abstract record IpodPlaylistChange;

/// <summary>
/// A new playlist: <paramref name="TrackIds"/> (songs already on the iPod), then the songs in
/// <see cref="IpodChangeSet.Add"/> named by <paramref name="NewSongKeys"/> (they only get track ids during the save).
/// <paramref name="Key"/> identifies it in <see cref="IpodSaveResult.CreatedPlaylists"/>.
/// </summary>
public sealed record CreateIpodPlaylist(string Key, string Name, IReadOnlyList<uint> TrackIds, IReadOnlyList<string> NewSongKeys) : IpodPlaylistChange;

/// <summary>
/// Rename (<paramref name="Name"/> not null) and/or set the songs of a playlist. Songs are <paramref name="TrackIds"/>
/// followed by the new songs named by <paramref name="NewSongKeys"/>; with <paramref name="TrackIds"/> null and new
/// songs given, the new songs are added after the playlist's current songs.
/// </summary>
public sealed record SetIpodPlaylist(ulong PersistentId, string? Name, IReadOnlyList<uint>? TrackIds, IReadOnlyList<string> NewSongKeys) : IpodPlaylistChange;

public sealed record DeleteIpodPlaylist(ulong PersistentId) : IpodPlaylistChange;

/// <summary>
/// A new cover (<paramref name="Image"/>: JPEG/PNG bytes) for a song already on the iPod, or null to remove its cover.
/// As iOpenPod does, the old cover entry and its pictures stay in the ArtworkDB and .ithmb files (other songs may share
/// them); only its link back to this song is cleared. New songs take their cover from <see cref="IpodSongToAdd.Cover"/>.
/// </summary>
public sealed record IpodCoverChange(uint TrackId, byte[]? Image);

/// <summary>Everything one sync changes, applied in one save: removals → updates → replacements → adds → playlists → covers.</summary>
public sealed record IpodChangeSet
{
    public IReadOnlyCollection<uint> Remove { get; init; } = [];
    /// <summary>
    /// Removed song → the song that takes its place in the iPod's ordinary playlists (track ids): the removed one was an
    /// extra copy. Playlists in <see cref="Playlists"/> and ones Wheelhouse can't edit (smart, podcasts, in a folder) aren't changed by it.
    /// </summary>
    public IReadOnlyDictionary<uint, uint> StandIns { get; init; } = new Dictionary<uint, uint>();
    public IReadOnlyList<IpodTrackUpdate> Update { get; init; } = [];
    public IReadOnlyList<IpodReplaceAudio> Replace { get; init; } = [];
    public IReadOnlyList<IpodSongToAdd> Add { get; init; } = [];
    public IReadOnlyList<IpodPlaylistChange> Playlists { get; init; } = [];
    public IReadOnlyList<IpodCoverChange> Covers { get; init; } = [];
}
