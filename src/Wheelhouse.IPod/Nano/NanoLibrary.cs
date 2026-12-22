namespace Wheelhouse.IPod.Nano;

/// <summary>The song list as the nano's small databases need it. Dates are Unix seconds (0 = none).</summary>
internal sealed record NanoLibrary(IReadOnlyList<NanoSong> Songs, IReadOnlyList<NanoContainer> Containers, ulong Id, int Version, string DeviceName,
    ulong MasterId, long MasterCreated, long MasterModified)
{
    public bool HasPodcasts => Songs.Any(s => s.IsPodcast);
}

internal sealed class NanoSong
{
    public uint Id { get; init; }
    public ulong PersistentId { get; init; }
    public uint MediaType { get; init; }
    public bool IsPodcast { get; init; }
    public uint FileType { get; init; }
    public bool Compilation { get; init; }
    public int Rating { get; init; }
    public int AppRating { get; init; }
    public long LastModified { get; init; }
    public uint Size { get; init; }
    public uint LengthMs { get; init; }
    public uint Number { get; init; }
    public uint TotalNumber { get; init; }
    public uint Disc { get; init; }
    public uint TotalDiscs { get; init; }
    public uint Year { get; init; }
    public uint BitRate { get; init; }
    public uint SampleRate { get; init; }
    public int Volume { get; init; }
    public uint StartMs { get; init; }
    public uint StopMs { get; init; }
    public uint SoundCheck { get; init; }
    public uint Plays { get; init; }
    public long LastPlayed { get; init; }
    public uint Skips { get; init; }
    public long LastSkipped { get; init; }
    public long DateAdded { get; init; }
    public long Released { get; init; }
    public uint BookmarkMs { get; init; }
    public bool Unticked { get; init; }
    public int Bpm { get; init; }
    public int MpegType { get; init; }
    public int Advisory { get; init; }
    public bool Purchased { get; init; }
    public bool SkipWhenShuffling { get; init; }
    public bool RememberPosition { get; init; }
    public bool HasLyrics { get; init; }
    public bool Played { get; init; }
    public uint Pregap { get; init; }
    public ulong SampleCount { get; init; }
    public uint Postgap { get; init; }
    public ulong GaplessPayload { get; init; }
    public bool Gapless { get; init; }
    public bool GaplessAlbum { get; init; }
    public uint Season { get; init; }
    public uint EpisodeNumber { get; init; }
    public uint ArtworkId { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";
    public string Composer { get; init; } = "";
    public string Show { get; init; } = "";
    public string Episode { get; init; } = "";
    public string Category { get; init; } = "";
    public string Equalizer { get; init; } = "";
    public string Comment { get; init; } = "";
    public string Grouping { get; init; } = "";
    public string Description { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Copyright { get; init; } = "";
    public string PodcastGuid { get; init; } = "";
    public string PodcastFeed { get; init; } = "";
    public string Keywords { get; init; } = "";
    public string Network { get; init; } = "";
    public string SortTitle { get; init; } = "";
    public string SortArtist { get; init; } = "";
    public string SortAlbum { get; init; } = "";
    public string SortAlbumArtist { get; init; } = "";
    public string SortComposer { get; init; } = "";
    public string SortShow { get; init; } = "";
    /// <summary>Like iPod_Control/Music/F00/ABCD.m4a.</summary>
    public string Location { get; init; } = "";
    public byte[]? Chapters { get; init; }
}

/// <summary>A smart playlist's settings, as stored in the song list.</summary>
internal sealed record NanoSmartRules(int LiveUpdate, int CheckRules, int CheckLimits, int LimitType, uint LimitSort, uint LimitValue, int CheckedOnly, int Reverse);

/// <summary>A playlist, a playlist folder, or one of the iPod's own menu entries (<see cref="IsCategory"/>).</summary>
internal sealed class NanoContainer
{
    public ulong Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsCategory { get; init; }
    public int Category { get; init; }
    public bool Hidden { get; init; }
    public bool IsFolder { get; init; }
    public bool IsGenius { get; init; }
    public bool IsPodcasts { get; init; }
    /// <summary>The song a Genius playlist was made from (its persistent id), or 0.</summary>
    public ulong Seed { get; init; }
    public ulong Parent { get; set; }
    public long Created { get; init; }
    public long Modified { get; init; }
    public IReadOnlyList<uint> Songs { get; init; } = [];
    public NanoSmartRules? Rules { get; init; }
    public byte[]? Criteria { get; init; }
}
