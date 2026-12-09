using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Editing songs already on the iPod. mm-style.update-*.itdb (and the other start files below) were made by
/// tests/tools/make_ipod_fixtures.py: iOpenPod's own Library write after the same edit of a synthetic database
/// (HASH58-signed).
/// </summary>
public static class IpodUpdateTests
{
    public static void Run(Check t, string dir, byte[] guid)
    {
        Console.WriteLine("iPod song edits (ported from iOpenPod):");
        var mm = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        var ids = ITunesDbDocument.Load(mm).Tracks.Select(m => m.U32(0x10)).ToArray();
        var songs1 = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")));
        var songs3 = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-3.json")));

        // Load the start file, apply the edit, sign, and compare with iOpenPod's result for the same edit.
        void Compare(string name, string start, Action<ITunesDbDocument> edit)
        {
            var expected = File.ReadAllBytes(Path.Combine(dir, $"mm-style.{name}.itdb"));
            var written = Attempt(() =>
            {
                var doc = ITunesDbDocument.Load(File.ReadAllBytes(Path.Combine(dir, start)));
                edit(doc);
                return doc.Write(guid);
            }, out var error);
            t.True($"{name}: matches iOpenPod byte for byte", written is not null && written.AsSpan().SequenceEqual(expected),
                error ?? Describe(written!, expected));
        }

        foreach (var (name, start, updates) in new (string Name, string Start, IpodTrackUpdate[] Updates)[]
        {
            ("update-title", "mm-style.itdb", [new(ids[0]) { Title = "The Opening (Remastered)" }]),
            ("update-sort-clear", "mm-style.itdb", [new(ids[6]) { SortTitle = "" }]),
            ("update-album-artist", "mm-style.itdb", [new(ids[0]) { Album = "Alpha Album (Deluxe)", AlbumArtist = "The Zeta" }]),
            ("update-rating-plays", "mm-style.itdb", [new(ids[1]) { Rating = 80, PlayCount = 7, LastPlayed = 1765200000 }]),
            ("update-soundcheck", "mm-style.itdb", [new(ids[2]) { NormalizationGainDb = -6.5 }]),
            // Track 3 has no Sound Check in mm-style, so clearing starts from the update-soundcheck result.
            ("update-soundcheck-clear", "mm-style.update-soundcheck.itdb", [new(ids[2]) { ClearNormalization = true }]),
            ("update-lyrics-flag", "mm-style.itdb", [new(ids[3]) { HasLyrics = true, SizeBytes = 4001234 }]),
            ("update-many", "mm-style.itdb",
                [new(ids[0]) { Title = "One" }, new(ids[4]) { Genre = "Rock" }, new(ids[5]) { Rating = 100 }]),
            ("update-replace-audio", "mm-style.itdb",
                [new(ids[1]) { Location = "iPod_Control/Music/F03/NEWA.mp3", SizeBytes = 4321000, Encoding = IpodAudioEncoding.Mp3, SampleRateHz = 44100 }]),
        })
            Compare(name, start, d => d.UpdateTracks(updates));

        // Starting from iOpenPod's update-title output: its dataset-2 master has browse indexes dataset 3's lacks.
        // extra-ds2/ds3-index: an extra 0x1D index pair only in one master; adding/removing songs keeps each master's
        // own set. extra-ds2-mhod: a dataset-2 playlist row with a private MHOD, edited in place and kept.
        foreach (var (name, start, edit) in new (string, string, Action<ITunesDbDocument>)[]
        {
            ("update-title-then-rating", "update-title", d => d.UpdateTracks([new(ids[1]) { Rating = 60 }])),
            ("update-title-then-album", "update-title", d => d.UpdateTracks(
                [new(ids[1]) { Album = "Beta Album", AlbumArtist = "Zeta Collective" }, new(ids[4]) { Composer = "ann writer" }])),
            ("update-title-then-add-1", "update-title", d => d.AddTracks(songs1)),
            ("update-title-then-remove-3", "update-title", d => d.RemoveTracks([ids[2]])),
            ("extra-ds2-index-then-remove-3", "extra-ds2-index", d => d.RemoveTracks([ids[2]])),
            ("extra-ds2-index-then-add-1", "extra-ds2-index", d => d.AddTracks(songs1)),
            ("extra-ds3-index-then-remove-3", "extra-ds3-index", d => d.RemoveTracks([ids[2]])),
            ("extra-ds3-index-then-add-1", "extra-ds3-index", d => d.AddTracks(songs1)),
            ("extra-ds2-mhod-then-remove-3", "extra-ds2-mhod", d => d.RemoveTracks([ids[2]])),
            ("extra-ds2-mhod-then-add-3", "extra-ds2-mhod", d => d.AddTracks(songs3)),
        })
            Compare(name, $"mm-style.{start}.itdb", edit);

        // Play Counts are merged first, then the edit (same order as the merge tests).
        Compare("update-with-playcounts", "mm-style.itdb", d =>
        {
            d.MergePlayCounts(File.ReadAllBytes(Path.Combine(dir, "play-counts.bin")));
            d.UpdateTracks([new(ids[1]) { Rating = 80, PlayCount = 7, LastPlayed = 1765200000 }]);
        });

        // Two new songs (the same ones make_ipod_fixtures.py builds): one with plays, skips and lyrics, one plain.
        Compare("add-with-plays", "mm-style.itdb", d => d.AddTracks(
        [
            songs1[0] with { PlayCount = 7, LastPlayed = 1765300000, SkipCount = 2, LastSkipped = 1765400000, HasLyrics = true },
            songs1[0] with { Title = "Brand New Too", TrackNumber = 3, Location = "iPod_Control/Music/F07/WHAC.mp3" },
            songs1[0] with { Title = "Brand New Three", TrackNumber = 4, Location = "iPod_Control/Music/F07/WHAD.mp3",
                LastPlayed = 1765310000, SkipCount = 3, LastSkipped = 1765410000 },
        ]));

        {
            // A visible playlist holding an entry for a song missing from the database: removing a song from it is
            // refused (iOpenPod would move that entry to the end; not ported) and nothing changes.
            var doc = ITunesDbDocument.Load(mm);
            var mix = doc.Datasets(3).Single().Children[0].Children.First(r => r.Marker == "mhyp" && r.U64(0x1C) == 0xBBBB);
            var orphan = mix.ChildrenWith("mhip").First().Clone();
            orphan.SetU32(0x18, 999999);
            mix.Children.Add(orphan);
            var before = doc.Write(guid);
            var refused = Throws<NotSupportedException>(() => doc.RemoveTracks([ids[2]]));
            t.True("removing from a playlist with a missing song's entry is refused, nothing changed",
                refused && doc.Write(guid).AsSpan().SequenceEqual(before));
        }
        {
            // A refusal inside the song edit (a record too short for its sort flags) must come before the start sync:
            // here dataset 2's "Mix" lacks an entry, so a sync would rewrite it.
            ITunesDbDocument Mismatched(out Chunk mix2)
            {
                var d = ITunesDbDocument.Load(File.ReadAllBytes(Path.Combine(dir, "mm-style.update-title.itdb")));
                mix2 = d.Datasets(2).Single().Children[0].Children.First(r => r.Marker == "mhyp" && r.U64(0x1C) == 0xBBBB);
                mix2.Children.Remove(mix2.ChildrenWith("mhip").Last());
                return d;
            }
            // (ds2-mismatch-* byte fixtures cover a reordered copy; this covers a copy missing an entry, which gets a
            // new occurrence with a fresh id.)
            var synced = Mismatched(out _);
            synced.UpdateTracks([new(ids[1]) { Rating = 60 }]);
            static Chunk MixIn(ITunesDbDocument d, int kind) =>
                d.Datasets(kind).Single().Children[0].Children.First(r => r.Marker == "mhyp" && r.U64(0x1C) == 0xBBBB);
            static (uint Track, uint? Position)[] Entries(Chunk row) => row.ChildrenWith("mhip")
                .Select(ip => (ip.U32(0x18), ip.ChildrenWith("mhod").Select(m => m.Position).FirstOrDefault(p => p is not null))).ToArray();
            var occurrenceIds = synced.Datasets(2).Concat(synced.Datasets(3)).SelectMany(d => d.Children[0].Children)
                .SelectMany(r => r.ChildrenWith("mhip")).Select(ip => ip.U64(0x3C)).Where(id => id != 0).ToList();
            t.True("a successful edit re-syncs a dataset-2 playlist that disagrees (same songs and positions, fresh unique ids)",
                Entries(MixIn(synced, 2)).SequenceEqual(Entries(MixIn(synced, 3)))
                && MixIn(synced, 2).ChildrenWith("mhip").All(ip => ip.U64(0x3C) != 0)
                && occurrenceIds.Distinct().Count() == occurrenceIds.Count);
            var doc = Mismatched(out _);
            var first = doc.Tracks.First(m => m.U32(0x10) == ids[0]);
            first.Header = first.Header[..0x136];   // ends inside sort_mhod_indicators (0x134..0x13C)
            var before = doc.Write(guid);
            var refused = Throws<NotSupportedException>(() => doc.UpdateTracks([new(ids[0]) { SortTitle = "Opening" }]));
            t.True("an edit the record can't store is refused before anything changes",
                refused && doc.Write(guid).AsSpan().SequenceEqual(before));
        }
        {
            var doc = ITunesDbDocument.Load(mm);
            var before = doc.Write(guid);
            doc.UpdateTracks([new(ids[0]) { Title = "The Opening", Rating = 0, SortTitle = "", ClearNormalization = true }]);
            t.True("update with nothing changed writes the same bytes", doc.Write(guid).AsSpan().SequenceEqual(before));
        }
        t.True("update of a track that isn't there is refused",
            Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).UpdateTracks([new(999999) { Title = "x" }])));
        t.True("rating above 100 is refused",
            Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).UpdateTracks([new(ids[0]) { Rating = 101 }])));
        t.True("a new file location without its encoding is refused",
            Throws<ArgumentException>(() => ITunesDbDocument.Load(mm).UpdateTracks([new(ids[0]) { Location = "iPod_Control/Music/F00/X.mp3" }])));
        {
            var doc = ITunesDbDocument.Load(mm);
            var before = doc.Write(guid);
            var refused = Throws<ArgumentException>(() => doc.UpdateTracks([new(ids[0]) { Title = "Changed" }, new(ids[1]) { Rating = 200 }]));
            t.True("a refused update changes nothing", refused && doc.Write(guid).AsSpan().SequenceEqual(before));
        }
        {
            // Changing the composer reuses the id of another song by the same composer (case-insensitively).
            var doc = ITunesDbDocument.Load(File.ReadAllBytes(Path.Combine(dir, "mm-style.add-1.itdb")));
            var tracks = doc.Tracks;
            var withId = tracks.FirstOrDefault(m => m.U32(0x1F4) != 0);
            t.True("add-1 fixture has a song with a composer id", withId is not null);
            if (withId is not null)
            {
                var name = withId.ChildrenWith("mhod").Where(c => c.MhodType == MhodType.Composer).Select(c => c.StringValue()).Last()!;
                var other = tracks.First(m => m != withId);
                doc.UpdateTracks([new(other.U32(0x10)) { Composer = name.ToUpperInvariant() }]);
                t.Equal("changed composer reuses the matching composer id", withId.U32(0x1F4),
                    doc.Tracks.First(m => m.U32(0x10) == other.U32(0x10)).U32(0x1F4));
            }
        }
    }

    internal static byte[]? Attempt(Func<byte[]> f, out string? error)
    {
        try { error = null; return f(); }
        catch (Exception e) { error = $"{e.GetType().Name}: {e.Message}"; return null; }
    }

    internal static string Describe(byte[] actual, byte[] expected)
    {
        var n = Math.Min(actual.Length, expected.Length);
        var first = Enumerable.Range(0, n).FirstOrDefault(i => actual[i] != expected[i], -1);
        return $"{actual.Length} vs {expected.Length} bytes, first difference at 0x{(first < 0 ? n : first):X}";
    }

    internal static bool Throws<TException>(Action a) where TException : Exception
    {
        try { a(); return false; }
        catch (TException) { return true; }
    }
}
