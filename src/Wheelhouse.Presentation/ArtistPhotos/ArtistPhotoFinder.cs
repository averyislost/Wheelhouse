using Wheelhouse.Presentation.Cd;

namespace Wheelhouse.Presentation.ArtistPhotos;

/// <summary>Whose photos to look for. The album titles tell artists of the same name apart.</summary>
public sealed record ArtistPhotoQuestion(string Artist, IReadOnlyList<string> Albums);

/// <summary>A photo to choose, and what its licence asks to be shown with it.</summary>
public sealed record ArtistPhoto(byte[] Bytes, string Author, string License, string Page, string Title = "")
{
    /// <summary>One from the person's own files: no author or licence to show.</summary>
    public bool IsOwn => Page.Length == 0;

    /// <summary>What is said under the photo.</summary>
    public string Credit => IsOwn ? "From this PC" : string.Join(" · ", new[] { Author, License }.Where(s => s.Length > 0));
}

/// <summary>Finds photos of an artist to choose from. The practice mode and the tests have their own.</summary>
public interface IArtistPhotoSearch
{
    /// <summary>Calls <paramref name="found"/> for each photo, on a background thread, the likeliest first. False: a service
    /// didn't answer, so there may be more. Never throws for network trouble.</summary>
    Task<bool> SearchAsync(ArtistPhotoQuestion question, Action<ArtistPhoto> found, CancellationToken ct);
}

/// <summary>MusicBrainz (who the artist is, by name and albums) → Wikidata (their main picture and their category) → Wikimedia
/// Commons (the pictures). When that leads nowhere, pictures whose description has the name. One question at a time; before
/// one to MusicBrainz it lets a CD's look-up go first.</summary>
public sealed class ArtistPhotoFinder(MusicBrainzClient musicBrainz, WikimediaClient wikimedia, Func<TimeSpan, CancellationToken, Task>? delay = null) : IArtistPhotoSearch
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    private async Task AfterCds(CancellationToken ct)
    {
        while (musicBrainz.IsBusyWithCd) await _delay(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
    }

    public async Task<bool> SearchAsync(ArtistPhotoQuestion question, Action<ArtistPhoto> found, CancellationToken ct)
    {
        var count = 0;
        var seen = new HashSet<string>();
        var (complete, entry) = await EntryOf(question, ct).ConfigureAwait(false);
        if (entry is { Picture.Length: > 0 }) await Show(await wikimedia.FileAsync(entry.Picture, ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (entry is { Category.Length: > 0 }) await Show(await wikimedia.CategoryAsync(entry.Category, ct).ConfigureAwait(false)).ConfigureAwait(false);
        if (count == 0) await Show(await wikimedia.ByNameAsync(question.Artist, ct).ConfigureAwait(false)).ConfigureAwait(false);
        return complete;

        async Task Show(IReadOnlyList<CommonsFile>? files)
        {
            complete &= files is not null;
            foreach (var file in files ?? [])
            {
                if (!file.IsUsable || !seen.Add(file.Page)) continue;
                var bytes = await wikimedia.DownloadAsync(file.PictureUrl, ct).ConfigureAwait(false);
                complete &= bytes is not null;
                if (bytes is not { Length: > 0 }) continue;
                count++;
                found(new ArtistPhoto(bytes, file.Author, file.License, file.Page, file.Title));
            }
        }
    }

    /// <summary>The artist's Wikidata entry; null = it isn't clear who they are, or there is none.</summary>
    private async Task<(bool Answered, WikidataEntry? Entry)> EntryOf(ArtistPhotoQuestion question, CancellationToken ct)
    {
        if (!ArtistNames.CanLookUp(question.Artist, question.Albums)) return (true, null);
        await AfterCds(ct).ConfigureAwait(false);
        if (await musicBrainz.FindArtistAsync(question.Artist, ArtistNames.Titles(question.Albums), ct).ConfigureAwait(false) is not { } who) return (false, null);
        if (!who.Found) return (true, null);
        await AfterCds(ct).ConfigureAwait(false);
        var id = await musicBrainz.WikidataIdAsync(who.Id, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(id)) return (id is not null, null);
        var entry = await wikimedia.EntryAsync(id, ct).ConfigureAwait(false);
        return (entry is not null, entry);
    }
}
