using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.ViewModels.Library;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>One line of a right-click menu. <paramref name="Items"/> = a submenu; neither command nor items = a separator.</summary>
public sealed record MenuEntry(string Header, RelayCommand? Command = null, object? Parameter = null, IReadOnlyList<MenuEntry>? Items = null)
{
    public static readonly MenuEntry Separator = new("");
    public bool IsSeparator => Command is null && Items is null;
}

/// <summary>
/// The right-click menu of an artist, album or genre, wherever it is shown: a <see cref="LibraryTile"/>, an <see cref="AlbumViewModel"/>
/// (Cover Flow) or a <see cref="BrowserTarget"/>. Playing and adding take the songs shown (the search narrows them); changing
/// takes the whole artist or album, as Remove from Library does, so that a search never splits one.
/// </summary>
public sealed partial class MainViewModel
{
    private ICoverSearch? _coverSearch;
    private Action<string, Exception>? _onCoverError;

    /// <summary>Hooks up "Look Up Album Art…". Nothing is looked up before it is chosen.</summary>
    public void AttachCoverSearch(ICoverSearch search, Action<string, Exception> onError) => (_coverSearch, _onCoverError) = (search, onError);

    /// <summary>The last thing a menu started, for the tests.</summary>
    internal Task GroupWork { get; private set; } = Task.CompletedTask;

    private static TileKind? KindOf(object target) => target switch
    {
        LibraryTile tile => tile.Kind,
        AlbumViewModel => TileKind.Album,
        BrowserTarget { Item.Value: not null } b => b.Column switch { BrowserColumn.Artist => TileKind.Artist, BrowserColumn.Album => TileKind.Album, _ => TileKind.Genre },
        _ => null,   // "All …"
    };

    private static string NameOf(object target) => target switch
    {
        LibraryTile tile => tile.Title,
        AlbumViewModel album => album.Title,
        BrowserTarget b => b.Item.Value ?? "",
        _ => "",
    };

    /// <summary>The menu's lines; none for "All …".</summary>
    public IReadOnlyList<MenuEntry> GroupMenu(object target)
    {
        if (KindOf(target) is not { } kind) return [];
        MenuEntry Do(string header, Func<Task> work) => new(header, new RelayCommand(() => GroupWork = work()));

        var menu = new List<MenuEntry>
        {
            Do("Play", () => PlayGroupAsync(target, shuffled: false)),
            Do("Play Shuffled", () => PlayGroupAsync(target, shuffled: true)),
            Do("Play Next", () => QueueGroupAsync(target, next: true)),
            Do("Add to Up Next", () => QueueGroupAsync(target, next: false)),
            MenuEntry.Separator,
        };
        if (CurrentTilePage?.Kind == LibraryPageKind.Audiobooks) menu.RemoveAt(1);   // a book is never shuffled
        var playlists = new List<MenuEntry> { Do("New Playlist…", () => NewPlaylistOfAsync(target)) };
        var regular = Playlists.Where(p => p.CanAcceptSongs).ToList();
        if (regular.Count > 0) playlists.Add(MenuEntry.Separator);
        playlists.AddRange(regular.Select(p => Do(p.Name, () => AddGroupToPlaylistAsync(target, p))));
        menu.Add(new MenuEntry("Add to Playlist", Items: playlists));
        if (kind == TileKind.Genre) return menu;

        menu.Add(MenuEntry.Separator);
        menu.Add(Do("Edit…", () => EditGroupAsync(target)));
        menu.Add(Do("Rename…", () => RenameGroupAsync(target, kind)));
        menu.Add(new MenuEntry("Rating", Items: Enumerable.Range(0, 6).Select(i => 5 - i)
            .Select(stars => Do(stars == 0 ? "None" : new string('★', stars) + new string('☆', 5 - stars), () => RateGroupAsync(target, stars))).ToList()));

        if (kind == TileKind.Album)
        {
            menu.Add(MenuEntry.Separator);
            if (_coverSearch is not null) menu.Add(Do("Look Up Album Art…", () => LookUpAlbumArtAsync(target)));
            menu.Add(Do("Choose Cover from File…", () => ChooseAlbumArtAsync(target)));
            menu.Add(MenuEntry.Separator);
            if (CurrentTilePage?.Kind is not (LibraryPageKind.Artists or LibraryPageKind.Audiobooks)) menu.Add(Do("Go to Artist", () => GoToArtistAsync(target)));
            menu.Add(Do("Show in File Explorer", () => ShowGroupInExplorerAsync(target)));
        }
        else if (target is LibraryTile artist && (CanChoosePhoto(artist) || HasChosenPhoto(artist)))
        {
            menu.Add(MenuEntry.Separator);
            if (CanChoosePhoto(artist)) menu.Add(new("Choose Artist Photo…", ChooseArtistPhotoCommand, artist));
            if (HasChosenPhoto(artist)) menu.Add(new("Use Album Art", UseAlbumArtCommand, artist));
            if (HasPhotoCredit(artist)) menu.Add(new("Photo Credit…", PhotoCreditCommand, artist));
        }
        menu.Add(MenuEntry.Separator);
        menu.Add(new("Remove from Library…", RemoveFromLibraryCommand, target));
        return menu;
    }

    // ---------- Which songs ----------

    /// <summary>The songs shown under it, album by album in track order.</summary>
    private async Task<IReadOnlyList<Track>> ShownSongsAsync(object target) => target switch
    {
        LibraryTile tile => tile.Songs(),
        AlbumViewModel album => album.Group.Tracks,
        BrowserTarget { Item.Value: not null } b => await BrowserSongsAsync(b),
        _ => [],
    };

    /// <summary>Every song of the artist or album in the library.</summary>
    private Task<(List<Track> Songs, string? What, bool SeveralAlbums)> WholeSongsAsync(object target)
    {
        var artist = _selectedArtist?.Value;
        var songs = SongsOfThisPage();
        return Task.Run(() => LibraryRemoval.WholeTarget(songs(), target, artist));
    }

    /// <summary>The songs of one album; null (with a message) when the column browser's "All" artists leaves open whose it is.</summary>
    private async Task<List<Track>?> OneAlbumAsync(object target)
    {
        var (songs, what, several) = await WholeSongsAsync(target);
        if (!several) return songs.Count > 0 ? songs : null;
        _ui.ShowError("Choose the artist first", $"There are {what}. Click the artist in the Artists column, then right-click the album again.");
        return null;
    }

    // ---------- Playing and adding ----------

    private async Task PlayGroupAsync(object target, bool shuffled)
    {
        var songs = await ShownSongsAsync(target);
        if (songs.Count == 0) return;
        if (shuffled) Shuffle = true;   // it keeps the first song first, so that one is drawn here
        PlayFrom(songs, shuffled ? Random.Shared.Next(songs.Count) : 0, NameOf(target));
    }

    private async Task QueueGroupAsync(object target, bool next) => QueueTracks(await ShownSongsAsync(target), next);

    private async Task AddGroupToPlaylistAsync(object target, SourceItem playlist) =>
        AddToPlaylist(playlist, (await ShownSongsAsync(target)).Select(t => t.Id).ToList());

    private void AddToPlaylist(SourceItem playlist, IReadOnlyList<long> ids)
    {
        if (ids.Count == 0) return;
        _library.AddToPlaylist(playlist.PlaylistId, ids);
        Activity = $"Added {TimeFormat.Count(ids.Count, "song", "songs")} to “{playlist.Name}”";
        ClearActivityLater(3);
    }

    private async Task NewPlaylistOfAsync(object target)
    {
        var ids = (await ShownSongsAsync(target)).Select(t => t.Id).ToList();
        if (ids.Count > 0) NewPlaylist(NameOf(target), ids);
    }

    // ---------- Changing ----------

    private async Task EditGroupAsync(object target) => await GetInfoAsync((await WholeSongsAsync(target)).Songs);

    private async Task RateGroupAsync(object target, int stars)
    {
        var songs = KindOf(target) == TileKind.Album ? await OneAlbumAsync(target) : (await WholeSongsAsync(target)).Songs;
        if (songs is not null) await RateAsync(songs.Select(t => t.Id).ToList(), stars);
    }

    private async Task RenameGroupAsync(object target, TileKind kind)
    {
        var (songs, what, several) = await WholeSongsAsync(target);
        if (songs.Count == 0) return;
        var old = NameOf(target);
        var isArtist = kind == TileKind.Artist;
        var answer = _ui.Prompt(isArtist ? "Rename Artist" : "Rename Album",
            $"New name for {(several ? what : $"“{old}”")} ({TimeFormat.Count(songs.Count, "song", "songs")}):", old);
        if (string.IsNullOrWhiteSpace(answer) || answer.Trim() is var name && name == old) return;

        var oldArtist = songs[0].EffectiveAlbumArtist;
        var edits = await Task.Run(() => isArtist ? NameChange.Artist(songs, name) : NameChange.Album(songs, name));
        if (isArtist) await CopyPhotoAsync(oldArtist, name);   // first, so the artist has it when the page shows the new name
        await SaveAsync($"Saving changes to {TimeFormat.Count(edits.Count, "song", "songs")}…",
            () => _editor.ApplyEachAsync(edits, isArtist ? "Rename Artist" : "Rename Album"));
    }

    /// <summary>The photo chosen for an artist goes with the new name. The old name keeps it too, for Undo.</summary>
    private async Task CopyPhotoAsync(string from, string to)
    {
        if (_photos is not { } photos) return;
        try { await Task.Run(() => photos.Copy(ArtistNames.KeyOf(from), ArtistNames.KeyOf(to))); }
        catch (Exception e) { _onPhotoError?.Invoke("Copying an artist's photo failed", e); }   // no reason not to rename
    }

    // ---------- Covers ----------

    /// <summary>The shorter side of a cover from a file: sharp on a large screen and small enough to be in every song.</summary>
    private const int CoverSide = 1000;

    private async Task LookUpAlbumArtAsync(object target)
    {
        if (_coverSearch is not null && await OneAlbumAsync(target) is { } songs) await LookUpAlbumArtAsync(songs);
    }

    private async Task LookUpAlbumArtAsync(List<Track> songs)
    {
        if (_coverSearch is not { } search) return;
        using var lookup = new CoverLookupViewModel(search, _ui, new CoverQuestion(songs[0].EffectiveAlbumArtist.Trim(), songs[0].Album.Trim()), _onCoverError);
        _ = lookup.SearchAsync();
        if (_ui.ShowCoverLookup(lookup) && lookup.Selected is { } chosen) await SetCoverAsync(songs, chosen.Picture);
    }

    private async Task ChooseAlbumArtAsync(object target)
    {
        if (await OneAlbumAsync(target) is { } songs) await ChooseAlbumArtAsync(songs);
    }

    private async Task ChooseAlbumArtAsync(List<Track> songs)
    {
        if (_ui.PickPicture("Choose a cover") is not { } path) return;
        if (await Task.Run(() => _ui.ReadPicture(path, CoverSide)) is { Length: > 0 } picture) await SetCoverAsync(songs, picture);
        else _ui.ShowError("Couldn't use that picture", $"Windows can't open “{Path.GetFileName(path)}” as a picture.");
    }

    private async Task SetCoverAsync(List<Track> songs, byte[] picture)
    {
        var result = await SaveAsync($"Saving the cover in {TimeFormat.Count(songs.Count, "song", "songs")}…",
            () => _editor.SetCoverAsync(songs.Select(t => t.Id).ToList(), picture));
        if (result is not { Waiting: > 0 }) return;
        Activity = result.Waiting == 1 ? "A song that is in use gets its cover when another song starts."
            : $"{result.Waiting} songs that are in use get their cover when another song starts.";
        ClearActivityLater(6);
    }

    // ---------- Going there ----------

    /// <summary>The artist to open once the Artists page has its tiles.</summary>
    private string? _artistToOpen;

    private async Task GoToArtistAsync(object target)
    {
        if (await OneAlbumAsync(target) is not { } songs) return;
        _artistToOpen = ArtistNames.KeyOf(songs[0].EffectiveAlbumArtist);
        SelectedSource = LibrarySources.First(s => s.Kind == SourceKind.Artists);   // its refresh opens the artist
    }

    private async Task ShowGroupInExplorerAsync(object target)
    {
        if ((await ShownSongsAsync(target)).FirstOrDefault() is { } song) _ui.RevealInExplorer(song.Path);
    }
}
