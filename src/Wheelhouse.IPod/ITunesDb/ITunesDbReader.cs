// Ported from iOpenPod (src/iPodDB/shared/chunk_reader.py, src/iPodDB/iTunesDB/parser), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later. Wheelhouse keeps iOpenPod's chunk layout rules; this port reads the
// fields Wheelhouse uses and records where each record sits so a later writer can preserve unknown bytes.

using System.Buffers.Binary;
using System.Text;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// Reads an uncompressed iTunesDB (iPod classic / older nanos). Read-only: never touches the source file.
/// Every chunk starts with a 4-byte marker, a u32 header size, then either a u32 total length
/// ("length" chunks) or a u32 child count (the mhl* list chunks).
/// </summary>
public static class ITunesDbReader
{
    public static ITunesDatabase ReadFile(string path) => Read(File.ReadAllBytes(path));

    public static ITunesDatabase Read(byte[] data)
    {
        var root = Expect(data, 0, "mhbd");
        // iOpenPod's is_iTunesCDB: a nonzero u16 at 0xA8 marks the compressed iTunesCDB of newer nanos.
        if (root.HeaderSize >= 0xAA && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0xA8)) != 0)
            throw new ITunesDbFormatException("This is a compressed iTunesCDB (newer iPod nanos), which isn't supported yet.");

        var header = ReadRootHeader(data, root);
        var datasetCount = U32(data, 0x14, root);
        var datasets = new List<int>();
        var tracks = new List<IpodTrack>();
        var playlists = new List<IpodPlaylist>();
        var albums = new List<IpodAlbumItem>();

        var pos = root.HeaderSize;
        for (var i = 0; i < datasetCount; i++)
        {
            var mhsd = Expect(data, pos, "mhsd", root.End);
            var type = (int)U32(data, pos + 0x0C, mhsd);
            datasets.Add(type);
            var listPos = pos + mhsd.HeaderSize;
            switch (type)
            {
                case 1: ReadList(data, listPos, mhsd.End, "mhlt", "mhit", p => tracks.Add(ReadTrack(data, p))); break;
                case 2 or 3 or 5: ReadList(data, listPos, mhsd.End, "mhlp", "mhyp", p => playlists.Add(ReadPlaylist(data, p, type))); break;
                case 4: ReadList(data, listPos, mhsd.End, "mhla", "mhia", p => albums.Add(ReadAlbum(data, p))); break;
                // 6/8/10 (extra track/artist lists) and 7/9 (opaque) aren't needed for reading the library.
            }
            pos = mhsd.End;
        }

        return new ITunesDatabase
        {
            Header = header,
            DatasetTypes = datasets,
            Tracks = tracks,
            Playlists = playlists,
            Albums = albums,
        };
    }

    // ---------- chunk walking ----------

    private readonly record struct Chunk(int Offset, int HeaderSize, int Total)
    {
        public int End => Offset + Total;
        public int HeaderEnd => Offset + HeaderSize;
    }

    private static bool Marker(byte[] d, int pos, string marker) =>
        pos >= 0 && pos + 4 <= d.Length && d[pos] == marker[0] && d[pos + 1] == marker[1] && d[pos + 2] == marker[2] && d[pos + 3] == marker[3];

    /// <summary>Read a "length" chunk header and check it fits inside its parent.</summary>
    private static Chunk Expect(byte[] d, int pos, string marker, int limit = -1)
    {
        if (limit < 0) limit = d.Length;
        if (pos + 12 > limit) throw new ITunesDbFormatException($"Expected {marker} at 0x{pos:x} but the data ends.");
        if (!Marker(d, pos, marker))
            throw new ITunesDbFormatException($"Expected {marker} at 0x{pos:x}, found '{Encoding.ASCII.GetString(d, pos, 4)}'.");
        var headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 4));
        var total = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 8));
        if (headerSize < 12 || total < headerSize || pos + total > limit)
            throw new ITunesDbFormatException($"{marker} at 0x{pos:x} has a bad length (header {headerSize}, total {total}).");
        return new Chunk(pos, headerSize, total);
    }

    /// <summary>mhl* list chunk: header then <c>count</c> child chunks back to back.</summary>
    private static void ReadList(byte[] d, int pos, int limit, string listMarker, string itemMarker, Action<int> readItem)
    {
        if (pos + 12 > limit || !Marker(d, pos, listMarker))
            throw new ITunesDbFormatException($"Expected {listMarker} at 0x{pos:x}.");
        var headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 4));
        var count = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 8));
        var p = pos + headerSize;
        for (var i = 0; i < count; i++)
        {
            var item = Expect(d, p, itemMarker, limit);
            readItem(p);
            p = item.End;
        }
    }

    // Field readers that return 0 when an older, shorter header doesn't contain the field.
    private static uint U32(byte[] d, int abs, Chunk c) => abs + 4 <= c.HeaderEnd ? BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(abs)) : 0;
    private static int I32(byte[] d, int abs, Chunk c) => abs + 4 <= c.HeaderEnd ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(abs)) : 0;
    private static ushort U16(byte[] d, int abs, Chunk c) => abs + 2 <= c.HeaderEnd ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(abs)) : (ushort)0;
    private static ulong U64(byte[] d, int abs, Chunk c) => abs + 8 <= c.HeaderEnd ? BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(abs)) : 0;
    private static byte U8(byte[] d, int abs, Chunk c) => abs < c.HeaderEnd ? d[abs] : (byte)0;

    // ---------- records ----------

    private static ITunesDbHeader ReadRootHeader(byte[] d, Chunk c)
    {
        var o = c.Offset;
        var hash58 = 0x58 + 20 <= c.HeaderSize ? d.AsSpan(o + 0x58, 20).ToArray() : [];
        var lang = 0x46 + 2 <= c.HeaderSize ? Encoding.ASCII.GetString(d, o + 0x46, 2).TrimEnd('\0') : "";
        return new ITunesDbHeader(c.HeaderSize, c.Total, U32(d, o + 0x10, c), U64(d, o + 0x18, c), U16(d, o + 0x30, c),
            hash58, U64(d, o + 0x48, c), I32(d, o + 0x6C, c), lang);
    }

    private static IpodTrack ReadTrack(byte[] d, int pos)
    {
        var c = Expect(d, pos, "mhit");
        var o = c.Offset;
        var strings = ReadMhodStrings(d, c, (int)U32(d, o + 0x0C, c), out _, out _);
        return new IpodTrack
        {
            SourceOffset = o,
            HeaderSize = c.HeaderSize,
            TrackId = U32(d, o + 0x10, c),
            FileTypeCode = U32(d, o + 0x18, c),
            Compilation = U8(d, o + 0x1E, c) != 0,
            Rating = U8(d, o + 0x1F, c),
            LastModifiedRaw = U32(d, o + 0x20, c),
            Size = U32(d, o + 0x24, c),
            LengthMs = U32(d, o + 0x28, c),
            TrackNumber = U32(d, o + 0x2C, c),
            TotalTracks = U32(d, o + 0x30, c),
            Year = U32(d, o + 0x34, c),
            Bitrate = U32(d, o + 0x38, c),
            SampleRate = U32(d, o + 0x3C, c) >> 16,
            Volume = I32(d, o + 0x40, c),
            SoundCheck = U32(d, o + 0x4C, c),
            PlayCount = U32(d, o + 0x50, c),
            LastPlayedRaw = U32(d, o + 0x58, c),
            DiscNumber = U32(d, o + 0x5C, c),
            TotalDiscs = U32(d, o + 0x60, c),
            DateAddedRaw = U32(d, o + 0x68, c),
            BookmarkMs = U32(d, o + 0x6C, c),
            DbTrackId = U64(d, o + 0x70, c),
            Bpm = U16(d, o + 0x7A, c),
            ArtworkCount = U16(d, o + 0x7C, c),
            SkipCount = U32(d, o + 0x98, c),
            LastSkippedRaw = U32(d, o + 0xA0, c),
            HasArtwork = U8(d, o + 0xA4, c) == 1,
            HasLyrics = (U8(d, o + 0xB0, c) & 1) != 0,
            Pregap = U32(d, o + 0xB8, c),
            SampleCount = U64(d, o + 0xBC, c),
            Postgap = U32(d, o + 0xC8, c),
            MediaType = U32(d, o + 0xD0, c),
            GaplessTrackFlag = U16(d, o + 0x100, c),
            GaplessAlbumFlag = U16(d, o + 0x102, c),
            AlbumId = U32(d, o + 0x120, c),
            ArtworkIdRef = U32(d, o + 0x160, c),
            Strings = strings,
        };
    }

    private static IpodPlaylist ReadPlaylist(byte[] d, int pos, int dataset)
    {
        var c = Expect(d, pos, "mhyp");
        var o = c.Offset;
        var mhodCount = (int)U32(d, o + 0x0C, c);
        var mhipCount = (int)U32(d, o + 0x10, c);
        var strings = ReadMhodStrings(d, c, mhodCount, out var after, out var types);

        var items = new List<IpodPlaylistItem>(mhipCount);
        var p = after;
        for (var i = 0; i < mhipCount; i++)
        {
            var ip = Expect(d, p, "mhip", c.End);
            var groupMarker = U8(d, p + 0x11, ip);
            uint position = 0;
            // An mhip's MHOD 100 child carries its position in the list (u32 at +0x18 of the MHOD).
            var childCount = (int)U32(d, p + 0x0C, ip);
            var cp = ip.HeaderEnd;
            for (var k = 0; k < childCount && cp < ip.End; k++)
            {
                var m = Expect(d, cp, "mhod", ip.End);
                if (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(cp + 0x0C)) == MhodType.PlaylistPosition && cp + 0x1C <= m.End)
                    position = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(cp + 0x18));
                cp = m.End;
            }
            items.Add(new IpodPlaylistItem(U32(d, p + 0x18, ip), groupMarker != 0, U32(d, p + 0x14, ip), position));
            p = ip.End;
        }

        return new IpodPlaylist
        {
            SourceOffset = o,
            Dataset = dataset,
            IsMaster = U8(d, o + 0x14, c) != 0,
            TimestampRaw = U32(d, o + 0x18, c),
            PlaylistId = U64(d, o + 0x1C, c),
            SortOrder = U32(d, o + 0x2C, c),
            ParentFolderId = U64(d, o + 0x30, c),
            HasSmartRules = types.Contains(MhodType.SmartRules),
            Name = strings.TryGetValue(MhodType.Title, out var n) ? n : null,
            Items = items,
            MhodTypes = types,
            // The same tests as the writer's IsFolder, HasPodcastFlag and IsVisible (ITunesDbDocument).
            Kind = (U16(d, o + 0x2A, c) & 0x100) != 0 ? IpodPlaylistKind.Folder
                : (U16(d, o + 0x2A, c) & 0x1) != 0 ? IpodPlaylistKind.Podcasts
                : types.Contains(MhodType.GeniusSeed) ? IpodPlaylistKind.Genius
                : types.Contains(MhodType.SmartPrefs) || types.Contains(MhodType.SmartRules) ? IpodPlaylistKind.Smart
                : IpodPlaylistKind.Ordinary,
            IsBuiltIn = dataset == 5 || U16(d, o + 0x50, c) != 0 || (U16(d, o + 0x52, c) & 0xFF) == 32,
        };
    }

    private static IpodAlbumItem ReadAlbum(byte[] d, int pos)
    {
        var c = Expect(d, pos, "mhia");
        var s = ReadMhodStrings(d, c, (int)U32(d, c.Offset + 0x0C, c), out _, out _);
        return new IpodAlbumItem(U32(d, c.Offset + 0x10, c),
            s.GetValueOrDefault(MhodType.AlbumItemAlbum), s.GetValueOrDefault(MhodType.AlbumItemArtist),
            s.GetValueOrDefault(MhodType.AlbumItemSortArtist));
    }

    /// <summary>Read <paramref name="count"/> MHODs right after the parent's header; keep the string ones.</summary>
    private static Dictionary<int, string> ReadMhodStrings(byte[] d, Chunk parent, int count, out int end, out List<int> types)
    {
        var result = new Dictionary<int, string>();
        types = new List<int>(count);
        var p = parent.HeaderEnd;
        for (var i = 0; i < count; i++)
        {
            var m = Expect(d, p, "mhod", parent.End);
            var type = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 0x0C));
            types.Add(type);
            if (MhodType.IsString(type) && TryReadString(d, m) is { } text)
                result[type] = text; // last one wins, like a dictionary built in file order
            p = m.End;
        }
        end = p;
        return result;
    }

    /// <summary>
    /// Standard string MHOD: 24-byte header, then a 16-byte prefix (encoding u32 @0x18, byte length u32 @0x1C),
    /// text from 0x28. Encoding 2 = UTF-8, 1 = UTF-16LE. Anything else is left unread (as iOpenPod does).
    /// </summary>
    private static string? TryReadString(byte[] d, Chunk m)
    {
        if (m.Total < 0x28) return null;
        var encoding = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(m.Offset + 0x18));
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(m.Offset + 0x1C));
        var start = m.Offset + 0x28;
        if (length < 0 || start + length > m.End)
            throw new ITunesDbFormatException($"String MHOD at 0x{m.Offset:x} is longer than its chunk.");
        return encoding switch
        {
            2 => Encoding.UTF8.GetString(d, start, length),
            1 when length % 2 == 0 => Encoding.Unicode.GetString(d, start, length),
            1 => throw new ITunesDbFormatException($"UTF-16 string MHOD at 0x{m.Offset:x} has an odd byte length."),
            _ => null,
        };
    }
}
