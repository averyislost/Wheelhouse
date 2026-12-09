using System.Security.Cryptography;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.SelfTest;

/// <summary>Reading what's on an iPod without writing anything to it.</summary>
public static class IpodSnapshotTests
{
    public static void Run(Check t, string dir, byte[] guid)
    {
        Console.WriteLine("iPod read-only snapshot (fake iPod):");
        var mm = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        var playCounts = File.ReadAllBytes(Path.Combine(dir, "play-counts.bin"));
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-snapshot-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var n = 0;
            string MakeIpod(bool withPlayCounts = true)
            {
                var root = Path.Combine(work, $"iPod{n++}");
                var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
                Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", "F00"));
                File.WriteAllText(Path.Combine(root, "iPod_Control", "Music", "F00", "T001.mp3"), "song 1");
                File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), mm);
                if (withPlayCounts) File.WriteAllBytes(Path.Combine(itunes, "Play Counts"), playCounts);
                return root;
            }
            static string TreeHash(string root)
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var f in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                {
                    sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(root, f) + "\n"));
                    if (File.Exists(f)) sha.AppendData(File.ReadAllBytes(f));
                }
                return Convert.ToHexString(sha.GetHashAndReset());
            }

            var ipod = MakeIpod();
            var before = TreeHash(ipod);
            var snap = IpodSnapshot.Read(ipod);
            t.True("reading a snapshot changes nothing on the iPod", TreeHash(ipod) == before);
            t.True("pending Play Counts are noticed", snap.HasPendingPlayCounts);
            t.True("no recovery needed on a clean iPod", !snap.NeedsRecovery);
            t.True("no blocker on a clean iPod", snap.Blocker is null);
            t.True("free space and capacity are reported", snap.FreeBytes > 0 && snap.CapacityBytes > 0);

            var doc = ITunesDbDocument.Load(mm);
            t.True("the plays fixture merges at least one song", doc.MergePlayCounts(playCounts) > 0);
            var expected = ITunesDbReader.Read(doc.Write(null));
            var unmerged = ITunesDbReader.Read(mm);
            t.Equal("same number of songs as the merged database", expected.Tracks.Count, snap.Database.Tracks.Count);
            t.True("each song's plays, rating, last played and skips match the merged database", expected.Tracks.All(e =>
            {
                var s = snap.Database.Tracks.Single(x => x.TrackId == e.TrackId);
                return s.PlayCount == e.PlayCount && s.Rating == e.Rating && s.LastPlayedRaw == e.LastPlayedRaw && s.SkipCount == e.SkipCount;
            }));
            t.True("merged play counts went up for some songs", snap.Database.Tracks.Any(s =>
                s.PlayCount > unmerged.Tracks.Single(u => u.TrackId == s.TrackId).PlayCount));
            t.Equal("header time zone offset matches the database", ITunesDbDocument.Load(mm).HeaderTimeZoneOffset, snap.HeaderTimeZoneOffset);

            var again = IpodSnapshot.Read(ipod);
            t.Equal("fingerprint is stable for an unchanged iPod", snap.Fingerprint, again.Fingerprint);
            File.AppendAllText(Path.Combine(ipod, "iPod_Control", "Music", "F00", "T001.mp3"), "more");
            t.Equal("a song file change doesn't alter the fingerprint", snap.Fingerprint, IpodSnapshot.Read(ipod).Fingerprint);
            var pc = Path.Combine(ipod, "iPod_Control", "iTunes", "Play Counts");
            var changedPc = (byte[])playCounts.Clone();
            changedPc[^1] ^= 1;
            File.WriteAllBytes(pc, changedPc);
            t.True("fingerprint changes when Play Counts changes", IpodSnapshot.Read(ipod).Fingerprint != snap.Fingerprint);
            File.Delete(pc);
            t.True("fingerprint changes when Play Counts is gone", IpodSnapshot.Read(ipod).Fingerprint != snap.Fingerprint);
            var changedDb = (byte[])mm.Clone();
            changedDb[^1] ^= 1;
            File.WriteAllBytes(pc, playCounts);
            File.WriteAllBytes(Path.Combine(ipod, "iPod_Control", "iTunes", "iTunesDB"), changedDb);
            t.True("fingerprint changes when the iTunesDB changes", IpodSnapshot.Read(ipod).Fingerprint != snap.Fingerprint);

            var none = IpodSnapshot.Read(MakeIpod(withPlayCounts: false));
            t.True("no Play Counts file means nothing pending", !none.HasPendingPlayCounts);
            t.True("without Play Counts the songs are as stored", none.Database.Tracks.All(s =>
                s.PlayCount == unmerged.Tracks.Single(u => u.TrackId == s.TrackId).PlayCount));

            var recovering = MakeIpod();
            var rec = Path.Combine(recovering, IpodTransaction.RecoveryFolder);
            Directory.CreateDirectory(rec);
            File.WriteAllText(Path.Combine(rec, "pending.txt"), "left over");
            var recBefore = TreeHash(recovering);
            var recSnap = IpodSnapshot.Read(recovering);
            t.True("a leftover recovery folder is reported", recSnap.NeedsRecovery);
            t.True("nothing is recovered or changed while reading", TreeHash(recovering) == recBefore);

            var emptyRec = MakeIpod();
            Directory.CreateDirectory(Path.Combine(emptyRec, IpodTransaction.RecoveryFolder));
            t.True("an empty recovery folder needs no recovery", !IpodSnapshot.Read(emptyRec).NeedsRecovery);

            var damagedIpod = MakeIpod();
            File.WriteAllBytes(Path.Combine(damagedIpod, "iPod_Control", "iTunes", "Play Counts"), playCounts[..(playCounts.Length / 2)]);
            var damagedBefore = TreeHash(damagedIpod);
            var damagedSnap = IpodSnapshot.Read(damagedIpod);
            t.True("a truncated Play Counts file is reported as a blocker", damagedSnap.Blocker?.Contains("Play Counts file is damaged") == true);
            t.True("a damaged Play Counts file still counts as pending", damagedSnap.HasPendingPlayCounts);
            t.True("with damaged Play Counts the database is unmerged", damagedSnap.Database.Tracks.All(s =>
                s.PlayCount == unmerged.Tracks.Single(u => u.TrackId == s.TrackId).PlayCount));
            t.True("a damaged Play Counts iPod is left untouched", TreeHash(damagedIpod) == damagedBefore);

            // A dataset 2 that disagrees with dataset 3 is repaired by every save; the snapshot shows the repaired playlists.
            var mismatch = MakeIpod();
            var mismatchDb = Path.Combine(mismatch, "iPod_Control", "iTunes", "iTunesDB");
            File.WriteAllBytes(mismatchDb, Hash58.Sign(File.ReadAllBytes(Path.Combine(dir, "mm-style.ds2-mismatch.itdb")), guid));
            var mismatchSnap = IpodSnapshot.Read(mismatch);
            IpodLibrarySave.Open(mismatch).Save(new IpodChangeSet(), guid);
            var saved = ITunesDbReader.ReadFile(mismatchDb);
            static string Lists(ITunesDatabase d) => string.Join("|", d.Playlists.Select(p =>
                $"{p.Dataset}/{p.Name}/{string.Join(",", p.Items.Select(i => i.TrackId))}"));
            t.Equal("snapshot playlists equal what a save writes (dataset 2 repaired)", Lists(saved), Lists(mismatchSnap.Database));

            var blocked = MakeIpod();
            File.WriteAllText(Path.Combine(blocked, "iPod_Control", "iTunes", "OTGPlaylistInfo"), "x");
            var blockedBefore = TreeHash(blocked);
            var blockedSnap = IpodSnapshot.Read(blocked);
            t.True("an On-The-Go playlist file is reported as a blocker", blockedSnap.Blocker is not null && blockedSnap.Blocker.Contains("OTGPlaylistInfo"));
            var openMessage = "";
            try { IpodLibrarySave.Open(blocked); } catch (NotSupportedException e) { openMessage = e.Message; }
            t.Equal("the blocker uses the same wording as Open", openMessage, blockedSnap.Blocker);
            t.True("a blocked iPod is left untouched", TreeHash(blocked) == blockedBefore);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}
