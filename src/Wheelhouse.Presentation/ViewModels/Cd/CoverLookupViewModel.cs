using System.Collections.ObjectModel;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The "Look Up Cover" window: the artist and album to look for (editable), and the covers found, which appear one by one.
/// Runs on the UI thread; the search runs in the background. Disposing it (the window closed) stops the search.
/// </summary>
public sealed class CoverLookupViewModel : ObservableObject, IDisposable
{
    public const string Searching = "Looking for covers…";
    public const string AskForNames = "Type the album's name (and the artist), then click Search.";
    public const string NoneFound = "No covers found. Check the spelling, or try a shorter album name.";
    public const string NoAnswer = "MusicBrainz or the Cover Art Archive didn't answer (they may be busy). Try again in a moment.";
    public const string SomeMissing = " Some couldn't be loaded; search again to retry.";

    private readonly ICoverSearch _search;
    private readonly IUiServices _ui;
    private readonly Action<string, Exception>? _onError;
    private readonly CoverQuestion _start;
    private CancellationTokenSource? _cts;
    private int _version;
    private bool _disposed;

    private string _artist, _album;
    private CoverFound? _selected;
    private bool _isSearching;
    private string _status = AskForNames;

    public CoverLookupViewModel(ICoverSearch search, IUiServices ui, CoverQuestion start, Action<string, Exception>? onError = null)
    {
        (_search, _ui, _start, _onError) = (search, ui, start, onError);
        (_artist, _album) = (start.Artist, start.Album);
        SearchCommand = new RelayCommand(() => _ = SearchAsync(), () => CanSearch);
    }

    public RelayCommand SearchCommand { get; }

    public string Artist { get => _artist; set => Set(ref _artist, value ?? ""); }
    public string Album { get => _album; set { if (Set(ref _album, value ?? "")) SearchCommand.RaiseCanExecuteChanged(); } }

    public ObservableCollection<CoverFound> Covers { get; } = [];

    public CoverFound? Selected { get => _selected; set { if (Set(ref _selected, value)) OnPropertyChanged(nameof(CanUse)); } }
    public bool CanUse => Selected is not null;

    public bool IsSearching { get => _isSearching; private set => Set(ref _isSearching, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    /// <summary>The CD's own look-up already found the album: usable until the person asks for another one.</summary>
    private string? KnownAlbum => Artist == _start.Artist && Album == _start.Album ? _start.ReleaseGroupId : null;

    private bool CanSearch => !string.IsNullOrWhiteSpace(Album) || KnownAlbum is { Length: > 0 };

    /// <summary>Starts over with the names in the boxes; a search still running is given up.</summary>
    public async Task SearchAsync()
    {
        if (_disposed || !CanSearch) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var (ct, version) = (_cts.Token, ++_version);
        var question = new CoverQuestion(Artist.Trim(), Album.Trim(), KnownAlbum);
        Covers.Clear();
        Selected = null;
        (IsSearching, Status) = (true, Searching);

        var complete = false;
        try
        {
            complete = await Task.Run(() => _search.SearchAsync(question, cover => Post(version, () => Covers.Add(cover)), ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e)   // anything unforeseen must not leave the window searching forever
        {
            try { _onError?.Invoke("Looking for covers failed", e); }
            catch (Exception) { /* logging must not break the window */ }
        }
        Post(version, () =>
        {
            IsSearching = false;
            Status = Covers.Count == 0 ? (complete ? NoneFound : NoAnswer)
                : (Covers.Count == 1 ? "1 cover found." : $"{Covers.Count} covers found.") + (complete ? "" : SomeMissing);
        });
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
