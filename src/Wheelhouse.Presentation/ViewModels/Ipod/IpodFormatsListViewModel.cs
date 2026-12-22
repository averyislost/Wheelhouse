using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.Presentation.ViewModels;

/// <summary>
/// The Formats window ("Formats for albums and playlists"): a search box over one list of every playlist and album.
/// First come the ones with their own format (ones no longer in the library too, greyed), then the other playlists,
/// then the other albums, each group by name. The list is built and filtered off the UI thread (latest wins) and built
/// again after every format change, so rows move between the groups and their tags follow. The right-click Format menu
/// acts on the highlighted rows through the page.
/// </summary>
public sealed class IpodFormatsListViewModel : ObservableObject
{
    private readonly IpodPageViewModel _page;
    private int _buildVersion;
    private int _filterVersion;
    private volatile bool _closed;
    private IReadOnlyList<IpodFormatsListRow> _all = [];

    internal IpodFormatsListViewModel(IpodPageViewModel page) => _page = page;

    public string Title => IpodPageText.FormatsWindowTitle;

    private string _search = "";
    /// <summary>Filters the list (part of the name, any case).</summary>
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value ?? "")) ScheduleFilter();
        }
    }

    private IReadOnlyList<IpodFormatsListRow> _rows = [];
    /// <summary>The rows shown (after the search).</summary>
    public IReadOnlyList<IpodFormatsListRow> Rows { get => _rows; private set => Set(ref _rows, value); }

    private bool _isLoading = true;
    /// <summary>True until the list has been built once.</summary>
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    /// <summary>The Format menu for the highlighted rows (null when there are none); see <see cref="IpodPageViewModel.FormatMenuFor"/>.</summary>
    public IpodFormatMenu? FormatMenuFor(IEnumerable<object?> rows) => _closed ? null : _page.FormatMenuFor(rows);

    /// <summary>Raised once when the list stops, e.g. its page went away because the iPod was unplugged: the window closes.</summary>
    public event EventHandler? Closed;

    /// <summary>The window closed, or its page did: nothing more is built or shown.</summary>
    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The list has stopped (its window or its page closed).</summary>
    public bool IsClosed => _closed;

    /// <summary>Builds the list again in the background from the library and the page's overrides now.</summary>
    internal void Rebuild()
    {
        if (_closed) return;
        var version = Interlocked.Increment(ref _buildVersion);
        var (overrides, search, library) = (_page.Overrides, _search, _page.Library);
        _page.RunListJob(() => !_closed && Volatile.Read(ref _buildVersion) == version, () =>
        {
            var all = Build(library, overrides);
            var shown = Filter(all, search);
            return () =>
            {
                _all = all;
                Interlocked.Increment(ref _filterVersion);
                if (search == _search) Rows = shown;
                else ScheduleFilter();
                IsLoading = false;
            };
        });
    }

    private void ScheduleFilter()
    {
        if (_closed) return;
        var version = Interlocked.Increment(ref _filterVersion);
        var (all, search) = (_all, _search);
        _page.RunListJob(() => !_closed && Volatile.Read(ref _filterVersion) == version, () =>
        {
            var shown = Filter(all, search);
            return () => Rows = shown;
        });
    }

    private static IReadOnlyList<IpodFormatsListRow> Filter(IReadOnlyList<IpodFormatsListRow> all, string search)
    {
        var text = search.Trim();
        return text.Length == 0 ? all : all.Where(r => r.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    /// <summary>The whole list (off the UI thread): own format first (missing ones included), then playlists, then albums.</summary>
    internal static IReadOnlyList<IpodFormatsListRow> Build(MusicLibrary library, IReadOnlyList<IpodFormatOverride> overrides)
    {
        var playlists = library.Playlists.Select(p => new IpodFormatTarget(p.Id, null, p.Name)).ToList();
        var albums = IpodSyncSelection.Music(library.Snapshot()).GroupBy(t => t.AlbumKey, StringComparer.Ordinal)
            .Select(g => new IpodFormatTarget(null, g.Key, IpodPageText.AlbumName(g.First().EffectiveAlbumArtist, g.First().Album)))
            .ToList();
        var inLibrary = new Dictionary<string, IpodFormatTarget>(StringComparer.Ordinal);
        foreach (var t in playlists.Concat(albums)) inLibrary.TryAdd(t.Key, t);

        var own = new List<IpodFormatsListRow>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in overrides)
        {
            var key = IpodFormatTarget.KeyOf(o);
            if (!taken.Add(key)) continue;
            var tag = IpodPageText.FormatTag(IpodFormatChoices.Parse(o.ConvertTo));
            var found = inLibrary.GetValueOrDefault(key);
            var target = found ?? new IpodFormatTarget(o.PlaylistId, o.AlbumKey,
                string.IsNullOrWhiteSpace(o.Name) ? (o.PlaylistId is not null ? "A playlist" : "An album") : o.Name);
            own.Add(new IpodFormatsListRow(target, found is null, tag));
        }

        var byName = StringComparer.CurrentCultureIgnoreCase;
        IEnumerable<IpodFormatsListRow> Others(IEnumerable<IpodFormatTarget> targets) => targets
            .Where(t => !taken.Contains(t.Key))
            .OrderBy(t => t.Name, byName)
            .Select(t => new IpodFormatsListRow(t, false, null));
        return own.OrderBy(r => r.Name, byName).Concat(Others(playlists)).Concat(Others(albums)).ToList();
    }
}
