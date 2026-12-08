// Ported from iOpenPod (https://github.com/TheRealSavi/iOpenPod), GPL-3.0-or-later:
// src/iPodDB/library/_artwork_writing.py (reconcile_artwork: new covers, append_image, aligned_offset, reverse links),
// src/iPodDB/ArtworkDB/builder/build_ArtworkDB.py (new_ArtworkDB, new_string_mhod, new_auxiliary_mhod).
using System.Buffers.Binary;
using System.Text;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.ArtworkDb;

/// <summary>One song that should show a cover. Songs with the same <paramref name="CoverKey"/> share one cover entry.</summary>
public sealed record CoverLink(ulong TrackDbId, string CoverKey);

/// <summary>What a song's MHIT must point at: the cover entry id, its picture count and its source size.</summary>
public sealed record ArtworkLink(uint ImageId, ushort Count, uint SourceSize);

public sealed partial class ArtworkDbDocument
{
    /// <summary>iOpenPod's MHOD type 6 body for new covers (empty MHAF), as Original iOpenPod and Apple write it.</summary>
    private static readonly byte[] EmptyMhafBody = [.. "mhaf"u8, 0x60, 0, 0, 0, 0x3C, 0, 0, 0, .. new byte[84]];

    /// <summary>A new, empty ArtworkDB (new_ArtworkDB: ids start at 100, like libgpod and iOpenPod).</summary>
    public static ArtworkDbDocument CreateEmpty(uint rootValue = 2)
    {
        var root = Chunk.Create("mhfd", 132);
        root.SetU32(0x10, rootValue);
        root.SetU32(0x1C, 100);
        root.SetU32(0x30, 2);
        foreach (var (type, list) in new[] { (1, "mhli"), (2, "mhla"), (3, "mhlf") })
        {
            var mhsd = Chunk.Create("mhsd", 96);
            mhsd.SetU16(0x0C, (ushort)type);
            mhsd.Children.Add(Chunk.Create(list, 92));
            root.Children.Add(mhsd);
        }
        return new ArtworkDbDocument(root, []);
    }

    /// <summary>Highest image id in the database (0 when empty).</summary>
    public uint MaxImageId => (Dataset(1)?.Children ?? []).Where(c => c.Marker == "mhii").Select(c => c.U32(0x10)).DefaultIfEmpty(0u).Max();

    /// <summary>For each .ithmb file the database points into, the furthest byte it uses.</summary>
    public IReadOnlyDictionary<string, long> ReferencedExtents()
    {
        var extents = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Images.SelectMany(i => i.Thumbnails))
        {
            if (t.FileName is null) continue;
            var name = t.FileName.TrimStart(':');
            var end = (long)t.Offset + Math.Max(t.Size, t.Size2);
            extents[name] = Math.Max(extents.GetValueOrDefault(name), end);
        }
        return extents;
    }

    /// <summary>
    /// Clear the reverse link of every cover entry that points at one of these songs (they're being removed or
    /// re-covered). The entries and their pictures stay, as iOpenPod leaves them. Returns how many changed.
    /// </summary>
    public int ClearTrackLinks(IReadOnlyCollection<ulong> trackDbIds)
    {
        var changed = 0;
        foreach (var row in (Dataset(1)?.Children ?? []).Where(c => c.Marker == "mhii"))
        {
            var owner = row.U64(0x14);
            if (owner == 0 || !trackDbIds.Contains(owner)) continue;
            row.SetU64(0x14, 0);
            changed++;
        }
        return changed;
    }

    /// <summary>
    /// Add a cover entry for each distinct cover and link the songs to it, encoding every picture format and appending
    /// the pictures to the .ithmb files through <paramref name="files"/>. Covers are processed in the order songs are
    /// given; the first song using a cover becomes its owner (the iPod classic shares one entry per cover).
    /// </summary>
    /// <param name="maxTrackArtworkRef">Highest artwork id any song in the iTunesDB already points at.</param>
    public IReadOnlyDictionary<ulong, ArtworkLink> AddCovers(IReadOnlyList<CoverLink> links, IReadOnlyDictionary<string, RgbImage> covers,
        IReadOnlyList<IthmbFormat> formats, IthmbAppender files, uint maxTrackArtworkRef)
    {
        var images = Dataset(1) ?? throw new ArtworkDbFormatException("Artwork changes require an image list.");
        var fileList = Dataset(3) ?? throw new ArtworkDbFormatException("Artwork encoding requires a file-format list.");
        if (formats.Count == 0) throw new ArgumentException("This iPod has no cover formats.");
        var rows = images.Children.Where(c => c.Marker == "mhii").ToDictionary(c => c.U32(0x10));
        var retainedSizes = fileList.Children.Where(c => c.Marker == "mhif").ToDictionary(c => c.U32(0x10), c => c.U32(0x14));

        ulong nextId = Math.Max(Math.Max(NextImageId, MaxImageId + 1UL), Math.Max(maxTrackArtworkRef + 1UL, 1UL));
        ClearTrackLinks(links.Select(l => l.TrackDbId).ToHashSet());

        var fileSizes = new List<(uint Format, uint Size)>();
        var byKey = new Dictionary<string, Chunk>();
        var created = new List<Chunk>();
        var result = new Dictionary<ulong, ArtworkLink>();
        foreach (var link in links)
        {
            if (link.TrackDbId == 0) throw new ArgumentException("Artwork requires a nonzero song database id.");
            if (!byKey.TryGetValue(link.CoverKey, out var row))
            {
                if (!covers.TryGetValue(link.CoverKey, out var pixels)) throw new ArgumentException($"No pixels for cover '{link.CoverKey}'.");
                if (nextId > uint.MaxValue) throw new InvalidOperationException("Artwork identities are exhausted.");
                row = NewImage((uint)nextId++, pixels, formats, files, retainedSizes, fileSizes);
                byKey[link.CoverKey] = row;
                created.Add(row);
            }
            if (row.U64(0x14) == 0) row.SetU64(0x14, link.TrackDbId);
            result[link.TrackDbId] = new ArtworkLink(row.U32(0x10), 1, row.U32(0x30));
        }

        images.Children.AddRange(created);
        if (created.Count > 0) Root.SetU32(0x1C, (uint)nextId);
        foreach (var (format, size) in fileSizes.Where(f => !retainedSizes.ContainsKey(f.Format)))
        {
            var mhif = Chunk.Create("mhif", 124);
            mhif.SetU32(0x10, format);
            mhif.SetU32(0x14, size);
            fileList.Children.Add(mhif);
        }
        return result;
    }

    private static Chunk NewImage(uint imageId, RgbImage pixels, IReadOnlyList<IthmbFormat> formats, IthmbAppender files,
        Dictionary<uint, uint> retainedSizes, List<(uint Format, uint Size)> fileSizes)
    {
        var row = Chunk.Create("mhii", 152);
        row.SetU32(0x10, imageId);
        row.SetU32(0x30, checked((uint)pixels.Pixels.Length));   // source_image_size: the RGB888 asset's byte length
        foreach (var format in formats)
        {
            var encoded = Ithmb.EncodeRgb565(pixels, format);
            if (retainedSizes.TryGetValue(format.FormatId, out var retained) && retained != encoded.Length)
                throw new ArtworkDbFormatException(
                    $"Cover format {format.FormatId} is stored as {retained} bytes on this iPod, expected {encoded.Length}. Not changing it.");
            var known = fileSizes.FindIndex(f => f.Format == format.FormatId);
            if (known < 0) fileSizes.Add((format.FormatId, (uint)encoded.Length));
            else if (fileSizes[known].Size != encoded.Length) throw new InvalidOperationException("Artwork files require a consistent image size for each format.");

            var (fileName, offset) = files.Append(format.FormatId, encoded);
            var mhni = Chunk.Create("mhni", 76);
            mhni.SetU32(0x10, format.FormatId);
            mhni.SetU32(0x14, offset);
            mhni.SetU32(0x18, (uint)encoded.Length);
            mhni.SetU16(0x20, (ushort)format.Height);
            mhni.SetU16(0x22, (ushort)format.Width);
            mhni.SetU32(0x28, (uint)encoded.Length);
            mhni.Children.Add(NewStringMhod(3, ":" + fileName, encoding: 2));
            var container = Chunk.Create("mhod", 24);
            container.SetU16(0x0C, 2);
            container.Children.Add(mhni);
            row.Children.Add(container);
        }
        var auxiliary = Chunk.Create("mhod", 24);
        auxiliary.SetU16(0x0C, 6);
        auxiliary.Body = (byte[])EmptyMhafBody.Clone();
        row.Children.Add(auxiliary);
        return row;
    }

    /// <summary>ArtworkDB string MHOD (mhod_encoder.py): 12-byte prefix, text, zero padding to 4 bytes; padding length at 0x0F.</summary>
    public static Chunk NewStringMhod(int type, string value, byte encoding)
    {
        var text = encoding == 2 ? Encoding.Unicode.GetBytes(value) : Encoding.UTF8.GetBytes(value);
        var padding = (4 - text.Length % 4) % 4;
        var body = new byte[12 + text.Length + padding];
        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)text.Length);
        body[4] = encoding;
        text.CopyTo(body, 12);
        var m = Chunk.Create("mhod", 24);
        m.SetU16(0x0C, (ushort)type);
        m.SetU8(0x0F, (byte)padding);
        m.Body = body;
        return m;
    }
}

/// <summary>New bytes for one .ithmb file: the existing file's first <paramref name="PrefixLength"/> bytes, then these.</summary>
public sealed record IthmbAppend(string FileName, long PrefixLength, byte[] Added);

/// <summary>
/// Chooses where new pictures go (iOpenPod's append_image): the first F&lt;format&gt;_&lt;n&gt;.ithmb that exists and has
/// room, appended at the next multiple of the picture size; a new file when none does. A file the database points
/// into that is missing or too short on the iPod is never reused. Existing bytes are never changed.
/// </summary>
public sealed class IthmbAppender(IReadOnlyDictionary<string, long> filesOnIpod, IReadOnlyDictionary<string, long> referencedExtents,
    long maxFileBytes = 256L * 1024 * 1024)
{
    private readonly Dictionary<string, (long Prefix, MemoryStream Added)> _outputs = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IthmbAppend> Appends =>
        _outputs.Select(o => new IthmbAppend(o.Key, o.Value.Prefix, o.Value.Added.ToArray())).ToList();

    public (string FileName, uint Offset) Append(uint formatId, byte[] picture)
    {
        var limit = Math.Min(maxFileBytes, uint.MaxValue);
        if (picture.Length > limit) throw new ArgumentException("One picture exceeds the artwork file size limit.");
        for (var number = 1; ; number++)
        {
            var name = $"F{formatId}_{number}.ithmb";
            name = filesOnIpod.Keys.Concat(referencedExtents.Keys).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
            if (!_outputs.TryGetValue(name, out var output))
            {
                var onIpod = filesOnIpod.TryGetValue(name, out var size);
                var referenced = referencedExtents.TryGetValue(name, out var extent);
                if (referenced && (!onIpod || extent > size)) continue;   // damaged: keep its name reserved
                if (onIpod && Aligned(size, picture.Length) + picture.Length > limit) continue;
                output = (onIpod ? size : 0, new MemoryStream());
            }
            var length = output.Prefix + output.Added.Length;
            var offset = Aligned(length, picture.Length);
            if (offset + picture.Length > limit) continue;
            output.Added.Write(new byte[offset - length]);
            output.Added.Write(picture);
            _outputs[name] = output;
            return (name, (uint)offset);
        }
    }

    /// <summary>aligned_offset: append whole fixed-size frames after the existing bytes.</summary>
    public static long Aligned(long size, int frame) => (size + frame - 1) / frame * frame;
}
