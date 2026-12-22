using System.Collections.ObjectModel;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Podcasts;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels.Podcasts;

/// <summary>A show in the "Add Podcast" window's list.</summary>
public sealed class FoundShowViewModel : ObservableObject
{
    private byte[]? _picture;
    private bool _isSubscribed, _isBusy;

    public FoundShowViewModel(PodcastFound found, bool subscribed) => (Found, _isSubscribed) = (found, subscribed);

    public PodcastFound Found { get; }
    public string Title => Found.Title;
    public string Detail => string.Join(" · ", new[]
    {
        Found.Author, Found.Genre, Found.EpisodeCount > 0 ? $"{Found.EpisodeCount:N0} episode{(Found.EpisodeCount == 1 ? "" : "s")}" : "",
    }.Where(s => s.Length > 0));

    public byte[]? Picture { get => _picture; internal set => Set(ref _picture, value); }
    public bool IsSubscribed { get => _isSubscribed; internal set { if (Set(ref _isSubscribed, value)) Announce(); } }
    public bool IsBusy { get => _isBusy; internal set { if (Set(ref _isBusy, value)) Announce(); } }
    public string ButtonText => IsSubscribed ? "Subscribed" : IsBusy ? "Adding…" : "Subscribe";
    public bool CanSubscribe => !IsSubscribed && !IsBusy;

    private void Announce()
    {
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(CanSubscribe));
    }
}

/// <summary>
/// The "Add Podcast" window: words to look for in Apple's podcast directory, or a feed's address to subscribe to directly.
/// Runs on the UI thread. Disposing it (the window closed) stops what is still loading.
/// </summary>
public sealed class AddPodcastViewModel : ObservableObject, IDisposable
{
    public const string Start = "Type a show's name, or paste the address of its feed.";
    private readonly PodcastLibrary _podcasts;
    private readonly IUiServices _ui;
    private CancellationTokenSource _cts = new();
    private int _version;
    private bool _disposed;
    private string _text = "";
    private string _status = Start;
    private bool _isBusy;

    public AddPodcastViewModel(PodcastLibrary podcasts, IUiServices ui)
    {
        (_podcasts, _ui) = (podcasts, ui);
        SearchCommand = new RelayCommand(() => _ = SearchAsync(), () => !string.IsNullOrWhiteSpace(Text));
        SubscribeCommand = new RelayCommand(p => { if (p is FoundShowViewModel show) _ = SubscribeAsync(show); });
    }

    public RelayCommand SearchCommand { get; }
    public RelayCommand SubscribeCommand { get; }
    public ObservableCollection<FoundShowViewModel> Results { get; } = [];

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value ?? "")) return;
            OnPropertyChanged(nameof(ButtonText));
            SearchCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Words are searched for; an address is subscribed to.</summary>
    private string? Address => _text.Contains('/') ? PodcastFeed.FeedAddress(_text) : null;
    public string ButtonText => Address is null ? "Search" : "Subscribe";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    /// <summary>The feed of the last show subscribed to here, so the page can open it.</summary>
    public string? LastAdded { get; private set; }

    public async Task SearchAsync()
    {
        if (_disposed || string.IsNullOrWhiteSpace(Text)) return;
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        var (ct, version) = (_cts.Token, ++_version);
        var address = Address;
        IsBusy = true;
        if (address is null) Results.Clear();
        Status = address is null ? "Searching…" : "Reading the feed…";
        string status;
        IReadOnlyList<PodcastFound> found = [];
        try
        {
            if (address is not null)
            {
                var show = await _podcasts.SubscribeAsync(address, ct).ConfigureAwait(false);
                LastAdded = show.Feed;
                status = $"Subscribed to “{show.Title}”.";
            }
            else
            {
                found = await _podcasts.Client.SearchAsync(Text, ct).ConfigureAwait(false);
                status = found.Count switch { 0 => "No shows found. Check the spelling, or try fewer words.", 1 => "1 show found.", _ => $"{found.Count} shows found." };
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (PodcastException e) { status = e.Message; }
        catch (Exception e)   // the window must not stay busy forever
        {
            _podcasts.OnError?.Invoke("Looking for podcasts failed", e);
            status = "Something went wrong. Try again.";
        }
        Post(version, () =>
        {
            foreach (var f in found) Results.Add(new FoundShowViewModel(f, _podcasts.IsSubscribed(f.Feed)));
            IsBusy = false;
            Status = status;
            _ = LoadPicturesAsync(version, Results.ToList(), ct);
        });
    }

    private async Task LoadPicturesAsync(int version, IReadOnlyList<FoundShowViewModel> shows, CancellationToken ct)
    {
        try
        {
            foreach (var show in shows)
            {
                if (show.Found.ImageUrl is not { } url) continue;
                if (await _podcasts.Client.PictureAsync(url, ct).ConfigureAwait(false) is { } picture) Post(version, () => show.Picture = picture);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _podcasts.OnError?.Invoke("Loading podcast covers failed", e); }
    }

    public async Task SubscribeAsync(FoundShowViewModel show)
    {
        if (!show.CanSubscribe) return;
        show.IsBusy = true;
        string status;
        var done = false;
        try
        {
            // Not cancelled by another search or by closing the window: the person clicked Subscribe.
            var added = await _podcasts.SubscribeAsync(show.Found.Feed).ConfigureAwait(false);
            LastAdded = added.Feed;
            status = $"Subscribed to “{added.Title}”.";
            done = true;
        }
        catch (PodcastException e) { status = $"{show.Title}: {e.Message}"; }
        catch (Exception e)
        {
            _podcasts.OnError?.Invoke("Subscribing to a podcast failed", e);
            status = "Something went wrong. Try again.";
        }
        _ui.Post(() =>
        {
            show.IsBusy = false;
            show.IsSubscribed = done;
            if (!_disposed) Status = status;
            else if (!done) _ui.ShowError("Couldn't subscribe", status);
        });
    }

    private void Post(int version, Action apply) => _ui.Post(() =>
    {
        if (!_disposed && version == _version) apply();
    });

    public void Dispose()
    {
        _disposed = true;
        _cts.Cancel();
    }
}
