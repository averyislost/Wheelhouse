using System.Globalization;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Podcasts;
using Wheelhouse.Core.Util;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Podcasts;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.ViewModels.Podcasts;

/// <summary>A line in the list of shows.</summary>
public sealed record PodcastShowItem(string Feed, string Title, string Author, string Description, byte[]? Picture, int Episodes, int Unplayed, int Downloaded, bool DownloadNew)
{
    public string Initials => TileText.Initials(Title);
    /// <summary>Downloaded episodes not heard yet.</summary>
    public string Badge => Unplayed > 0 ? Unplayed.ToString("N0") : "";
    public bool HasBadge => Unplayed > 0;
    public string Subtitle => string.Join(" · ", new[] { Author, TimeFormat.Count(Episodes, "episode", "episodes"), Downloaded > 0 ? $"{Downloaded:N0} downloaded" : "" }.Where(s => s.Length > 0));
}

/// <summary>A line in a show's list of episodes.</summary>
public sealed class PodcastEpisodeItem : ObservableObject
{
    private EpisodeDownload _download;

    internal PodcastEpisodeItem(string feed, PodcastEpisode episode, Track? track, EpisodeDownload download)
    {
        (Feed, Episode, Track, _download) = (feed, episode, track, download);
        IsPlayed = track is null ? episode.Played : track.ResumeMs == 0 && (track.PlayCount > 0 || episode.Played);
        Description = episode.Description.ReplaceLineEndings(" ");
    }

    public string Feed { get; }
    public PodcastEpisode Episode { get; }
    /// <summary>Its library entry when it is downloaded.</summary>
    public Track? Track { get; }
    public string Guid => Episode.Guid;
    public string Title => Episode.Title;
    public string Description { get; }
    /// <summary>All of it, for the tooltip.</summary>
    public string? FullDescription => Episode.Description.Length > 0 ? Episode.Description : null;
    public bool IsPlayed { get; }
    public bool IsDownloaded => Track is not null;

    public string Detail
    {
        get
        {
            var ms = Track is { DurationMs: > 0 } t ? t.DurationMs : Episode.DurationMs;
            var date = Episode.PublishedUtc?.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture) ?? "";
            var length = Track is { ResumeMs: > 0 } left && ms > left.ResumeMs ? Minutes(ms - left.ResumeMs) + " left" : ms > 0 ? Minutes(ms) : "";
            var number = Episode.Number == 0 ? "" : Episode.Season > 0 ? $"Season {Episode.Season}, episode {Episode.Number}" : $"Episode {Episode.Number}";
            return string.Join(" · ", new[] { date, length, number, IsPlayed ? "Played" : "" }.Where(s => s.Length > 0));
        }
    }

    internal static string Minutes(double ms)
    {
        var minutes = Math.Max(1, (int)Math.Round(ms / 60000));
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} hr" : $"{minutes / 60} hr {minutes % 60} min";
    }

    internal EpisodeDownload Download
    {
        set
        {
            if (!Set(ref _download, value)) return;
            foreach (var name in new[] { nameof(IsDownloading), nameof(IsWaiting), nameof(Percent), nameof(PercentUnknown), nameof(ButtonText), nameof(Problem), nameof(HasProblem) }) OnPropertyChanged(name);
        }
    }

    public bool IsWaiting => _download.State == EpisodeDownloadState.Waiting;
    public bool IsDownloading => _download.State == EpisodeDownloadState.Downloading;
    public int Percent => Math.Max(0, _download.Percent);
    public bool PercentUnknown => IsDownloading && _download.Percent < 0;
    public string? Problem => _download.Problem;
    public bool HasProblem => _download.Problem is not null;
    /// <summary>What the line's button does.</summary>
    public string ButtonText => IsWaiting || IsDownloading ? "Cancel" : IsDownloaded ? "Play" : HasProblem ? "Try Again" : "Download";
}

/// <summary>
/// The Podcasts page: the shows on the left, the chosen show's episodes on the right. The lists are made off the UI thread and
/// only the latest result is shown. All other members run on the UI thread.
/// </summary>
public sealed class PodcastsViewModel : ObservableObject
{
    private readonly PodcastLibrary _podcasts;
    private readonly IUiServices _ui;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly Action<IReadOnlyList<Track>, int, string> _play;
    private readonly Action _statusChanged;
    private string _search = "";
    private string _episodeSearch = "";
    private bool _onlyDownloaded;
    private string? _selectedFeed;
    private int _version;
    private int _queued;
    private Task _refresh = Task.CompletedTask;
    private IReadOnlyList<PodcastShowItem> _shows = [];
    private IReadOnlyList<PodcastEpisodeItem> _episodes = [];
    private bool _isChecking;
    private string _note = "";

    public PodcastsViewModel(PodcastLibrary podcasts, IUiServices ui, AppSettings settings, Action saveSettings,
        Action<IReadOnlyList<Track>, int, string> play, Action statusChanged)
    {
        (_podcasts, _ui, _settings, _saveSettings, _play, _statusChanged) = (podcasts, ui, settings, saveSettings, play, statusChanged);
        AddCommand = new RelayCommand(Add);
        CheckCommand = new RelayCommand(() => _ = CheckAsync(null), () => HasShows && !IsChecking);
        UnsubscribeCommand = new RelayCommand(Unsubscribe, () => SelectedShow is not null);
        ChooseFolderCommand = new RelayCommand(ChooseFolder);
        ActCommand = new RelayCommand(p => { if (p is PodcastEpisodeItem e) Act(e); });
        podcasts.Changed += QueueRefresh;
        podcasts.Progress += (feed, guid, download) => _ui.Post(() =>
        {
            if (feed == _selectedFeed && _episodes.FirstOrDefault(e => e.Guid == guid) is { } item) item.Download = download;
        });
    }

    public RelayCommand AddCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand UnsubscribeCommand { get; }
    public RelayCommand ChooseFolderCommand { get; }
    /// <summary>A line's button: Download, Cancel, Play or Try Again.</summary>
    public RelayCommand ActCommand { get; }

    public IReadOnlyList<PodcastShowItem> Shows { get => _shows; private set => Set(ref _shows, value); }
    public IReadOnlyList<PodcastEpisodeItem> Episodes { get => _episodes; private set => Set(ref _episodes, value); }
    public bool HasShows => _shows.Count > 0;
    public bool NoMatches => SelectedShow is not null && _episodes.Count == 0;
    /// <summary>What an empty list says.</summary>
    public string NoMatchesText => _onlyDownloaded && SelectedShow?.Downloaded == 0 ? "No downloaded episodes of this show"
        : _onlyDownloaded ? "No matches in the downloaded episodes" : "No matches";

    /// <summary>The page's own search box: words in this show's episodes. The library's search box narrows the list as well.</summary>
    public string EpisodeSearch
    {
        get => _episodeSearch;
        set { if (Set(ref _episodeSearch, value ?? "")) Refresh(_search); }
    }

    /// <summary>The two tabs above the episodes; the choice stays when another show is opened.</summary>
    public bool ShowsAll { get => !_onlyDownloaded; set { if (value) ShowOnlyDownloaded(false); } }
    public bool ShowsDownloaded { get => _onlyDownloaded; set { if (value) ShowOnlyDownloaded(true); } }
    public string AllLabel => $"All Episodes ({SelectedShow?.Episodes ?? 0:N0})";
    public string DownloadedLabel => $"Downloaded ({SelectedShow?.Downloaded ?? 0:N0})";

    private void ShowOnlyDownloaded(bool only)
    {
        if (_onlyDownloaded == only) return;
        _onlyDownloaded = only;
        OnPropertyChanged(nameof(ShowsAll));
        OnPropertyChanged(nameof(ShowsDownloaded));
        Refresh(_search);
    }

    private void ClearEpisodeSearch()
    {
        _episodeSearch = "";
        OnPropertyChanged(nameof(EpisodeSearch));
    }

    public PodcastShowItem? SelectedShow
    {
        get => _shows.FirstOrDefault(s => s.Feed == _selectedFeed);
        set
        {
            if (value is null || value.Feed == _selectedFeed) return;   // a list being refilled says null for a moment
            _selectedFeed = value.Feed;
            ClearEpisodeSearch();
            Episodes = [];
            AnnounceSelected();
            Refresh(_search);
        }
    }

    public bool DownloadNew
    {
        get => SelectedShow?.DownloadNew == true;
        set { if (SelectedShow is { } show) _podcasts.SetDownloadNew(show.Feed, value); }
    }

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (!Set(ref _isChecking, value)) return;
            OnPropertyChanged(nameof(CheckLabel));
            CheckCommand.RaiseCanExecuteChanged();
        }
    }
    public string CheckLabel => IsChecking ? "Checking…" : "Check for New Episodes";
    public string FolderText => "Episodes are saved in " + Folder(_settings);

    /// <summary>What the last check found.</summary>
    public string Note { get => _note; private set { if (Set(ref _note, value)) _statusChanged(); } }

    public string StatusText => string.Join("   ·   ", new[]
    {
        _shows.Count == 0 ? "No podcasts yet" : $"{TimeFormat.Count(_shows.Count, "show", "shows")}, {TimeFormat.Count(_shows.Sum(s => s.Downloaded), "episode", "episodes")} downloaded",
        _note,
    }.Where(s => s.Length > 0));

    /// <summary>The folder chosen, or Podcasts in the person's Music folder.</summary>
    public static string Folder(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.PodcastFolder) ? settings.PodcastFolder
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Podcasts");

    // ---------- The lists ----------

    /// <summary>Many changes in a row (a check of all shows) make one refresh.</summary>
    internal void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        _ui.Post(() =>
        {
            Interlocked.Exchange(ref _queued, 0);
            Refresh(_search);
        });
    }

    public void Refresh(string? search)
    {
        _search = search?.Trim() ?? "";
        _refresh = RefreshAsync(++_version, _search + " " + _episodeSearch, _onlyDownloaded, _selectedFeed);
    }

    /// <summary>Completes when the lists show the latest (for the tests).</summary>
    internal async Task WhenRefreshedAsync()
    {
        Task task;
        do { task = _refresh; await task; } while (task != _refresh);
    }

    private async Task RefreshAsync(int version, string search, bool onlyDownloaded, string? selected)
    {
        var (shows, episodes, feed) = await Task.Run(() => Build(search, onlyDownloaded, selected));
        if (version != _version) return;
        _selectedFeed = feed;
        Shows = shows;
        Episodes = episodes;
        OnPropertyChanged(nameof(HasShows));
        AnnounceSelected();
        CheckCommand.RaiseCanExecuteChanged();
        _statusChanged();
    }

    private (IReadOnlyList<PodcastShowItem> Shows, IReadOnlyList<PodcastEpisodeItem> Episodes, string? Feed) Build(string search, bool onlyDownloaded, string? selected)
    {
        var all = _podcasts.Shows;
        var tracks = _podcasts.Downloaded();
        var byShow = tracks.GroupBy(d => d.Key.Feed).ToDictionary(g => g.Key, g => g.Select(d => d.Value).ToList());
        var shows = all.Select(s =>
        {
            var have = byShow.GetValueOrDefault(s.Feed) ?? [];
            return new PodcastShowItem(s.Feed, s.Title, s.Author, s.Description, PictureOf(s.Feed), s.Episodes.Count,
                have.Count(t => t.PlayCount == 0 || t.ResumeMs > 0), have.Count, s.DownloadNew);
        }).ToList();
        var show = all.FirstOrDefault(s => s.Feed == selected) ?? all.FirstOrDefault();
        if (show is null) return (shows, [], null);
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var episodes = show.Episodes
            .Where(e => !onlyDownloaded || tracks.ContainsKey((show.Feed, e.Guid)))
            .Where(e => words.All(w => e.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || e.Description.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .Select(e => new PodcastEpisodeItem(show.Feed, e, tracks.GetValueOrDefault((show.Feed, e.Guid)), _podcasts.DownloadOf(show.Feed, e.Guid))).ToList();
        return (shows, episodes, show.Feed);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Written, byte[] Picture)> _pictures = new();

    private byte[]? PictureOf(string feed)
    {
        if (_podcasts.CoverOf(feed) is not { } path) return null;
        try
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (_pictures.TryGetValue(feed, out var had) && had.Written == written) return had.Picture;
            var picture = File.ReadAllBytes(path);
            _pictures[feed] = (written, picture);
            return picture;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void AnnounceSelected()
    {
        OnPropertyChanged(nameof(SelectedShow));
        OnPropertyChanged(nameof(DownloadNew));
        foreach (var name in new[] { nameof(NoMatches), nameof(NoMatchesText), nameof(AllLabel), nameof(DownloadedLabel) }) OnPropertyChanged(name);
        UnsubscribeCommand.RaiseCanExecuteChanged();
    }

    // ---------- Shows ----------

    private void Add()
    {
        using var window = new AddPodcastViewModel(_podcasts, _ui);
        _ui.ShowAddPodcast(window);
        if (window.LastAdded is not { } feed) return;
        _selectedFeed = feed;
        ClearEpisodeSearch();
        ShowsAll = true;        // nothing of a new show is downloaded yet
        Refresh(_search);
    }

    /// <summary>Looks for new episodes: of all shows, or (<paramref name="feeds"/>) of those that are due.</summary>
    public async Task CheckAsync(IReadOnlyCollection<string>? feeds)
    {
        if (IsChecking) return;
        IsChecking = true;
        var note = "";
        try
        {
            var (count, problems) = await _podcasts.CheckAsync(feeds);
            note = count == 0 ? feeds is null ? "No new episodes" : "" : TimeFormat.Count(count, "new episode", "new episodes");
            // A check nobody asked for doesn't interrupt; one line on the status bar is enough.
            if (problems.Count > 0 && feeds is null) _ui.Post(() => _ui.ShowMessageWithList("Some podcasts couldn't be checked",
                problems.Count == 1 ? problems[0] : $"{problems.Count} podcasts couldn't be checked.", "Show the podcasts", problems));
        }
        catch (Exception e) { _podcasts.OnError?.Invoke("Checking podcasts failed", e); }
        _ui.Post(() =>
        {
            IsChecking = false;
            Note = note;
        });
    }

    /// <summary>Shows that download new episodes by themselves are looked at every 6 hours while Wheelhouse is open.</summary>
    public void CheckDue()
    {
        if (!IsChecking && _podcasts.DueForCheck(TimeSpan.FromHours(6), DateTime.UtcNow) is { Count: > 0 } due) _ = CheckAsync(due);
    }

    private void Unsubscribe()
    {
        if (SelectedShow is not { } show) return;
        if (!_ui.Confirm("Unsubscribe", $"Unsubscribe from “{show.Title}”?" + (show.Downloaded == 0 ? ""
                : $"\n\nIts {TimeFormat.Count(show.Downloaded, "downloaded episode", "downloaded episodes")} will be deleted from this PC."))) return;
        _podcasts.Unsubscribe(show.Feed, deleteFiles: true);
    }

    private void ChooseFolder()
    {
        if (_ui.PickFolder("Choose where podcast episodes are saved") is not { } folder) return;
        _settings.PodcastFolder = folder;
        _saveSettings();
        OnPropertyChanged(nameof(FolderText));
    }

    // ---------- Episodes ----------

    /// <summary>The line's button, a double-click or Enter.</summary>
    public void Act(PodcastEpisodeItem e)
    {
        if (e.IsWaiting || e.IsDownloading) _podcasts.CancelDownload(e.Feed, e.Guid);
        else if (e.IsDownloaded) Play(e);
        else _podcasts.Download(e.Feed, e.Guid);
    }

    /// <summary>Plays it, and then the show's later downloaded episodes.</summary>
    private void Play(PodcastEpisodeItem e)
    {
        var list = _episodes.Where(x => x.Track is not null).Select(x => x.Track!).Reverse().ToList();   // oldest first
        var index = list.FindIndex(t => t.Id == e.Track!.Id);
        if (index >= 0) _play(list, index, SelectedShow?.Title ?? "Podcasts");
    }

    public void Download(IReadOnlyList<PodcastEpisodeItem> episodes)
    {
        foreach (var e in episodes.Where(e => !e.IsDownloaded).Reverse()) _podcasts.Download(e.Feed, e.Guid);   // oldest first
    }

    public void SetPlayed(IReadOnlyList<PodcastEpisodeItem> episodes, bool played)
    {
        if (episodes.Count > 0) _podcasts.SetPlayed(episodes[0].Feed, episodes.Select(e => e.Guid).ToHashSet(), played);
    }

    public void DeleteDownloads(IReadOnlyList<PodcastEpisodeItem> episodes)
    {
        var have = episodes.Where(e => e.IsDownloaded).ToList();
        if (have.Count == 0) return;
        if (!_ui.Confirm("Delete Download", (have.Count == 1 ? $"Delete the download of “{have[0].Title}”" : $"Delete {have.Count:N0} downloads")
                + " from this PC?\n\nYou can download " + (have.Count == 1 ? "it" : "them") + " again as long as the show offers " + (have.Count == 1 ? "it." : "them."))) return;
        var failed = _podcasts.DeleteDownloads(have[0].Feed, have.Select(e => e.Guid).ToHashSet());
        if (failed.Count > 0) _ui.ShowMessageWithList("Some downloads couldn't be deleted",
            "They may be playing right now. Stop them, then try again.", "Show the episodes", failed);
    }

    /// <summary>The right-click menu of these lines.</summary>
    public IReadOnlyList<(string Text, Action Run)> MenuFor(IReadOnlyList<PodcastEpisodeItem> episodes)
    {
        var menu = new List<(string, Action)>();
        if (episodes.Count == 0) return menu;
        if (episodes is [{ IsDownloaded: true } one]) menu.Add(("Play", () => Play(one)));
        if (episodes.Any(e => !e.IsDownloaded && !e.IsWaiting && !e.IsDownloading)) menu.Add(("Download", () => Download(episodes)));
        if (episodes.Any(e => e.IsWaiting || e.IsDownloading))
            menu.Add(("Cancel Download", () => { foreach (var e in episodes) _podcasts.CancelDownload(e.Feed, e.Guid); }));
        if (episodes.Any(e => !e.IsPlayed)) menu.Add(("Mark as Played", () => SetPlayed(episodes, true)));
        if (episodes.Any(e => e.IsPlayed)) menu.Add(("Mark as Not Played", () => SetPlayed(episodes, false)));
        if (episodes.Any(e => e.IsDownloaded)) menu.Add(("Delete Download…", () => DeleteDownloads(episodes)));
        if (episodes is [{ Track: { } track }]) menu.Add(("Show in File Explorer", () => _ui.RevealInExplorer(track.Path)));
        return menu;
    }
}
