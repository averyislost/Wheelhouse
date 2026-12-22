using System.Buffers.Binary;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;
using static Wheelhouse.SelfTest.IpodSyncRunnerTests;

namespace Wheelhouse.SelfTest;

/// <summary>Audiobooks and podcasts in a sync: what is chosen, whole syncs on a fake iPod, and the page's two check boxes.</summary>
public static class IpodSpokenTests
{
    private const string Feed = "https://example.test/harbour.xml";

    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod sync: audiobooks and podcasts (fake iPod):");
        Places(t);
        Choosing(t, dir);
        WholeSyncs(t, dir);
        Page(t, dir).GetAwaiter().GetResult();
    }

    private static void Places(Check t)
    {
        static long Of(long library, long ipod, long? last, long libraryPlayed = 0, long ipodPlayed = 0)
        {
            var o = PlaysAndRatings.Resolve(new SideValues(0, 0, libraryPlayed, library), new SideValues(0, 0, ipodPlayed, ipod),
                last is { } l ? new SideValues(0, 0, 0, l) : null);
            return o.Library.ResumeMs == o.Ipod.ResumeMs ? o.Library.ResumeMs : -1;
        }
        t.Equal("place: moved on the iPod only", 9000L, Of(5000, 9000, 5000));
        t.Equal("place: moved in Wheelhouse only", 9000L, Of(9000, 5000, 5000));
        t.Equal("place: finished on the iPod", 0L, Of(5000, 0, 5000));
        t.Equal("place: moved on both, the one played last", 7000L, Of(7000, 9000, 5000, libraryPlayed: 20, ipodPlayed: 10));
        t.Equal("place: the first time a place beats none", 7000L, Of(7000, 0, null));
    }

    /// <summary>Two audiobook parts and three episodes of two shows, on top of the rig's songs.</summary>
    private static (Track[] Book, Track[] Episodes) AddSpoken(Rig r)
    {
        Track Make(long id, Action<Track> change)
        {
            var track = r.Scenario.File(id);
            WriteMp3(track.Path, (int)(id % 5));
            track.FileSize = new FileInfo(track.Path).Length;
            change(track);
            r.Library.AddOrUpdateFromScan([track]);
            return r.Library.Get(track.Id)!;
        }
        Track Part(long id, int n) => Make(id, x => { x.Title = $"Part {n}"; x.Artist = "A Writer"; x.Album = "The Long Book"; x.Genre = "Audiobook"; x.TrackNumber = n; });
        Track Episode(long id, string show, int n) => Make(id, x =>
        {
            x.Title = $"Episode {n}"; x.Artist = "A Host"; x.Album = show; x.Genre = "Podcast"; x.TrackNumber = n; x.DiscNumber = 2;
            x.Episode = new EpisodeInfo { Feed = Feed + show.Length, Guid = $"guid-{id}", Description = new string('d', 300), PublishedUtc = new DateTime(2026, 5, n, 0, 0, 0, DateTimeKind.Utc) };
        });
        return ([Part(301, 1), Part(302, 2)], [Episode(311, "Harbour Radio", 1), Episode(312, "Knots", 1), Episode(313, "Harbour Radio", 2)]);
    }

    private static void Choosing(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2], 0, withPlayCounts: false);
        var (book, episodes) = AddSpoken(r);
        var library = r.Library;
        long[] books = [.. book.Select(x => x.Id)], shows = [.. episodes.Select(x => x.Id)], music = [r.Songs[1].Id, r.Songs[2].Id];
        bool Is(IpodSyncMode mode, IpodSelection sel, bool podcasts, params long[][] ids) =>
            IpodSyncSelection.Chosen(library, mode, sel, podcasts).SetEquals(ids.SelectMany(x => x));

        t.True("chosen: the entire library with audiobooks and podcasts", Is(IpodSyncMode.EntireLibrary, new IpodSelection(), true, music, books, shows));
        t.True("chosen: … without audiobooks", Is(IpodSyncMode.EntireLibrary, new IpodSelection { SkipAudiobooks = true }, true, music, shows));
        t.True("chosen: … on an iPod without a Podcasts menu", Is(IpodSyncMode.EntireLibrary, new IpodSelection(), false, music, books));
        t.True("chosen: nothing ticked still has the audiobooks and podcasts", Is(IpodSyncMode.Selected, new IpodSelection { ArtistsLinked = true }, true, books, shows));
        var list = library.CreatePlaylist("Mixed");
        library.AddToPlaylist(list.Id, [music[0], books[0], shows[0]]);
        var off = new IpodSelection { ArtistsLinked = true, SkipAudiobooks = true, SkipPodcasts = true, PlaylistIds = [list.Id], Genres = ["Audiobook"] };
        t.True("chosen: off means none, not even from a ticked playlist or genre", Is(IpodSyncMode.Selected, off, true, [music[0]]));
        var rows = IpodSyncSelection.PickerRows(library, new IpodSelection { ArtistsLinked = true });
        t.True("picker: only music", rows.Artists.All(a => a.Label is not ("A Writer" or "A Host")) && rows.Albums.All(a => !a.Label.StartsWith("The Long Book"))
            && rows.Genres.All(g => g.Label is not ("Audiobook" or "Podcast")));
        t.True("the choice survives a copy", off.Clone() is { SkipAudiobooks: true, SkipPodcasts: true });
    }

    private static IpodTrack? Find(Rig r, string title, string album) =>
        ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB"))).Tracks.SingleOrDefault(x => x.Title == title && x.Album == album);

    private static (IpodSyncPlan Plan, IpodSyncResult Result) Sync(Rig r, IpodSyncMode mode = IpodSyncMode.EntireLibrary, IpodSelection? selection = null)
    {
        var input = Input(r, mode, selection: selection);
        var plan = IpodSyncPlanner.Plan(input);
        return (plan, r.Runner.Run(r.Root, plan, input));
    }

    /// <summary>The Play Counts file an iPod writes: one entry per song, here only with places and plays.</summary>
    private static void WritePlayCounts(Rig r, Dictionary<ulong, (uint Plays, uint LastPlayedRaw, uint PlaceMs)> played)
    {
        var folder = Path.Combine(r.Root, "iPod_Control", "iTunes");
        var tracks = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(folder, "iTunesDB"))).Tracks;
        var file = new byte[96 + 28 * tracks.Count];
        "mhdp"u8.CopyTo(file);
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
        Put(4, 96); Put(8, 28); Put(12, (uint)tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            var p = tracks[i];
            var (plays, last, place) = played.TryGetValue(p.DbTrackId, out var v) ? v : (0, p.LastPlayedRaw, p.BookmarkMs);
            var at = 96 + 28 * i;
            Put(at, plays); Put(at + 4, last); Put(at + 8, place); Put(at + 12, p.Rating);
        }
        File.WriteAllBytes(Path.Combine(folder, "Play Counts"), file);
    }

    private static void WholeSyncs(Check t, string dir)
    {
        using var r = MakeRig(dir, Enumerable.Range(1, 12).ToList(), 0, withPlayCounts: false);
        var (book, episodes) = AddSpoken(r);
        r.Library.Update([book[0].Id], x => x.ResumeMs = 42_000);
        var (plan, first) = Sync(r);
        t.True("sync: books and episodes are added", first.Synced && plan.Add.Count == 5, $"{plan.Add.Count} · {first.Message} {string.Join(" | ", first.Problems)}");
        var part = Find(r, "Part 1", "The Long Book");
        var episode = Find(r, "Episode 2", "Harbour Radio");
        t.True("sync: an audiobook is one on the iPod, with its place", part is { Kind: IpodMediaKind.Audiobook, BookmarkMs: 42_000 }, part?.MediaType.ToString());
        t.True("sync: an episode is a podcast with its show, feed and a short description", episode is { Kind: IpodMediaKind.Podcast }
            && episode.Strings[MhodType.Show] == "Harbour Radio" && episode.Strings[MhodType.Subtitle].Length == 255);
        var db = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(r.Root, "iPod_Control", "iTunes", "iTunesDB")));
        var podcasts = db.Playlists.Single(p => p.Dataset == 3 && p.Kind == IpodPlaylistKind.Podcasts);
        t.True("sync: the Podcasts list has two shows and three episodes", podcasts.Items.Count(i => i.IsGroup) == 2 && podcasts.Items.Count(i => !i.IsGroup) == 3);
        t.True("sync: the iPod's songs stay music", db.Tracks.Count(x => x.Kind == IpodMediaKind.Music) == 12);
        var again = IpodSyncPlanner.Plan(Input(r));
        t.True("sync: then everything is up to date", again.Add.Count + again.Update.Count + again.Remove.Count + again.Replacements.Count() +again.PlaysAndRatings.Count + again.Review.Count == 0);
        t.True("On This iPod: Wheelhouse's own Podcasts list isn't offered", IpodContents.Make(IPod.Device.IpodSnapshot.Read(r.Root), r.Library.Snapshot(), [],
            r.Records.Load(Identity)).Playlists.All(p => p.Kind != IpodPlaylistKind.Podcasts));

        // Listened to on the iPod: the place moves on, and an episode is finished.
        r.Library.Update([episodes[2].Id], x => x.ResumeMs = 5_000);
        Sync(r);
        t.True("place: from Wheelhouse to the iPod", Find(r, "Episode 2", "Harbour Radio")!.BookmarkMs == 5_000);
        WritePlayCounts(r, new() { [part!.DbTrackId] = (0, 0, 77_000), [episode!.DbTrackId] = (1, 3_900_000_000, 0) });
        var (heard, result) = Sync(r);
        t.True("place: from the iPod to Wheelhouse", result.Synced && r.Library.Get(book[0].Id)!.ResumeMs == 77_000 && heard.PlaysAndRatings.Count == 2,
            $"{r.Library.Get(book[0].Id)!.ResumeMs} · {heard.PlaysAndRatings.Count} · {result.Message}");
        t.True("place: a finished episode counts as played, from the start", r.Library.Get(episodes[2].Id) is { ResumeMs: 0, PlayCount: 1 });
        t.True("place: kept on the iPod", Find(r, "Part 1", "The Long Book")!.BookmarkMs == 77_000);

        // Turned into another kind in Get Info.
        r.Library.Update([book[1].Id], x => x.KindChoice = MediaKind.Music);
        var (kinds, _) = Sync(r);
        t.True("kind: a changed media kind is an update", kinds.Update.Count == 1 && Find(r, "Part 2", "The Long Book")!.Kind == IpodMediaKind.Music);

        // An episode deleted from the library leaves the iPod in Selected mode too; music isn't touched by that.
        r.Library.Remove([episodes[1].Id]);
        var ticks = new IpodSelection { ArtistsLinked = true, SongIds = [.. r.Songs.Values.Select(x => x.Id), book[1].Id] };
        var (gone, removed) = Sync(r, IpodSyncMode.Selected, ticks);
        t.True("selected: a deleted episode leaves the iPod", removed.Synced && gone.Remove.Count == 1 && gone.Review.Count == 0 && Find(r, "Episode 1", "Knots") is null,
            $"{gone.Remove.Count} removed, {gone.Review.Count} to review");
        ticks.SkipPodcasts = true;
        var (none, _) = Sync(r, IpodSyncMode.Selected, ticks);
        t.True("podcasts off: the episodes leave, the book and the music stay", none.Remove.Count == 2 && Find(r, "Part 1", "The Long Book") is not null
            && Find(r, "Episode 1", "Harbour Radio") is null);
        t.True("podcasts off: remembered for this iPod", r.Records.Load(Identity) is { } saved && saved.Songs.Count == 14);
    }

    private static async Task Page(Check t, string dir)
    {
        using var r = MakeRig(dir, [1, 2, 3], 0, withPlayCounts: false);
        AddSpoken(r);
        var access = new WrappedAccess(TestAccess.For(r, r.Runner, []));
        using (var page = TestPage.For(r, access, new PlanSpy()))
        {
            await TestPage.LoadAsync(page);
            t.True("page: both boxes start on", page is { SyncsAudiobooks: true, SyncsPodcasts: true, HasPodcasts: true } && page.Plan!.Add.Count == 5, page.Plan?.Add.Count.ToString());
            var add = page.Line(IpodPreviewKind.Add)!;
            t.Equal("overview: books and episodes aren't called songs", "Add 2 audiobook files and 3 podcast episodes", add.Title);
            t.True("overview: … nor under their show or book", add.Children.All(c => !c.Detail!.Contains("song"))
                && add.Children.Any(c => c.Detail!.EndsWith("podcast episodes")), string.Join(" | ", add.Children.Select(c => c.Detail)));
            page.TickOverview(add.Leaves().First(l => l.Title.StartsWith("Episode")), false);
            await page.WhenIdleAsync();
            t.Equal("overview: an unticked episode is counted out", "Add 2 audiobook files and 2 of 3 podcast episodes", page.Line(IpodPreviewKind.Add)!.Title);
            page.SyncsPodcasts = false;
            await page.WhenIdleAsync();
            t.True("page: podcasts off plans none", page.Plan!.Add.Count == 2);
            t.Equal("overview: only books left", "Add 2 audiobook files", page.Line(IpodPreviewKind.Add)!.Title);
            t.True("page: … and is saved", r.Records.Load(Identity) is { Selection: { SkipPodcasts: true, SkipAudiobooks: false } });
        }
        using var second = TestPage.For(r, access, new PlanSpy());
        await TestPage.LoadAsync(second);
        t.True("page: opened again, podcasts are still off", second is { SyncsAudiobooks: true, SyncsPodcasts: false } && second.Plan!.Add.Count == 2);
    }
}
