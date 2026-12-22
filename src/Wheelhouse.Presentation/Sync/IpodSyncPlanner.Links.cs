using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

public static partial class IpodSyncPlanner
{
    /// <summary>A tag hash that never matches, so a change the user unticked is offered again next time.</summary>
    public const string NotSent = "";

    /// <summary>A link with the library song's file facts as they are now. Plays, rating and how it was sent are left for the caller.</summary>
    internal static IpodSongLink Facts(Track t, ulong persistentId, string? coverHash) => new()
    {
        IpodPersistentId = persistentId,
        LibraryTrackId = t.Id,
        LibraryPath = t.Path,
        FileSize = t.FileSize,
        FileModifiedUtc = t.FileModifiedUtc,
        AudioKey = IpodSongFacts.AudioKey(t),
        LyricsHash = t.LyricsHash,
        TagHash = IpodSongFacts.TagHash(t),
        CoverHash = coverHash,
    };

    private sealed partial class Work
    {
        /// <summary>
        /// Links made in this plan (matcher or "Pair with"), with the values both sides hold after the sync. A link whose
        /// iPod song is being removed is left out; an unticked update stores <see cref="NotSent"/> as its tag hash.
        /// </summary>
        public List<IpodSongLink> NewLinks()
        {
            var removed = RemovedTicked();
            var untickedUpdates = Update.Where(u => !IsTicked(u.Item1)).Select(u => u.Item2.Id).ToHashSet();
            var replacedTicked = Replace.Where(r => IsTicked(r.Item1)).Select(r => r.Item2.Id).ToHashSet();
            var links = new List<IpodSongLink>();
            foreach (var song in IpodSongs)
            {
                if (!Links.TryGetValue(song.DbTrackId, out var link) || link.Last is not null || removed.Contains(song.DbTrackId)) continue;
                var t = ById[link.LibraryId];
                var after = WithPlays(Facts(t, song.DbTrackId, coverHash: null), Outcomes[song.DbTrackId].Ipod);
                if (untickedUpdates.Contains(t.Id)) after.TagHash = NotSent;
                // Found again after being removed and added back: unless new audio is really being sent, keep the old
                // audio facts, so a different audio file (an upgraded rip) is offered again next time.
                if (RelinkedFrom.TryGetValue(song.DbTrackId, out var old) && !replacedTicked.Contains(t.Id))
                {
                    // New audio was planned but not sent (unticked or can't be copied): no tags were sent either.
                    if (old.AudioKey != after.AudioKey || old.LyricsHash != after.LyricsHash) after.TagHash = NotSent;
                    after.AudioKey = old.AudioKey;
                    after.LyricsHash = old.LyricsHash;
                }
                if (replacedTicked.Contains(t.Id)) after.SentAs = FormatInfo.SentAsKey(Formats[t.Id]);
                after.HandPaired = Paired.Contains(song.DbTrackId);
                links.Add(after);
            }
            return links;
        }

        /// <summary>
        /// The record's song list after a fully successful sync of the ticked items: removed links dropped; kept links
        /// with refreshed plays/ratings and, for ticked updates/replacements or a changed file with nothing to send, the
        /// new file facts (unticked or skipped songs keep their old facts); new links; then one entry per ticked add with
        /// <see cref="IpodSongLink.IpodPersistentId"/> 0, filled in by the runner (see <see cref="IpodSyncPlan.LinksAfter"/>).
        /// </summary>
        public List<IpodSongLink> LinksAfter(IReadOnlyList<IpodSongLink> newLinks)
        {
            var removed = RemovedTicked();
            var made = newLinks.ToDictionary(l => l.IpodPersistentId);
            var replaced = Replace.Where(r => IsTicked(r.Item1)).Select(r => r.Item2.Id).ToHashSet();
            var sent = Update.Where(u => IsTicked(u.Item1)).Select(u => u.Item2.Id).Concat(replaced).ToHashSet();
            var result = new List<IpodSongLink>();
            foreach (var song in IpodSongs)
            {
                if (!Links.TryGetValue(song.DbTrackId, out var link) || removed.Contains(song.DbTrackId)) continue;
                if (link.Last is not { } last)
                {
                    if (made.TryGetValue(song.DbTrackId, out var fresh)) result.Add(fresh);
                    continue;
                }
                var t = ById[link.LibraryId];
                var refreshed = sent.Contains(t.Id) || FileOnly.Contains(t.Id);
                var cover = NewCovers.TryGetValue(t.Id, out var c) ? c : CoverNow.TryGetValue(t.Id, out var now) ? now : last.CoverHash;
                var kept = refreshed ? Facts(t, song.DbTrackId, cover) : Clone(last);
                kept.HandPaired = last.HandPaired;
                kept.SentAs = replaced.Contains(t.Id) ? FormatInfo.SentAsKey(Formats[t.Id]) : last.SentAs;
                result.Add(WithPlays(kept, Outcomes[song.DbTrackId].Ipod));
            }
            foreach (var (item, t) in Add)
                if (IsTicked(item))
                {
                    var added = WithPlays(Facts(t, 0, coverHash: null),
                        new SideValues(t.Rating, t.PlayCount, IpodTrackMapper.UnixSeconds(t.LastPlayedUtc), IpodTrackMapper.ResumeOf(t)));
                    added.SentAs = FormatInfo.SentAsKey(Formats[t.Id]);
                    result.Add(added);
                }
            return result;
        }

        private static IpodSongLink Clone(IpodSongLink l) => new()
        {
            IpodPersistentId = l.IpodPersistentId, LibraryTrackId = l.LibraryTrackId, LibraryPath = l.LibraryPath, FileSize = l.FileSize,
            FileModifiedUtc = l.FileModifiedUtc, AudioKey = l.AudioKey, LyricsHash = l.LyricsHash, TagHash = l.TagHash,
            CoverHash = l.CoverHash, Rating = l.Rating, PlayCount = l.PlayCount, LastPlayedUnix = l.LastPlayedUnix, HandPaired = l.HandPaired,
            SentAs = l.SentAs, ResumeMs = l.ResumeMs,
        };

        private static IpodSongLink WithPlays(IpodSongLink l, SideValues v)
        {
            l.Rating = v.Rating;
            l.PlayCount = v.PlayCount;
            l.LastPlayedUnix = v.LastPlayedUnix;
            l.ResumeMs = v.ResumeMs;
            return l;
        }
    }
}
