using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;
using Wheelhouse.Presentation.ViewModels.Library;
using static Wheelhouse.SelfTest.LibraryViewsTests;

namespace Wheelhouse.SelfTest;

/// <summary>The right-click menu of artists, albums and genres: playlists, playing, renaming, rating and covers.</summary>
public static class GroupMenuTests
{
    public static void Run(Check t) => RunAsync(t).GetAwaiter().GetResult();

    private static async Task RunAsync(Check t)
    {
        Console.WriteLine("right-click menus of artists, albums and genres:");
        Names(t);
        await Menus(t);
        await Playlists(t);
        await Playing(t);
        await Renaming(t);
        await Covers(t);
        WaitingFiles(t);
    }

    private static void Names(Check t)
    {
        string? In(string credit, string to = "Big Punisher") => NameChange.InCredit(credit, "Big Pun", to);
        t.Equal("rename: the name alone, whatever its case", "Big Punisher", In("big pun"));
        t.Equal("rename: a guest stays", "Big Punisher feat. Fat Joe", In("Big Pun feat. Fat Joe"));
        t.Equal("rename: a guest in brackets", "Big Punisher (ft. Fat Joe)", In("Big Pun (ft. Fat Joe)"));
        t.Equal("rename: featuring", "Big Punisher featuring Fat Joe", In("Big Pun featuring Fat Joe"));
        t.True("rename: other credits stay", In("Fat Joe feat. Big Pun") is null && In("Big Pun & Fat Joe") is null && In("Big Puns") is null && In("Big Pun feature") is null);
        t.Equal("rename: a name with signs in it", "X feat. Y", NameChange.InCredit("A$AP (R.) feat. Y", "A$AP (R.)", "X"));

        var own = Song(1, "Big Pun", "Capital", 1);
        (own.SortArtist, own.SortAlbumArtist) = ("Pun", "Pun");
        var compiled = Song(2, "Someone", "Hits", 1);
        (compiled.AlbumArtist, compiled.Compilation) = ("", true);
        var bare = Song(3, "Big Pun", "Loose", 1);
        bare.AlbumArtist = "";
        var edits = NameChange.Artist([own, bare], "New");
        t.True("rename: both artist fields, and their sort fields are emptied", edits[1] is { Artist: "New", AlbumArtist: "New", SortArtist: "", SortAlbumArtist: "", Album: null });
        t.True("rename: a song without an album artist doesn't get one", edits[3] is { Artist: "New", AlbumArtist: null });
        t.True("rename: Various Artists gets an album artist, its songs keep theirs", NameChange.Artist([compiled], "New")[2] is { Artist: null, AlbumArtist: "New" });
        t.Equal("rename: the same name changes nothing", 0, NameChange.Artist([own], "Big Pun").Count + NameChange.Album([own], "Capital").Count);
    }

    private static List<Track> Music()
    {
        var songs = new List<Track>
        {
            Song(0, "Amy", "First", 1, "A1", "Soul", 2001), Song(0, "Amy", "First", 2, "A2", "Soul", 2001),
            Song(0, "Amy", "Second", 1, "A3", "Jazz", 2005), Song(0, "Bob", "First", 1, "B1", "Jazz", 1999),
            Song(0, "Bob", "First", 2, "B2", "Jazz", 1999),
        };
        songs[1].Artist = "Amy feat. Bob";
        return songs;
    }

    private static string Headers(IReadOnlyList<MenuEntry> menu) => string.Join("|", menu.Select(m => m.IsSeparator ? "-" : m.Header));

    private static async Task Pick(MainViewModel vm, object target, params string[] path)
    {
        var items = vm.GroupMenu(target);
        foreach (var step in path[..^1]) items = items.Single(m => m.Header == step).Items!;
        var entry = items.Single(m => m.Header == path[^1]);
        entry.Command!.Execute(entry.Parameter);
        await vm.GroupWork;
        await vm.WhenRefreshed;
    }

    /// <summary>A page follows a change of the library a moment later.</summary>
    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 150 && !done(); i++) await Task.Delay(20);
    }

    private static string Titles(MusicLibrary library, IEnumerable<long> ids) => string.Join(",", ids.Select(id => library.Get(id)!.Title));

    private static BrowserTarget Browse(BrowserColumn column, string name) => new(column, new BrowserItem(name, name));

    private static async Task Menus(Check t)
    {
        using var rig = new Rig(Music(), TagEditor.LibraryOnly);
        var vm = rig.Vm;
        const string start = "Play|Play Shuffled|Play Next|Add to Up Next|-|Add to Playlist", change = "|-|Edit…|Rename…|Rating", remove = "|-|Remove from Library…";
        await rig.Show(SourceKind.Artists);
        var amy = vm.ArtistsPage.Tiles.Single(a => a.Title == "Amy");
        t.Equal("menu: an artist", start + change + remove, Headers(vm.GroupMenu(amy)));
        t.True("menu: an album inside the Artists page has no Go to Artist", !Headers(vm.GroupMenu(amy.AlbumTiles[0])).Contains("Go to Artist"));
        await rig.Show(SourceKind.Albums);
        var album = vm.AlbumsPage.Tiles[0];
        t.Equal("menu: an album; no look-up before it is hooked up", start + change + "|-|Choose Cover from File…|-|Go to Artist|Show in File Explorer" + remove, Headers(vm.GroupMenu(album)));
        vm.AttachCoverSearch(new CdPageTests.FakeCoverSearch(), (_, _) => { });
        t.True("menu: Look Up Album Art", Headers(vm.GroupMenu(album)).Contains("|Look Up Album Art…|"));
        t.True("menu: Cover Flow and the column browser have the same", Headers(vm.GroupMenu(album.Album!)) == Headers(vm.GroupMenu(album))
            && Headers(vm.GroupMenu(Browse(BrowserColumn.Album, "First"))) == Headers(vm.GroupMenu(album)));
        await rig.Show(SourceKind.Genres);
        t.Equal("menu: a genre", start, Headers(vm.GroupMenu(vm.GenresPage.Tiles[0])));
        t.Equal("menu: a genre in the column browser", start, Headers(vm.GroupMenu(Browse(BrowserColumn.Genre, "Jazz"))));
        t.Equal("menu: none for All", 0, vm.GroupMenu(new BrowserTarget(BrowserColumn.Genre, new BrowserItem("All", null))).Count);

        await rig.Show(SourceKind.Albums);
        await Pick(vm, vm.AlbumsPage.Tiles.Single(a => a.Title == "First" && a.Subtitle == "Bob"), "Go to Artist");
        t.True("go to artist: the Artists page with the artist open", vm.CurrentTilePage == vm.ArtistsPage && vm.ArtistsPage.Open?.Title == "Bob");
        await rig.Show(SourceKind.Music);
        await Pick(vm, Browse(BrowserColumn.Album, "First"), "Go to Artist");
        t.True("an album name two artists share: asks for the artist first", rig.Ui.Errors.Count == 1 && rig.Ui.Errors[0].ToString()!.Contains("2 albums named “First”"));
        await Pick(vm, album, "Show in File Explorer");
        t.Equal("show in File Explorer: the album's first song", vm.AlbumsPage.Tiles[0].Songs()[0].Path, rig.Ui.Revealed.Single());
    }

    private static async Task Playlists(Check t)
    {
        using var rig = new Rig(Music(), TagEditor.LibraryOnly);
        var (vm, library) = (rig.Vm, rig.Library);
        library.CreatePlaylist("Mix_1");
        library.CreatePlaylist("Smart", new SmartRules());
        await vm.WhenRefreshed;
        string In(string name) => Titles(library, library.Playlists.Single(p => p.Name == name).TrackIds);

        await rig.Show(SourceKind.Artists);
        var amy = vm.ArtistsPage.Tiles.Single(a => a.Title == "Amy");
        t.Equal("playlist menu: new first, then the regular ones", "New Playlist…|-|Mix_1", Headers(vm.GroupMenu(amy).Single(m => m.Header == "Add to Playlist").Items!));
        await Pick(vm, amy, "Add to Playlist", "Mix_1");
        t.Equal("playlist: an artist, album by album", "A1,A2,A3", In("Mix_1"));
        await Pick(vm, Browse(BrowserColumn.Genre, "Jazz"), "Add to Playlist", "Mix_1");
        t.Equal("playlist: a genre is added after them, doubles included", "A1,A2,A3,A3,B1,B2", In("Mix_1"));

        rig.Ui.PromptAnswer = null;
        var lists = library.Playlists.Count;
        await Pick(vm, amy, "Add to Playlist", "New Playlist…");
        t.True("new playlist: cancelled makes none; the name was filled in", library.Playlists.Count == lists && rig.Ui.Prompts.Single().Initial == "Amy");
        rig.Ui.PromptAnswer = "Bob's";
        await rig.Show(SourceKind.Albums);
        await Pick(vm, vm.AlbumsPage.Tiles.Single(a => a.Subtitle == "Bob"), "Add to Playlist", "New Playlist…");
        t.True("new playlist: has the album's songs and opens", In("Bob's") == "B1,B2" && vm.SelectedSource?.Name == "Bob's", In("Bob's"));

        await rig.Show(SourceKind.Artists);
        vm.SearchText = "A3";
        await Task.Delay(400);   // typing settles first
        await vm.WhenRefreshed;
        rig.Ui.PromptAnswer = "Found";
        await Pick(vm, vm.ArtistsPage.Tiles.Single(), "Add to Playlist", "New Playlist…");
        t.Equal("new playlist: a search narrows the songs", "A3", In("Found"));
        vm.SearchText = "";
        await Task.Delay(400);
        await vm.WhenRefreshed;

        var mix = vm.Playlists.Single(p => p.Name == "Mix_1");
        var drag = MainViewModel.DragBrowserItem(Browse(BrowserColumn.Genre, "Soul"))!;
        t.True("drag: a genre goes on a regular playlist, not on a smart one", MainViewModel.DropActionFor(drag, mix) == DropAction.AddToPlaylist
            && MainViewModel.DropActionFor(drag, vm.Playlists.Single(p => p.Name == "Smart")) == DropAction.None);
        await vm.DropOnSourceAsync(drag, mix);
        t.True("drag: a genre of the column browser", In("Mix_1").EndsWith(",B2,A1,A2"), In("Mix_1"));
        await rig.Show(SourceKind.Genres);
        await vm.DropOnSourceAsync(MainViewModel.DragTile(vm.GenresPage.Tiles.Single(g => g.Title == "Soul")), mix);
        t.True("drag: a genre tile", In("Mix_1").EndsWith(",A1,A2,A1,A2"), In("Mix_1"));
        t.True("drag: nothing for All", MainViewModel.DragBrowserItem(new BrowserTarget(BrowserColumn.Genre, new BrowserItem("All", null))) is null);
    }

    private static async Task Playing(Check t)
    {
        using var rig = new Rig(Music(), TagEditor.LibraryOnly);
        var vm = rig.Vm;
        await rig.Show(SourceKind.Artists);
        var amy = vm.ArtistsPage.Tiles.Single(a => a.Title == "Amy");
        await Pick(vm, amy, "Play");
        t.True("play: from the first song, not shuffled", vm.NowPlayingId == amy.Songs()[0].Id && !vm.Shuffle);
        await Pick(vm, vm.ArtistsPage.Tiles.Single(a => a.Title == "Bob"), "Play Next");
        t.Equal("play next: after this song", "B1,B2,A2,A3", string.Join(",", vm.UpNext.Select(u => u.Track.Title)));
        var firsts = new HashSet<long>();
        var whole = true;
        for (var i = 0; i < 60; i++)
        {
            await Pick(vm, amy, "Play Shuffled");
            firsts.Add(vm.NowPlayingId);
            whole &= vm.UpNext.Select(u => u.Track.Id).Append(vm.NowPlayingId).Intersect(amy.Songs().Select(s => s.Id)).Count() == 3;
        }
        t.True("play shuffled: turns Shuffle on, any song can be first, all of them play", vm.Shuffle && firsts.Count == 3 && whole, $"{firsts.Count} {whole}");
    }

    private static async Task Renaming(Check t)
    {
        var folder = Directory.CreateTempSubdirectory("wheelhouse-rename-").FullName;
        using var rig = new Rig(Music(), TagEditor.LibraryOnly);
        var (vm, library) = (rig.Vm, rig.Library);
        var photos = new ArtistPhotoStore(folder);
        photos.Save("amy", new ArtistPhoto([0xFF, 0xD8, 1], "Ann", "CC", "page"));
        vm.AttachArtistPhotos(null!, photos, (_, _) => { });
        string Artists() => string.Join(",", library.Snapshot().OrderBy(s => s.Title).Select(s => s.Artist + "/" + s.AlbumArtist));
        var before = Artists();

        await rig.Show(SourceKind.Artists);
        vm.SearchText = "A3";   // shows one of their songs: the rename is still for all of them
        await Task.Delay(400);
        await vm.WhenRefreshed;
        rig.Ui.PromptAnswer = " Amelia ";
        await Pick(vm, vm.ArtistsPage.Tiles.Single(), "Rename…");
        t.Equal("rename artist: every song, guests kept, others untouched", "Amelia/Amelia,Amelia feat. Bob/Amelia,Amelia/Amelia,Bob/Bob,Bob/Bob", Artists());
        t.True("rename artist: the question has the name and how many songs", rig.Ui.Prompts[^1] is { Title: "Rename Artist", Initial: "Amy" } p && p.Message.Contains("3 songs"), rig.Ui.Prompts[^1].Message);
        await Until(() => vm.ArtistsPage.Tiles is [{ Title: "Amelia" }]);
        t.True("rename artist: the photo goes along", vm.ArtistsPage.Tiles.Single() is { Title: "Amelia", Photo: not null } && photos.CreditOf("amelia")?.Author == "Ann");
        t.Equal("rename artist: one undo step with its name", "Undo Rename Artist", vm.UndoLabel);
        vm.UndoCommand.Execute(null);
        await Until(() => Artists() == before);
        t.Equal("rename artist: undone", before, Artists());

        vm.SearchText = "";
        await Task.Delay(400);
        await rig.Show(SourceKind.Albums);
        rig.Ui.PromptAnswer = "Debut";
        await Pick(vm, vm.AlbumsPage.Tiles.Single(a => a.Title == "First" && a.Subtitle == "Amy"), "Rename…");
        t.Equal("rename album: only that artist's, and the artists stay", "Debut,Debut,Second,First,First|" + before,
            string.Join(",", library.Snapshot().OrderBy(s => s.Title).Select(s => s.Album)) + "|" + Artists());
        await Until(() => vm.AlbumsPage.Tiles.Any(a => a.Title == "Debut"));
        await Pick(vm, vm.AlbumsPage.Tiles.Single(a => a.Title == "Second"), "Rating", "★★★★☆");
        t.True("rating: the album's songs", library.Snapshot().Where(s => s.Album == "Second").All(s => s.Stars == 4) && library.Snapshot().Count(s => s.Stars == 4) == 1);
        rig.Ui.OnGetInfo = info => { info.Genre.Value = "Folk"; return true; };
        await Pick(vm, vm.AlbumsPage.Tiles.Single(a => a.Title == "Debut"), "Edit…");
        t.Equal("edit: Get Info for the whole album", 2, library.Snapshot().Count(s => s.Genre == "Folk"));
        Directory.Delete(folder, true);
    }

    /// <summary>An editor whose "files" are lists of pictures in memory; those in <c>Busy</c> are in use.</summary>
    private sealed class Files
    {
        public readonly Dictionary<string, IReadOnlyList<SongPicture>> Pictures = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Busy = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Tagged = [];
        public TagEditor Editor(MusicLibrary library) => new(library, Write, Write, (track, change) =>
        {
            Check(track);
            var old = Pictures.GetValueOrDefault(track.Path) ?? [];
            Pictures[track.Path] = change(old);
            return old;
        });
        private void Write(Track track) { Check(track); Tagged.Add(track.Title + "=" + track.Artist); }
        private void Check(Track track) { if (Busy.Contains(track.Path)) throw new IOException("in use", unchecked((int)0x80070020)); }
        public string Of(Track track) => string.Join(",", (Pictures.GetValueOrDefault(track.Path) ?? []).Select(p => $"{p.Type}:{p.Data[0]}"));
    }

    private static async Task Covers(Check t)
    {
        var files = new Files();
        using var rig = new Rig(Music(), files.Editor);
        var (vm, library) = (rig.Vm, rig.Library);
        var search = new CdPageTests.FakeCoverSearch();
        vm.AttachCoverSearch(search, (_, _) => { });
        var songs = library.Snapshot().Where(s => s.AlbumArtist == "Amy" && s.Album == "First").OrderBy(s => s.Title).ToList();
        files.Pictures[songs[0].Path] = [new([9], 3, "image/jpeg", ""), new([8], 4, "image/jpeg", "back")];
        await rig.Show(SourceKind.Albums);
        LibraryTile Album() => vm.AlbumsPage.Tiles.Single(a => a.Title == "First" && a.Subtitle == "Amy");
        string All() => string.Join(" ", songs.Select(files.Of));

        rig.Ui.OnCoverLookup = lookup => { SpinWait.SpinUntil(() => search.Asked.Count == 1, 5000); lookup.Selected = search.Found[1]; return true; };
        await Pick(vm, Album(), "Look Up Album Art…");
        t.True("look up: asked for this artist and album", search.Asked.Single() is { Artist: "Amy", Album: "First" });
        t.Equal("look up: the cover is in every song, a back cover stays", "3:2,4:8 3:2", All());
        t.True("look up: only that album's files, and the library knows", files.Pictures.Count == 2 && songs.All(s => library.Get(s.Id)!.HasEmbeddedArtwork));
        t.Equal("look up: undo", "Undo Album Art", vm.UndoLabel);

        files.Busy.Add(songs[0].Path);   // playing
        (rig.Ui.PictureAnswer, rig.Ui.PictureBytes) = (@"C:\x\front.png", [7]);
        await Pick(vm, Album(), "Choose Cover from File…");
        t.True("from a file: a song in use waits, and the status line says so", All() == "3:2,4:8 3:7" && vm.Activity?.Contains("when another song starts") == true, All() + vm.Activity);
        files.Busy.Clear();
        vm.NextCommand.Execute(null);
        await Pick(vm, Album(), "Play");
        await Until(() => All() == "3:7,4:8 3:7");
        t.Equal("from a file: it gets it when another song starts", "3:7,4:8 3:7", All());

        async Task Undo(string wanted, string name)
        {
            vm.UndoCommand.Execute(null);
            await Until(() => All() == wanted);
            t.Equal(name, wanted, All());
        }
        await Undo("3:2,4:8 3:2", "undo: the cover before, also in the song that waited");
        await Undo("3:9,4:8 ", "undo: the first pictures, and none where there were none");
        t.True("undo: the library knows there is none", !library.Get(songs[1].Id)!.HasEmbeddedArtwork && library.Get(songs[0].Id)!.HasEmbeddedArtwork);

        rig.Ui.PictureBytes = null;
        var errors = rig.Ui.Errors.Count;
        await Pick(vm, Album(), "Choose Cover from File…");
        t.True("from a file that isn't a picture: says so, nothing changes", rig.Ui.Errors.Count == errors + 1 && All() == "3:9,4:8 ");
    }

    private static void WaitingFiles(Check t)
    {
        using var library = new MusicLibrary(null);
        library.AddOrUpdateFromScan([new Track { Path = @"C:\made-up\a.mp3", Title = "One", Artist = "Old" }]);
        var song = library.Snapshot().Single();
        var files = new Files();
        var editor = files.Editor(library);
        files.Busy.Add(song.Path);
        var result = editor.Apply([song.Id], new TagEdit { Artist = "New" });
        editor.SetCoverAsync([song.Id], [1]).Wait();
        t.True("a file in use: no failure, both changes wait, the library has the name", result.Failures.Count == 0 && editor.PendingFileCount == 1 && library.Get(song.Id)!.Artist == "New");
        editor.Undo();
        files.Busy.Clear();
        editor.RetryPendingWrites();
        t.True("a file in use: an undone cover is never written, the name is", files.Of(song) == "" && files.Tagged.SequenceEqual(["One=New"]) && editor.PendingFileCount == 0, files.Of(song) + string.Join(",", files.Tagged));
    }

    /// <summary>Covers in real files of every kind (part of the media self-test). Works on copies.</summary>
    public static void RealFiles(Check t, string media)
    {
        Console.WriteLine("covers in real files:");
        var work = Directory.CreateTempSubdirectory("wheelhouse-covers-").FullName;
        byte[] cover = File.ReadAllBytes(Path.Combine(media, "cover.png")), jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        var sources = Directory.GetFiles(Path.Combine(media, "Library"), "*", SearchOption.AllDirectories).Where(f => FormatInfo.IsAudioFile(f) && new FileInfo(f).Length > 1000).ToList();
        foreach (var source in sources)
        {
            var name = Path.GetFileName(source);
            var path = Path.Combine(work, name);
            File.Copy(source, path);
            using var library = new MusicLibrary(null);
            var before = TagReader.Read(path);
            library.AddOrUpdateFromScan([before]);
            var id = library.Snapshot().Single().Id;
            var hadCover = before.HasEmbeddedArtwork;
            var editor = new TagEditor(library);
            var result = editor.SetCoverAsync([id], cover).Result;
            var after = TagReader.Read(path);
            t.True($"{name}: the cover is inside", result.Failures.Count == 0 && after.HasEmbeddedArtwork && ArtworkExtractor.TryGetImageBytes(path)?.AsSpan().SequenceEqual(cover) == true,
                string.Join(";", result.Failures));
            t.True($"{name}: names and length are as before", (after.Title, after.Artist, after.Album, after.TrackNumber, after.DurationMs / 100) == (before.Title, before.Artist, before.Album, before.TrackNumber, before.DurationMs / 100));
            t.True($"{name}: a rescan sees nothing new", library.Get(id) is { } now && now.FileSize == new FileInfo(path).Length && now.FileModifiedUtc == after.FileModifiedUtc && now.HasEmbeddedArtwork);
            var second = editor.SetCoverAsync([id], jpeg).Result;
            t.True($"{name}: another cover takes its place", second.Failures.Count == 0 && ArtworkExtractor.TryGetImageBytes(path)?.AsSpan().SequenceEqual(jpeg) == true);
            editor.Undo();
            editor.Undo();
            t.True($"{name}: undone", TagReader.Read(path).HasEmbeddedArtwork == hadCover);
        }
        t.True("covers: several kinds of file were tried, no work files stay", sources.Select(Path.GetExtension).Distinct().Count() >= 6 && Directory.GetFiles(work).Length == sources.Count,
            string.Join(",", Directory.GetFiles(work).Select(Path.GetFileName)));
        Directory.Delete(work, true);
    }
}
