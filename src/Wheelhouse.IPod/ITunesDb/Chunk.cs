// Ported from iOpenPod (src/iPodDB/shared/chunk_reader.py, chunk_writer.py, chunk.py and the iTunesDB chunk
// definitions), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using System.Text;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// One node of an iTunesDB, kept losslessly: the exact header bytes, children, an opaque body (MHODs and
/// opaque datasets) and any bytes after the children. Writing recomputes only lengths and child counts, so an
/// unedited tree writes back byte-for-byte (iOpenPod's lossless-writer rule).
/// </summary>
public sealed class Chunk
{
    public string Marker { get; }
    /// <summary>Full header bytes (marker, header size, length/count, typed fields).</summary>
    public byte[] Header { get; set; }
    public List<Chunk> Children { get; } = new();
    /// <summary>Raw body for MHODs, opaque datasets and unknown chunks (null for children chunks).</summary>
    public byte[]? Body { get; set; }
    /// <summary>Bytes between the last child and the end of a length-delimited chunk.</summary>
    public byte[] Trailing { get; set; } = [];

    public Chunk(string marker, byte[] header) { Marker = marker; Header = header; }

    /// <summary>A new chunk with a zeroed header of <paramref name="headerSize"/> bytes.</summary>
    public static Chunk Create(string marker, int headerSize)
    {
        var h = new byte[headerSize];
        Encoding.ASCII.GetBytes(marker, h);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), (uint)headerSize);
        return new Chunk(marker, h) { IsNew = true };
    }

    /// <summary>Made by this write rather than read from the iPod (copies too).</summary>
    public bool IsNew { get; private init; }

    public Chunk Clone()
    {
        var c = new Chunk(Marker, (byte[])Header.Clone()) { Body = (byte[]?)Body?.Clone(), Trailing = (byte[])Trailing.Clone(), IsNew = IsNew };
        foreach (var child in Children) c.Children.Add(child.Clone());
        return c;
    }

    // ---- header field access (offsets relative to the chunk start; absent fields read as 0) ----
    public uint U32(int at) => at + 4 <= Header.Length ? BinaryPrimitives.ReadUInt32LittleEndian(Header.AsSpan(at)) : 0;
    public ulong U64(int at) => at + 8 <= Header.Length ? BinaryPrimitives.ReadUInt64LittleEndian(Header.AsSpan(at)) : 0;
    public ushort U16(int at) => at + 2 <= Header.Length ? BinaryPrimitives.ReadUInt16LittleEndian(Header.AsSpan(at)) : (ushort)0;
    public byte U8(int at) => at < Header.Length ? Header[at] : (byte)0;
    public void SetU32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Header.AsSpan(at), v);
    public void SetU64(int at, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(Header.AsSpan(at), v);
    public void SetU16(int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(Header.AsSpan(at), v);
    public void SetU8(int at, byte v) => Header[at] = v;

    /// <summary>MHOD type (only meaningful when <see cref="Marker"/> is "mhod").</summary>
    public int MhodType => (int)U32(0x0C);

    public IEnumerable<Chunk> ChildrenWith(string marker) => Children.Where(c => c.Marker == marker);

    // ---------- reading ----------

    private static readonly HashSet<string> ListMarkers = ["mhlt", "mhlp", "mhla", "mhli"];
    private static readonly HashSet<int> StructuredDatasets = [1, 2, 3, 4, 5, 6, 8, 10];

    /// <summary>Parse a whole iTunesDB. Bytes after the root (if any) are kept in <paramref name="suffix"/>.</summary>
    public static Chunk ParseDatabase(byte[] data, out byte[] suffix)
    {
        var root = ParseLength(data, 0, data.Length, "mhbd");
        suffix = data.AsSpan(LengthOf(data, 0)).ToArray();
        return root;
    }

    private static int LengthOf(byte[] d, int pos) => (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 8));

    private static string MarkerAt(byte[] d, int pos, int limit)
    {
        if (pos + 12 > limit) throw new ITunesDbFormatException($"A chunk at 0x{pos:x} runs past its parent.");
        return Encoding.ASCII.GetString(d, pos, 4);
    }

    private static int HeaderSizeAt(byte[] d, int pos, int limit)
    {
        var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 4));
        if (size < 12 || pos + size > limit) throw new ITunesDbFormatException($"Chunk at 0x{pos:x} has a bad header size {size}.");
        return size;
    }

    /// <summary>A length-delimited chunk (everything except the mhl* lists).</summary>
    private static Chunk ParseLength(byte[] d, int pos, int limit, string? expected = null)
    {
        var marker = MarkerAt(d, pos, limit);
        if (expected is not null && marker != expected)
            throw new ITunesDbFormatException($"Expected {expected} at 0x{pos:x}, found '{marker}'.");
        var headerSize = HeaderSizeAt(d, pos, limit);
        var total = LengthOf(d, pos);
        if (total < headerSize || pos + total > limit)
            throw new ITunesDbFormatException($"{marker} at 0x{pos:x} has a bad length {total}.");
        var chunk = new Chunk(marker, d.AsSpan(pos, headerSize).ToArray());
        var end = pos + total;
        var p = pos + headerSize;

        switch (marker)
        {
            case "mhbd":
                p = ReadChildren(d, chunk, p, end, (int)chunk.U32(0x14), "mhsd");
                break;
            case "mhsd":
                if (StructuredDatasets.Contains((int)chunk.U32(0x0C)) && p < end)
                {
                    var list = ParseList(d, p, end);
                    chunk.Children.Add(list.Chunk);
                    p = list.End;
                }
                else
                {
                    chunk.Body = d.AsSpan(p, end - p).ToArray();
                    p = end;
                }
                break;
            case "mhit" or "mhip" or "mhia" or "mhii":
                p = ReadChildren(d, chunk, p, end, (int)chunk.U32(0x0C), "mhod");
                break;
            case "mhyp":
                p = ReadChildren(d, chunk, p, end, (int)chunk.U32(0x0C), "mhod");
                p = ReadChildren(d, chunk, p, end, (int)chunk.U32(0x10), "mhip");
                break;
            default: // mhod and unknown chunks: opaque body
                chunk.Body = d.AsSpan(p, end - p).ToArray();
                p = end;
                break;
        }
        chunk.Trailing = d.AsSpan(p, end - p).ToArray();
        return chunk;
    }

    private static int ReadChildren(byte[] d, Chunk parent, int p, int end, int count, string marker)
    {
        for (var i = 0; i < count; i++)
        {
            var child = ParseLength(d, p, end, marker);
            parent.Children.Add(child);
            p += LengthOf(d, p);
        }
        return p;
    }

    /// <summary>mhl* list: header, then a child count at +8 instead of a total length.</summary>
    private static (Chunk Chunk, int End) ParseList(byte[] d, int pos, int limit)
    {
        var marker = MarkerAt(d, pos, limit);
        if (!ListMarkers.Contains(marker)) throw new ITunesDbFormatException($"Expected a list chunk at 0x{pos:x}, found '{marker}'.");
        var headerSize = HeaderSizeAt(d, pos, limit);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 8));
        var chunk = new Chunk(marker, d.AsSpan(pos, headerSize).ToArray());
        var p = pos + headerSize;
        for (var i = 0; i < count; i++)
        {
            chunk.Children.Add(ParseLength(d, p, limit));
            p += LengthOf(d, p);
        }
        return (chunk, p);
    }

    // ---------- writing ----------

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        Write(ms);
        return ms.ToArray();
    }

    private void Write(Stream s)
    {
        var header = (byte[])Header.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)header.Length);
        var isList = ListMarkers.Contains(Marker);

        // Child counts live in typed header fields (iOpenPod's counts_children fields).
        switch (Marker)
        {
            case "mhbd": W(header, 0x14, Children.Count); break;
            case "mhit" or "mhip" or "mhia" or "mhii": W(header, 0x0C, Children.Count); break;
            case "mhyp":
                W(header, 0x0C, Children.Count(c => c.Marker == "mhod"));
                W(header, 0x10, Children.Count(c => c.Marker == "mhip"));
                break;
        }

        byte[] body;
        using (var bodyStream = new MemoryStream())
        {
            if (Body is not null) bodyStream.Write(Body);
            foreach (var child in Children) child.Write(bodyStream);
            if (!isList) bodyStream.Write(Trailing);
            body = bodyStream.ToArray();
        }
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), isList ? (uint)Children.Count : (uint)(header.Length + body.Length));
        s.Write(header);
        s.Write(body);
    }

    private static void W(byte[] h, int at, int value)
    {
        if (at + 4 <= h.Length) BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at), (uint)value);
    }

    // ---------- MHOD helpers (mhod_encoder.py) ----------

    /// <summary>Standard string MHOD: UTF-16LE (encoding 1) like iOpenPod's new_string_mhod default.</summary>
    public static Chunk NewStringMhod(int type, string value)
    {
        var m = Create("mhod", 24);
        m.SetU32(0x0C, (uint)type);
        var text = Encoding.Unicode.GetBytes(value);
        var body = new byte[16 + text.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 1);                 // 0x18 encoding: UTF-16LE
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)text.Length); // 0x1C byte length
        body[8] = 1;                                                       // 0x20 bypass pair composition (default 1)
        text.CopyTo(body, 16);
        m.Body = body;
        return m;
    }

    /// <summary>Read a string MHOD's text (null for non-string layouts).</summary>
    public string? StringValue()
    {
        if (Marker != "mhod" || Body is null || Body.Length < 16 || !ITunesDb.MhodType.IsString(MhodType)) return null;
        var enc = BinaryPrimitives.ReadUInt32LittleEndian(Body);
        var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(Body.AsSpan(4));
        if (16 + len > Body.Length) return null;
        return enc switch { 2 => Encoding.UTF8.GetString(Body, 16, len), 1 => Encoding.Unicode.GetString(Body, 16, len), _ => null };
    }

    /// <summary>The podcast address MHODs (types 15 and 16): plain UTF-8 with no text header.</summary>
    public string? UrlValue() =>
        Marker == "mhod" && Body is not null && MhodType is ITunesDb.MhodType.PodcastGuid or ITunesDb.MhodType.PodcastRssUrl
            ? Encoding.UTF8.GetString(Body).TrimEnd('\0') : null;

    /// <summary>A podcast address MHOD (types 15 and 16).</summary>
    public static Chunk NewUrlMhod(int type, string value)
    {
        var m = Create("mhod", 24);
        m.SetU32(0x0C, (uint)type);
        m.Body = Encoding.UTF8.GetBytes(value);
        return m;
    }

    /// <summary>MHOD 100 under an MHIP: playlist position (u32 at chunk +0x18) plus 16 zero bytes.</summary>
    public static Chunk NewPositionMhod(uint position)
    {
        var m = Create("mhod", 24);
        m.SetU32(0x0C, ITunesDb.MhodType.PlaylistPosition);
        var body = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(body, position);
        m.Body = body;
        return m;
    }

    public uint? Position =>
        Marker == "mhod" && MhodType == ITunesDb.MhodType.PlaylistPosition && Body is { Length: >= 4 }
            ? BinaryPrimitives.ReadUInt32LittleEndian(Body) : null;

    public void SetPosition(uint position) => BinaryPrimitives.WriteUInt32LittleEndian(Body!, position);
}
