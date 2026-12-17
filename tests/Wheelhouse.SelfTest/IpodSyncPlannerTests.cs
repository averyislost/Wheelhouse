using Wheelhouse.Core.Formats;
using Wheelhouse.Core.Models;
using Wheelhouse.IPod.Device;
using Wheelhouse.IPod.ITunesDb;
using Wheelhouse.Presentation.Sync;

namespace Wheelhouse.SelfTest;

/// <summary>
/// A made-up library against the mm-style fixture's 12 songs (iPod song n has persistent id 0x1000 + n). Library id
/// 100 + n is iPod song n. Shared by the planner and change-set builder checks.
/// </summary>
public sealed class IpodSyncScenario
{
    public static readonly DateTime T0 = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    public static ulong Pid(int n) => 0x1000UL + (ulong)n;

    public required string Folder { get; init; }
    public required ITunesDatabase Database { get; init; }
    public Dictionary<long, Track> Songs { get; } = [];
    public int CoverReads { get; set; }

    /// <summary>A real file of a known size so the copy checks pass.</summary>
    public Track File(long id, string ext = ".mp3")
    {
        var path = Path.Combine(Folder, $"song{id}{ext}");
        System.IO.File.WriteAllBytes(path, Enumerable.Repeat((byte)(id % 251), 1000 + (int)id).ToArray());
        return new Track { Id = id, Path = path, FileSize = 1000 + id, FileModifiedUtc = T0, Title = $"New {id}", Artist = "Someone",
            DurationMs = 200_000, Format = AudioFormat.Mp3, SampleRate = 44100, Bitrate = 192 };
    }

    /// <summary>A library song with exactly the tags iPod song <paramref name="n"/> has.</summary>
    public Track Like(int n, long id)
    {
        var p = Database.Tracks.Single(x => x.DbTrackId == Pid(n));
        string S(int type) => p.Strings.TryGetValue(type, out var s) ? s : "";
        var t = File(id);
        t.Title = p.Title ?? ""; t.Artist = p.Artist ?? ""; t.Album = p.Album ?? ""; t.AlbumArtist = p.AlbumArtist ?? "";
        t.Genre = p.Genre ?? ""; t.Composer = p.Composer ?? ""; t.SortTitle = S(MhodType.SortTitle); t.SortArtist = S(MhodType.SortArtist);
        t.SortAlbum = S(MhodType.SortAlbum); t.SortAlbumArtist = S(MhodType.SortAlbumArtist); t.Year = (int)p.Year;
        t.TrackNumber = (int)p.TrackNumber; t.TrackCount = (int)p.TotalTracks; t.DiscNumber = (int)p.DiscNumber;
        t.DiscCount = (int)p.TotalDiscs; t.Compilation = p.Compilation; t.DurationMs = p.LengthMs;
        return t;
    }

    public static IpodSongLink LinkOf(Track t, ulong pid, int plays = 0) => new()
    {
        IpodPersistentId = pid, LibraryTrackId = t.Id, FileSize = t.FileSize, FileModifiedUtc = t.FileModifiedUtc,
        AudioKey = IpodSongFacts.AudioKey(t), LyricsHash = t.LyricsHash, TagHash = IpodSongFacts.TagHash(t),
        CoverHash = "c" + t.Id, PlayCount = plays,
    };

    public static IpodSnapshot Snapshot(ITunesDatabase db, long free, string root = @"C:\fake-ipod") => new()
    {
        Root = root, Database = db, Fingerprint = "fp", NeedsRecovery = false, HasPendingPlayCounts = false,
        HeaderTimeZoneOffset = TimeSpan.FromHours(-5), FreeBytes = free, CapacityBytes = 80_000_000_000,
    };

    /// <summary>A copy of an iPod song with other plays, rating and last played (raw device time).</summary>
    public static IpodTrack WithPlays(IpodTrack p, uint plays, byte rating, uint lastPlayedRaw) => new()
    {
        TrackId = p.TrackId, DbTrackId = p.DbTrackId, Size = p.Size, LengthMs = p.LengthMs, Strings = p.Strings, Year = p.Year,
        TrackNumber = p.TrackNumber, TotalTracks = p.TotalTracks, DiscNumber = p.DiscNumber, TotalDiscs = p.TotalDiscs,
        Compilation = p.Compilation, PlayCount = plays, Rating = rating, LastPlayedRaw = lastPlayedRaw,
    };

    /// <summary>
    /// The full scenario: record links 1-6 plus a stale link for song 7; 101 retagged (unticked) with plays, 102's
    /// cover changed, 103 re-encoded, 104 new lyrics, 105 not chosen, 106 deleted from the library, 107 rematched,
    /// song 8 kept earlier, 9 set to Remove, 10 paired with 112, 11 paired with an already-linked song, 12 ambiguous
    /// (112/113) and paired with 112 too; 200 and 202 (unticked) new, 201 FLAC.
    /// </summary>
    public IpodSyncInput FullInput(IpodSnapshot snap, IpodSyncMode mode = IpodSyncMode.EntireLibrary, bool stale = false)
    {
        var lib = new List<Track>();
        for (var n = 1; n <= 7; n++) if (n != 6) lib.Add(Songs[100 + n] = Like(n, 100 + n));
        var gone = Like(6, 106);
        var record = new IpodDeviceRecord { LoadedFromBackup = stale, KeptUnmatched = [Pid(8)] };
        foreach (var t in lib.Where(t => t.Id <= 105).Append(gone)) record.Songs.Add(LinkOf(t, Pid((int)(t.Id - 100)), plays: t.Id == 101 ? 2 : 0));
        record.Songs.Add(LinkOf(Songs[107], 0xDEAD));
        record.Playlists.Add(new IpodPlaylistLink { IpodPlaylistId = 0xCCCC, LibraryPlaylistId = 2 });
        record.Playlists.Add(new IpodPlaylistLink { IpodPlaylistId = 0xBBBB, LibraryPlaylistId = 3 });

        Songs[101].Title = "Renamed"; Songs[101].PlayCount = 10;
        Songs[102].FileSize += 1;
        Songs[103].Bitrate = 256;
        Songs[104].LyricsHash = "new lyrics";
        var dup1 = Like(12, 112); var dup2 = Like(12, 113);
        var add = File(200); add.PlayCount = 4; add.Rating = 60;
        var flac = File(201, ".flac"); flac.Format = AudioFormat.Flac; flac.BitsPerSample = 16;
        var unticked = File(202);
        foreach (var t in new[] { dup1, dup2, add, flac, unticked }) { Songs[t.Id] = t; lib.Add(t); }

        var playlists = new List<Playlist>
        {
            new() { Id = 1, Name = "Road Trip", TrackIds = [200, 201, 105, 202, 101] },
            new() { Id = 3, Name = "Mix ß & Æ", TrackIds = [103, 107, 101] },
        };
        return new IpodSyncInput(lib, playlists, lib.Select(t => t.Id).Where(id => id != 105).ToHashSet(), snap, record,
            new HashSet<string> { "add:202", "update:101" },
            new Dictionary<ulong, ReviewChoice> { [Pid(9)] = ReviewChoice.Remove, [Pid(10)] = ReviewChoice.PairWith,
                [Pid(11)] = ReviewChoice.PairWith, [Pid(12)] = ReviewChoice.PairWith },
            t => { CoverReads++; return t.Id == 102 ? "new cover" : "c" + t.Id; })
        {
            Mode = mode,
            ReviewPairs = new Dictionary<ulong, long> { [Pid(10)] = 112, [Pid(11)] = 101, [Pid(12)] = 112 },
        };
    }
}

/// <summary>The sync planner, one synthetic scenario per plan category.</summary>
public static class IpodSyncPlannerTests
{
    public static void Run(Check t, string dir)
    {
        Console.WriteLine("iPod sync planner:");
        var db = ITunesDbReader.Read(File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb")));
        var work = Path.Combine(Path.GetTempPath(), "wheelhouse-planner-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        try
        {
            NoRecord(t, db, work);
            Full(t, db, work);
            SelectedAndStale(t, db, work);
            ReviewHolds(t, db, work);
            ExtraCopies(t, db, work);
            KeptSongs(t, db, work);
            LinksAfterChecks(t, db, work);
            BigRemoval(t);
            BlankTagsKeepIpodValue(t);
            Conversion(t, db, work);
            Reconvert(t, db, work);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    /// <summary>A blank album artist or sort tag in the library leaves the iPod's value alone (not a difference, not sent).</summary>
    private static void BlankTagsKeepIpodValue(Check t)
    {
        var onIpod = new IpodTrack
        {
            Strings = new Dictionary<int, string>
            {
                [MhodType.Title] = "Broken Van", [MhodType.Artist] = "The CunninLynguists", [MhodType.Album] = "Album",
                [MhodType.AlbumArtist] = "The CunninLynguists", [MhodType.SortArtist] = "CunninLynguists, The",
                [MhodType.SortAlbumArtist] = "CunninLynguists, The", [MhodType.SortAlbum] = "Album, The", [MhodType.SortTitle] = "Broken Van",
            },
        };
        var song = new Track { Title = "Broken Van", Artist = "The CunninLynguists", Album = "Album" };
        t.True("blank album artist and sort tags in the library are not differences", IpodSyncPlanner.DifferencesOnIpod(song, onIpod).Count == 0);
        var update = IpodSongFacts.ToUpdate(song, 1);
        t.True("and an update leaves those iPod values alone", update.AlbumArtist is null && update.SortArtist is null
            && update.SortAlbumArtist is null && update.SortAlbum is null && update.SortTitle is null);

        song.SortArtist = "Cunninlynguists";
        var diffs = IpodSyncPlanner.DifferencesOnIpod(song, onIpod);
        t.True("a filled-in library sort tag that differs is still a difference", diffs.Count == 1 && diffs[0].Field == "sort artist");
        t.True("and is sent", IpodSongFacts.ToUpdate(song, 1).SortArtist == "Cunninlynguists");

        // Several genres: the iPod gets only the first, and an iPod already holding it isn't a difference.
        var genreOnIpod = new IpodTrack { Strings = new Dictionary<int, string> { [MhodType.Title] = "DLMD", [MhodType.Genre] = "Hip hop" } };
        var multiGenre = new Track { Title = "DLMD", Genre = "Hip hop; Reggae; Rock" };
        t.True("several genres: only the first goes to the iPod", IpodSongFacts.IpodGenre(multiGenre.Genre) == "Hip hop"
            && IpodSongFacts.ToUpdate(multiGenre, 1).Genre == "Hip hop" && IpodSongFacts.IpodGenre("R&B/Soul") == "R&B/Soul");
        t.True("and the first genre on the iPod already counts as the same", IpodSyncPlanner.DifferencesOnIpod(multiGenre, genreOnIpod).Count == 0);
    }

    /// <summary>Songs that need converting are added with their plan and estimated size, or skipped without the converter.</summary>
    private static void Conversion(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var flac = s.File(300, ".flac"); flac.Format = AudioFormat.Flac; flac.BitsPerSample = 16;
        var mp3 = s.File(301);
        var lib = new List<Track> { flac, mp3 };
        var all = lib.Select(x => x.Id).ToHashSet();
        var plan = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary));
        var add = plan.Add.FirstOrDefault(a => a.Song.Id == 300);
        t.True("conversion: a FLAC song is added, not skipped", add.Song is not null && plan.Skipped.All(x => x.Song.Id != 300),
            string.Join(", ", plan.Skipped.Select(x => x.Reason)));
        t.Equal("conversion: its plan is ALAC", IpodAction.ToAlac, plan.Formats.GetValueOrDefault(300).Action);
        t.Equal("conversion: its size is the estimate", FormatInfo.EstimateIpodBytes(flac, FormatInfo.PlanForIpod(flac)), add.Item?.Bytes ?? -1);
        var copy = plan.Add.FirstOrDefault(a => a.Song.Id == 301);
        t.True("conversion: an MP3 is still a copy at its file size", copy.Song is not null && plan.Formats[301].Action == IpodAction.Copy
            && copy.Item.Bytes == mp3.FileSize);

        var none = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary) with { CanConvert = false });
        t.True("conversion: without the converter the FLAC song is skipped with the reason",
            none.Skipped.Any(x => x.Song.Id == 300 && x.Reason == "the converter (ffmpeg) is missing") && none.Add.All(a => a.Song.Id != 300)
            && none.Add.Any(a => a.Song.Id == 301));

        var aac = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary)
            with { FormatFor = x => FormatInfo.PlanForIpod(x, IpodFormatChoice.Aac256) });
        t.True("conversion: FormatFor decides the format (AAC 256)", aac.Formats[300] is { Action: IpodAction.ToAac, TargetBitrate: 256 });
        t.Equal("conversion: and the size is that format's estimate", FormatInfo.EstimateIpodBytes(flac, aac.Formats[300]),
            aac.Add.Single(a => a.Song.Id == 300).Item.Bytes);

        // A hi-res ALAC scanned before its real settings could be read (0 bits, 48 kHz in the library): the planner reads the
        // file's ALAC settings block (24-bit 96 kHz) and plans a downsample, without changing the library song.
        var alac = s.File(302, ".m4a"); alac.Format = AudioFormat.Alac; alac.BitsPerSample = 0; alac.SampleRate = 48000;
        File.WriteAllBytes(alac.Path, SyntheticAlac(24, 96000));
        alac.FileSize = new FileInfo(alac.Path).Length;
        var hires = IpodSyncPlanner.Plan(Simple(s, [alac], new HashSet<long> { 302 }, null, IpodSyncMode.EntireLibrary));
        t.True("conversion: a stale hi-res ALAC is planned from the file's real 24/96 settings",
            hires.Formats.GetValueOrDefault(302) is { Action: IpodAction.ToAlacDownsampled, Label: "ALAC 16/48" }, hires.Formats.GetValueOrDefault(302).ToString());
        t.True("conversion: the library song itself is not changed", alac.BitsPerSample == 0 && alac.SampleRate == 48000);
        var plain = s.File(303, ".m4a"); plain.Format = AudioFormat.Alac; plain.BitsPerSample = 16;
        var noBlock = IpodSyncPlanner.Plan(Simple(s, [plain], new HashSet<long> { 303 }, null, IpodSyncMode.EntireLibrary));
        t.Equal("conversion: an ALAC file without a readable settings block keeps the stored values (copied)",
            IpodAction.Copy, noBlock.Formats.GetValueOrDefault(303).Action);
    }

    /// <summary>
    /// Re-convert rows (spec "Changing the format later"): a linked song sent as one format, now wanted as another, is sent
    /// again as new audio; a link without SentAs (sent before the feature, or matched) never is.
    /// </summary>
    private static void Reconvert(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var song = s.Like(1, 101);
        song.Format = AudioFormat.Flac; song.BitsPerSample = 16; song.SampleRate = 44100;
        var other = s.Like(2, 102);
        var lib = new List<Track> { song, other };
        var all = lib.Select(x => x.Id).ToHashSet();
        var sentTags = IpodSongFacts.TagHash(song);
        IpodDeviceRecord Record(string? sentAs)
        {
            var link = IpodSyncScenario.LinkOf(song, IpodSyncScenario.Pid(1));
            link.SentAs = sentAs;
            link.TagHash = sentTags;   // the tags as first sent, even after the test retitles the song
            var otherLink = IpodSyncScenario.LinkOf(other, IpodSyncScenario.Pid(2));
            otherLink.SentAs = "copy";
            return new IpodDeviceRecord { Songs = [link, otherLink] };
        }
        IpodSyncInput Input(string? sentAs, IpodFormatChoice choice, HashSet<string>? unticked = null) =>
            Simple(s, lib, all, Record(sentAs), IpodSyncMode.EntireLibrary, unticked: unticked)
                with { FormatFor = x => FormatInfo.PlanForIpod(x, choice) };

        var plan = IpodSyncPlanner.Plan(Input("alac", IpodFormatChoice.Aac256));
        var row = plan.Reconvert.SingleOrDefault();
        t.True("re-convert: sent as ALAC, now AAC 256 → a ticked re-convert row",
            plan.Reconvert.Count == 1 && row.Item.Key == "reconvert:101" && !row.Item.Unticked && row.OnIpod.DbTrackId == IpodSyncScenario.Pid(1),
            string.Join(", ", plan.Reconvert.Select(r => r.Item.Key)));
        t.True("re-convert: it isn't also a replacement or an update, and the copied MP3 is left alone",
            plan.ReplaceAudio.Count == 0 && plan.Update.Count == 0 && plan.Add.Count == 0);
        t.True("re-convert: its plan and size are the new format's", plan.Formats.GetValueOrDefault(101) is { Action: IpodAction.ToAac, TargetBitrate: 256 }
            && row.Item?.Bytes == FormatInfo.EstimateIpodBytes(song, FormatInfo.PlanForIpod(song, IpodFormatChoice.Aac256)));
        t.True("re-convert: batches take it like a replacement", IpodChangeSetBuilder.SelectBatch(plan, new HashSet<string>()).Keys.SequenceEqual(["reconvert:101"]));
        t.Equal("re-convert: after the sync the link says AAC 256", "aac256",
            plan.LinksAfter.Single(l => l.LibraryTrackId == 101).SentAs);
        var fake = new Wheelhouse.Core.Conversion.ConvertedAudio(Path.Combine(s.Folder, "c.m4a"), AudioFormat.Aac, 5000, 256, 44100, 0, song.DurationMs);
        File.WriteAllBytes(fake.Path, new byte[5000]);
        var built = IpodChangeSetBuilder.Build(plan, new HashSet<string>(), DateTimeOffset.UnixEpoch, _ => null,
            new Dictionary<long, Wheelhouse.Core.Conversion.ConvertedAudio> { [101] = fake }).Changes;
        t.True("re-convert: the change set sends the converted file as new audio for the same iPod song",
            built.Replace.Count == 1 && built.Replace[0].SourceFile == fake.Path && built.Replace[0].Update.Encoding == IpodAudioEncoding.Aac
            && built.Add.Count == 0 && built.Remove.Count == 0);

        var same = IpodSyncPlanner.Plan(Input("aac256", IpodFormatChoice.Aac256));
        t.True("re-convert: already sent as AAC 256 → nothing to do", same.Reconvert.Count == 0 && same.ReplaceAudio.Count == 0 && same.Update.Count == 0);

        var unknown = IpodSyncPlanner.Plan(Input(null, IpodFormatChoice.Aac256));
        t.True("re-convert: a link without SentAs (sent before, or matched) is never re-converted",
            unknown.Reconvert.Count == 0 && unknown.ReplaceAudio.Count == 0 && unknown.Update.Count == 0);

        var held = IpodSyncPlanner.Plan(Input("alac", IpodFormatChoice.Aac256, ["reconvert:101"]));
        t.True("re-convert: unticked, the row stays listed but unticked", held.Reconvert.Count == 1 && held.Reconvert[0].Item.Unticked);
        var heldChanges = IpodChangeSetBuilder.Build(held, new HashSet<string> { "reconvert:101" }, DateTimeOffset.UnixEpoch, _ => null).Changes;
        t.True("re-convert: unticked, the song stays on the iPod unchanged (not in the change set)",
            heldChanges.Replace.Count == 0 && heldChanges.Update.Count == 0 && heldChanges.Add.Count == 0 && heldChanges.Remove.Count == 0
            && IpodChangeSetBuilder.SelectBatch(held, new HashSet<string> { "reconvert:101" }).Keys.Count == 0);
        t.Equal("re-convert: unticked, the link keeps how it was sent", "alac", held.LinksAfter.Single(l => l.LibraryTrackId == 101).SentAs);

        var title = song.Title;
        song.Title = "Retitled";
        var retagged = IpodSyncPlanner.Plan(Input("alac", IpodFormatChoice.Aac256, ["reconvert:101"]));
        t.True("re-convert: unticked with new tags, the tags are still updated", retagged.Update.Count == 1 && retagged.Reconvert.Count == 1);
        var retaggedChanges = IpodChangeSetBuilder.Build(retagged, new HashSet<string> { "reconvert:101" }, DateTimeOffset.UnixEpoch, _ => null).Changes;
        t.True("re-convert: unticked with new tags, the change set sends the tag update but no new audio",
            retaggedChanges.Update.Count == 1 && retaggedChanges.Replace.Count == 0);
        t.Equal("re-convert: unticked with new tags, the link still says how the audio was sent", "alac",
            retagged.LinksAfter.Single(l => l.LibraryTrackId == 101).SentAs);
        var both = IpodSyncPlanner.Plan(Input("alac", IpodFormatChoice.Aac256));
        t.True("re-convert: ticked with new tags, the re-convert carries them (no separate update)", both.Update.Count == 0 && both.Reconvert.Count == 1);
        var bothChanges = IpodChangeSetBuilder.Build(both, new HashSet<string>(), DateTimeOffset.UnixEpoch, _ => null,
            new Dictionary<long, Wheelhouse.Core.Conversion.ConvertedAudio> { [101] = fake }).Changes;
        t.True("re-convert: ticked with new tags, one replacement (with the new title) and no separate tag update in the change set",
            bothChanges.Replace.Count == 1 && bothChanges.Update.Count == 0 && bothChanges.Replace[0].Update.Title == "Retitled");
        t.Equal("re-convert: ticked with new tags, the link says AAC 256", "aac256", both.LinksAfter.Single(l => l.LibraryTrackId == 101).SentAs);
        song.Title = title;

        var noConverter = IpodSyncPlanner.Plan(Input("alac", IpodFormatChoice.Aac256) with { CanConvert = false });
        t.True("re-convert: without the converter nothing is offered", noConverter.Reconvert.Count == 0);
    }

    /// <summary>A tiny .m4a holding only an ftyp and a moov whose 'alac' settings block says <paramref name="bits"/>/<paramref name="rate"/>.</summary>
    public static byte[] SyntheticAlac(int bits, int rate)
    {
        static byte[] Box(string type, params byte[][] parts)
        {
            var body = parts.SelectMany(p => p).ToArray();
            var size = BitConverter.GetBytes(8 + body.Length); Array.Reverse(size);
            return [.. size, .. System.Text.Encoding.ASCII.GetBytes(type), .. body];
        }
        var r = BitConverter.GetBytes(rate); Array.Reverse(r);
        byte[] config = [0, 0, 0, 0, 0, 0, 0x10, 0, 0, (byte)bits, 40, 10, 14, 2, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, .. r];
        var entryHead = new byte[28]; entryHead[7] = 1; entryHead[17] = 2; entryHead[19] = 16; entryHead[24] = 0xBB; entryHead[25] = 0x80;
        var stsd = Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1], Box("alac", entryHead, Box("alac", config)));
        return [.. Box("ftyp", System.Text.Encoding.ASCII.GetBytes("M4A "), new byte[4]),
            .. Box("moov", Box("trak", Box("mdia", Box("minf", Box("stbl", stsd)))))];
    }

    private static IpodSyncScenario Scenario(ITunesDatabase db, string work) =>
        new() { Folder = Directory.CreateDirectory(Path.Combine(work, Guid.NewGuid().ToString("N")[..6])).FullName, Database = db };

    private static void NoRecord(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var lib = Enumerable.Range(1, 6).Select(n => s.Like(n, 100 + n)).ToList();
        lib[1].Genre = "Changed";
        lib.Add(s.Like(7, 107)); lib.Add(s.Like(7, 117));
        var fresh = s.File(200);
        lib.Add(fresh);
        var plan = IpodSyncPlanner.Plan(new IpodSyncInput(lib, [new Playlist { Id = 1, Name = "Mine", TrackIds = [101, 200] }],
            lib.Select(x => x.Id).ToHashSet(), IpodSyncScenario.Snapshot(db, 10_000_000_000), null,
            new HashSet<string>(), new Dictionary<ulong, ReviewChoice>(), _ => null));
        t.True("no record: matched songs become new links",
            plan.NewLinks.Select(l => l.LibraryTrackId).Order().SequenceEqual([101L, 102, 103, 104, 105, 106]));
        t.True("no record: new link pairs the right iPod song", plan.NewLinks.All(l => l.IpodPersistentId == IpodSyncScenario.Pid((int)(l.LibraryTrackId - 100))));
        t.True("no record: unmatched and ambiguous songs go to Review",
            plan.Review.Select(r => r.OnIpod.DbTrackId).SequenceEqual(Enumerable.Range(7, 6).Select(IpodSyncScenario.Pid)));
        t.True("no record: the ambiguous song lists both candidates", plan.Review[0].Candidates.Select(c => c.Id).Order().SequenceEqual([107L, 117]));
        t.True("no record: a new link whose tags differ on the iPod is updated", plan.Update.Select(u => u.Song.Id).SequenceEqual([102L]));
        t.True("no record: a chosen song not on the iPod is added", plan.Add.Select(a => a.Song.Id).SequenceEqual([200L]));
        t.True("no record: candidates of an undecided Review song are held back",
            plan.Skipped.Select(x => x.Song.Id).Order().SequenceEqual([107L, 117]) && plan.Skipped.All(x => x.Reason.Contains("Review")));
        t.True("no record: only a Create for the library playlist (iPod playlists without a link untouched)",
            plan.Playlists.Count == 1 && plan.Playlists[0].Action == IpodPlaylistAction.Create && plan.Playlists[0].MemberTrackIds.SequenceEqual([101L, 200]));
        t.True("no record: nothing removed", plan.Remove.Count == 0 && !plan.IsBigRemoval);
    }

    private static void Full(Check t, ITunesDatabase mm, string work)
    {
        var s = Scenario(mm, work);
        var lastPlayedUnix = 1_700_000_000L;
        var raw = (uint)(lastPlayedUnix + 2082844800 - 5 * 3600);   // the iPod's local time at the header's −5 h
        var tracks = mm.Tracks.Select(p => p.DbTrackId == IpodSyncScenario.Pid(1) ? IpodSyncScenario.WithPlays(p, 5, 0, raw) : p).ToList();
        var db = new ITunesDatabase { Header = mm.Header, DatasetTypes = mm.DatasetTypes, Tracks = tracks, Playlists = mm.Playlists, Albums = mm.Albums };
        var input = s.FullInput(IpodSyncScenario.Snapshot(db, 50_000_000_000));
        var plan = IpodSyncPlanner.Plan(input);
        t.Equal("pure: the cover is read only for the one song whose file changed", 1, s.CoverReads);
        var again = IpodSyncPlanner.Plan(input);
        t.Equal("pure: the same input gives the same plan", Summary(plan), Summary(again));
        t.Equal("pure: a second plan reads the cover once more, nothing else", 2, s.CoverReads);
        Categories(t, plan, s);
        ReviewChecks(t, plan);
        PlaysChecks(t, plan, lastPlayedUnix);
        PlaylistChecks(t, plan);
        SpaceChecks(t, plan, s, input);
    }

    private static void Categories(Check t, IpodSyncPlan plan, IpodSyncScenario s)
    {
        t.True("add: chosen songs not on the iPod, the FLAC one too (converted)", plan.Add.Select(a => a.Song.Id).SequenceEqual([200L, 201, 202]));
        t.True("unticks: an unticked add stays in the plan, marked", plan.Add.Single(a => a.Song.Id == 202).Item.Unticked
            && !plan.Add.Single(a => a.Song.Id == 200).Item.Unticked);
        t.True("add: a FLAC song is no longer skipped; its plan is ALAC", plan.Skipped.All(x => x.Song.Id != 201)
            && plan.Formats.TryGetValue(201, out var flacPlan) && flacPlan.Action == IpodAction.ToAlac);
        t.True("update: retagged and cover-changed songs, and a hand-paired song whose tags differ",
            plan.Update.Select(u => u.Song.Id).SequenceEqual([101L, 102, 112]));
        t.True("unticks: an unticked update stays, marked", plan.Update.Single(u => u.Song.Id == 101).Item.Unticked);
        t.True("update: the changed cover's new hash is kept", plan.NewCoverHashes.Count == 1 && plan.NewCoverHashes[102] == "new cover");
        t.True("replace audio: new bitrate or lyrics", plan.ReplaceAudio.Select(r => r.Song.Id).SequenceEqual([103L, 104]));
        t.True("remove: not chosen, gone from the library (entire mode), Review → Remove, and an extra copy",
            plan.Remove.Select(r => r.OnIpod.DbTrackId).Order().SequenceEqual(new[] { 5, 6, 9, 11 }.Select(IpodSyncScenario.Pid)));
        t.True("remove: item keys name the persistent id", plan.Remove.All(r => r.Item.Key == IpodSyncPlanner.RemoveKey(r.OnIpod.DbTrackId)));
        t.True("record link to a missing iPod song is dropped and the song re-matched",
            plan.NewLinks.Any(l => l.LibraryTrackId == 107 && l.IpodPersistentId == IpodSyncScenario.Pid(7)));
        t.Equal("snapshot fingerprint carried", "fp", plan.SnapshotFingerprint);
    }

    private static void ReviewChecks(Check t, IpodSyncPlan plan)
    {
        var review = plan.Review.ToDictionary(r => r.OnIpod.DbTrackId);
        t.True("review: a song kept earlier is not listed again", !review.ContainsKey(IpodSyncScenario.Pid(8)));
        t.True("review: Pair with turns into a link", !review.ContainsKey(IpodSyncScenario.Pid(10))
            && plan.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(10) && l.LibraryTrackId == 112));
        t.True("review: pairing with a song that is already on the iPod makes the old one an extra copy: removed, and out of Review",
            !review.ContainsKey(IpodSyncScenario.Pid(11)) && plan.NewLinks.All(l => l.LibraryTrackId != 101)
            && plan.Remove.Any(x => x.OnIpod.DbTrackId == IpodSyncScenario.Pid(11) && !x.Item.Unticked)
            && plan.ExtraCopies.Single() is { Value: 101 } copy && copy.Key == IpodSyncScenario.Pid(11));
        t.True("review: pairing with a song linked earlier in this plan leaves it in Review without that candidate",
            review.TryGetValue(IpodSyncScenario.Pid(12), out var twelve) && twelve.Candidates.Select(c => c.Id).SequenceEqual([113L]));
        t.True("review: one link per library song", plan.OnIpod.Count == plan.OnIpod.Values.Select(v => v.DbTrackId).Distinct().Count()
            && plan.NewLinks.Select(l => l.LibraryTrackId).Distinct().Count() == plan.NewLinks.Count);
        t.True("review: a song set to Remove is listed and removed", review.ContainsKey(IpodSyncScenario.Pid(9)));
    }

    private static void PlaysChecks(Check t, IpodSyncPlan plan, long ipodLastPlayed)
    {
        var one = plan.PlaysAndRatings.SingleOrDefault(p => p.Song.Id == 101);
        t.True("plays: iPod plays since the last sync are added (10 + 5 - 2)", one is not null && one.Outcome.Library.PlayCount == 13 && one.Outcome.Ipod.PlayCount == 13);
        t.True("plays: iPod last played read in the iPod's time zone", one is not null && one.Outcome.Library.LastPlayedUnix == ipodLastPlayed
            && one.IpodBefore.LastPlayedUnix == ipodLastPlayed, one?.Outcome.ToString());
        t.True("plays: songs where nothing changes aren't listed", plan.PlaysAndRatings.All(p => p.Song.Id == 101));
    }

    private static void PlaylistChecks(Check t, IpodSyncPlan plan)
    {
        var create = plan.Playlists.SingleOrDefault(p => p.Action == IpodPlaylistAction.Create);
        t.True("playlists: create, members in library order minus skipped, removed and unticked songs",
            create is not null && create.Library!.Id == 1 && create.MemberTrackIds.SequenceEqual([200L, 201, 101]));
        var update = plan.Playlists.SingleOrDefault(p => p.Action == IpodPlaylistAction.Update);
        t.True("playlists: update when members differ", update is not null && update.IpodPlaylistId == 0xBBBB
            && update.MemberTrackIds.SequenceEqual([103L, 107, 101]));
        var delete = plan.Playlists.SingleOrDefault(p => p.Action == IpodPlaylistAction.Delete);
        t.True("playlists: delete a link whose playlist is no longer synced", delete is not null && delete.IpodPlaylistId == 0xCCCC);
        t.Equal("playlists: nothing else", 3, plan.Playlists.Count);
    }

    private static void SpaceChecks(Check t, IpodSyncPlan plan, IpodSyncScenario s, IpodSyncInput input)
    {
        var flacBytes = FormatInfo.EstimateIpodBytes(s.Songs[201], FormatInfo.PlanForIpod(s.Songs[201]));
        t.Equal("space: bytes to add count ticked adds only (the FLAC by its ALAC estimate)", s.Songs[200].FileSize + flacBytes, plan.BytesToAdd);
        t.Equal("space: bytes to remove", 4000005L + 4000006 + 4000009 + 4000011, plan.BytesToRemove);
        var expected = input.Ipod.FreeBytes + plan.BytesToRemove + 4000003 + 4000004 - plan.BytesToAdd - s.Songs[103].FileSize - s.Songs[104].FileSize;
        t.Equal("space: free after counts replaced songs' old and new sizes", expected, plan.FreeAfter);
        t.True("space: fits with room to spare", plan.Fits);
        var free = input.Ipod.FreeBytes - (plan.FreeAfter - IpodSyncPlan.SpaceReserve);
        var exact = IpodSyncPlanner.Plan(input with { Ipod = IpodSyncScenario.Snapshot(input.Ipod.Database, free) });
        var tight = IpodSyncPlanner.Plan(input with { Ipod = IpodSyncScenario.Snapshot(input.Ipod.Database, free - 1) });
        t.True("space: exactly the reserve left fits, one byte less doesn't", exact.Fits && !tight.Fits);
    }

    private static void SelectedAndStale(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var plan = IpodSyncPlanner.Plan(s.FullInput(IpodSyncScenario.Snapshot(db, 50_000_000_000), IpodSyncMode.Selected));
        t.True("selected mode: a song deleted from the library is not removed but goes to Review",
            plan.Remove.All(r => r.OnIpod.DbTrackId != IpodSyncScenario.Pid(6)) && plan.Review.Any(r => r.OnIpod.DbTrackId == IpodSyncScenario.Pid(6)));

        var stale = Scenario(db, work);
        var tracks = db.Tracks.Select(p => p.DbTrackId == IpodSyncScenario.Pid(1) ? IpodSyncScenario.WithPlays(p, 5, 0, 0)
            : p.DbTrackId == IpodSyncScenario.Pid(2) ? IpodSyncScenario.WithPlays(p, 30, 0, 0) : p).ToList();
        var played = new ITunesDatabase { Header = db.Header, DatasetTypes = db.DatasetTypes, Tracks = tracks, Playlists = db.Playlists, Albums = db.Albums };
        var stalePlan = IpodSyncPlanner.Plan(stale.FullInput(IpodSyncScenario.Snapshot(played, 50_000_000_000), stale: true));
        var one = stalePlan.PlaysAndRatings.SingleOrDefault(p => p.Song.Id == 101);
        t.True("stale record: no plays added from the difference (library 10, iPod 5 → 10)", one is not null && one.Outcome.Library.PlayCount == 10 && one.Outcome.Ipod.PlayCount == 10);
        var two = stalePlan.PlaysAndRatings.SingleOrDefault(p => p.Song.Id == 102);
        t.True("stale record: the iPod's higher count is kept, not lost (library 0, iPod 30 → 30)", two is not null && two.Outcome.Library.PlayCount == 30);
    }

    private static IpodSyncInput Simple(IpodSyncScenario s, List<Track> lib, IReadOnlySet<long> chosen, IpodDeviceRecord? record,
        IpodSyncMode mode, Dictionary<ulong, ReviewChoice>? choices = null, Dictionary<ulong, long>? pairs = null, HashSet<string>? unticked = null) =>
        new(lib, [], chosen, IpodSyncScenario.Snapshot(s.Database, 50_000_000_000), record, unticked ?? [],
            choices ?? [], _ => null) { Mode = mode, ReviewPairs = pairs ?? [] };

    /// <summary>Unconfirmed matches, kept songs, Review → Remove, hand pairs in selected mode, the unticked-update sentinel.</summary>
    private static void ReviewHolds(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var lib = new List<Track> { s.Like(1, 101), s.Like(2, 102), s.Like(7, 107), s.Like(7, 117), s.File(120) };
        var sel = IpodSyncPlanner.Plan(Simple(s, lib, new HashSet<long> { 101 }, null, IpodSyncMode.Selected));
        var pid2 = IpodSyncScenario.Pid(2);
        t.True("selected mode, no record: a matched song that isn't chosen is not removed and not linked",
            sel.Remove.Count == 0 && sel.NewLinks.All(l => l.IpodPersistentId != pid2) && !sel.OnIpod.ContainsKey(102)
            && sel.LinksAfter.All(l => l.IpodPersistentId != pid2 && l.LibraryTrackId != 102));
        t.True("selected mode: a matched song that isn't chosen is not in Review (it is in the library) and not added",
            sel.Review.All(r => r.OnIpod.DbTrackId != pid2) && sel.Add.All(a => a.Song.Id != 102)
            && sel.Skipped.All(x => x.Song.Id != 102) && sel.Update.All(u => u.Song.Id != 102));
        t.True("selected mode: a chosen match is still linked",
            sel.NewLinks.Any(l => l.IpodPersistentId == IpodSyncScenario.Pid(1) && l.LibraryTrackId == 101) && sel.OnIpod.ContainsKey(101));
        t.True("selected mode: an iPod song that isn't in the library is still in Review",
            sel.Review.SingleOrDefault(r => r.OnIpod.DbTrackId == IpodSyncScenario.Pid(3)) is { Candidates.Count: 0 });
        t.True("selected mode: Review lists only the iPod songs not matched to one library song (12 songs - 2 exact matches)",
            sel.Review.Count == 10);

        var pid7 = IpodSyncScenario.Pid(7);
        var all = lib.Select(x => x.Id).ToHashSet();
        var kept = IpodSyncPlanner.Plan(Simple(s, lib, all, new IpodDeviceRecord { KeptUnmatched = [pid7] }, IpodSyncMode.EntireLibrary));
        t.True("kept song: not in Review, and its candidates aren't added (no duplicate)", kept.Review.All(r => r.OnIpod.DbTrackId != pid7)
            && kept.Add.All(a => a.Song.Id is not (107 or 117)) && kept.Skipped.Count(x => x.Song.Id is 107 or 117) == 2);
        var remove = new Dictionary<ulong, ReviewChoice> { [pid7] = ReviewChoice.Remove };
        var ticked = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary, remove));
        t.True("Review → Remove (ticked): its candidates are released and added", ticked.Add.Count(a => a.Song.Id is 107 or 117) == 2);
        var held = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary, remove,
            unticked: [IpodSyncPlanner.RemoveKey(pid7)]));
        t.True("Review → Remove (unticked): its candidates stay held back", held.Add.All(a => a.Song.Id is not (107 or 117)));

        var pid8 = IpodSyncScenario.Pid(8);
        var paired = IpodSyncPlanner.Plan(Simple(s, lib, new HashSet<long> { 101 }, null, IpodSyncMode.Selected,
            new() { [pid8] = ReviewChoice.PairWith }, new() { [pid8] = 120 }));
        t.True("selected mode: pairing with a song that isn't chosen keeps the link and doesn't remove it",
            paired.NewLinks.Any(l => l.IpodPersistentId == pid8 && l.LibraryTrackId == 120) && paired.Remove.All(x => x.OnIpod.DbTrackId != pid8)
            && paired.LinksAfter.Any(l => l.IpodPersistentId == pid8));

        lib[1].Genre = "Changed";
        var untickedUpdate = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary, unticked: ["update:102"]));
        t.True("new link with an unticked update stores a tag hash that never matches",
            untickedUpdate.NewLinks.SingleOrDefault(l => l.LibraryTrackId == 102)?.TagHash == IpodSyncPlanner.NotSent);
        var fake = IpodSyncPlanner.Plan(Simple(s, lib, all, null, IpodSyncMode.EntireLibrary) with { WhyNotCopyable = x => x.Id == 120 ? "test reason" : null });
        t.True("the planner asks the input's WhyNotCopyable", fake.Skipped.Any(x => x.Song.Id == 120 && x.Reason == "test reason"));
    }

    /// <summary>
    /// averyislost's "13 13" (Dec 16 2026): an old iPod song without an album, and the copy Wheelhouse added beside it because the
    /// tags differ. Pairing the old one with the library song did nothing.
    /// </summary>
    private static void ExtraCopies(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var lib = new List<Track> { s.Like(1, 101) };
        var all = new HashSet<long> { 101 };
        ulong synced = IpodSyncScenario.Pid(1), old = IpodSyncScenario.Pid(8);
        var record = new IpodDeviceRecord { Songs = [IpodSyncScenario.LinkOf(lib[0], synced, plays: 3)] };
        lib[0].PlayCount = 3;
        var tracks = db.Tracks.Select(p => p.DbTrackId == synced ? IpodSyncScenario.WithPlays(p, 3, 0, 0)
            : p.DbTrackId == old ? IpodSyncScenario.WithPlays(p, 9, 80, 0) : p).ToList();
        var played = new ITunesDatabase { Header = db.Header, DatasetTypes = db.DatasetTypes, Tracks = tracks, Playlists = db.Playlists, Albums = db.Albums };
        var snap = IpodSyncScenario.Snapshot(played, 50_000_000_000);
        IpodSyncPlan Plan(HashSet<string>? unticked = null, List<ulong>? kept = null)
        {
            record.KeptUnmatched = kept ?? [];
            return IpodSyncPlanner.Plan(Simple(s, lib, all, record, IpodSyncMode.EntireLibrary,
                new() { [old] = ReviewChoice.PairWith }, new() { [old] = 101 }, unticked) with { Ipod = snap });
        }

        var plan = Plan();
        t.True("extra copy: leaves Review and is removed", plan.Review.All(r => r.OnIpod.DbTrackId != old)
            && plan.Remove.Select(x => x.OnIpod.DbTrackId).SequenceEqual([old]) && plan.ExtraCopies.ContainsKey(old));
        t.True("extra copy: the song that was synced stays linked", plan.OnIpod[101].DbTrackId == synced && plan.LinksAfter.Single().IpodPersistentId == synced);
        var plays = plan.PlaysAndRatings.SingleOrDefault();
        t.True("extra copy: its plays and rating go to the song that stays", plays is { Outcome.RatingFromIpod: true }
            && plays.OnIpod.DbTrackId == synced && plays.Outcome.Library is { PlayCount: 9, Rating: 80 } && plays.Outcome.Ipod is { PlayCount: 9, Rating: 80 },
            plays?.Outcome.ToString());
        var section = IpodPreview.Sections(plan).Single(x => x.Kind == IpodPreviewKind.Remove);
        t.True("extra copy: the overview says why it goes", section.Reason == IpodPageText.ExtraCopies && section.Lines.Single().Detail == "extra copy", section.Reason);
        var unticked = Plan([IpodSyncPlanner.RemoveKey(old)]);
        t.True("extra copy: unticked, it stays and nothing is taken from it", unticked.Remove.Single().Item.Unticked && unticked.PlaysAndRatings.Count == 0);
        var removed = IpodSyncPlanner.Plan(Simple(s, lib, all, record, IpodSyncMode.EntireLibrary, new() { [old] = ReviewChoice.Remove }) with
            { Ipod = IpodSyncScenario.Snapshot(AsCopyOf(played, old, synced), 50_000_000_000) });
        t.True("extra copy: choosing Remove for a duplicate does the same", removed.ExtraCopies.Single() is { Value: 101 } one && one.Key == old
            && removed.Remove.Count == 1 && removed.PlaysAndRatings.Single().Outcome.Library.PlayCount == 9);
        var plain = IpodSyncPlanner.Plan(Simple(s, lib, all, record, IpodSyncMode.EntireLibrary, new() { [old] = ReviewChoice.Remove }) with { Ipod = snap });
        t.True("review: a song with Remove chosen is listed once in the overview, under Remove",
            IpodPreview.Sections(plain).Where(x => x.Kind == IpodPreviewKind.Review).All(x => x.Count == plain.Review.Count - 1));
        t.True("extra copy: removing a song that is like no other hands nothing over", plain.ExtraCopies.Count == 0 && plain.Remove.Count == 1 && plain.PlaysAndRatings.Count == 0);
        t.True("extra copy: works for a song kept by an earlier sync too", Plan(kept: [old]).Remove.Any(x => x.OnIpod.DbTrackId == old));
    }

    /// <summary>The same iPod, where song <paramref name="copy"/> has the names of <paramref name="of"/> but no album.</summary>
    private static ITunesDatabase AsCopyOf(ITunesDatabase db, ulong copy, ulong of)
    {
        var model = db.Tracks.Single(p => p.DbTrackId == of);
        var tracks = db.Tracks.Select(p => p.DbTrackId != copy ? p : new IpodTrack
        {
            TrackId = p.TrackId, DbTrackId = p.DbTrackId, Size = p.Size, LengthMs = model.LengthMs, PlayCount = p.PlayCount, Rating = p.Rating,
            Strings = new Dictionary<int, string> { [MhodType.Title] = model.Title ?? "", [MhodType.Artist] = model.Artist ?? "", [MhodType.Location] = p.Strings[MhodType.Location] },
        }).ToList();
        return new ITunesDatabase { Header = db.Header, DatasetTypes = db.DatasetTypes, Tracks = tracks, Playlists = db.Playlists, Albums = db.Albums };
    }

    /// <summary>Songs kept in Review stay out of the "not in your library" line but can still be changed.</summary>
    private static void KeptSongs(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var lib = new List<Track> { s.Like(1, 101), s.File(120) };
        var all = lib.Select(x => x.Id).ToHashSet();
        var pid8 = IpodSyncScenario.Pid(8);
        var record = new IpodDeviceRecord { KeptUnmatched = [pid8, 0xDEAD] };
        IpodSyncPlan Plan(ReviewChoice? choice) => IpodSyncPlanner.Plan(Simple(s, lib, all, record, IpodSyncMode.EntireLibrary,
            choice is { } c ? new() { [pid8] = c } : null, new() { [pid8] = 120 }));
        var kept = Plan(null);
        t.True("kept song: listed as kept (only songs still on the iPod), not in Review", kept.Kept.Select(k => k.OnIpod.DbTrackId).SequenceEqual([pid8])
            && kept.Kept[0].KeptBefore && kept.Review.All(r => r.OnIpod.DbTrackId != pid8));
        t.True("kept song: choosing Keep again leaves it kept", Plan(ReviewChoice.Keep).Kept.Count == 1);
        var removed = Plan(ReviewChoice.Remove);
        t.True("kept song: Remove chosen later removes it", removed.Remove.Any(x => x.OnIpod.DbTrackId == pid8) && removed.Kept.Count == 0);
        var paired = Plan(ReviewChoice.PairWith);
        t.True("kept song: Pair chosen later links it", paired.NewLinks.Any(l => l.IpodPersistentId == pid8 && l.LibraryTrackId == 120)
            && paired.Kept.Count == 0 && paired.Add.All(a => a.Song.Id != 120));
        var line = IpodPreview.Sections(kept).Single(x => x.Kind == IpodPreviewKind.KeptOnIpod);
        t.True("kept song: the overview has a line for them", line is { Count: 1, CanUntick: false } && line.Title == "1 iPod song you chose to keep", line.Title);
        t.True("kept songs alone are nothing to sync: still up to date", IpodPreview.IsEmpty(new IpodSyncPlan { Kept = kept.Kept })
            && IpodPreview.Summary(new IpodSyncPlan { Kept = kept.Kept }) == IpodPageText.UpToDate);
    }

    /// <summary>LinksAfter is the record after a full sync: re-planning against an iPod that took the outcome changes nothing.</summary>
    private static void LinksAfterChecks(Check t, ITunesDatabase db, string work)
    {
        var s = Scenario(db, work);
        var input = s.FullInput(IpodSyncScenario.Snapshot(db, 50_000_000_000)) with { Unticked = new HashSet<string>() };
        var plan = IpodSyncPlanner.Plan(input);
        var removed = plan.Remove.Select(r => r.OnIpod.DbTrackId).ToHashSet();
        t.True("new links leave out songs being removed", plan.NewLinks.All(l => !removed.Contains(l.IpodPersistentId)));
        t.True("links after: removed songs dropped", plan.LinksAfter.All(l => !removed.Contains(l.IpodPersistentId)));
        t.True("links after: adds listed with persistent id 0", plan.LinksAfter.Where(l => l.IpodPersistentId == 0).Select(l => l.LibraryTrackId).SequenceEqual([200L, 201, 202]));
        t.True("links after: replaced song has its new audio key", plan.LinksAfter.Single(l => l.LibraryTrackId == 103).AudioKey == IpodSongFacts.AudioKey(s.Songs[103]));
        t.True("links after: new links included", plan.NewLinks.All(n => plan.LinksAfter.Contains(n)));

        foreach (var p in plan.PlaysAndRatings)
        {
            p.Song.PlayCount = p.Outcome.Library.PlayCount;
            p.Song.Rating = p.Outcome.Library.Rating;
            p.Song.LastPlayedUtc = p.Outcome.Library.LastPlayedUnix == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(p.Outcome.Library.LastPlayedUnix).UtcDateTime;
        }
        var after = plan.LinksAfter.Where(l => l.IpodPersistentId != 0).ToDictionary(l => l.IpodPersistentId);
        var tracks = db.Tracks.Where(p => !removed.Contains(p.DbTrackId)).Select(p => after.TryGetValue(p.DbTrackId, out var l)
            ? IpodSyncScenario.WithPlays(p, (uint)l.PlayCount, (byte)l.Rating, l.LastPlayedUnix == 0 ? 0 : (uint)(l.LastPlayedUnix + 2082844800 - 5 * 3600)) : p).ToList();
        var synced = new ITunesDatabase { Header = db.Header, DatasetTypes = db.DatasetTypes, Tracks = tracks, Playlists = db.Playlists, Albums = db.Albums };
        var record = new IpodDeviceRecord { Songs = after.Values.ToList(), Playlists = input.Record!.Playlists, KeptUnmatched = input.Record.KeptUnmatched };
        var again = IpodSyncPlanner.Plan(input with { Ipod = IpodSyncScenario.Snapshot(synced, 50_000_000_000), Record = record });
        t.True("links after: re-planning an unchanged iPod gives no plays/ratings changes, updates or replacements",
            again.PlaysAndRatings.Count == 0 && again.Update.Count == 0 && again.ReplaceAudio.Count == 0,
            $"{again.PlaysAndRatings.Count} plays, {again.Update.Count} updates, {again.ReplaceAudio.Count} replacements");
    }

    /// <summary>26 removals is big, 25 isn't (600 songs); on a 100-song iPod 6 (over 5 %) is big, 5 isn't.</summary>
    private static void BigRemoval(Check t)
    {
        static bool Big(int songs, int removed, bool deletedFromStaleRecord = false)
        {
            var header = new ITunesDbHeader(0, 0, 0, 0, 0, [], 0, 0, "en");
            var ipod = Enumerable.Range(1, songs).Select(i => new IpodTrack
            {
                TrackId = (uint)i, DbTrackId = (ulong)i, LengthMs = 1000, Size = 10,
                Strings = new Dictionary<int, string> { [MhodType.Title] = $"S{i}" },
            }).ToList();
            var lib = ipod.Select(p => new Track { Id = (long)p.DbTrackId, Title = p.Title!, DurationMs = 1000, Path = "x.mp3", Format = AudioFormat.Mp3 }).ToList();
            var record = new IpodDeviceRecord { Songs = lib.Select(x => IpodSyncScenario.LinkOf(x, (ulong)x.Id)).ToList(), LoadedFromBackup = deletedFromStaleRecord };
            var db = new ITunesDatabase { Header = header, DatasetTypes = [1], Tracks = ipod, Playlists = [], Albums = [] };
            if (deletedFromStaleRecord) lib = lib.Skip(removed).ToList();   // the songs are gone from the library itself
            var plan = IpodSyncPlanner.Plan(new IpodSyncInput(lib, [], lib.Skip(deletedFromStaleRecord ? 0 : removed).Select(x => x.Id).ToHashSet(),
                IpodSyncScenario.Snapshot(db, 1L << 40), record, new HashSet<string>(), new Dictionary<ulong, ReviewChoice>(), _ => null));
            return plan.Remove.Count == removed && plan.IsBigRemoval;
        }
        t.True("big removal: 26 of 600 songs asks first", Big(600, 26));
        t.True("big removal: 25 of 600 songs doesn't", !Big(600, 25));
        t.True("big removal: 6 of 100 songs (over 5 %) asks first", Big(100, 6));
        t.True("big removal: 5 of 100 songs doesn't", !Big(100, 5));
        t.True("big removal: a backup record linking 26 songs deleted from the library (entire mode) removes them and asks first",
            Big(600, 26, deletedFromStaleRecord: true));
    }

    /// <summary>A text form of a plan, for comparing two plans.</summary>
    public static string Summary(IpodSyncPlan p) => string.Join("|",
        string.Join(",", p.Add.Select(a => a.Item)), string.Join(",", p.Update.Select(a => a.Item)),
        string.Join(",", p.ReplaceAudio.Select(a => a.Item)), string.Join(",", p.Remove.Select(a => a.Item)),
        string.Join(",", p.Review.Select(r => r.OnIpod.DbTrackId + ":" + string.Join("/", r.Candidates.Select(c => c.Id)))),
        string.Join(",", p.Skipped.Select(x => $"{x.Song.Id}:{x.Plan}:{x.Reason}")),
        string.Join(",", p.PlaysAndRatings.Select(x => $"{x.Song.Id}:{x.Outcome}")),
        string.Join(",", p.Playlists.Select(x => $"{x.Action}:{x.IpodPlaylistId}:{x.Name}:{string.Join("/", x.MemberTrackIds)}")),
        string.Join(",", p.NewLinks.Select(l => System.Text.Json.JsonSerializer.Serialize(l))),
        string.Join(",", p.NewCoverHashes.Select(c => $"{c.Key}={c.Value}")),
        $"{p.BytesToAdd},{p.BytesToRemove},{p.FreeAfter},{p.IsBigRemoval},{p.SnapshotFingerprint}");
}
