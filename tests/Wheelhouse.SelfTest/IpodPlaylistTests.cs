using Wheelhouse.IPod.ITunesDb;
using static Wheelhouse.SelfTest.IpodUpdateTests;

namespace Wheelhouse.SelfTest;

/// <summary>
/// Wheelhouse's own playlists on the iPod. mm-style.pl-*.itdb were made by tests/tools/make_ipod_fixtures.py:
/// iOpenPod's own Library write after the same playlist change (HASH58-signed).
/// </summary>
public static class IpodPlaylistTests
{
    private const ulong Master = 0xAAAA, Mix = 0xBBBB, Empty = 0xCCCC;

    public static void Run(Check t, string dir, byte[] guid)
    {
        Console.WriteLine("iPod playlists (ported from iOpenPod):");
        byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(dir, $"mm-style.{name}.itdb"));
        var mm = File.ReadAllBytes(Path.Combine(dir, "mm-style.itdb"));
        var ids = ITunesDbDocument.Load(mm).Tracks.Select(m => m.U32(0x10)).ToArray();
        uint first = ids[0], second = ids[1], third = ids[2], fifth = ids[4], seventh = ids[6];
        // iOpenPod gives a new playlist the next free id: one more than the largest (0xCCCC).
        const ulong created = 0xCCCD;

        void Compare(string name, string start, Action<ITunesDbDocument> edit)
        {
            var expected = Bytes(name);
            var written = Attempt(() =>
            {
                var doc = ITunesDbDocument.Load(start == "base" ? mm : Bytes(start));
                edit(doc);
                return doc.Write(guid);
            }, out var error);
            t.True($"{name}: matches iOpenPod byte for byte", written is not null && written.AsSpan().SequenceEqual(expected),
                error ?? Describe(written!, expected));
        }

        ulong newId = 0;
        Compare("pl-create", "base", d => newId = d.CreatePlaylist("Wheelhouse Mix", [first, third, fifth]));
        t.Equal("new playlist gets the id iOpenPod gave it", created, newId);
        Compare("pl-rename", "pl-create", d => d.SetPlaylist(created, "Wheelhouse Mix 2", null));
        Compare("pl-reorder", "pl-create", d => d.SetPlaylist(created, null, [fifth, first, third]));
        Compare("pl-members", "pl-create", d => d.SetPlaylist(created, null, [third, second]));
        Compare("pl-delete", "pl-create", d => d.DeletePlaylist(created));
        Compare("pl-empty", "base", d => d.CreatePlaylist("Empty", []));
        // extra-ds2-mhod: the dataset-2 copy of "Mix ß & Æ" has a private MHOD; it is edited in place and kept.
        Compare("pl-create-on-companion", "extra-ds2-mhod", d => d.CreatePlaylist("Wheelhouse Mix", [first, third, fifth]));
        Compare("pl-members-on-companion", "extra-ds2-mhod", d => d.SetPlaylist(Mix, null, [seventh, third, second]));
        Compare("pl-rename-on-companion", "extra-ds2-mhod", d => d.SetPlaylist(Mix, "Mix Renamed", null));
        Compare("pl-delete-on-companion", "extra-ds2-mhod", d => d.DeletePlaylist(Mix));

        // ds-order-2-3: datasets stored 1, 2, 3; any write that rewrites playlists puts dataset 3 back in front (shared
        // by songs and playlists). ds2-mismatch: dataset 2's "Mix" disagrees with dataset 3, so even an edit with
        // nothing to change repairs it (and, with ds-order-mismatch, re-sorts the datasets).
        uint[] mixTracks = [third, seventh, ids[10], first];
        foreach (var (name, start, edit) in new (string, string, Action<ITunesDbDocument>)[]
        {
            ("ds-order-2-3-then-pl-create", "ds-order-2-3", d => d.CreatePlaylist("Wheelhouse Mix", [first, third, fifth])),
            ("ds-order-2-3-then-remove-3", "ds-order-2-3", d => d.RemoveTracks([third])),
            ("ds-order-2-3-then-add-1", "ds-order-2-3", d => d.AddTracks(
                IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json"))))),
            ("ds-order-2-3-then-update-title", "ds-order-2-3", d => d.UpdateTracks([new(first) { Title = "Opening Again" }])),
            ("ds2-mismatch-then-pl-noop", "ds2-mismatch", d => d.SetPlaylist(Mix, null, mixTracks)),
            ("ds2-mismatch-then-update-rating", "ds2-mismatch", d => d.UpdateTracks([new(second) { Rating = 60 }])),
            ("ds-order-mismatch-then-pl-noop", "ds-order-mismatch", d => d.SetPlaylist(Mix, "Mix ß & Æ", mixTracks)),
            ("ds-order-mismatch-then-update-rating", "ds-order-mismatch", d => d.UpdateTracks([new(second) { Rating = 60 }])),
            ("ds-order-mismatch-then-update-nothing", "ds-order-mismatch", d => d.UpdateTracks([])),
        })
            Compare(name, start, edit);

        {
            var doc = ITunesDbDocument.Load(Bytes("pl-create"));
            var before = doc.Write(guid);
            doc.SetPlaylist(created, "Wheelhouse Mix", [first, third, fifth]);
            t.True("setting a playlist to what it already is changes nothing", doc.Write(guid).AsSpan().SequenceEqual(before));
        }

        // Refusals: each leaves the database exactly as it was.
        void Refused<TException>(string name, byte[] start, Action<ITunesDbDocument> prepare, Action<ITunesDbDocument> edit)
            where TException : Exception
        {
            var doc = ITunesDbDocument.Load(start);
            prepare(doc);
            var before = doc.Write(guid);
            var refused = Throws<TException>(() => edit(doc));
            t.True($"{name} is refused, nothing changed", refused && doc.Write(guid).AsSpan().SequenceEqual(before));
        }
        static Chunk Row(ITunesDbDocument d, ulong id) =>
            d.Datasets(3).Single().Children[0].Children.First(r => r.Marker == "mhyp" && r.U64(0x1C) == id);
        void None(ITunesDbDocument _) { }

        Refused<InvalidOperationException>("deleting the master playlist", mm, None, d => d.DeletePlaylist(Master));
        // Only the flat dataset 2 (dataset 3 dropped from a database that had both): playlist edits fail closed.
        void FlatOnly(ITunesDbDocument d) => d.Root.Children.Remove(d.Datasets(3).Single());
        var companion = Bytes("extra-ds2-mhod");
        Refused<NotSupportedException>("creating a playlist with only dataset 2", companion, FlatOnly, d => d.CreatePlaylist("x", [first]));
        Refused<NotSupportedException>("changing a playlist with only dataset 2", companion, FlatOnly, d => d.SetPlaylist(Mix, "x", null));
        Refused<NotSupportedException>("deleting a playlist with only dataset 2", companion, FlatOnly, d => d.DeletePlaylist(Mix));
        // Song edits share the layout check: only dataset 2, or a second dataset 2 or 3.
        var songs1 = IpodTests.NewTracksFromJson(File.ReadAllText(Path.Combine(dir, "songs-1.json")));
        void SecondDataset(ITunesDbDocument d, int kind)
        {
            var dataset = d.Datasets(kind).Single();
            d.Root.Children.Insert(d.Root.Children.IndexOf(dataset) + 1, dataset.Clone());
        }
        foreach (var (layout, prepare) in new (string, Action<ITunesDbDocument>)[]
        {
            ("only dataset 2", FlatOnly),
            ("two datasets 2", d => SecondDataset(d, 2)),
            ("two datasets 3", d => SecondDataset(d, 3)),
        })
        {
            Refused<NotSupportedException>($"removing songs with {layout}", companion, prepare, d => d.RemoveTracks([third]));
            Refused<NotSupportedException>($"adding songs with {layout}", companion, prepare, d => d.AddTracks(songs1));
            Refused<NotSupportedException>($"editing songs with {layout}", companion, prepare, d => d.UpdateTracks([new(second) { Rating = 60 }]));
        }
        Refused<NotSupportedException>("creating a playlist with two datasets 3", companion, d => SecondDataset(d, 3), d => d.CreatePlaylist("x", [first]));
        {
            // Adding no songs still repairs dataset 2 (iOpenPod writes the same as an empty song edit).
            var doc = ITunesDbDocument.Load(Bytes("ds-order-mismatch"));
            doc.AddTracks([]);
            var expected = Bytes("ds-order-mismatch-then-update-nothing");
            var written = doc.Write(guid);
            t.True("adding no songs still repairs dataset 2 like iOpenPod", written.AsSpan().SequenceEqual(expected), Describe(written, expected));
        }
        {
            var doc = ITunesDbDocument.Load(Bytes("ds-order-mismatch"));
            doc.RemoveTracks([]);
            var expected = Bytes("ds-order-mismatch-then-update-nothing");
            var written = doc.Write(guid);
            t.True("removing no songs still repairs dataset 2 like iOpenPod", written.AsSpan().SequenceEqual(expected), Describe(written, expected));
        }
        foreach (var start in new[] { "ds-order-2-3", "update-title" })
        {
            var doc = ITunesDbDocument.Load(Bytes(start));
            var before = doc.Write(guid);
            doc.RemoveTracks([]);
            t.True($"removing no songs from {start} (in sync) changes nothing", doc.Write(guid).AsSpan().SequenceEqual(before));
        }
        Refused<InvalidOperationException>("changing the master playlist", mm, None, d => d.SetPlaylist(Master, "x", null));
        Refused<ArgumentException>("a playlist listing a song that isn't on the iPod", mm, None, d => d.CreatePlaylist("x", [first, 999999]));
        Refused<ArgumentException>("changing a playlist to list a song that isn't on the iPod", mm, None, d => d.SetPlaylist(Mix, null, [999999]));
        Refused<ArgumentException>("a playlist without a name", mm, None, d => d.CreatePlaylist("  ", [first]));
        Refused<ArgumentException>("a playlist that isn't there", mm, None, d => d.DeletePlaylist(0x1234567));
        foreach (var (label, prepare) in new (string, Action<ITunesDbDocument>)[]
        {
            ("smart", d => Row(d, Empty).Children.Insert(1, SmartRulesMhod())),
            ("podcast", d => Row(d, Empty).SetU16(0x2A, 1)),
            ("folder", d => Row(d, Empty).SetU16(0x2A, 0x100)),
        })
        {
            Refused<NotSupportedException>($"changing a {label} playlist", mm, prepare, d => d.SetPlaylist(Empty, "x", null));
            if (label != "smart") Refused<NotSupportedException>($"deleting a {label} playlist", mm, prepare, d => d.DeletePlaylist(Empty));
        }
        Refused<NotSupportedException>("deleting a Genius playlist", mm, d =>
        {
            var seed = SmartRulesMhod();
            seed.SetU32(0x0C, MhodType.GeniusSeed);
            Row(d, Empty).Children.Insert(1, seed);
        }, d => d.DeletePlaylist(Empty));
        {
            // A smart playlist goes as a whole: exactly what deleting the same playlist without its rules leaves.
            var smart = ITunesDbDocument.Load(mm);
            Row(smart, Empty).Children.Insert(1, SmartRulesMhod(Mix));
            var read = ITunesDbReader.Read(smart.Write(guid)).Playlists.First(p => p.PlaylistId == Empty && p.Dataset == 3);
            t.Equal("a smart playlist is read as one", IpodPlaylistKind.Smart, read.Kind);
            smart.DeletePlaylist(Empty);
            var plain = ITunesDbDocument.Load(mm);
            plain.DeletePlaylist(Empty);
            t.True("a smart playlist can be deleted, and nothing else changes", smart.Write(guid).AsSpan().SequenceEqual(plain.Write(guid)));
            t.True("and then the playlist its rules used can be deleted too", !Throws<NotSupportedException>(() => smart.DeletePlaylist(Mix)));
        }
        {
            // A playlist with an entry for a missing song can't be rebuilt, but it can go.
            var doc = ITunesDbDocument.Load(mm);
            var ip = Row(doc, Mix).ChildrenWith("mhip").First().Clone();
            ip.SetU32(0x18, 999999);
            Row(doc, Mix).Children.Add(ip);
            doc.DeletePlaylist(Mix);
            t.True("a playlist with an entry for a missing song can be deleted", ITunesDbReader.Read(doc.Write(guid)).Playlists.All(p => p.PlaylistId != Mix));
        }
        {
            IpodPlaylistKind KindWith(ushort flags)
            {
                var doc = ITunesDbDocument.Load(mm);
                Row(doc, Empty).SetU16(0x2A, flags);
                return ITunesDbReader.Read(doc.Write(guid)).Playlists.First(p => p.PlaylistId == Empty && p.Dataset == 3).Kind;
            }
            t.True("the reader tells ordinary, podcast and folder playlists apart",
                (KindWith(0), KindWith(1), KindWith(0x100)) == (IpodPlaylistKind.Ordinary, IpodPlaylistKind.Podcasts, IpodPlaylistKind.Folder));
        }
        Refused<NotSupportedException>("deleting a playlist a smart playlist's rules use", mm,
            d => Row(d, Empty).Children.Insert(1, SmartRulesMhod(Mix)), d => d.DeletePlaylist(Mix));
        Refused<NotSupportedException>("changing a playlist with an entry for a missing song", mm,
            d => { var ip = Row(d, Mix).ChildrenWith("mhip").First().Clone(); ip.SetU32(0x18, 999999); Row(d, Mix).Children.Add(ip); },
            d => d.SetPlaylist(Mix, null, [first]));
    }

    /// <summary>An MHOD 51 (SLst rules) body; with a playlist id, it holds one "playlist is" rule naming it.</summary>
    private static Chunk SmartRulesMhod(ulong? playlist = null)
    {
        var m = Chunk.Create("mhod", 24);
        m.SetU32(0x0C, MhodType.SmartRules);
        var body = new byte[136 + (playlist is null ? 0 : 56 + 0x44)];
        "SLst"u8.CopyTo(body);
        if (playlist is { } id)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(8), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(136), 0x28);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(136 + 52), 0x44);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(body.AsSpan(136 + 56), id);
        }
        m.Body = body;
        return m;
    }
}
