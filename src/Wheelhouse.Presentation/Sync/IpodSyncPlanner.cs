using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Works out what a sync would change (spec "Planner"). Nearly pure: no clock, no randomness, nothing written, and the
/// only questions it asks about files go through <see cref="IpodSyncInput.CoverHash"/>, <see cref="IpodSyncInput.WhyNotCopyable"/>
/// (or <see cref="IpodTrackMapper.WhyNotSyncable"/>: does the file exist) and the header of each ALAC song
/// (<see cref="IpodTrackMapper.WithFileAlacFacts"/>: read-only, cached per path + size + time in a process-wide cache), so
/// the same input and files give the same plan and it can rerun for the preview. Songs that need converting are added or replaced like any other (the runner converts them);
/// each one's plan is in <see cref="IpodSyncPlan.Formats"/> and its size is the estimate.
/// In "Selected" mode, an iPod song that isn't linked yet and matches a library song that isn't chosen is left alone
/// (not linked, removed or reviewed). Songs already linked by an earlier sync are still removed when their library
/// song isn't chosen any more (unless hand-paired); a large removal asks first (<see cref="IpodSyncPlan.IsBigRemoval"/>).
/// In "Entire library" mode, a linked song whose library song is gone (e.g. removed and added back with a new id) is
/// found again first: by its file (path, or size + time + audio; hand-paired ones too), then by tags. A different audio
/// file is sent as new audio. Only the ones with no possible match are removed; unsure ones go to Review.
/// </summary>
public static partial class IpodSyncPlanner
{
    public static IpodSyncPlan Plan(IpodSyncInput input)
    {
        var w = new Work(input);
        w.LinkFromRecord();
        w.RelinkByFile();
        w.MatchTheRest();
        w.ApplyReview();
        w.PlanLinkedSongs();
        w.HoldBackForKeptRemovals();
        w.PlanNewSongs();
        w.PlanPlays();
        return w.Finish(PlanPlaylists(w));
    }

    /// <summary>
    /// The playlists to sync and their songs in library order: every playlist in "Entire library" mode, the ticked ones in
    /// "Selected" mode. Smart playlists are evaluated now with a seed from their id (decision 4).
    /// </summary>
    public static (IReadOnlyList<Playlist> Playlists, IReadOnlyDictionary<long, IReadOnlyList<long>> Members) PlaylistsToSync(
        MusicLibrary library, IpodSyncMode mode, IpodSelection selection)
    {
        var ticked = selection.PlaylistIds.ToHashSet();
        var playlists = library.Playlists.Where(p => mode == IpodSyncMode.EntireLibrary || ticked.Contains(p.Id)).ToList();
        var members = playlists.ToDictionary(p => p.Id,
            p => (IReadOnlyList<long>)library.GetPlaylistTracks(p.Id, new Random((int)p.Id)).Select(t => t.Id).ToList());
        return (playlists, members);
    }

    /// <summary>More than this many songs gone from the library (and over half of the synced ones) counts as "most are gone".</summary>
    private const int MassGoneMinimum = 20;

    internal static string Label(Track t) => string.IsNullOrWhiteSpace(t.Artist) ? t.DisplayTitle : $"{t.DisplayTitle} - {t.Artist}";

    internal static string Label(IpodTrack p) =>
        (string.IsNullOrWhiteSpace(p.Title) ? "(untitled)" : p.Title) + (string.IsNullOrWhiteSpace(p.Artist) ? "" : $" - {p.Artist}");

    /// <summary>The key of an iPod song's removal line.</summary>
    public static string RemoveKey(ulong persistentId) => $"remove:0x{persistentId:x16}";

    /// <summary>The key of a song's re-convert line (same audio, sent again in the format now chosen).</summary>
    public static string ReconvertKey(long libraryId) => $"reconvert:{libraryId}";

    /// <summary>Whether the tags Wheelhouse would send differ from what the iPod has now (used for links with no history).</summary>
    internal static bool DiffersOnIpod(Track t, IpodTrack p) => DifferencesOnIpod(t, p).Count > 0;

    /// <summary>
    /// Which tags differ between the library song and the iPod's copy, as (field name, library value, iPod value).
    /// Used by the planner (any difference = update) and by the preview command to explain the updates.
    /// </summary>
    public static IReadOnlyList<(string Field, string Library, string Ipod)> DifferencesOnIpod(Track t, IpodTrack p)
    {
        var diffs = new List<(string, string, string)>();
        static uint U(int v) => (uint)Math.Max(0, v);
        string? S(int type) => p.Strings.TryGetValue(type, out var s) ? s : null;
        void Text(string field, string? a, string? b)
        {
            if (!string.Equals(a ?? "", b ?? "", StringComparison.Ordinal)) diffs.Add((field, a ?? "", b ?? ""));
        }
        // Album artist and sort tags: a blank library tag leaves the iPod's value alone, so it isn't a difference.
        void KeptText(string field, string? a, string? b)
        {
            if (IpodSongFacts.KeepIpodIfBlank(a) is not null) Text(field, a, b);
        }
        void Number(string field, uint a, uint b)
        {
            if (a != b) diffs.Add((field, a.ToString(), b.ToString()));
        }
        Text("title", t.DisplayTitle, p.Title);
        Text("artist", t.Artist, p.Artist);
        Text("album", t.Album, p.Album);
        KeptText("album artist", t.AlbumArtist, p.AlbumArtist);
        Text("genre", IpodSongFacts.IpodGenre(t.Genre), p.Genre);
        Text("composer", t.Composer, p.Composer);
        KeptText("sort title", t.SortTitle, S(MhodType.SortTitle));
        KeptText("sort artist", t.SortArtist, S(MhodType.SortArtist));
        KeptText("sort album", t.SortAlbum, S(MhodType.SortAlbum));
        KeptText("sort album artist", t.SortAlbumArtist, S(MhodType.SortAlbumArtist));
        Number("year", U(t.Year), p.Year);
        Number("track number", U(t.TrackNumber), p.TrackNumber);
        Number("track count", U(t.TrackCount), p.TotalTracks);
        Number("disc number", U(t.DiscNumber), p.DiscNumber);
        Number("disc count", U(t.DiscCount), p.TotalDiscs);
        var kind = IpodTrackMapper.KindOf(t);
        if (kind != p.Kind) diffs.Add(("media kind", kind.ToString(), p.Kind.ToString()));
        if (t.Compilation != p.Compilation) diffs.Add(("compilation", t.Compilation.ToString(), p.Compilation.ToString()));
        return diffs;
    }

    /// <summary>The planner's working state; each step fills one part of the plan.</summary>
    private sealed partial class Work(IpodSyncInput input)
    {
        public readonly IpodSyncInput In = input;
        public readonly Dictionary<long, Track> ById = input.Library.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        /// <summary>iPod songs in database order, one per persistent id.</summary>
        public readonly List<IpodTrack> IpodSongs = input.Ipod.Database.Tracks.GroupBy(p => p.DbTrackId).Select(g => g.First()).ToList();
        /// <summary>iPod persistent id → (library id, last-sync values or null for a link made now).</summary>
        public readonly Dictionary<ulong, (long LibraryId, IpodSongLink? Last)> Links = [];
        public readonly HashSet<long> LinkedLibrary = [];
        /// <summary>Links made by hand ("Pair with") in this plan: confirmed, so kept even when not chosen.</summary>
        public readonly HashSet<ulong> Paired = [];
        /// <summary>iPod songs already decided (removed) that must not be matched again.</summary>
        public readonly HashSet<ulong> Handled = [];
        public List<(IpodTrack Ipod, IReadOnlyList<Track> Candidates)> Unplaced = [];

        public readonly List<(IpodPlanItem, Track)> Add = [];
        public readonly List<(IpodPlanItem, Track, IpodTrack)> Update = [];
        public readonly List<(IpodPlanItem, Track, IpodTrack)> Replace = [];
        public readonly List<(IpodPlanItem, IpodTrack)> Remove = [];
        public readonly List<IpodReviewItem> Review = [];
        public readonly List<IpodReviewItem> Kept = [];
        /// <summary>Extra copies (<see cref="IpodSyncPlan.ExtraCopies"/>): the iPod song, and the library song it is a copy of.</summary>
        public readonly List<(IpodTrack Song, long LibraryId)> Extra = [];
        public readonly List<(Track, IpodPlan, string)> Skipped = [];
        public readonly List<IpodPlaysChange> Plays = [];
        /// <summary>Plays outcome of every linked song (by persistent id), changed or not.</summary>
        public readonly Dictionary<ulong, PlaysOutcome> Outcomes = [];
        public readonly Dictionary<long, string?> NewCovers = [];
        /// <summary>Cover hashes read this plan (songs whose file changed), by library id.</summary>
        public readonly Dictionary<long, string?> CoverNow = [];
        /// <summary>Linked songs whose file changed but have nothing to send: the record just takes the new file facts.</summary>
        public readonly HashSet<long> FileOnly = [];
        /// <summary>Library songs held back from adding because they may already be on the iPod (Review or kept songs).</summary>
        public readonly HashSet<long> HeldForReview = [];

        /// <summary>Held back because an iPod song in Review may be this one (as opposed to a song the user chose to keep).</summary>
        public readonly HashSet<long> HeldInReview = [];
        /// <summary>Held back because it may be an iPod song whose removal is unticked (it stays on the iPod).</summary>
        public readonly HashSet<long> HeldForRemoval = [];
        /// <summary>
        /// "Entire library" mode: iPod songs linked to a library song that is gone, in record order. They are matched
        /// again before anything is removed (a song removed and added back has a new id).
        /// </summary>
        public readonly List<IpodTrack> GoneLinks = [];
        /// <summary>The record's link for each iPod song (by persistent id), as it was at the last sync.</summary>
        public readonly Dictionary<ulong, IpodSongLink> RecordLinks = [];
        /// <summary>Gone links found again (new library id): the old link, whose audio facts are compared with the new file.</summary>
        public readonly Dictionary<ulong, IpodSongLink> RelinkedFrom = [];
        /// <summary>Record links whose iPod song is still on the iPod (the base for "most are gone").</summary>
        public int OnIpodLinkCount;
        /// <summary>Most of the record's songs are gone from the library: their removals are left unticked.</summary>
        public bool MassGone;
        public bool AnyForcedUnticked;

        /// <summary>Each song's plan, worked out once (library id → plan).</summary>
        private readonly Dictionary<long, IpodPlan> Plans = [];
        /// <summary>The plans of the songs in Add and Replace.</summary>
        public readonly Dictionary<long, IpodPlan> Formats = [];

        /// <summary>What the song becomes on the iPod (ALAC songs with the bits/rate their file really has).</summary>
        public IpodPlan PlanOf(Track t)
        {
            if (!Plans.TryGetValue(t.Id, out var plan)) Plans[t.Id] = plan = In.FormatFor(IpodTrackMapper.WithFileAlacFacts(t));
            return plan;
        }

        /// <summary>Why the song can't go on the iPod, or null.</summary>
        public string? WhyNot(Track t) =>
            In.WhyNotCopyable is { } fake ? fake(t) : IpodTrackMapper.WhyNotSyncable(t, PlanOf(t), In.CanConvert);

        /// <summary>About how many bytes the song takes on the iPod (its file size when copied).</summary>
        public long IpodBytes(Track t) => FormatInfo.EstimateIpodBytes(IpodTrackMapper.WithFileAlacFacts(t), PlanOf(t));

        public void AddSong(Track t)
        {
            Formats[t.Id] = PlanOf(t);
            Add.Add((Item($"add:{t.Id}", Label(t), IpodBytes(t)), t));
        }

        /// <summary>New audio for a linked song: a changed file ("replace:{id}") or a re-convert (<see cref="ReconvertKey"/>).</summary>
        public void ReplaceSong(Track t, IpodTrack song, string? key = null)
        {
            Formats[t.Id] = PlanOf(t);
            Replace.Add((Item(key ?? $"replace:{t.Id}", Label(t), IpodBytes(t)), t, song));
        }

        public IpodPlanItem Item(string key, string label, long bytes, bool forceUnticked = false) =>
            new(key, label, bytes, In.Unticked.Contains(key) || (forceUnticked && !In.Ticked.Contains(key)));

        public static bool IsTicked(IpodPlanItem item) => !item.Unticked;

        public void RemoveSong(IpodTrack p, bool forceUnticked = false)
        {
            Handled.Add(p.DbTrackId);
            // A key in both Ticked and Unticked stays held (untick wins), and the warning still clears for it.
            var key = RemoveKey(p.DbTrackId);
            AnyForcedUnticked |= forceUnticked && !In.Ticked.Contains(key);
            Remove.Add((Item(key, Label(p), p.Size, forceUnticked), p));
        }

        /// <summary>Persistent ids of the iPod songs whose removal is ticked.</summary>
        public HashSet<ulong> RemovedTicked() => Remove.Where(r => IsTicked(r.Item1)).Select(r => r.Item2.DbTrackId).ToHashSet();

        private void Link(ulong persistentId, long libraryId, IpodSongLink? last)
        {
            Links[persistentId] = (libraryId, last);
            LinkedLibrary.Add(libraryId);
        }

        /// <summary>
        /// Links from the record. A link whose iPod song is gone is dropped (its library song is matched again). A link
        /// whose library song is gone: in "Entire library" mode it waits in <see cref="GoneLinks"/> to be matched again
        /// (a hand-paired one isn't matched; it is removed as before); otherwise it is matched again (Review).
        /// Audiobooks and podcasts are synced whole in both modes, so a deleted episode always leaves the iPod too.
        /// </summary>
        public void LinkFromRecord()
        {
            if (In.Record is not { } record) return;
            var onIpod = IpodSongs.ToDictionary(p => p.DbTrackId);
            bool AllSynced(IpodTrack p) => In.Mode == IpodSyncMode.EntireLibrary || p.Kind != IpodMediaKind.Music;
            OnIpodLinkCount = record.Songs.Count(l => onIpod.TryGetValue(l.IpodPersistentId, out var p) && AllSynced(p));
            var waiting = new HashSet<ulong>();
            foreach (var link in record.Songs)
            {
                if (!onIpod.TryGetValue(link.IpodPersistentId, out var song)) continue;
                RecordLinks.TryAdd(link.IpodPersistentId, link);
                if (Links.ContainsKey(link.IpodPersistentId) || LinkedLibrary.Contains(link.LibraryTrackId) || Handled.Contains(song.DbTrackId)) continue;
                if (!ById.ContainsKey(link.LibraryTrackId))
                {
                    if (AllSynced(song) && waiting.Add(song.DbTrackId))
                    {
                        GoneLinks.Add(song);
                        GoneRecord[song.DbTrackId] = link;
                        if (link.HandPaired) Handled.Add(song.DbTrackId);   // confirmed by hand: not matched by tags
                    }
                    continue;
                }
                Link(link.IpodPersistentId, link.LibraryTrackId, link);
                if (link.HandPaired) Paired.Add(link.IpodPersistentId);
            }
        }

        /// <summary>The record's link of each gone link.</summary>
        private readonly Dictionary<ulong, IpodSongLink> GoneRecord = [];

        /// <summary>
        /// Gone links found again by their file, before any tag matching (hand-paired ones too, which keep the flag): a
        /// chosen, unlinked library song at the same path, or else with the same size, modified time and audio (the same
        /// file scanned again under a new id). More than one candidate, or one library song claimed by two gone links,
        /// isn't guessed: those fall through to tag matching (hand-paired ones are then removed).
        /// </summary>
        public void RelinkByFile()
        {
            if (GoneLinks.Count == 0) return;
            var free = In.Library.Where(t => In.Chosen.Contains(t.Id) && !LinkedLibrary.Contains(t.Id)).ToList();
            // Library paths are stored full and normalized (MusicLibrary), and the record keeps them as they were.
            var byPath = free.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var byFile = free.GroupBy(FileIdentity).ToDictionary(g => g.Key, g => g.ToList());
            var picks = new List<(IpodTrack Song, IpodSongLink Old, Track Track)>();
            foreach (var song in GoneLinks)
            {
                var old = GoneRecord[song.DbTrackId];
                Track? pick = null;
                // A path can now hold a different song (replaced in place, reused names like "01 Track.mp3"): it counts
                // only if the file is unchanged or the song still matches the iPod's by title, artist, album and length.
                if (old.LibraryPath is { } path && byPath.TryGetValue(path, out var samePath) && samePath.Count == 1
                    && (FileIdentity(samePath[0]) == FileIdentity(old) || SameSong(song, samePath[0])))
                    pick = samePath[0];
                else if (byFile.TryGetValue(FileIdentity(old), out var sameFile) && sameFile.Count == 1)
                    pick = sameFile[0];
                if (pick is not null) picks.Add((song, old, pick));
            }
            var claims = picks.GroupBy(p => p.Track.Id).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (song, old, t) in picks)
            {
                if (claims[t.Id] != 1) continue;
                Link(song.DbTrackId, t.Id, null);
                RelinkedFrom[song.DbTrackId] = old;
                Handled.Remove(song.DbTrackId);
                if (old.HandPaired) Paired.Add(song.DbTrackId);
            }
        }

        /// <summary>Whether the matcher would pair these (same folded title, artist, album; length within 2 seconds).</summary>
        private static bool SameSong(IpodTrack song, Track t) =>
            IpodSongFacts.MatchKey(song) == IpodSongFacts.MatchKey(t)
            && Math.Abs(t.DurationMs - (long)song.LengthMs) <= IpodMatcher.LengthToleranceMs;

        private static (long, DateTime, string) FileIdentity(Track t) => (t.FileSize, t.FileModifiedUtc, IpodSongFacts.AudioKey(t));

        private static (long, DateTime, string) FileIdentity(IpodSongLink l) => (l.FileSize, l.FileModifiedUtc, l.AudioKey);

        /// <summary>
        /// The matcher pairs unlinked iPod songs with unlinked library songs. A match to a chosen song is linked. A match to
        /// a song that isn't chosen (only possible in "Selected" mode) is left alone: not linked (that would remove it on an
        /// unconfirmed match) and not listed in Review, because the song is in the library, just not picked for this iPod. Only
        /// a song the first connection found and showed ticked (<see cref="IpodSelection.FoundOnIpod"/>) is removed: it was unticked.
        /// Songs not in the library and songs with more than one possible match go to Review, except songs whose earlier
        /// link is gone ("Entire library" mode) and that have no possible match at all, which are removed.
        /// </summary>
        public void MatchTheRest()
        {
            var library = In.Library.Where(t => !LinkedLibrary.Contains(t.Id)).ToList();
            var ipod = IpodSongs.Where(p => !Links.ContainsKey(p.DbTrackId) && !Handled.Contains(p.DbTrackId)).ToList();
            var result = IpodMatcher.Match(library, ipod);
            var found = In.Selection?.FoundOnIpod.ToHashSet() ?? [];
            foreach (var (song, track) in result.Linked)
                if (In.Chosen.Contains(track.Id))
                {
                    Link(song.DbTrackId, track.Id, null);
                    if (GoneRecord.TryGetValue(song.DbTrackId, out var old)) RelinkedFrom[song.DbTrackId] = old;
                }
                else if (found.Contains(song.DbTrackId)) RemoveSong(song);
            // A gone link with more than one possible match isn't removed: it goes to Review like other unsure songs.
            RemoveGoneLinks(result.Ambiguous.Select(a => a.Ipod.DbTrackId).ToHashSet());
            var order = ipod.Select((p, i) => (p.DbTrackId, i)).ToDictionary(x => x.DbTrackId, x => x.i);
            Unplaced = result.NotInLibrary.Select(p => (p, (IReadOnlyList<Track>)[]))
                .Concat(result.Ambiguous)
                .Where(u => !Handled.Contains(u.Item1.DbTrackId))
                .OrderBy(u => order[u.Item1.DbTrackId]).ToList();
        }

        /// <summary>
        /// Removes the iPod songs whose library song is really gone (not matched again). A library that is empty, or that
        /// has lost most of what was synced (a wrong folder, a failed drive), must not turn into a list of ticked removals:
        /// those removals are left unticked and the plan carries a warning. Songs matched again don't count as gone.
        /// </summary>
        private void RemoveGoneLinks(IReadOnlySet<ulong> unsure)
        {
            var gone = GoneLinks.Where(p => !Links.ContainsKey(p.DbTrackId) && !unsure.Contains(p.DbTrackId)).ToList();
            MassGone = gone.Count > 0
                && (ById.Count == 0 || (gone.Count > MassGoneMinimum && gone.Count * 2 > OnIpodLinkCount));
            foreach (var song in gone) RemoveSong(song, forceUnticked: MassGone);
        }

        /// <summary>
        /// Review choices: "Pair with" links the song. When that library song is on the iPod already (linked to another song), this
        /// one is an extra copy and is removed: leaving it would do nothing, and it would come back in Review after every sync.
        /// Two songs paired with one library song in the same plan: the first gets it, the other stays in Review without it.
        /// "Remove" removes it. Songs kept earlier are in <see cref="Kept"/> unless the user now chose something else for
        /// them. Linked songs are never candidates.
        /// Candidates stay held back from adding unless their iPod song is really being removed (ticked).
        /// </summary>
        public void ApplyReview()
        {
            var kept = In.Record?.KeptUnmatched.ToHashSet() ?? [];
            var linkedBefore = LinkedLibrary.ToHashSet();
            var waiting = new List<(IpodTrack Ipod, IReadOnlyList<Track> Candidates, bool Kept)>();
            foreach (var (song, candidates) in Unplaced)
            {
                var isKept = kept.Contains(song.DbTrackId) && Choice(song) == ReviewChoice.Keep;
                var list = candidates;
                if (Choice(song) == ReviewChoice.PairWith && In.ReviewPairs.TryGetValue(song.DbTrackId, out var target))
                {
                    if (ById.ContainsKey(target) && !LinkedLibrary.Contains(target))
                    {
                        Link(song.DbTrackId, target, null);
                        Paired.Add(song.DbTrackId);
                        continue;
                    }
                    if (linkedBefore.Contains(target))
                    {
                        Extra.Add((song, target));
                        RemoveSong(song);
                        continue;
                    }
                    list = candidates.Where(c => c.Id != target).ToList();
                }
                waiting.Add((song, list, isKept));
            }
            foreach (var (song, candidates, isKept) in waiting)
            {
                var free = candidates.Where(c => !LinkedLibrary.Contains(c.Id)).ToList();
                var released = false;
                if (isKept) Kept.Add(new IpodReviewItem(song, free, KeptBefore: true));
                else
                {
                    Review.Add(new IpodReviewItem(song, free));
                    if (Choice(song) == ReviewChoice.Remove)
                    {
                        RemoveSong(song);
                        released = IsTicked(Remove[^1].Item1);
                    }
                }
                if (!released)
                    foreach (var c in free)
                    {
                        HeldForReview.Add(c.Id);
                        if (!isKept) HeldInReview.Add(c.Id);
                    }
            }
            RemovedDuplicates();
        }

        /// <summary>
        /// "Remove" chosen for a song that looks like one that stays linked: an extra copy too, so its plays and its places in
        /// playlists go to the one that stays, as when it is paired.
        /// </summary>
        private void RemovedDuplicates()
        {
            var removed = Review.Where(r => Choice(r.OnIpod) == ReviewChoice.Remove)
                .Select(r => r with { Candidates = Unplaced.First(u => u.Item1.DbTrackId == r.OnIpod.DbTrackId).Item2 }).ToList();
            if (removed.Count == 0) return;
            var byPid = IpodSongs.ToDictionary(p => p.DbTrackId);
            var linked = Links.ToDictionary(l => l.Value.LibraryId, l => byPid[l.Key]);
            var likely = IpodLikelyDuplicates.Find(removed, In.Library, linked);
            foreach (var r in removed)
                if (likely[r.OnIpod.DbTrackId] is { Song: { } stays } && linked.ContainsKey(stays.Id)) Extra.Add((r.OnIpod, stays.Id));
        }

        private ReviewChoice Choice(IpodTrack song) => In.ReviewChoices.GetValueOrDefault(song.DbTrackId, ReviewChoice.Keep);

        /// <summary>
        /// Linked songs: removed when no longer chosen (a hand-paired link is kept), else replaced, updated or left
        /// alone (decision 2).
        /// </summary>
        public void PlanLinkedSongs()
        {
            foreach (var song in IpodSongs)
            {
                if (!Links.TryGetValue(song.DbTrackId, out var link)) continue;
                var t = ById[link.LibraryId];
                if (!In.Chosen.Contains(t.Id))
                {
                    if (!Paired.Contains(song.DbTrackId)) RemoveSong(song);
                }
                else if (link.Last is null)
                {
                    // Found again after being removed and added back: a different audio file (an upgraded rip) is sent
                    // as new audio. The plays baseline stays "no last sync", so the iPod's plays since then aren't lost.
                    if (RelinkedFrom.TryGetValue(song.DbTrackId, out var old)
                        && (old.AudioKey != IpodSongFacts.AudioKey(t) || old.LyricsHash != t.LyricsHash))
                    {
                        if (WhyNot(t) is { } reason) Skipped.Add((t, PlanOf(t), reason));
                        else ReplaceSong(t, song);
                    }
                    else if (DiffersOnIpod(t, song)) Update.Add((Item($"update:{t.Id}", Label(t), 0), t, song));
                }
                else PlanChanges(t, song, link.Last);
            }
        }

        private void PlanChanges(Track t, IpodTrack song, IpodSongLink last)
        {
            var fileChanged = last.FileSize != t.FileSize || last.FileModifiedUtc != t.FileModifiedUtc;
            var coverChanged = false;
            if (fileChanged)
            {
                var cover = CoverNow[t.Id] = In.CoverHash(t);
                // Never looked at before: the file may have changed for another reason (its stars are written into it), so the cover counts
                // as new only when the iPod shows none.
                coverChanged = last.CoverHash is { } known ? (cover ?? IpodSongLink.NoCover) != known : cover is not null && !song.HasArtwork;
                if (coverChanged) NewCovers[t.Id] = cover;
            }
            var audioChanged = last.AudioKey != IpodSongFacts.AudioKey(t) || last.LyricsHash != t.LyricsHash;
            if (audioChanged)
            {
                if (WhyNot(t) is { } reason)
                {
                    NewCovers.Remove(t.Id);
                    Skipped.Add((t, PlanOf(t), reason));
                }
                else ReplaceSong(t, song);
                return;
            }
            // Same audio, but the format setting now wants it sent differently (spec "Changing the format later"). Only
            // links Wheelhouse sent with a known format: a link without SentAs is never re-converted. An unticked
            // re-convert stays listed (so it can be ticked again) and the song's other changes go as usual.
            if (last.SentAs is { } sentAs && sentAs != FormatInfo.SentAsKey(PlanOf(t)) && WhyNot(t) is null)
            {
                ReplaceSong(t, song, ReconvertKey(t.Id));
                if (IsTicked(Replace[^1].Item1)) return;
            }
            if (coverChanged || last.TagHash != IpodSongFacts.TagHash(t))
                Update.Add((Item($"update:{t.Id}", Label(t), 0), t, song));
            else if (fileChanged)
                FileOnly.Add(t.Id);
        }

        /// <summary>
        /// Safety net: a chosen, unlinked library song that matches an iPod song whose removal is unticked (so it stays on
        /// the iPod) is not added, so the iPod never ends up with the song twice.
        /// </summary>
        public void HoldBackForKeptRemovals()
        {
            var staying = Remove.Where(r => !IsTicked(r.Item1)).Select(r => r.Item2).ToList();
            if (staying.Count == 0) return;
            var free = In.Library.Where(t => In.Chosen.Contains(t.Id) && !LinkedLibrary.Contains(t.Id) && !HeldForReview.Contains(t.Id)).ToList();
            var result = IpodMatcher.Match(free, staying);
            foreach (var (_, t) in result.Linked) HeldForRemoval.Add(t.Id);
            foreach (var (_, candidates) in result.Ambiguous)
                foreach (var t in candidates) HeldForRemoval.Add(t.Id);
            // By file too (a hand-paired song's tags differ by design): the same path, or the same size and audio.
            var oldLinks = staying.Select(p => RecordLinks.GetValueOrDefault(p.DbTrackId)).OfType<IpodSongLink>().ToList();
            if (oldLinks.Count == 0) return;
            var paths = oldLinks.Where(l => l.LibraryPath is not null).Select(l => l.LibraryPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sizes = oldLinks.Select(l => (l.FileSize, l.AudioKey)).ToHashSet();
            foreach (var t in free)
                if (paths.Contains(t.Path) || sizes.Contains((t.FileSize, IpodSongFacts.AudioKey(t))))
                    HeldForRemoval.Add(t.Id);
        }

        /// <summary>Chosen songs not on the iPod: added if copyable, otherwise listed with the reason.</summary>
        public void PlanNewSongs()
        {
            foreach (var t in In.Library)
            {
                if (!In.Chosen.Contains(t.Id) || LinkedLibrary.Contains(t.Id)) continue;
                if (HeldForRemoval.Contains(t.Id))
                    Skipped.Add((t, PlanOf(t), "it may already be on the iPod as a song you chose not to remove"));
                else if (HeldForReview.Contains(t.Id))
                    Skipped.Add((t, PlanOf(t), HeldInReview.Contains(t.Id)
                        ? "it may already be on the iPod; choose in Review first"
                        : "it may be the iPod song you chose to keep, so it isn't added again; change that in Review"));
                else if (WhyNot(t) is { } reason)
                    Skipped.Add((t, PlanOf(t), reason));
                else
                    AddSong(t);
            }
        }

        /// <summary>
        /// Plays, last played and ratings for every linked song (task 11). An extra copy that is being removed hands its own to
        /// the song that stays: the higher play count (as for a first match, shared history isn't counted twice), the later
        /// last played, and its rating if that song has none.
        /// </summary>
        public void PlanPlays()
        {
            var stale = In.Record?.LoadedFromBackup == true;
            var removed = RemovedTicked();
            var extra = Extra.Where(x => removed.Contains(x.Song.DbTrackId)).ToLookup(x => x.LibraryId, x => x.Song);
            foreach (var song in IpodSongs)
            {
                if (!Links.TryGetValue(song.DbTrackId, out var link)) continue;
                var t = ById[link.LibraryId];
                var library = new SideValues(t.Rating, t.PlayCount, IpodTrackMapper.UnixSeconds(t.LastPlayedUtc), IpodTrackMapper.ResumeOf(t));
                var ipod = new SideValues(song.Rating, (int)Math.Min(song.PlayCount, int.MaxValue),
                    MacTime.ToUnix(song.LastPlayedRaw, In.DeviceZone, In.Ipod.HeaderTimeZoneOffset), t.IsMusic ? 0 : song.BookmarkMs);
                // A record read from a backup may be older than the last sync: treating the library's count as the
                // last-sync count makes the result max(library, iPod), so no plays are lost or counted twice.
                var last = link.Last is not { } l ? null
                    : new SideValues(l.Rating, stale ? t.PlayCount : l.PlayCount, l.LastPlayedUnix, l.ResumeMs);
                var outcome = PlaysAndRatings.Resolve(library, ipod, last);
                foreach (var copy in extra[t.Id])
                    outcome = PlaysAndRatings.WithExtraCopy(outcome, library.Rating, new SideValues(copy.Rating,
                        (int)Math.Min(copy.PlayCount, int.MaxValue), MacTime.ToUnix(copy.LastPlayedRaw, In.DeviceZone, In.Ipod.HeaderTimeZoneOffset)));
                Outcomes[song.DbTrackId] = outcome;
                if (outcome.Library != library || outcome.Ipod != ipod) Plays.Add(new IpodPlaysChange(t, song, outcome, ipod, library));
            }
        }

        /// <summary>Library ids of the songs on the iPod after this sync (ticked removals gone, ticked adds in).</summary>
        public HashSet<long> OnIpodAfter()
        {
            var removed = RemovedTicked();
            var after = Links.Where(l => !removed.Contains(l.Key)).Select(l => l.Value.LibraryId).ToHashSet();
            foreach (var (item, t) in Add) if (IsTicked(item)) after.Add(t.Id);
            return after;
        }

        public IpodSyncPlan Finish(IReadOnlyList<IpodPlaylistPlan> playlists)
        {
            var (add, remove, free, big) = Space();
            var byPid = IpodSongs.ToDictionary(p => p.DbTrackId);
            var newLinks = NewLinks();
            return new IpodSyncPlan
            {
                Add = Add, Update = Update, Remove = Remove,
                ReplaceAudio = Replace.Where(r => !r.Item1.Key.StartsWith("reconvert:", StringComparison.Ordinal)).ToList(),
                Reconvert = Replace.Where(r => r.Item1.Key.StartsWith("reconvert:", StringComparison.Ordinal)).ToList(), Review = Review, Skipped = Skipped,
                Kept = Kept, ExtraCopies = Extra.ToDictionary(x => x.Song.DbTrackId, x => x.LibraryId),
                PlaysAndRatings = Plays, Playlists = playlists, NewLinks = newLinks, LinksAfter = LinksAfter(newLinks),
                NewCoverHashes = NewCovers, Formats = Formats, OnIpod = Links.ToDictionary(l => l.Value.LibraryId, l => byPid[l.Key]),
                BytesToAdd = add, BytesToRemove = remove, FreeAfter = free, IsBigRemoval = big,
                SnapshotFingerprint = In.Ipod.Fingerprint,
                Warning = AnyForcedUnticked
                    ? "Most of the songs Wheelhouse put on this iPod aren't in your library any more. Nothing will be removed unless you select it."
                    : null,
            };
        }

        /// <summary>
        /// Free after = free + removed + old size of replaced − added − new size of replaced (ticked items only). Added and
        /// new sizes are the items' bytes: the file size for a copy, the estimate for a conversion.
        /// </summary>
        private (long Add, long Remove, long FreeAfter, bool Big) Space()
        {
            var add = Add.Where(a => IsTicked(a.Item1)).Sum(a => a.Item1.Bytes);
            var removing = Remove.Where(r => IsTicked(r.Item1)).ToList();
            var remove = removing.Sum(r => (long)r.Item2.Size);
            var replaced = Replace.Where(r => IsTicked(r.Item1)).ToList();
            var oldBytes = replaced.Sum(r => (long)r.Item3.Size);
            var newBytes = replaced.Sum(r => r.Item1.Bytes);
            var free = In.Ipod.FreeBytes + remove + oldBytes - add - newBytes;
            var big = removing.Count > 25 || (long)removing.Count * 20 > IpodSongs.Count;
            return (add, remove, free, big);
        }
    }
}
