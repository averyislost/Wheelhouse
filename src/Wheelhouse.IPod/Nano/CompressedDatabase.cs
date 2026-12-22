// Ported from iOpenPod (src/iPodDB/iTunesDB/cdb.py), Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Buffers.Binary;
using System.IO.Compression;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Nano;

/// <summary>
/// iTunesCDB, the song list of the iPod nano 5th to 7th generation: an ordinary iTunesDB whose contents, after the root header, are
/// one zlib stream.
/// </summary>
public static class CompressedDatabase
{
    private const int FlagAt = 0xA8, CapabilityAt = 0x0C;
    private const long Limit = 1L << 30;

    public static bool Is(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16 || !data[..4].SequenceEqual("mhbd"u8)) return false;
        var header = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (header < 16 || header >= data.Length) return false;
        var flagged = header >= FlagAt + 2 && BinaryPrimitives.ReadUInt16LittleEndian(data[FlagAt..]) == 1;
        return (flagged || BinaryPrimitives.ReadUInt32LittleEndian(data[CapabilityAt..]) == 2) && data[(int)header] == (byte)'x';
    }

    /// <summary>The ordinary iTunesDB inside. Bytes after the compressed part, which nobody has seen in use, are refused.</summary>
    public static byte[] Unpack(byte[] data)
    {
        if (!Is(data)) throw new ITunesDbFormatException("The iPod's song list isn't a compressed one.");
        var header = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        if (size <= header || size > data.Length) throw Damaged();
        if (size != data.Length) throw new ITunesDbFormatException("The iPod's song list has extra data after it that Wheelhouse doesn't know.");
        using var output = new MemoryStream();
        output.Write(data, 0, header);
        try
        {
            using var zip = new ZLibStream(new MemoryStream(data, header, (int)size - header), CompressionMode.Decompress);
            var buffer = new byte[81920];
            for (int n; (n = zip.Read(buffer)) > 0;)
            {
                output.Write(buffer, 0, n);
                if (output.Length > Limit) throw Damaged();
            }
        }
        catch (InvalidDataException) { throw Damaged(); }
        var logical = output.ToArray();
        // zlib ends with the contents' Adler-32: it says whether the stream was whole and nothing follows it.
        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)size - 4)) != Adler32(logical.AsSpan(header))) throw Damaged();
        BinaryPrimitives.WriteUInt32LittleEndian(logical.AsSpan(8), (uint)logical.Length);
        if (header >= FlagAt + 2) logical.AsSpan(FlagAt, 2).Clear();
        return logical;

        static ITunesDbFormatException Damaged() => new("The iPod's song list is damaged: it can't be unpacked.");
    }

    /// <summary>Packs an iTunesDB. Sign it afterwards: the signature covers the packed bytes.</summary>
    public static byte[] Pack(byte[] logical)
    {
        var header = (int)BinaryPrimitives.ReadUInt32LittleEndian(logical.AsSpan(4));
        if (header < FlagAt + 2) throw new ITunesDbFormatException("This iPod's song list has too short a header to be packed.");
        using var output = new MemoryStream();
        output.Write(logical, 0, header);
        using (var zip = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(logical, header, logical.Length - header);
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)result.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(CapabilityAt), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(FlagAt), 1);
        return result;
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        uint a = 1, b = 0;
        while (data.Length > 0)
        {
            var part = data[..Math.Min(5552, data.Length)];
            foreach (var x in part) { a += x; b += a; }
            a %= 65521; b %= 65521;
            data = data[part.Length..];
        }
        return (b << 16) | a;
    }
}
