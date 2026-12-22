using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;

namespace Wheelhouse.Presentation.Sync;

/// <summary>What the page reads when it opens (or re-reads) an iPod.</summary>
/// <param name="Name">The iPod's name: the master playlist's name, else the volume label, else "iPod".</param>
/// <param name="Format">The drive's file system ("FAT32"), or "" if Windows won't say.</param>
/// <param name="Identity">IpodIdentity.For(...) as the runner works it out, or null with <paramref name="IdentityProblem"/>.</param>
public sealed record IpodLook(IpodSnapshot Snapshot, string Name, string Format, long MusicBytes,
    string? Identity, string? IdentityProblem)
{
    /// <summary>Which iPod model this is, or null if it wasn't worked out (then Sync stays off).</summary>
    public Wheelhouse.IPod.Models.IpodModelResult? Model { get; init; }
}

/// <summary>Everything the iPod page needs from outside. Every member may block: call them off the UI thread.</summary>
public interface IIpodAccess
{
    /// <summary>Reads the iPod (IpodSnapshot.Read). Throws IOException / UnauthorizedAccessException /
    /// ITunesDbFormatException when it's gone or unreadable.</summary>
    IpodLook Look(string root);
    /// <summary>As IpodDeviceRecordStore.Load: null = none yet; InvalidDataException = damaged (offer start fresh);
    /// IOException = busy right now.</summary>
    IpodDeviceRecord? LoadRecord(string identity);
    /// <summary>Stores Sync music mode, selection, "Eject when done" and (when given) the format settings in the record,
    /// keeping everything else. Does nothing if the stored record came from a backup. Calls are serialised.</summary>
    void SaveChoices(string identity, IpodSyncMode mode, IpodSelection selection, bool ejectWhenDone, IpodFormatSettings? format = null);
    /// <summary>Ticks albums (Track.AlbumKey) on every iPod remembered in Selected mode, plugged in or not ("Add to iPod on
    /// next sync" of a CD import). Records that can't be read or came from a backup are left alone. Never waits for a
    /// sync: while one runs, the albums are kept and go into the records when it ends. Returns how many iPods get them.</summary>
    int AddAlbums(IReadOnlyList<string> albumKeys);
    /// <summary>Raised by <see cref="AddAlbums"/> (off the UI thread) with the albums, so that a page already showing an
    /// iPod's choices takes them in too and doesn't save its own over them.</summary>
    event EventHandler<IReadOnlyList<string>>? AlbumsAdded;
    IpodSyncResult Sync(string root, IpodSyncPlan plan, IpodSyncInput input,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct, bool startFresh);
    /// <summary>Takes playlists and songs (with their files) off the iPod right away, in one save (<see cref="IpodPlaylistRemover"/>).
    /// The songs of a removed playlist stay unless they are in <paramref name="songs"/>; the library isn't touched.</summary>
    /// <param name="identity">The iPod the page shows; another one at this drive letter is refused.</param>
    IpodWorkResult RemoveFromIpod(string root, string identity, IReadOnlyList<IpodPlaylistToRemove> playlists, IReadOnlyList<IpodSongToRemove> songs,
        IProgress<IpodSyncProgress>? progress, CancellationToken ct);
    /// <summary>Lets a library playlist go on the iPod again (<see cref="IpodDeviceRecord.KeptOffPlaylists"/>). False if
    /// the notes can't be changed (none, or from a backup).</summary>
    bool AllowPlaylist(string identity, long libraryPlaylistId);
    /// <summary>Remembers what was imported from the iPod, so that a sync neither adds it again nor removes it. False if
    /// the notes came from a backup: they aren't changed then, and the next sync matches the songs by their names.
    /// Throws IOException, UnauthorizedAccessException or InvalidDataException when they can't be read or saved.</summary>
    bool SaveImported(string identity, IpodImportNotes notes);
    /// <summary>Safely ejects. Null = done; otherwise a plain message saying what to do.</summary>
    string? Eject(string root);
    /// <summary>For IpodSyncInput.CoverHash (IpodSyncRunner.CoverHashOf in the real app).</summary>
    string? CoverHash(Track track);
    /// <summary>Whether the iPod is still there (its iPod_Control folder exists).</summary>
    bool IsPresent(string root);
    /// <summary>The backups on this PC (the Backups tab); null = not offered.</summary>
    IIpodBackups? Backups => null;
}
