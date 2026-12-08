// Ported from iOpenPod (https://github.com/TheRealSavi/iOpenPod), GPL-3.0-or-later:
// src/iPodDB/ArtworkDB (chunk definitions, parser, writer/mhod_encoder.py).
using System.Buffers.Binary;
using System.Text;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.ArtworkDb;

public sealed class ArtworkDbFormatException(string message) : Exception(message);

/// <summary>One stored picture of a cover: where it is in which .ithmb file, and its size.</summary>
/// <param name="FileName">The iPod path as stored, e.g. ":F1060_1.ithmb".</param>
/// <param name="Width">Width from the database; MediaMonkey sometimes writes 0 (use <see cref="IthmbFormats"/>).</param>
public sealed record ArtworkThumbnail(int MhodType, uint FormatId, string? FileName, uint Offset, uint Size,
    int Width, int Height, short HorizontalPadding, short VerticalPadding, uint TimeKey, uint Size2);

/// <summary>An MHII: one song's cover (or a shared one), with one thumbnail per format.</summary>
public sealed record ArtworkImage(uint ImageId, ulong DbTrackId, IReadOnlyList<ArtworkThumbnail> Thumbnails);

/// <summary>An MHIF: a picture format the database uses, and its byte size per picture.</summary>
public sealed record ArtworkFormat(uint FormatId, uint ImageSize);

/// <summary>
/// The iPod's ArtworkDB (iPod_Control/Artwork/ArtworkDB) as a lossless chunk tree: every byte not understood is
/// kept and written back unchanged. Layout (iOpenPod's ArtworkDB chunk definitions):
/// mhfd → mhsd (1: mhli of mhii, 2: mhla of mhba, 3: mhlf of mhif). An mhii holds mhod type 2 containers, each with
/// one mhni (format, .ithmb offset, size, dimensions) whose mhod type 3 names the .ithmb file.
/// </summary>
public sealed partial class ArtworkDbDocument
{
    public Chunk Root { get; }
    /// <summary>Bytes after the root chunk, if any (kept).</summary>
    public byte[] Suffix { get; }

    private ArtworkDbDocument(Chunk root, byte[] suffix) { Root = root; Suffix = suffix; }

    public static ArtworkDbDocument Parse(byte[] data)
    {
        if (data.Length < 12 || Encoding.ASCII.GetString(data, 0, 4) != "mhfd")
            throw new ArtworkDbFormatException("This isn't an ArtworkDB (no mhfd header).");
        var root = ParseChunk(data, 0, data.Length, null);
        return new ArtworkDbDocument(root, data.AsSpan(Length(data, 0)).ToArray());
    }

    public uint NextImageId => Root.U32(0x1C);

    public Chunk? Dataset(int type) =>
        Root.Children.FirstOrDefault(c => c.Marker == "mhsd" && c.U16(0x0C) == type)?.Children.FirstOrDefault();

    public IReadOnlyList<ArtworkImage> Images =>
        (Dataset(1)?.Children ?? []).Where(c => c.Marker == "mhii").Select(ToImage).ToList();

    public IReadOnlyList<ArtworkFormat> Formats =>
        (Dataset(3)?.Children ?? []).Where(c => c.Marker == "mhif").Select(c => new ArtworkFormat(c.U32(0x10), c.U32(0x14))).ToList();

    private static ArtworkImage ToImage(Chunk mhii)
    {
        var thumbs = new List<ArtworkThumbnail>();
        foreach (var mhod in mhii.Children.Where(c => c.Marker == "mhod"))
        {
            var mhni = mhod.Children.FirstOrDefault(c => c.Marker == "mhni");
            if (mhni is null) continue;
            var name = mhni.Children.Where(c => c.Marker == "mhod" && c.U16(0x0C) == 3).Select(StringOf).FirstOrDefault();
            thumbs.Add(new ArtworkThumbnail(mhod.U16(0x0C), mhni.U32(0x10), name, mhni.U32(0x14), mhni.U32(0x18),
                Width: mhni.U16(0x22), Height: mhni.U16(0x20),
                HorizontalPadding: (short)mhni.U16(0x1E), VerticalPadding: (short)mhni.U16(0x1C),
                TimeKey: mhni.U32(0x24), Size2: mhni.U32(0x28)));
        }
        return new ArtworkImage(mhii.U32(0x10), mhii.U64(0x14), thumbs);
    }

    /// <summary>A string MHOD's text: u32 byte length, u8 encoding (2 = UTF-16LE, else UTF-8), 7 more bytes, text.</summary>
    public static string? StringOf(Chunk mhod)
    {
        var b = mhod.Body;
        if (b is null || b.Length < 12) return null;
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(b);
        if (12 + length > b.Length) return null;
        var text = b[4] == 2 ? Encoding.Unicode.GetString(b, 12, length) : Encoding.UTF8.GetString(b, 12, length);
        return text.TrimEnd('\u0000');
    }

    // ---------- reading ----------

    private static readonly HashSet<string> Lists = ["mhli", "mhla", "mhlf"];

    private static int Length(byte[] d, int pos) => (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 8));

    private static Chunk ParseChunk(byte[] d, int pos, int limit, string? parent)
    {
        if (pos + 12 > limit) throw new ArtworkDbFormatException($"A chunk at 0x{pos:x} runs past its parent.");
        var marker = Encoding.ASCII.GetString(d, pos, 4);
        var headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 4));
        if (headerSize < 12 || pos + headerSize > limit)
            throw new ArtworkDbFormatException($"{marker} at 0x{pos:x} has a bad header size {headerSize}.");
        var chunk = new Chunk(marker, d.AsSpan(pos, headerSize).ToArray());
        var p = pos + headerSize;

        if (Lists.Contains(marker))
        {
            var count = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 8));
            for (var i = 0; i < count; i++) p = Add(chunk, ParseChunk(d, p, limit, marker), d, p);
            return chunk;   // a list has no total length; its end is where the last child ends
        }

        var total = Length(d, pos);
        if (total < headerSize || pos + total > limit)
            throw new ArtworkDbFormatException($"{marker} at 0x{pos:x} has a bad length {total}.");
        var end = pos + total;
        switch (marker)
        {
            case "mhfd":
                p = Children(chunk, d, p, end, chunk.U32(0x14));
                break;
            case "mhsd":
                if (chunk.U16(0x0C) is >= 1 and <= 3 && p < end)
                {
                    var list = ParseChunk(d, p, end, marker);
                    chunk.Children.Add(list);
                    p = ListEnd(list, p);
                }
                break;
            case "mhii" or "mhni" or "mhif":
                p = Children(chunk, d, p, end, chunk.U32(0x0C));
                break;
            case "mhba":
                p = Children(chunk, d, p, end, chunk.U32(0x0C) + chunk.U32(0x10));
                break;
            case "mhod":
                var type = chunk.U16(0x0C);
                var container = (type == 2 && parent != "mhba") || type == 5 || type == 6;
                if (container && end - p >= 12 && Encoding.ASCII.GetString(d, p, 4) == "mhni")
                {
                    var child = ParseChunk(d, p, end, marker);
                    chunk.Children.Add(child);
                    p += Length(d, p);
                }
                break;
        }
        // Whatever follows the children (or the whole body of opaque chunks) is kept as-is.
        if (chunk.Children.Count == 0 && marker is not ("mhfd" or "mhii" or "mhni" or "mhif" or "mhba"))
        {
            chunk.Body = d.AsSpan(p, end - p).ToArray();
            p = end;
        }
        chunk.Trailing = d.AsSpan(p, end - p).ToArray();
        return chunk;
    }

    private static int Add(Chunk parent, Chunk child, byte[] d, int p)
    {
        parent.Children.Add(child);
        return Lists.Contains(child.Marker) ? ListEnd(child, p) : p + Length(d, p);
    }

    private static int Children(Chunk parent, byte[] d, int p, int end, uint count)
    {
        for (var i = 0; i < count; i++) p = Add(parent, ParseChunk(d, p, end, parent.Marker), d, p);
        return p;
    }

    private static int ListEnd(Chunk list, int start) => start + list.Header.Length + list.Children.Sum(SerializedLength);

    private static int SerializedLength(Chunk c) => Lists.Contains(c.Marker)
        ? c.Header.Length + c.Children.Sum(SerializedLength)
        : c.Header.Length + (c.Body?.Length ?? 0) + c.Children.Sum(SerializedLength) + c.Trailing.Length;

    // ---------- writing ----------

    public byte[] Serialize()
    {
        using var ms = new MemoryStream();
        Write(Root, ms);
        ms.Write(Suffix);
        return ms.ToArray();
    }

    private static void Write(Chunk c, Stream s)
    {
        var header = (byte[])c.Header.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)header.Length);
        switch (c.Marker)   // child counts live in header fields (iOpenPod's counts_children fields)
        {
            case "mhfd": Set(header, 0x14, c.Children.Count); break;
            case "mhii" or "mhni" or "mhif": Set(header, 0x0C, c.Children.Count); break;
            case "mhba":
                Set(header, 0x0C, c.Children.Count(x => x.Marker == "mhod"));
                Set(header, 0x10, c.Children.Count(x => x.Marker == "mhia"));
                break;
        }
        var isList = Lists.Contains(c.Marker);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), isList ? (uint)c.Children.Count : (uint)SerializedLength(c));
        s.Write(header);
        if (c.Body is not null) s.Write(c.Body);
        foreach (var child in c.Children) Write(child, s);
        if (!isList) s.Write(c.Trailing);
    }

    private static void Set(byte[] h, int at, int value)
    {
        if (at + 4 <= h.Length) BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at), (uint)value);
    }
}
