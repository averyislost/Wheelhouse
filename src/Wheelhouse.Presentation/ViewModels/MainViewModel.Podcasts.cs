using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Podcasts;
using Wheelhouse.Presentation.ViewModels.Podcasts;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>The Podcasts entry in the sidebar and its page.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Null until <see cref="AttachPodcasts"/>.</summary>
    public PodcastsViewModel? Podcasts { get; private set; }

    public bool IsPodcastsSource => _selectedSource?.Kind == SourceKind.Podcasts;

    private long _nextPodcastLook;

    /// <summary>Once a minute: are there shows whose new episodes should be downloaded by themselves?</summary>
    private void TickPodcasts()
    {
        if (Podcasts is null || Environment.TickCount64 < _nextPodcastLook) return;
        _nextPodcastLook = Environment.TickCount64 + 60_000;
        Podcasts.CheckDue();
    }

    /// <summary>Hooks up the subscriptions. Nothing goes online here.</summary>
    public void AttachPodcasts(PodcastLibrary podcasts, Action saveSettings)
    {
        Podcasts = new PodcastsViewModel(podcasts, _ui, _settings, saveSettings, PlayFrom, () => { if (IsPodcastsSource) UpdateStatus(); });
        // Plays, places and removals of downloaded episodes show on the page (while it is open; opening it reads everything anew).
        _library.Changed += (_, e) =>
        {
            if (IsPodcastsSource && e.Kind is LibraryChangeKind.StatsUpdated or LibraryChangeKind.TracksUpdated or LibraryChangeKind.TracksAdded or LibraryChangeKind.TracksRemoved)
                Podcasts.QueueRefresh();
        };
        OnPropertyChanged(nameof(Podcasts));
    }
}
