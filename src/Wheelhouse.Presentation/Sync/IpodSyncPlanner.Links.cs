using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

public static partial class IpodSyncPlanner
{
    /// <summary>A tag hash that never matches, so a change the user unticked is offered again next time.</summary>
    public const string NotSent = "";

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
            var links = new List<IpodSongLink>();
            foreach (var song in IpodSongs)
            {
                if (!Links.TryGetValue(song.DbTrackId, out var link) || link.Last is not null || removed.Contains(song.DbTrackId)) continue;
                var t = ById[link.LibraryId];
                var after = WithPlays(Facts(t, song.DbTrackId, coverHash: null), Outcomes[song.DbTrackId].Ipod);
                if (untickedUpdates.Contains(t.Id)) after.TagHash = NotSent;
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
            var sent = Update.Where(u => IsTicked(u.Item1)).Select(u => u.Item2.Id)
                .Concat(Replace.Where(r => IsTicked(r.Item1)).Select(r => r.Item2.Id)).ToHashSet();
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
                result.Add(WithPlays(kept, Outcomes[song.DbTrackId].Ipod));
            }
            foreach (var (item, t) in Add)
                if (IsTicked(item))
                    result.Add(WithPlays(Facts(t, 0, coverHash: null),
                        new SideValues(t.Rating, t.PlayCount, IpodTrackMapper.UnixSeconds(t.LastPlayedUtc))));
            return result;
        }

        private static IpodSongLink Facts(Track t, ulong persistentId, string? coverHash) => new()
        {
            IpodPersistentId = persistentId,
            LibraryTrackId = t.Id,
            FileSize = t.FileSize,
            FileModifiedUtc = t.FileModifiedUtc,
            AudioKey = IpodSongFacts.AudioKey(t),
            LyricsHash = t.LyricsHash,
            TagHash = IpodSongFacts.TagHash(t),
            CoverHash = coverHash,
        };

        private static IpodSongLink Clone(IpodSongLink l) => new()
        {
            IpodPersistentId = l.IpodPersistentId, LibraryTrackId = l.LibraryTrackId, FileSize = l.FileSize,
            FileModifiedUtc = l.FileModifiedUtc, AudioKey = l.AudioKey, LyricsHash = l.LyricsHash, TagHash = l.TagHash,
            CoverHash = l.CoverHash, Rating = l.Rating, PlayCount = l.PlayCount, LastPlayedUnix = l.LastPlayedUnix, HandPaired = l.HandPaired,
        };

        private static IpodSongLink WithPlays(IpodSongLink l, SideValues v)
        {
            l.Rating = v.Rating;
            l.PlayCount = v.PlayCount;
            l.LastPlayedUnix = v.LastPlayedUnix;
            return l;
        }
    }
}
