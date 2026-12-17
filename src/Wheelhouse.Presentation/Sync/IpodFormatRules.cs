using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;

namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// Turns an iPod's format settings into "what does this song become" (spec "Per-playlist/album overrides"). A song in
/// one or more overrides takes the best of their choices (<see cref="IpodFormatChoices.Rank"/>), which beats the main
/// choice in both directions; any other song takes the main choice. Overrides whose playlist isn't in the members, or
/// whose album key matches no song, simply match nothing. Immutable and safe to share between threads.
/// </summary>
public sealed class IpodFormatRules
{
    private readonly IReadOnlyList<IpodFormatOverride> _overrides;
    private readonly IReadOnlyDictionary<long, IReadOnlyList<long>> _playlistMembers;
    /// <summary>Library track id → the best choice among playlist overrides holding it.</summary>
    private readonly Dictionary<long, IpodFormatChoice> _byTrack = [];
    /// <summary>Track.AlbumKey → the best choice among album overrides for it.</summary>
    private readonly Dictionary<string, IpodFormatChoice> _byAlbum = new(StringComparer.Ordinal);

    public IpodFormatRules(IpodFormatChoice main, IReadOnlyList<IpodFormatOverride> overrides,
        IReadOnlyDictionary<long, IReadOnlyList<long>> playlistMembers)
    {
        Main = main;
        _overrides = overrides.Select(o => o.Clone()).ToList();
        _playlistMembers = playlistMembers;
        foreach (var o in _overrides)
        {
            var choice = IpodFormatChoices.Parse(o.ConvertTo);
            if (o.PlaylistId is { } id && playlistMembers.TryGetValue(id, out var members))
                foreach (var trackId in members) Keep(_byTrack, trackId, choice);
            if (o.AlbumKey is { } album) Keep(_byAlbum, album, choice);
        }
    }

    /// <summary>The rules for a record's settings (defaults without a record).</summary>
    public static IpodFormatRules For(IpodFormatSettings settings, IReadOnlyDictionary<long, IReadOnlyList<long>> playlistMembers) =>
        new(IpodFormatChoices.Parse(settings.ConvertTo), settings.Overrides, playlistMembers);

    public IpodFormatChoice Main { get; }

    /// <summary>The songs of each playlist with its own format.</summary>
    public IReadOnlyDictionary<long, IReadOnlyList<long>> PlaylistMembers => _playlistMembers;

    private static void Keep<TKey>(Dictionary<TKey, IpodFormatChoice> map, TKey key, IpodFormatChoice choice) where TKey : notnull =>
        map[key] = map.TryGetValue(key, out var had) ? IpodFormatChoices.Best(had, choice) : choice;

    /// <summary>The song's choice: the best among overrides that contain it, else the main choice.</summary>
    public IpodFormatChoice ChoiceFor(Track t)
    {
        IpodFormatChoice? best = null;
        if (_byTrack.TryGetValue(t.Id, out var byPlaylist)) best = byPlaylist;
        if (_byAlbum.Count > 0 && _byAlbum.TryGetValue(t.AlbumKey, out var byAlbum))
            best = best is { } b ? IpodFormatChoices.Best(b, byAlbum) : byAlbum;
        return best ?? Main;
    }

    public IpodPlan PlanFor(Track t) => FormatInfo.PlanForIpod(t, ChoiceFor(t));

    /// <summary>The same rules with a different main choice (for the size of each drop-down option).</summary>
    public IpodFormatRules WithMain(IpodFormatChoice main) => new(main, this);

    /// <summary>A copy with another main choice, sharing the (read-only) override maps.</summary>
    private IpodFormatRules(IpodFormatChoice main, IpodFormatRules from)
    {
        Main = main;
        _overrides = from._overrides;
        _playlistMembers = from._playlistMembers;
        _byTrack = from._byTrack;
        _byAlbum = from._byAlbum;
    }
}
