using Wheelhouse.IPod.Device;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>Device record save/load, file naming, damaged-file recovery and backups (made-up identity only).</summary>
public static class IpodDeviceRecordTests
{
    private const string Identity = "guid:0123456789abcdef";

    public static void Run(Check t)
    {
        Console.WriteLine("iPod device record:");
        var dir = Path.Combine(Path.GetTempPath(), "wheelhouse-devrec-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new IpodDeviceRecordStore(dir);
            t.True("no file: Load returns null", store.Load(Identity) is null);
            RoundTrip(t, store, dir);
            Recovery(t, store, dir);
            Backups(t, new IpodDeviceRecordStore(Path.Combine(dir, "b")), Path.Combine(dir, "b"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static IpodDeviceRecord Sample(int marker) => new()
    {
        LastSyncedUtc = new DateTime(2026, 12, 8, 10, 30, 0, DateTimeKind.Utc),
        Fingerprint = "fp-" + marker,
        Mode = IpodSyncMode.Selected,
        Selection = new IpodSelection { PlaylistIds = [7, 9], Artists = ["Pink Floyd"], Genres = ["Rock"], AlbumKeys = ["a\u001fb"] },
        EjectWhenDone = true,
        Songs =
        [
            new IpodSongLink
            {
                IpodPersistentId = ulong.MaxValue - 5, LibraryTrackId = 42, FileSize = 5_000_000_000,
                FileModifiedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), AudioKey = "Mp3|44100|320|180",
                LyricsHash = "ab", TagHash = "cd", CoverHash = "ef", Rating = 80, PlayCount = 3, LastPlayedUnix = 1_700_000_000,
            },
        ],
        Playlists = [new IpodPlaylistLink { IpodPlaylistId = ulong.MaxValue, LibraryPlaylistId = 12 }],
        KeptUnmatched = [1UL << 63, 5],
    };

    private static void RoundTrip(Check t, IpodDeviceRecordStore store, string dir)
    {
        store.Save(Identity, Sample(1));
        var r = store.Load(Identity)!;
        var s = Sample(1);
        t.True("round trip: top-level fields", r.Version == 1 && r.LastSyncedUtc == s.LastSyncedUtc && r.Fingerprint == "fp-1"
            && r.Mode == IpodSyncMode.Selected && r.EjectWhenDone);
        t.True("round trip: selection", r.Selection.PlaylistIds.SequenceEqual([7L, 9L]) && r.Selection.Artists.SequenceEqual(["Pink Floyd"])
            && r.Selection.Genres.SequenceEqual(["Rock"]) && r.Selection.AlbumKeys.SequenceEqual(["a\u001fb"]));
        var a = r.Songs.Single();
        var b = s.Songs.Single();
        t.True("round trip: song link", a.IpodPersistentId == b.IpodPersistentId && a.LibraryTrackId == 42 && a.FileSize == b.FileSize
            && a.FileModifiedUtc == b.FileModifiedUtc && a.AudioKey == b.AudioKey && a.LyricsHash == "ab" && a.TagHash == "cd"
            && a.CoverHash == "ef" && a.Rating == 80 && a.PlayCount == 3 && a.LastPlayedUnix == 1_700_000_000);
        t.True("round trip: playlist link and kept ids", r.Playlists.Single().IpodPlaylistId == ulong.MaxValue
            && r.Playlists.Single().LibraryPlaylistId == 12 && r.KeptUnmatched.SequenceEqual([1UL << 63, 5UL]));
        var name = Path.GetFileName(store.PathFor(Identity));
        t.Equal("file name is the file key", IpodIdentity.FileKey(Identity) + ".json", name);
        t.True("file name doesn't contain the identity", !name.Contains("0123456789abcdef", StringComparison.OrdinalIgnoreCase));
        t.True("file exists in the folder", File.Exists(Path.Combine(dir, name)));
    }

    private static void Recovery(Check t, IpodDeviceRecordStore store, string dir)
    {
        t.True("a normal load isn't marked as from a backup", store.Load(Identity)?.LoadedFromBackup == false);
        var json = File.ReadAllText(store.PathFor(Identity));
        t.True("enums are saved as words", json.Contains("\"Selected\"") && !json.Contains("\"Mode\": 1"));
        store.Save(Identity, Sample(2));
        store.Save(Identity, Sample(3));
        File.WriteAllText(store.PathFor(Identity), "{ not json");
        t.Equal("damaged main file: newest backup loads", "fp-2", store.Load(Identity)?.Fingerprint);
        t.True("a record from a backup is marked", store.Load(Identity)?.LoadedFromBackup == true);
        File.WriteAllText(store.PathFor(Identity), "");
        t.Equal("empty main file: newest backup loads", "fp-2", store.Load(Identity)?.Fingerprint);
        File.WriteAllText(store.PathFor(Identity), "{ not json");
        var before = Directory.GetFiles(dir, "*.bak*.json").Select(File.ReadAllText).ToList();
        store.Save(Identity, Sample(9));
        t.True("a damaged main file isn't rotated into the backups", Directory.GetFiles(dir, "*.bak*.json").Select(File.ReadAllText).SequenceEqual(before)
            && before.All(b => !b.Contains("not json")));
        var stem = Path.ChangeExtension(store.PathFor(Identity), null);
        File.WriteAllText(stem + ".bak1.json", "also damaged");
        File.WriteAllText(store.PathFor(Identity), "{ not json");
        t.Equal("damaged newest backup: next good one loads", "fp-1", store.Load(Identity)?.Fingerprint);
        File.WriteAllText(stem + ".bak2.json", "damaged too");
        t.True("every copy damaged: InvalidDataException", Throws<InvalidDataException>(() => store.Load(Identity)));
        store.Save(Identity, Sample(4));
        t.Equal("save after damage works", "fp-4", store.Load(Identity)?.Fingerprint);
        t.True("no stray temp file left", !Directory.GetFiles(dir, "*.tmp").Any());
        using (new FileStream(store.PathFor(Identity), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            t.True("locked main file: IOException, no fallback to a backup", Throws<IOException>(() => store.Load(Identity)));
            string? message = null;
            try { store.Load(Identity); }
            catch (IOException e) { message = e.Message; }
            // The page and IpodPageText look for exactly "Nothing was changed." to know the iPod wasn't touched.
            t.True("locked main file: the message says \"Nothing was changed.\" as a sentence", message is not null
                && message.Contains("Nothing was changed.") && message.EndsWith("Please try again."), message);
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    private static void Backups(Check t, IpodDeviceRecordStore store, string dir)
    {
        for (var i = 1; i <= 4; i++) store.Save(Identity, Sample(i));
        var backups = Directory.GetFiles(dir, "*.bak*.json");
        t.Equal("4 saves keep 3 backups", 3, backups.Length);
        var stem = Path.ChangeExtension(store.PathFor(Identity), null);
        t.True("backups hold fp-3, fp-2, fp-1 (newest first)", new[] { 1, 2, 3 }.Select(n => File.ReadAllText($"{stem}.bak{n}.json"))
            .Zip(new[] { "fp-3", "fp-2", "fp-1" }).All(p => p.First.Contains($"\"{p.Second}\"")));
        store.Save(Identity, Sample(5));
        t.Equal("5th save still keeps 3 backups", 3, Directory.GetFiles(dir, "*.bak*.json").Length);
        t.Equal("newest wins on load", "fp-5", store.Load(Identity)?.Fingerprint);
    }
}
