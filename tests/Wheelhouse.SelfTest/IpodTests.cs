using System.Text.Json;
using System.Text.Json.Nodes;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.SelfTest;

/// <summary>
/// iPod database checks. The expected results (Fixtures/iTunesDB/*.iopenpod.json) were produced by running
/// iOpenPod's own parser on the same fixture databases, so these tests prove the C# port reads what iOpenPod reads.
/// </summary>
public static class IpodTests
{
    private const string FixtureGuid = "0123456789abcdef";

    /// <summary>Read the songs JSON that tests/tools (iop_add / make_ipod_fixtures.py) also feed to iOpenPod.</summary>
    public static IReadOnlyList<NewIpodTrack> NewTracksFromJson(string json)
    {
        var result = new List<NewIpodTrack>();
        foreach (var node in JsonNode.Parse(json)!["tracks"]!.AsArray())
        {
            var t = node!.AsObject();
            var m = t["metadata"]?.AsObject() ?? new JsonObject();
            string S(JsonObject o, string k) => o[k]?.GetValue<string>() ?? "";
            uint U(JsonObject o, string k) => o[k]?.GetValue<uint>() ?? 0;
            long L(JsonObject o, string k) => o[k]?.GetValue<long>() ?? 0;
            bool B(JsonObject o, string k) => o[k]?.GetValue<bool>() ?? false;
            result.Add(new NewIpodTrack
            {
                Title = S(t, "title"), Artist = S(t, "artist"), Album = S(t, "album"), Genre = S(t, "genre"),
                AlbumArtist = S(t, "album_artist"), LengthMs = U(t, "length_ms"), Year = U(t, "year"),
                TrackNumber = U(t, "track_number"), SizeBytes = U(t, "size_bytes"), BitrateKbps = U(t, "bitrate_kbps"),
                Rating = (byte)U(t, "rating"),
                Encoding = Enum.Parse<IpodAudioEncoding>(S(t, "encoding"), ignoreCase: true),
                Playlists = t["playlists"]?.AsArray().Select(p => p!.GetValue<ulong>()).ToArray() ?? [],
                Location = S(m, "location"), FileFormat = S(m, "file_format"), Composer = S(m, "composer"),
                Comment = S(m, "comment"), Grouping = S(m, "grouping"), SortTitle = S(m, "sort_title"),
                SortArtist = S(m, "sort_artist"), SortAlbum = S(m, "sort_album"), SortAlbumArtist = S(m, "sort_album_artist"),
                SortComposer = S(m, "sort_composer"), SampleRateHz = U(m, "sample_rate_hz"), TotalTracks = U(m, "total_tracks"),
                DiscNumber = U(m, "disc_number"), TotalDiscs = U(m, "total_discs"), DateAdded = L(m, "date_added"),
                LastModified = L(m, "last_modified"), ReleaseDate = L(m, "release_date"), Bpm = (ushort)U(m, "bpm"),
                VariableBitrate = B(m, "variable_bitrate"), Compilation = B(m, "compilation"),
                Pregap = U(m, "pregap"), SampleCount = m["sample_count"]?.GetValue<ulong>() ?? 0, Postgap = U(m, "postgap"),
                Gapless = B(m, "gapless"), GaplessAlbum = B(m, "gapless_album"),
                NormalizationGainDb = m["normalization_gain_db"]?.GetValue<double>(),
                Kind = Enum.TryParse<IpodMediaKind>(S(t, "kind"), true, out var kind) ? kind : IpodMediaKind.Music, BookmarkMs = U(m, "bookmark_time_ms"),
                Show = S(t, "show"), SeasonNumber = U(t, "season_number"), EpisodeNumber = U(t, "episode_number"), Description = S(m, "description"),
                Subtitle = S(m, "subtitle"), PodcastGuid = S(m, "podcast_guid"), PodcastFeed = S(m, "podcast_rss_url"),
            });
        }
        return result;
    }

    public static void Run(Check t)
    {
        Console.WriteLine("iPod database (ported from iOpenPod):");
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "iTunesDB");

        foreach (var name in new[] { "original-empty", "captured-album-index-36", "captured-album-index-36-overrides" })
        {
            var bytes = Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, name + ".b64")));
            var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, name + ".iopenpod.json")))!.AsObject();
            var db = ITunesDbReader.Read(bytes);
            var actual = Summary(db);

            foreach (var key in new[] { "version", "dbid", "scheme", "datasets", "tracks", "playlists" })
                t.True($"{name}: {key} matches iOpenPod", JsonNode.DeepEquals(expected[key], actual[key]),
                    Diff(expected[key], actual[key]));

            if (expected["hash58"] is { } h)
            {
                var signed = Hash58.Sign(bytes, Hash58.ParseGuid(FixtureGuid));
                var sig = Convert.ToHexString(signed, Hash58.SignatureOffset, Hash58.SignatureSize).ToLowerInvariant();
                t.Equal($"{name}: HASH58 matches iOpenPod", h.GetValue<string>(), sig);
                t.True($"{name}: signed copy verifies", Hash58.Verify(signed, Hash58.ParseGuid(FixtureGuid)));
                t.True($"{name}: wrong GUID doesn't verify", !Hash58.Verify(signed, Hash58.ParseGuid("0123456789abcdee")));
                t.Equal($"{name}: re-reading signed copy keeps tracks", db.Tracks.Count, ITunesDbReader.Read(signed).Tracks.Count);
            }
        }

        // Real-world-shaped details on the larger fixture.
        var big = ITunesDbReader.Read(Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, "captured-album-index-36.b64"))));
        t.Equal("fixture has 60 tracks", 60, big.Tracks.Count);
        t.True("master playlist found", big.Master is { IsMaster: true });
        t.Equal("master lists every track", big.Tracks.Count, big.Master!.Items.Count);
        t.True("every master item points at a track",
            big.Master.Items.All(i => big.Tracks.Any(tr => tr.TrackId == i.TrackId)));
        t.Equal("first track title", "Fixture Track 001", big.Tracks[0].Title);

        // Damaged data is reported, not misread.
        var empty = Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, "original-empty.b64")));
        t.True("truncated database is rejected", Throws(() => ITunesDbReader.Read(empty[..(empty.Length - 10)])));
        var bad = (byte[])empty.Clone(); bad[0] = (byte)'x';
        t.True("wrong root marker is rejected", Throws(() => ITunesDbReader.Read(bad)));

        // GUID, SysInfo, paths, dates.
        t.Equal("GUID parse", "000A27001234ABCD", Convert.ToHexString(Hash58.ParseGuid("0x000A27001234abcd")));
        t.Equal("SysInfo GUID", "000A27001234ABCD",
            IpodDevice.FirewireGuidFromSysInfo("BoardHwName: iPod Q98\nFirewireGuid: 0x000A27001234abcd\nModelNumStr: xB029\n"));
        t.Equal("SysInfoExtended GUID", "000A27001234ABCD", IpodDevice.FirewireGuidFromSysInfoExtended(
            "<dict><key>FireWireGUID</key>\n\t<string>000A27001234ABCD</string></dict>"));
        t.Equal("all-zero GUID ignored", null, IpodDevice.FirewireGuidFromSysInfo("FirewireGuid: 0x0000000000000000"));
        t.Equal("iPod location → Windows path", @"E:\iPod_Control\Music\F01\ABCD.mp3",
            IpodDevice.LocationToPath(@"E:\", ":iPod_Control:Music:F01:ABCD.mp3"));
        t.Equal("Mac time 0 = never", null, MacTime.ToDateTime(0));
        t.Equal("Mac time round trip", new DateTime(2026, 12, 8, 14, 30, 0),
            MacTime.ToDateTime(MacTime.FromDateTime(new DateTime(2026, 12, 8, 14, 30, 0))));

        BackupTest(t, empty);
        WriterTests(t, dir);
        IpodTestAlbumTests.Run(t, dir);
        ArtworkTests.Run(t);
        ArtworkTests.EncodeTests(t);
        ArtworkTests.WriteTests(t);
        IpodUpdateTests.Run(t, dir, Hash58.ParseGuid(FixtureGuid));
        IpodPlaylistTests.Run(t, dir, Hash58.ParseGuid(FixtureGuid));
        IpodChangeSetTests.Run(t, dir, Hash58.ParseGuid(FixtureGuid));
        IpodCoverChangeTests.Run(t, dir, Hash58.ParseGuid(FixtureGuid));
        IpodWriterLockTests.Run(t);
        IpodReadExtrasTests.Run(t, dir);
        IpodSnapshotTests.Run(t, dir, Hash58.ParseGuid(FixtureGuid));
        SoundCheckTests.RunPure(t, dir);
        IpodDeviceRecordTests.Run(t);
        IpodMatcherTests.Run(t);
        IpodSyncSelectionTests.Run(t);
        IpodSelectionTreeTests.Run(t);
        PlaysAndRatingsTests.Run(t);
        IpodSyncPlannerTests.Run(t, dir);
        IpodPlannerRelinkTests.Run(t, dir);
        IpodChangeSetBuilderTests.Run(t, dir, Hash58.ParseGuid(FixtureGuid));
        IpodSyncRunnerTests.Run(t, dir);
        IpodSpokenTests.Run(t, dir);      // audiobooks and podcasts in a sync
        IpodPageHelpersTests.Run(t, dir);
        IpodAccessTests.Run(t, dir);
        IpodPlaylistRemovalTests.Run(t, dir);
        IpodBackupsTests.RunAsync(t, dir).GetAwaiter().GetResult();   // the Backups tab
        IpodImportTests.Run(t, dir);
        IpodPageLoadTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodPagePickerTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodFirstConnectionTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodOverviewTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodPagePreviewTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodPageSyncTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodContentsTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodPageFormatTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodPageTimingTests.RunAsync(t, dir).GetAwaiter().GetResult();
        IpodReviewTests.RunAsync(t, dir).GetAwaiter().GetResult();
        MainViewModelDeviceTests.RunAsync(t, dir).GetAwaiter().GetResult();
        LibraryRemovalTests.Run(t);
        RecycleBinTests.Run(t);
        PaneLayoutTests.Run(t);   // not iPod, but part of the everyday `-- --ipod` run
        PracticeModeTests.Run(t);
        MenuStateTests.Run(t);
        SmoothScrollingTests.Run(t);
        ToolbarLayoutTests.Run(t);
        MediaControlsTests.Run(t);    // Windows' media controls: the song, the buttons, the position
        MiniPlayerTests.Run(t);       // the mini player: where it opens, its keys, the switch
        PlaybackPolishTests.Run(t);   // UI polish group A: volume levelling, remembered queue, sleep timer
        ListPolishTests.Run(t);       // UI polish group B: Now Playing clicks, click-to-rate, type to jump
        LibraryViewsTests.Run(t);         // Artists, Albums, Genres, Recently Added
        GroupMenuTests.Run(t);            // right-click menus of artists, albums and genres
        LibraryCheckupTests.Run(t);       // File > Library Checkup
        PortholeTests.Run(t);             // the porthole visualizer
        AudiobookTests.Run(t);            // audiobooks: kinds, carrying on where they were left, Shuffle
        PodcastTests.Run(t);              // podcasts: feeds, the directory, downloads, the page
        ArtistPhotoTests.Run(t);          // artist photos: matching names, the finder, the store, the window
        DragColumnsTaskbarTests.Run(t);   // UI polish group C: drag and drop, song list columns, taskbar
        AccentTests.Run(t);               // accent colours (View ▸ Accent Colour) and the palette's contrast
        DisplayColourTests.Run(t);        // the Now Playing display's colours (View ▸ Display Colour)
        IpodModelTests.Run(t);
        IpodModelWriteTests.Run(t);
        IpodModelSaveTests.Run(t);
        IpodNanoTests.Run(t);
        IpodModelSyncTests.Run(t, dir);
        IpodDescriptionTests.Run(t);
        IpodPictureTests.Run(t);
        IpodFinishTests.Run(t);          // the picture in the iPod's own colour
        ConversionRuleTests.Run(t);
        IpodFormatRulesTests.Run(t);
        ConversionQueueTests.Run(t);
        IpodWatcherTests.RunAsync(t).GetAwaiter().GetResult();
        CdTests.Run(t);                   // CD ripping: TOC, disc ids, CUETools Database, careful reading, names
        CdRipperTests.Run(t);             // CD ripping: the whole import, on a fake drive and a fake converter
        CdDriveTests.Run(t);              // CD ripping: the Windows drive's byte parsing, error mapping and --cd-toc
        CdWatcherTests.RunAsync(t).GetAwaiter().GetResult();    // CD ripping: discs arriving and leaving
        CdPageTests.RunAsync(t).GetAwaiter().GetResult();       // CD ripping: the page, the sidebar entry, closing, the taskbar
        CdPlaybackDriveTests.Run(t);      // CD playback: reading ahead, seeking, bad sectors, letting go of the drive
        CdStreamTests.Run(t);             // CD playback: CD songs in the player's chain
        CdPlaybackTests.RunAsync(t).GetAwaiter().GetResult();   // CD playback: the page, the queue, Now Playing
    }

    /// <summary>
    /// Writer checks. mm-style*.itdb were made by tests/tools/make_ipod_fixtures.py: a synthetic MediaMonkey-style
    /// database and iOpenPod's own Library-write results for removing tracks from it (HASH58-signed).
    /// </summary>
    private static void WriterTests(Check t, string dir)
    {
        Console.WriteLine("iPod database writer (ported from iOpenPod):");
        var guid = Hash58.ParseGuid(FixtureGuid);

        foreach (var name in new[] { "original-empty", "captured-album-index-36", "captured-album-index-36-overrides" })
        {
            var bytes = Convert.FromBase64String(File.ReadAllText(Path.Combine(dir, name + ".b64")));
            t.True($"{name}: unchanged write is byte-identical", bytes.AsSpan().SequenceEqual(Chunk.ParseDatabase(bytes, out _).Serialize()));
        }

        var mm = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        var expected3 = File.ReadAllBytes(Path.Combine(dir, "mm-style.remove-3.itdb"));
        var expected711 = File.ReadAllBytes(Path.Combine(dir, "mm-style.remove-3-then-7-11.itdb"));
        foreach (var (label, bytes) in new[] { ("mm-style", mm), ("after removal", expected3), ("after second removal", expected711) })
            t.True($"{label}: unchanged write is byte-identical", bytes.AsSpan().SequenceEqual(ITunesDbDocument.Load(bytes).Root.Serialize()));

        var doc = ITunesDbDocument.Load(mm);
        var removed = doc.RemoveTracks([3u]);
        t.Equal("removal reports the song file", ":iPod_Control:Music:F03:T003.mp3", removed.Single());
        var written = doc.Write(guid);
        t.True("remove track 3 = iOpenPod byte for byte (companion, indexes, positions, HASH58)", written.AsSpan().SequenceEqual(expected3),
            $"{written.Length} vs {expected3.Length} bytes");

        var again = ITunesDbDocument.Load(expected3);
        again.RemoveTracks([7u, 11u]);
        var written2 = again.Write(guid);
        t.True("then remove 7 + 11 = iOpenPod byte for byte (mirror path)", written2.AsSpan().SequenceEqual(expected711),
            $"{written2.Length} vs {expected711.Length} bytes");

        var read = ITunesDbReader.Read(written2);
        t.Equal("result has 9 tracks", 9, read.Tracks.Count);
        t.Equal("both playlist datasets present", "1,3,2", string.Join(",", read.DatasetTypes));
        t.True("removed tracks gone from every playlist", read.Playlists.All(p => p.Items.All(i => i.TrackId is not (3 or 7 or 11))));
        t.True("signature verifies", Hash58.Verify(written2, guid));

        t.True("unknown track id is refused", Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).RemoveTracks([999u])));

        AddTests(t, dir, mm, expected3, guid);
        PlayCountsTests(t, dir, mm, guid);
        SaveTests(t, dir, mm, guid);
        GuidTests(t, dir, mm, guid);

        t.Equal("casefold ß", "strasse", BrowseIndex.CaseFold("Straße"));
        t.Equal("article dropped, NFKD", "fine", BrowseIndex.Text("The ﬁne"));
        t.Equal("jump letter for digits", (ushort)'0', BrowseIndex.Jump("10 seconds"));
        t.Equal("jump letter for Æ", (ushort)'Æ', BrowseIndex.Jump("ænima"));
    }

    /// <summary>Adding songs must equal iOpenPod's output for the same songs (songs-*.json feed both).</summary>
    private static void AddTests(Check t, string dir, byte[] mm, byte[] afterRemoval, byte[] guid)
    {
        var songs1 = NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")));
        var songs3 = NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-3.json")));
        foreach (var (label, source, songs, file) in new[]
        {
            ("add 1 MP3 song", mm, songs1, "mm-style.add-1.itdb"),
            ("add 3 songs (AAC/ALAC/WAV, playlists, shared composer, Unicode)", mm, songs3, "mm-style.add-3.itdb"),
            ("add 1 song after a removal (dataset 2 already there)", afterRemoval, songs1, "mm-style.remove-3-then-add-1.itdb"),
        })
        {
            var expected = File.ReadAllBytes(Path.Combine(dir, file));
            var doc = ITunesDbDocument.Load(source);
            doc.AddTracks(songs);
            var written = doc.Write(guid);
            t.True($"{label} = iOpenPod byte for byte", written.AsSpan().SequenceEqual(expected), $"{written.Length} vs {expected.Length} bytes");
        }

        var added = ITunesDbDocument.Load(mm);
        var ids = added.AddTracks(songs3);
        t.Equal("new songs get the next track ids", "13,14,15", string.Join(",", ids.Select(a => a.TrackId)));
        t.Equal("new songs get the next persistent ids", "100D,100E,100F", string.Join(",", ids.Select(a => a.PersistentId.ToString("X"))));
        var read = ITunesDbReader.Read(added.Write(guid));
        t.Equal("result has 15 tracks", 15, read.Tracks.Count);
        t.True("every song is in the master playlist", read.Playlists.Where(p => p.IsMaster).All(p => p.Items.Count == 15));
        t.Equal("AAC song stored as M4A, 48 kHz", "4D344120/48000",
            $"{read.Tracks[12].FileTypeCode:X8}/{read.Tracks[12].SampleRate}");

        NewIpodTrack Song(Func<NewIpodTrack, NewIpodTrack> change) => change(songs1[0]);
        t.True("a song without a sample rate is refused (as iOpenPod does)",
            Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).AddTracks([Song(s => s with { SampleRateHz = 0 })])));
        t.True("a Windows-style location is refused",
            Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).AddTracks([Song(s => s with { Location = @"iPod_Control\Music\F00\A.mp3" })])));
        t.True("an unknown playlist is refused",
            Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).AddTracks([Song(s => s with { Playlists = [0x9999] })])));
        t.Equal("default kind text", "Apple Lossless audio file", IpodAudioFormats.Kind(IpodAudioEncoding.Alac));
        t.Equal("dates use the iPod's offset", 3_000_000_000u + 3600u,
            ITunesDbDocument.UnixToMac(3_000_000_000 - 2_082_844_800, null, TimeSpan.FromHours(1)));

        // MusicPathAllocator (iOpenPod's music_paths.py): AAAA in F00 is slot 0; taken names are skipped in any form.
        var paths = new MusicPathAllocator(50, [":iPod_Control:Music:F00:AAAA.mp3", "iPod_Control/Music/F01/aaaa.m4a"], start: 0);
        t.Equal("file names skip taken ones", "iPod_Control/Music/F02/AAAA.mp3", paths.Allocate("mp3"));
        t.Equal("file names spread over folders", "iPod_Control/Music/F03/AAAA.m4a", paths.Allocate("M4A"));
        var wrap = new MusicPathAllocator(2, [], start: 2 * 26 * 26 * 26 * 26 - 1);
        t.Equal("last name, then wraps to the first", "iPod_Control/Music/F01/ZZZZ.wav|iPod_Control/Music/F00/AAAA.wav",
            wrap.Allocate("wav") + "|" + wrap.Allocate("wav"));
        t.True("unsupported extension refused", Throws<ArgumentException>(() => paths.Allocate("flac")));
    }

    /// <summary>Merging the iPod's Play Counts file must equal iOpenPod consuming it (alone, or in the same save as edits).</summary>
    private static void PlayCountsTests(Check t, string dir, byte[] mm, byte[] guid)
    {
        var playCounts = File.ReadAllBytes(Path.Combine(dir, "play-counts.bin"));
        var songs1 = NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")));
        foreach (var (label, file, edit) in new (string, string, Action<ITunesDbDocument>)[]
        {
            ("merge Play Counts", "mm-style.merge.itdb", _ => { }),
            ("merge Play Counts + remove track 3", "mm-style.merge-remove-3.itdb", d => d.RemoveTracks([3u])),
            ("merge Play Counts + add 1 song", "mm-style.merge-add-1.itdb", d => d.AddTracks(songs1)),
        })
        {
            var expected = File.ReadAllBytes(Path.Combine(dir, file));
            var doc = ITunesDbDocument.Load(mm);
            doc.MergePlayCounts(playCounts);
            edit(doc);
            var written = doc.Write(guid);
            t.True($"{label} = iOpenPod byte for byte", written.AsSpan().SequenceEqual(expected), $"{written.Length} vs {expected.Length} bytes");
        }

        var rows = PlayCountsFile.Parse(playCounts);
        t.Equal("Play Counts rows read", 13, rows.Count);
        t.Equal("row 2: 2 skips, rating 80, marked unplayed", "2/80/2", $"{rows[1].SkipCount}/{rows[1].Rating}/{rows[1].PlayedMarker}");
        t.True("rating 0xFFFFFFFF means no rating change", rows[0].Rating is null);
        var merged = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.merge.itdb")));
        t.Equal("Finder's no-date marker doesn't change last played", 0u, merged.Tracks[2].LastPlayedRaw);
        var bad = (byte[])playCounts.Clone();
        bad[0] = (byte)'x';
        t.True("a damaged Play Counts file is refused", Throws<ITunesDbFormatException>(() => ITunesDbDocument.Load(mm).MergePlayCounts(bad)));
    }

    /// <summary>Whole saves onto a fake iPod folder: files land, the database equals iOpenPod's, failures put everything back.</summary>
    private static void SaveTests(Check t, string dir, byte[] mm, byte[] guid)
    {
        var playCounts = File.ReadAllBytes(Path.Combine(dir, "play-counts.bin"));
        var song = NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")))[0];
        // songs-1.json's location is F07/WHAB.mp3: start the name picker there (slot = name × 50 folders + folder).
        var whab = (((('W' - 'A') * 26 + ('H' - 'A')) * 26 + 0) * 26 + 1) * 50 + 7;
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-ipodsave-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var source = Path.Combine(work, "Brand New.mp3");
            string MakeIpod(string name)
            {
                var root = Path.Combine(work, name);
                var itunes = Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes")).FullName;
                for (var f = 0; f < 50; f++) Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Music", $"F{f:00}"));
                for (var i = 1; i <= 12; i++)
                    File.WriteAllText(Path.Combine(root, "iPod_Control", "Music", $"F0{i % 4}", $"T{i:000}.mp3"), $"song {i}");
                File.WriteAllBytes(Path.Combine(itunes, "iTunesDB"), mm);
                File.WriteAllBytes(Path.Combine(itunes, "Play Counts"), playCounts);
                return root;
            }
            Directory.CreateDirectory(work);
            File.WriteAllBytes(source, new byte[song.SizeBytes]);
            string Db(string root) => Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB");
            string PlayCountsPath(string root) => Path.Combine(root, "iPod_Control", "iTunes", "Play Counts");

            // 1. Add one song (Play Counts merged in the same save).
            var a = MakeIpod("A");
            var result = IpodLibrarySave.Open(a).Save([], [new IpodSongToAdd(source, song)], guid, pathStart: whab);
            t.True("save: database = iOpenPod's (merge + add) byte for byte",
                File.ReadAllBytes(Db(a)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, "mm-style.merge-add-1.itdb"))));
            t.Equal("save: song copied to its new name", song.SizeBytes,
                (uint)new FileInfo(Path.Combine(a, "iPod_Control", "Music", "F07", "WHAB.mp3")).Length);
            t.True("save: Play Counts consumed, kept as Play Counts.bak",
                !File.Exists(PlayCountsPath(a)) && File.ReadAllBytes(PlayCountsPath(a) + ".bak").AsSpan().SequenceEqual(playCounts));
            t.Equal("save: 7 songs got play counts", 7, result.PlayCountsMerged);
            t.True("save: recovery folder cleaned up", !Directory.Exists(Path.Combine(a, IpodTransaction.RecoveryFolder)));

            // 2. Remove a song: its file goes too.
            var b = MakeIpod("B");
            var removed = IpodLibrarySave.Open(b).Save([3u], [], guid);
            t.True("save: removal database = iOpenPod's (merge + remove) byte for byte",
                File.ReadAllBytes(Db(b)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir, "mm-style.merge-remove-3.itdb"))));
            t.True("save: removed song's file deleted", removed.RemovedFiles.SequenceEqual(["iPod_Control/Music/F03/T003.mp3"])
                && !File.Exists(Path.Combine(b, "iPod_Control", "Music", "F03", "T003.mp3")));

            // 3. Failure mid-publish (song placed, database not yet): everything goes back.
            var c = MakeIpod("C");
            var save = IpodLibrarySave.Open(c);
            save.BeforePublishStep = step => { if (step == 2) throw new IOException("simulated unplug"); };
            t.True("failed save reports the error", Throws<IOException>(() => save.Save([3u], [new IpodSongToAdd(source, song)], guid, pathStart: whab)));
            t.True("failed save: database untouched", File.ReadAllBytes(Db(c)).AsSpan().SequenceEqual(mm));
            t.True("failed save: Play Counts still pending, no .bak", File.Exists(PlayCountsPath(c)) && !File.Exists(PlayCountsPath(c) + ".bak"));
            t.True("failed save: new song file removed again, old one kept",
                !File.Exists(Path.Combine(c, "iPod_Control", "Music", "F07", "WHAB.mp3"))
                && File.Exists(Path.Combine(c, "iPod_Control", "Music", "F03", "T003.mp3")));
            t.True("failed save: recovery folder cleaned up", !Directory.Exists(Path.Combine(c, IpodTransaction.RecoveryFolder)));

            // 4. "Power cut" after the database was replaced but before removals finished: undone on the next open.
            var d = MakeIpod("D");
            var crash = IpodLibrarySave.Open(d);
            crash.SimulateCrash = true;
            crash.BeforePublishStep = step => { if (step == 3) throw new IOException("simulated power cut"); };
            t.True("crashed save throws", Throws<IOException>(() => crash.Save([3u], [new IpodSongToAdd(source, song)], guid, pathStart: whab)));
            t.True("crash left the new database in place (as a power cut would)", !File.ReadAllBytes(Db(d)).AsSpan().SequenceEqual(mm));
            t.True("next open undoes the unfinished save", IpodTransaction.Recover(d));
            t.True("after recovery: database, Play Counts and song files as before",
                File.ReadAllBytes(Db(d)).AsSpan().SequenceEqual(mm) && File.ReadAllBytes(PlayCountsPath(d)).AsSpan().SequenceEqual(playCounts)
                && !File.Exists(PlayCountsPath(d) + ".bak") && !File.Exists(Path.Combine(d, "iPod_Control", "Music", "F07", "WHAB.mp3"))
                && File.Exists(Path.Combine(d, "iPod_Control", "Music", "F03", "T003.mp3"))
                && !Directory.Exists(Path.Combine(d, IpodTransaction.RecoveryFolder)));

            // 5. Someone else changed the database after it was read: refused before anything is touched.
            var e = MakeIpod("E");
            var stale = IpodLibrarySave.Open(e);
            File.AppendAllText(Db(e), "x");
            t.True("database changed since reading: save refused", Throws<IOException>(() => stale.Save([], [new IpodSongToAdd(source, song)], guid, pathStart: whab))
                && !File.Exists(Path.Combine(e, "iPod_Control", "Music", "F07", "WHAB.mp3")));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Finding the signing GUID: USB device ids, the signature check, and the save guard.</summary>
    private static void GuidTests(Check t, string dir, byte[] mm, byte[] guid)
    {
        t.Equal("GUID from an iPod classic USB id", FixtureGuid.ToUpperInvariant(),
            IpodDevice.FirewireGuidFromUsbInstanceId(@"USB\VID_05AC&PID_1261\" + FixtureGuid.ToUpperInvariant()));
        t.True("non-iPod USB ids ignored", IpodDevice.FirewireGuidFromUsbInstanceId(@"USB\VID_046D&PID_C52B\0123456789ABCDEF") is null
            && IpodDevice.FirewireGuidFromUsbInstanceId(@"USB\VID_05AC&PID_1261\6&1A2B3C&0&1") is null);
        t.Equal("GUID from the iPod's disk id (USB id made up by Windows)", FixtureGuid.ToUpperInvariant(),
            IpodDevice.FirewireGuidFromUsbInstanceId(@"USBSTOR\DISK&VEN_APPLE&PROD_IPOD&REV_1.62\7&2C5D2BAD&0&" + FixtureGuid.ToUpperInvariant() + "&0"));
        t.Equal("GUID from a plain iPod disk id", FixtureGuid.ToUpperInvariant(),
            IpodDevice.FirewireGuidFromUsbInstanceId(@"USBSTOR\DISK&VEN_APPLE&PROD_IPOD&REV_1.62\" + FixtureGuid.ToUpperInvariant() + "&0"));
        t.True("other disks ignored", IpodDevice.FirewireGuidFromUsbInstanceId(@"USBSTOR\DISK&VEN_SANDISK&PROD_ULTRA&REV_1.00\0123456789ABCDEF&0") is null
            && IpodDevice.FirewireGuidFromUsbInstanceId(@"USBSTOR\DISK&VEN_APPLE&PROD_IPOD&REV_1.62\7&2C5D2BAD&0&0") is null);

        var signed = File.ReadAllBytes(Path.Combine(dir, "mm-style.remove-3.itdb"));   // HASH58-signed with the fixture GUID
        const string other = "FEDCBA9876543210";
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-ipodguid-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            IpodDevice Fake(string name, byte[] db, string? sysInfo = null)
            {
                var root = Path.Combine(work, name);
                Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "iTunes"));
                File.WriteAllBytes(Path.Combine(root, "iPod_Control", "iTunes", "iTunesDB"), db);
                if (sysInfo is not null)
                {
                    Directory.CreateDirectory(Path.Combine(root, "iPod_Control", "Device"));
                    File.WriteAllText(Path.Combine(root, "iPod_Control", "Device", "SysInfo"), sysInfo);
                }
                return IpodDevice.TryOpen(root)!;
            }
            var right = FixtureGuid.ToUpperInvariant();
            var a = Fake("signed", signed).ResolveFirewireGuid([other, right]);
            t.True("two iPods plugged in: the signature picks the right one", a is { Check: GuidCheck.MatchesSignature } && a.Hex == right);
            var b = Fake("signed-wrong", signed).ResolveFirewireGuid([other]);
            t.True("a GUID that doesn't match the signature is flagged", b is { Check: GuidCheck.Mismatch });
            var c = Fake("sysinfo", signed, "FirewireGuid: 0x" + right).ResolveFirewireGuid([]);
            t.True("SysInfo GUID is used and checked", c is { Source: "SysInfo", Check: GuidCheck.MatchesSignature });
            t.True("unsigned database with two iPods plugged in: no guess", Fake("unsigned", mm).ResolveFirewireGuid([other, right]) is null);
            t.True("unsigned database with one iPod: used unchecked", Fake("unsigned1", mm).ResolveFirewireGuid([right]) is { Check: GuidCheck.Unchecked });

            var s = Fake("save", signed);
            t.True("save refuses a signed iPod without its GUID",
                Throws<InvalidOperationException>(() => IpodLibrarySave.Open(s.Root).Save([1u], [], null)));
            t.True("save refuses a wrong GUID", Throws<InvalidOperationException>(() => IpodLibrarySave.Open(s.Root).Save([1u], [], Hash58.ParseGuid(other))));
            t.True("refused saves change nothing", File.ReadAllBytes(s.DatabasePath).AsSpan().SequenceEqual(signed));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private static bool Throws<TException>(Action a) where TException : Exception
    {
        try { a(); return false; }
        catch (TException) { return true; }
    }

    /// <summary>Backup copies iTunes/Artwork/Device off a fake iPod, leaves the "iPod" untouched, and is readable.</summary>
    private static void BackupTest(Check t, byte[] database)
    {
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-ipod-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var fake = Path.Combine(work, "FakeIpod");
            Directory.CreateDirectory(Path.Combine(fake, "iPod_Control", "iTunes"));
            Directory.CreateDirectory(Path.Combine(fake, "iPod_Control", "Device"));
            Directory.CreateDirectory(Path.Combine(fake, "iPod_Control", "Music", "F00"));
            File.WriteAllBytes(Path.Combine(fake, "iPod_Control", "iTunes", "iTunesDB"), database);
            File.WriteAllText(Path.Combine(fake, "iPod_Control", "Device", "SysInfo"), "FirewireGuid: 0x000A27001234ABCD\n");
            File.WriteAllText(Path.Combine(fake, "iPod_Control", "Music", "F00", "SONG.mp3"), "not copied");

            var device = IpodDevice.TryOpen(fake);
            t.True("fake iPod recognised", device is not null);
            if (device is null) return;
            t.Equal("GUID read from SysInfo", "000A27001234ABCD", device.ReadFirewireGuid());

            var backup = IpodBackup.Create(device, Path.Combine(work, "Backups"), new DateTime(2026, 12, 8, 15, 0, 0));
            t.True("backup folder named by time", backup.EndsWith("2026-12-08 150000"));
            t.True("backup has the database", File.Exists(Path.Combine(backup, "iPod_Control", "iTunes", "iTunesDB")));
            t.True("backup skips music files", !Directory.Exists(Path.Combine(backup, "iPod_Control", "Music")));
            t.True("backup is readable as an iPod", IpodDevice.TryOpen(backup)?.ReadDatabase().Playlists.Count == 2);
            t.True("iPod database unchanged", File.ReadAllBytes(device.DatabasePath).AsSpan().SequenceEqual(database));
            t.True("no .partial left behind", !Directory.Exists(backup + ".partial"));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    /// <summary>Same shape as the oracle script's output, so real databases can be diffed against iOpenPod too.</summary>
    public static JsonObject Summary(ITunesDatabase db)
    {
        var tracks = new JsonArray();
        foreach (var tr in db.Tracks)
        {
            var s = new JsonObject();
            foreach (var (k, v) in tr.Strings) s[k.ToString()] = v;
            tracks.Add(new JsonObject
            {
                ["id"] = tr.TrackId, ["dbid"] = tr.DbTrackId, ["len"] = tr.LengthMs, ["trk"] = tr.TrackNumber,
                ["disc"] = tr.DiscNumber, ["year"] = tr.Year, ["rating"] = tr.Rating, ["plays"] = tr.PlayCount,
                ["size"] = tr.Size, ["added"] = tr.DateAddedRaw, ["media"] = tr.MediaType, ["s"] = s,
            });
        }
        var playlists = new JsonArray();
        foreach (var p in db.Playlists)
            playlists.Add(new JsonObject
            {
                ["ds"] = p.Dataset, ["name"] = p.Name, ["master"] = p.IsMaster ? 1 : 0, ["pid"] = p.PlaylistId,
                ["items"] = new JsonArray(p.Items.Select(i => (JsonNode)i.TrackId).ToArray()),
            });
        return new JsonObject
        {
            ["version"] = db.Header.Version, ["dbid"] = db.Header.DbId, ["scheme"] = db.Header.HashingScheme,
            ["datasets"] = new JsonArray(db.DatasetTypes.Select(d => (JsonNode)d).ToArray()),
            ["tracks"] = tracks, ["playlists"] = playlists,
        };
    }

    /// <summary>`--ipod-db &lt;iTunesDB or iPod root&gt;`: print the summary JSON (compare with iOpenPod's oracle output).</summary>
    public static int Dump(string path, string? guid = null)
    {
        var dbPath = Directory.Exists(path) ? Path.Combine(path, "iPod_Control", "iTunes", "iTunesDB") : path;
        var db = ITunesDbReader.ReadFile(dbPath);
        Console.OutputEncoding = System.Text.Encoding.UTF8; // song names can contain any character
        if (guid is not null)
            Console.Error.WriteLine($"HASH58 with given GUID: {(Hash58.Verify(File.ReadAllBytes(dbPath), Hash58.ParseGuid(guid)) ? "VERIFIES" : "does not verify")}");
        Console.Error.WriteLine($"{db.Tracks.Count} tracks, {db.Playlists.Count} playlists, version 0x{db.Header.Version:x}, scheme {db.Header.HashingScheme}");
        Console.WriteLine(Summary(db).ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return 0;
    }

    private static string Diff(JsonNode? expected, JsonNode? actual)
    {
        var e = expected?.ToJsonString() ?? "null";
        var a = actual?.ToJsonString() ?? "null";
        var i = 0;
        while (i < e.Length && i < a.Length && e[i] == a[i]) i++;
        var from = Math.Max(0, i - 60);
        return $"differs at char {i}: expected …{e[from..Math.Min(e.Length, i + 60)]}… got …{a[from..Math.Min(a.Length, i + 60)]}…";
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (ITunesDbFormatException) { return true; }
    }
}
