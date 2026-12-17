using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Everything the planner looks at. <see cref="Playlists"/> are the library playlists to sync (every playlist in
/// "Entire library" mode, the ticked ones in "Selected" mode; see <see cref="IpodSyncPlanner.PlaylistsToSync"/>).
/// <see cref="CoverHash"/> is the only way the planner reads a file; it is called only for songs whose file changed.
/// </summary>
public sealed record IpodSyncInput(
    IReadOnlyList<Track> Library, IReadOnlyList<Playlist> Playlists, IReadOnlySet<long> Chosen,
    IpodSnapshot Ipod, IpodDeviceRecord? Record,
    IReadOnlySet<string> Unticked,
    IReadOnlyDictionary<ulong, ReviewChoice> ReviewChoices,
    Func<Track, string?> CoverHash)
{
    /// <summary>Entire library or selected. Decides what happens to a linked song that left the library.</summary>
    public IpodSyncMode Mode { get; init; } = IpodSyncMode.EntireLibrary;
    /// <summary>For <see cref="ReviewChoice.PairWith"/>: iPod persistent id → the library track id to link it to.</summary>
    public IReadOnlyDictionary<ulong, long> ReviewPairs { get; init; } = new Dictionary<ulong, long>();
    /// <summary>Each playlist's songs in library order (smart playlists evaluated by the caller). Missing = <see cref="Playlist.TrackIds"/>.</summary>
    public IReadOnlyDictionary<long, IReadOnlyList<long>> PlaylistMembers { get; init; } = new Dictionary<long, IReadOnlyList<long>>();
    /// <summary>The iPod's time zone for reading its "last played" times; null = the database header's fixed offset.</summary>
    public TimeZoneInfo? DeviceZone { get; init; }
    /// <summary>
    /// Why a song can't go on the iPod, or null when it can (tests pass a fake). Null (the default) = ask
    /// <see cref="IpodTrackMapper.WhyNotSyncable"/> with <see cref="FormatFor"/> and <see cref="CanConvert"/>.
    /// </summary>
    public Func<Track, string?>? WhyNotCopyable { get; init; }
    /// <summary>
    /// What each song becomes on the iPod (format setting + overrides). Default: ALAC. The planner
    /// passes ALAC songs with their bits/rate refreshed from the file (<see cref="IpodTrackMapper.WithFileAlacFacts"/>).
    /// </summary>
    public Func<Track, IpodPlan> FormatFor { get; init; } = t => FormatInfo.PlanForIpod(t);
    /// <summary>False when ffmpeg is missing: songs that need converting are skipped with a reason.</summary>
    public bool CanConvert { get; init; } = true;
    /// <summary>Keys the person ticked that the planner would otherwise leave unticked (removals held back when most
    /// synced songs left the library). A key that is also in <see cref="Unticked"/> stays unticked.</summary>
    public IReadOnlySet<string> Ticked { get; init; } = new HashSet<string>();
    /// <summary>The page's current selection, saved into the record by the runner. Null = keep the record's.</summary>
    public IpodSelection? Selection { get; init; }
    /// <summary>The page's "Eject when done", saved into the record by the runner. Null = keep the record's.</summary>
    public bool? EjectWhenDone { get; init; }
    /// <summary>The page's format settings, saved into the record by the runner. Null = keep the record's.</summary>
    public IpodFormatSettings? FormatSettings { get; init; }
}

/// <summary>What the user chose for one iPod song in Review. PairWith's library id is in <see cref="IpodSyncInput.ReviewPairs"/>.</summary>
public enum ReviewChoice { Keep, Remove, PairWith }

/// <summary>One line in the preview. <see cref="Key"/> ("add:123", "update:123", "replace:123", "reconvert:123", "remove:0x…") is what unticking uses.</summary>
public sealed record IpodPlanItem(string Key, string Label, long Bytes, bool Unticked = false);

/// <summary>An iPod song Wheelhouse can't place: no library candidate (empty list) or more than one.</summary>
/// <param name="KeptBefore">The user chose to keep it in an earlier sync (<see cref="IpodSyncPlan.Kept"/>).</param>
public sealed record IpodReviewItem(IpodTrack OnIpod, IReadOnlyList<Track> Candidates, bool KeptBefore = false);

/// <summary>Plays/ratings that change for a linked song. <see cref="IpodBefore"/>: the iPod's values now (Unix seconds).</summary>
/// <param name="LibraryBefore">The library's values when the plan was made; the runner applies only the difference, so plays made in Wheelhouse since then are kept.</param>
public sealed record IpodPlaysChange(Track Song, IpodTrack OnIpod, PlaysOutcome Outcome, SideValues IpodBefore, SideValues? LibraryBefore = null);

/// <summary>What happens to one of Wheelhouse's playlists on the iPod.</summary>
public enum IpodPlaylistAction { Create, Update, Delete }

/// <summary>A playlist change. Members are the songs on the iPod after this sync, in library order, unticked and skipped songs left out.</summary>
public sealed record IpodPlaylistPlan(IpodPlaylistAction Action, Playlist? Library, ulong? IpodPlaylistId,
    string Name, IReadOnlyList<long> MemberTrackIds);

/// <summary>What one sync would change (spec "Planner"). Made by <see cref="IpodSyncPlanner.Plan"/>; nothing is written.</summary>
public sealed record IpodSyncPlan
{
    public IReadOnlyList<(IpodPlanItem Item, Track Song)> Add { get; init; } = [];
    public IReadOnlyList<(IpodPlanItem Item, Track Song, IpodTrack OnIpod)> Update { get; init; } = [];
    public IReadOnlyList<(IpodPlanItem Item, Track Song, IpodTrack OnIpod)> ReplaceAudio { get; init; } = [];
    /// <summary>
    /// Linked songs whose audio is unchanged but whose wanted format differs from how they were sent
    /// (<see cref="IpodSongLink.SentAs"/>), keys "reconvert:{id}". Sent exactly like <see cref="ReplaceAudio"/> (new
    /// audio, plays/ratings/playlists kept); unticked, the song stays on the iPod as it is.
    /// </summary>
    public IReadOnlyList<(IpodPlanItem Item, Track Song, IpodTrack OnIpod)> Reconvert { get; init; } = [];
    /// <summary>Everything sent as new audio: <see cref="ReplaceAudio"/>, then <see cref="Reconvert"/>.</summary>
    public IEnumerable<(IpodPlanItem Item, Track Song, IpodTrack OnIpod)> Replacements => ReplaceAudio.Concat(Reconvert);
    public IReadOnlyList<(IpodPlanItem Item, IpodTrack OnIpod)> Remove { get; init; } = [];
    /// <summary>Not-in-library and ambiguous iPod songs, minus the ones kept earlier and the ones paired now.</summary>
    public IReadOnlyList<IpodReviewItem> Review { get; init; } = [];
    /// <summary>iPod songs the user chose to keep in an earlier sync: not asked about again, but Review still shows them.</summary>
    public IReadOnlyList<IpodReviewItem> Kept { get; init; } = [];
    /// <summary>
    /// iPod songs (persistent ids, all in <see cref="Remove"/>) paired by hand with a library song (the value) that is on the
    /// iPod already as another song: extra copies. Their plays, rating and places in playlists go to the song that stays.
    /// </summary>
    public IReadOnlyDictionary<ulong, long> ExtraCopies { get; init; } = new Dictionary<ulong, long>();
    /// <summary>Chosen songs that can't go on yet, each with its format plan (task 6a) and the reason.</summary>
    public IReadOnlyList<(Track Song, IpodPlan Plan, string Reason)> Skipped { get; init; } = [];
    public IReadOnlyList<IpodPlaysChange> PlaysAndRatings { get; init; } = [];
    public IReadOnlyList<IpodPlaylistPlan> Playlists { get; init; } = [];
    /// <summary>Links made by the matcher or by "Pair with" in this plan, saved with the record after the sync.</summary>
    public IReadOnlyList<IpodSongLink> NewLinks { get; init; } = [];
    /// <summary>
    /// The record's complete <see cref="IpodDeviceRecord.Songs"/> after a fully successful sync of the ticked items.
    /// Entries for songs added in this sync have <see cref="IpodSongLink.IpodPersistentId"/> 0. To fill one in, the
    /// runner takes key = <see cref="IpodChangeSetBuilder.AddKey"/>(entry.LibraryTrackId), finds the index i of the
    /// <c>IpodChangeSet.Add</c> entry with that <c>Key</c>, and uses <c>IpodSaveResult.Added[i].PersistentId</c>
    /// (the save returns <c>Added</c> in the same order as <c>Add</c>). An entry whose add didn't happen is dropped.
    /// </summary>
    public IReadOnlyList<IpodSongLink> LinksAfter { get; init; } = [];
    /// <summary>Every link in effect (record + new): library track id → the iPod song.</summary>
    public IReadOnlyDictionary<long, IpodTrack> OnIpod { get; init; } = new Dictionary<long, IpodTrack>();
    /// <summary>What each song in <see cref="Add"/>, <see cref="ReplaceAudio"/> and <see cref="Reconvert"/> becomes on the iPod (library track id → plan).</summary>
    public IReadOnlyDictionary<long, IpodPlan> Formats { get; init; } = new Dictionary<long, IpodPlan>();
    /// <summary>Library track id → new cover hash, for updated or replaced songs whose cover changed (null = cover gone).</summary>
    public IReadOnlyDictionary<long, string?> NewCoverHashes { get; init; } = new Dictionary<long, string?>();
    public long BytesToAdd { get; init; }
    public long BytesToRemove { get; init; }
    public long FreeAfter { get; init; }
    public bool Fits => FreeAfter >= SpaceReserve;
    /// <summary>More than 25 songs, or more than 5 % of the iPod's songs, would be removed: ask first.</summary>
    public bool IsBigRemoval { get; init; }
    public string SnapshotFingerprint { get; init; } = "";
    /// <summary>A plain-English warning for the page to show (for example when most synced songs have left the library), or null.</summary>
    public string? Warning { get; init; }
    /// <summary>Space always left free on the iPod (docs/DECISIONS.md).</summary>
    public const long SpaceReserve = 100L * 1024 * 1024;
}
