using System.Collections.ObjectModel;
using Wheelhouse.Presentation.ArtistPhotos;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The "Choose Artist Photo" window: the name to look for (editable) and the photos found, which appear one by one, or a picture
/// of the person's own.
/// Runs on the UI thread; the search runs in the background. Disposing it (the window closed) stops the search.
/// </summary>
public sealed class ArtistPhotoViewModel : ObservableObject, IDisposable
{
    public const string Searching = "Looking for photos… This can take a minute.";
    public const string AskForName = "Type the artist's name, then click Search.";
    public const string NoneFound = "No photos found. Try another form of the name, or use a picture of your own (Choose from File…).";
    public const string NoAnswer = "MusicBrainz or Wikimedia didn't answer (they may be busy). Try again in a moment.";
    public const string SomeMissing = " There may be more; search again to retry.";

    private readonly IArtistPhotoSearch _search;
    private readonly IUiServices _ui;
    private readonly Action<string, Exception>? _onError;
    private readonly IReadOnlyList<string> _albums;
    private CancellationTokenSource? _cts;
    private int _version;
    private bool _disposed;

    private string _artist;
    private ArtistPhoto? _selected;
    private bool _isSearching;
    private string _status = AskForName;

    public ArtistPhotoViewModel(IArtistPhotoSearch search, IUiServices ui, ArtistPhotoQuestion start, Action<string, Exception>? onError = null)
    {
        (_search, _ui, _artist, _albums, _onError) = (search, ui, start.Artist, start.Albums, onError);
        SearchCommand = new RelayCommand(() => _ = SearchAsync(), () => CanSearch);
        FromFileCommand = new RelayCommand(() => FileRead = FromFileAsync());
    }

    public RelayCommand SearchCommand { get; }
    public RelayCommand FromFileCommand { get; }

    /// <summary>The last file being opened, for the tests.</summary>
    internal Task FileRead { get; private set; } = Task.CompletedTask;

    public string Artist { get => _artist; set { if (Set(ref _artist, value ?? "")) SearchCommand.RaiseCanExecuteChanged(); } }

    public ObservableCollection<ArtistPhoto> Photos { get; } = [];

    public ArtistPhoto? Selected { get => _selected; set { if (Set(ref _selected, value)) OnPropertyChanged(nameof(CanUse)); } }
    public bool CanUse => Selected is not null;

    public bool IsSearching { get => _isSearching; private set => Set(ref _isSearching, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    private bool CanSearch => !string.IsNullOrWhiteSpace(Artist);

    /// <summary>Starts over with the name in the box; a search still running is given up.</summary>
    public async Task SearchAsync()
    {
        if (_disposed || !CanSearch) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var (ct, version) = (_cts.Token, ++_version);
        var question = new ArtistPhotoQuestion(Artist.Trim(), _albums);
        foreach (var photo in Photos.Where(p => !p.IsOwn).ToList()) Photos.Remove(photo);   // a picture of one's own stays
        if (Selected is { IsOwn: false }) Selected = null;
        (IsSearching, Status) = (true, Searching);

        var complete = false;
        try
        {
            complete = await Task.Run(() => _search.SearchAsync(question, photo => Post(version, () => Photos.Add(photo)), ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e)   // anything unforeseen must not leave the window searching forever
        {
            try { _onError?.Invoke("Looking for artist photos failed", e); }
            catch (Exception) { /* logging must not break the window */ }
        }
        Post(version, () =>
        {
            IsSearching = false;
            var found = Photos.Count(p => !p.IsOwn);
            Status = found == 0 ? (complete ? NoneFound : NoAnswer)
                : (found == 1 ? "1 photo found." : $"{found} photos found.") + (complete ? "" : SomeMissing);
        });
    }

    /// <summary>A picture file of the person's own: shown first and selected, so it can be seen round before it is used.</summary>
    private async Task FromFileAsync()
    {
        if (_ui.PickPicture("Choose a picture") is not { } path) return;
        var bytes = await Task.Run(() => _ui.ReadPicture(path));
        if (_disposed) return;
        if (bytes is not { Length: > 0 })
        {
            _ui.ShowError("Couldn't open the picture", "Windows can't open this file as a picture. Try a JPEG or PNG.");
            return;
        }
        var photo = new ArtistPhoto(bytes, "", "", "", Path.GetFileNameWithoutExtension(path));
        Photos.Insert(0, photo);
        Selected = photo;
    }

    /// <summary>Runs on the UI thread, unless another search has started or the window has closed by then.</summary>
    private void Post(int version, Action apply) => _ui.Post(() =>
    {
        if (!_disposed && version == _version) apply();
    });

    public void Dispose()
    {
        _disposed = true;
        _cts?.Cancel();
    }
}
