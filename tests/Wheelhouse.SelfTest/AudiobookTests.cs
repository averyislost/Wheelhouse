using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Playback;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.SelfTest;

/// <summary>Audiobooks and episodes in the app: which files are which, where they show, carrying on where they were left,
/// Shuffle and Get Info's media kind.</summary>
public static class AudiobookTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("audiobooks:");
        Kinds(t);
        Queue(t);
        GetInfo(t);
        await Pages(t);
        await Places(t);
    }

    private static Track T(string path, string genre = "", string album = "A", string title = "T") => new() { Path = path, Genre = genre, Album = album, Title = title, Artist = "X", DurationMs = 600_000 };

    private static void Kinds(Check t)
    {
        t.True("kind: .m4b is an audiobook, whatever its genre", T(@"C:\a.m4b", "Rock").Kind == MediaKind.Audiobook && T(@"C:\a.M4B").Kind == MediaKind.Audiobook);
        t.True("kind: by genre", T(@"C:\a.mp3", "Audiobook").Kind == MediaKind.Audiobook && T(@"C:\a.mp3", " audio books ").Kind == MediaKind.Audiobook && T(@"C:\a.mp3", "Podcast").Kind == MediaKind.Podcast);
        t.True("kind: everything else is music", T(@"C:\a.mp3", "Pop").IsMusic && T(@"C:\a.mp3").IsMusic && T(@"C:\m4b.mp3", "Audiobook Rock").IsMusic);
        var chosen = T(@"C:\a.m4b");
        new TagEdit { Kind = MediaKind.Music }.ApplyTo(chosen);
        t.True("kind: chosen by hand wins", chosen.IsMusic && chosen.KindChoice == MediaKind.Music);
        new TagEdit { Kind = MediaKind.Audiobook }.ApplyTo(chosen);
        t.True("kind: choosing what the file says forgets the choice", chosen.Kind == MediaKind.Audiobook && chosen.KindChoice is null);
        t.True("kind: books without an album are books of their own",
            LibraryQuery.Albums([T(@"C:\1.m4b", album: "", title: "One"), T(@"C:\2.m4b", album: "", title: "Two")]).Select(a => a.Title).Order().SequenceEqual(["One", "Two"]));
    }

    private static void Queue(Check t)
    {
        var q = new PlaybackQueue { NotInShuffle = id => id >= 100, Shuffle = true };
        q.Start([1, 2, 3, 100, 101], 0, "Mix");
        var heard = new List<long> { q.Current };
        while (q.PeekNext() != 0) { q.MoveNext(); heard.Add(q.Current); }
        t.True("shuffle: a mixed list leaves out books and episodes", heard.Order().SequenceEqual([1, 2, 3]));
        q.Start([1, 2, 100], 2, "Mix");
        t.Equal("shuffle: … but plays the one chosen", 100L, q.Current);
        q.Start([100, 101, 102, 103], 1, "Book", inOrder: true);
        var saved = q.SaveState()!;
        heard = [q.Current];
        while (q.PeekNext() != 0) { q.MoveNext(); heard.Add(q.Current); }
        t.True("shuffle: a book plays in order, and Shuffle stays on for later", heard.SequenceEqual([101, 102, 103]) && q.Shuffle);
        t.True("shuffle: in order is remembered", saved.InOrder && saved.Shuffle);
        q.Start([1, 2, 3], 0, "Music");
        t.True("shuffle: the next list is mixed again", !q.InOrder);
    }

    private static void GetInfo(Check t)
    {
        var one = new GetInfoViewModel([T(@"C:\a.mp3")]);
        t.True("get info: the kind", one.Kind == "Music" && !one.KindIsEdited && one.BuildEdit().Kind is null);
        one.Kind = "Audiobook";
        t.True("get info: a changed kind", one.KindIsEdited && one.BuildEdit().Kind == MediaKind.Audiobook && !one.BuildEdit().WritesFiles && !one.BuildEdit().IsEmpty);
        var two = new GetInfoViewModel([T(@"C:\a.mp3"), T(@"C:\b.m4b")]);
        t.True("get info: mixed kinds stay unless chosen", two.KindIsMixed && two.BuildEdit().Kind is null);
    }

    private sealed class Bench : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "wheelhouse-books-" + Guid.NewGuid().ToString("N")[..8]);
        public readonly MusicLibrary Library;
        public readonly FakePlayer Player = new() { Duration = TimeSpan.FromMinutes(10) };
        public readonly MainViewModel Vm;

        public Bench()
        {
            Library = new MusicLibrary(new LibraryStore(Path.Combine(_folder, "data")));
            var store = new SettingsStore(Path.Combine(_folder, "data"));
            Vm = new MainViewModel(Library, new LibraryScanner(Library), TagEditor.LibraryOnly(Library), Player, new FakeUi(), store.Load(), store);
        }

        public Track Add(string name, string genre = "", string album = "A")
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, [1]);
            Library.AddOrUpdateFromScan([T(path, genre, album, Path.GetFileNameWithoutExtension(name))]);
            return Library.GetByPath(path)!;
        }

        public Track Now(Track track) => Library.Get(track.Id)!;

        public void Dispose()
        {
            Vm.Dispose();
            Library.Dispose();
            Directory.Delete(_folder, true);
        }
    }

    private static async Task Pages(Check t)
    {
        using var b = new Bench();
        b.Add("song.mp3");
        b.Add("book 1.m4b", album: "Book");
        b.Add("book 2.m4b", album: "Book");
        b.Add("episode.mp3", "Podcast", "Show");
        b.Vm.Refresh();
        await b.Vm.WhenRefreshed;
        t.True("pages: Music lists music only", b.Vm.Tracks.Select(r => r.Title).SequenceEqual(["song"]));
        t.True("pages: the sidebar has both", b.Vm.LibrarySources.Select(s => s.Name).TakeLast(2).SequenceEqual(["Audiobooks", "Podcasts"]));
        b.Vm.SelectedSource = b.Vm.LibrarySources.First(s => s.Kind == SourceKind.Audiobooks);
        b.Vm.Refresh();
        await b.Vm.WhenRefreshed;
        t.True("pages: Audiobooks is a page of tiles", b.Vm.IsTilePage && !b.Vm.ShowSongList && b.Vm.CurrentTilePage!.StatusText.Contains("1"));
        b.Vm.SelectedSource = b.Vm.LibrarySources.First(s => s.Kind == SourceKind.Podcasts);
        t.True("pages: Podcasts has its own", b.Vm.IsPodcastsSource && !b.Vm.ShowSongList && !b.Vm.IsTilePage);
    }

    private static Task Places(Check t)
    {
        t.True("place: not at the very start or end", MainViewModel.PlaceToKeep(4000, 600_000) == 0 && MainViewModel.PlaceToKeep(597_000, 600_000) == 0 && MainViewModel.PlaceToKeep(90_500, 600_000) == 90_500);
        using var b = new Bench();
        var (one, two, song) = (b.Add("1.m4b"), b.Add("2.m4b"), b.Add("song.mp3"));
        void At(int seconds) => b.Player.Position = TimeSpan.FromSeconds(seconds);

        b.Vm.PlayFrom([one, two], 0, "Book");
        At(100);
        b.Vm.PlayPause();
        t.Equal("place: kept on pause", 100_000L, b.Now(one).ResumeMs);
        b.Vm.PlayPause();
        At(120);
        b.Vm.Tick();
        t.Equal("place: not saved every moment", 100_000L, b.Now(one).ResumeMs);
        At(140);
        b.Vm.Tick();
        t.Equal("place: saved now and then while playing", 140_000L, b.Now(one).ResumeMs);
        At(300);
        b.Vm.PlayFrom([song], 0, "Music");
        t.True("place: kept when something else plays, without a play or a skip", b.Now(one) is { ResumeMs: 300_000, PlayCount: 0, SkipCount: 0 });
        At(50);
        b.Vm.PlayPause();
        t.Equal("place: never for music", 0L, b.Now(song).ResumeMs);

        b.Vm.PlayFrom([b.Now(one), b.Now(two)], 0, "Book");
        t.True("place: it carries on there", b.Player.Loaded[^1] == (one.Id, TimeSpan.FromSeconds(300)) && b.Player.State == PlayerState.Playing && b.Vm.IsPlaying);
        At(600);
        b.Player.Finish();
        t.True("place: heard to the end = one play, and from the start next time", b.Now(one) is { ResumeMs: 0, PlayCount: 1 } && b.Player.CurrentTrackId == two.Id);

        At(200);
        b.Vm.PlayPause();
        b.Vm.PlayFrom([b.Now(one), b.Now(two)], 0, "Book");
        t.Equal("place: a part left half-way isn't got ready ahead", 0L, b.Player.NextId);
        b.Player.Finish();
        t.True("place: … it carries on when its turn comes", b.Player.CurrentTrackId == two.Id && b.Player.Loaded[^1] == (two.Id, TimeSpan.FromSeconds(200)) && b.Vm.NowPlayingTrack?.Id == two.Id && b.Vm.IsPlaying);
        At(598);
        b.Vm.PlayFrom([song], 0, "Music");
        t.True("place: leaving in the last seconds counts as heard", b.Now(two) is { ResumeMs: 0, PlayCount: 1 });

        b.Library.Update([one.Id], x => x.ResumeMs = 250_000);
        b.Player.Unloadable.Add(one.Id);
        b.Vm.PlayFrom([b.Now(one)], 0, "Book");
        t.True("place: a file that can't be opened there plays from the start", b.Player.Played[^1] == one.Id);
        return Task.CompletedTask;
    }
}
