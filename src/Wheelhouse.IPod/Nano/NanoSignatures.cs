// Ported from iOpenPod (src/iPodDB/iTunesDB/writer/signature.py, library/signing.py, SQLiteDB/checksum.py), Copyright (C) 2025-2026
// John Gibbons, GPL-3.0-or-later. calcHashAB.wasm.b64 is Dylan Staley's public-domain calcHashAB (https://github.com/dstaley/hashab).

using System.Security.Cryptography;
using Wheelhouse.IPod.ITunesDb;

namespace Wheelhouse.IPod.Nano;

/// <summary>
/// What an iPod nano (5th generation) needs to sign with, besides its FireWire GUID. It can't be worked out: it comes from the iPod's
/// HashInfo file, or from a signature already on the iPod. Never shown, logged or stored.
/// </summary>
public sealed record Hash72Material(byte[] Iv, byte[] Random);

/// <summary>HASH72: the second signature of the iPod nano (5th generation), and one some older databases carry too.</summary>
public static class Hash72
{
    public const int SignatureOffset = 0x72, SignatureSize = 46;
    private static readonly byte[] Key = Convert.FromHexString("618ca10dc7f57fd3b4723e08157463d7");

    /// <summary>The iPod's HashInfo file; null when it isn't one, or belongs to another iPod.</summary>
    public static Hash72Material? FromHashInfo(byte[] data, ReadOnlySpan<byte> guid) =>
        data.Length == 54 && data.AsSpan(0, 6).SequenceEqual("HASHv0"u8) && guid.Length == 8
        && data.AsSpan(6, 8).SequenceEqual(guid) && data.AsSpan(14, 12).IndexOfAnyExcept((byte)0) < 0
            ? new Hash72Material(data[38..54], data[26..38]) : null;

    public static byte[] Envelope(ReadOnlySpan<byte> digest, Hash72Material material)
    {
        using var aes = Aes.Create();
        aes.Key = Key;
        byte[] plain = [.. digest, .. material.Random];
        return [1, 0, .. material.Random, .. aes.EncryptCbc(plain, material.Iv, PaddingMode.None)];
    }

    /// <summary>What a signature was made with, or null when it doesn't belong to this digest.</summary>
    public static Hash72Material? Recover(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SignatureSize || signature[0] != 1 || signature[1] != 0) return null;
        using var aes = Aes.Create();
        aes.Key = Key;
        var iv = aes.DecryptEcb(signature.Slice(14, 16), PaddingMode.None);
        for (var i = 0; i < 16; i++) iv[i] ^= digest[i];
        var material = new Hash72Material(iv, signature.Slice(2, 12).ToArray());
        return Envelope(digest, material).AsSpan().SequenceEqual(signature) ? material : null;
    }

    private static byte[] Digest(ReadOnlySpan<byte> database, ushort scheme) =>
        DatabaseSignature.Digest(database, scheme, (0x18, 8), (Hash58.SignatureOffset, Hash58.SignatureSize), (SignatureOffset, SignatureSize));

    public static Hash72Material? FromDatabase(ReadOnlySpan<byte> database) =>
        !DatabaseSignature.Holds(database, SignatureOffset + SignatureSize) || database[SignatureOffset] != 1 || database[SignatureOffset + 1] != 0 ? null
        : Recover(Digest(database, DatabaseSignature.Scheme(database)), database.Slice(SignatureOffset, SignatureSize));

    /// <summary>Signs a copy, with the scheme number for a database that gets a HASH58 signature as well.</summary>
    public static byte[] Sign(ReadOnlySpan<byte> database, Hash72Material material)
    {
        DatabaseSignature.Require(database, SignatureOffset + SignatureSize);
        var output = DatabaseSignature.WithScheme(database, 1);
        Envelope(Digest(database, 1), material).CopyTo(output, SignatureOffset);
        return output;
    }
}

/// <summary>HASHAB: the signature of the iPod nano (6th and 7th generation).</summary>
public static class HashAb
{
    public const int SignatureOffset = 0xAB, SignatureSize = 57;
    private const ushort SchemeNumber = 3;
    private static readonly byte[] DefaultRandom = "ABCDEFGHIJKLMNOPQRSTUVW"u8.ToArray();
    // Where a signature shows the random bytes it was made with.
    private static readonly int[] RandomAt = [23, 13, 29, 12, 37, 8, 4, 6, 10, 41, 53, 27, 5, 43, 28, 45, 16, 46, 34, 9, 19, 2, 56];

    private static readonly Lazy<byte[]> Program = new(() =>
    {
        using var stream = typeof(HashAb).Assembly.GetManifestResourceStream("calcHashAB.wasm.b64")!;
        using var reader = new StreamReader(stream);
        return Convert.FromBase64String(reader.ReadToEnd());
    });

    public static byte[] Envelope(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> guid, ReadOnlySpan<byte> random = default)
    {
        if (digest.Length != 20 || guid.Length != 8) throw new ArgumentException("HASHAB needs a 20-byte digest and 8 FireWire GUID bytes.");
        var machine = new SmallWasm(Program.Value);
        if (random.Length > 0)
        {
            var at = machine.Memory.AsSpan().IndexOf(DefaultRandom);
            if (at < 0 || random.Length != DefaultRandom.Length) throw new InvalidDataException("The signature program isn't the expected one.");
            random.CopyTo(machine.Memory.AsSpan(at));
        }
        digest.CopyTo(machine.Memory.AsSpan(machine.Call("getInputSha1")));
        guid.CopyTo(machine.Memory.AsSpan(machine.Call("getInputUuid")));
        var output = machine.Call("getOutput");
        machine.Call("calculateHash");
        return machine.Memory.AsSpan(output, SignatureSize).ToArray();
    }

    public static bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> guid, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SignatureSize || signature[0] != 3 || signature[1] != 0) return false;
        var random = new byte[RandomAt.Length];
        for (var i = 0; i < random.Length; i++) random[i] = signature[RandomAt[i]];
        return Envelope(digest, guid, random).AsSpan().SequenceEqual(signature);
    }

    private static byte[] Digest(ReadOnlySpan<byte> database) => DatabaseSignature.Digest(database, SchemeNumber, (0x18, 8), (0x32, 20),
        (Hash58.SignatureOffset, Hash58.SignatureSize), (Hash72.SignatureOffset, Hash72.SignatureSize), (SignatureOffset, SignatureSize));

    public static byte[] Sign(ReadOnlySpan<byte> database, ReadOnlySpan<byte> guid)
    {
        DatabaseSignature.Require(database, SignatureOffset + SignatureSize);
        var output = DatabaseSignature.WithScheme(database, SchemeNumber);
        Envelope(Digest(database), guid).CopyTo(output, SignatureOffset);
        return output;
    }

    public static bool Verify(ReadOnlySpan<byte> database, ReadOnlySpan<byte> guid) =>
        DatabaseSignature.Holds(database, SignatureOffset + SignatureSize) && DatabaseSignature.Scheme(database) == SchemeNumber
        && Verify(Digest(database), guid, database.Slice(SignatureOffset, SignatureSize));
}

/// <summary>The parts every database signature shares: the root header's scheme number and the bytes a signature covers.</summary>
internal static class DatabaseSignature
{
    private const int SchemeAt = 0x30;

    public static ushort Scheme(ReadOnlySpan<byte> database) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(database[SchemeAt..]);

    /// <summary>Whether this is a database whose root header reaches <paramref name="end"/>.</summary>
    public static bool Holds(ReadOnlySpan<byte> database, int end) => database.Length >= end && database[..4].SequenceEqual("mhbd"u8)
        && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(database[4..]) is var header && header >= end && header <= database.Length;

    public static void Require(ReadOnlySpan<byte> database, int end)
    {
        if (!Holds(database, end)) throw new ITunesDbFormatException("This iPod's song list has no room for its signature.");
    }

    public static byte[] WithScheme(ReadOnlySpan<byte> database, ushort scheme)
    {
        var output = database.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(SchemeAt), scheme);
        return output;
    }

    public static byte[] Digest(ReadOnlySpan<byte> database, ushort scheme, params (int At, int Size)[] blank)
    {
        var copy = WithScheme(database, scheme);
        foreach (var (at, size) in blank) copy.AsSpan(at, size).Clear();
        return SHA1.HashData(copy);
    }
}

/// <summary>Locations.itdb.cbk, the "checksum book" that signs the file saying where the songs are.</summary>
public static class LocationsBook
{
    private const int Block = 1024;

    private static (byte[] Final, byte[] Blocks) Parts(byte[] locations)
    {
        var blocks = new List<byte>();
        for (var at = 0; at < locations.Length; at += Block) blocks.AddRange(SHA1.HashData(locations.AsSpan(at, Math.Min(Block, locations.Length - at))));
        byte[] all = [.. blocks];
        return (SHA1.HashData(all), all);
    }

    public static byte[] Build(byte[] locations, ReadOnlySpan<byte> guid, Hash72Material? material)
    {
        var (final, blocks) = Parts(locations);
        return [.. material is not null ? Hash72.Envelope(final, material) : HashAb.Envelope(final, guid), .. final, .. blocks];
    }

    private static ReadOnlySpan<byte> Envelope(byte[] locations, byte[] book, int size, out byte[] final)
    {
        (final, var blocks) = Parts(locations);
        return book.Length == size + final.Length + blocks.Length && book.AsSpan(size).SequenceEqual((byte[])[.. final, .. blocks]) ? book.AsSpan(0, size) : default;
    }

    /// <summary>What a nano's (5th generation) book was signed with, or null when it doesn't match its file.</summary>
    public static Hash72Material? Recover(byte[] locations, byte[] book)
    {
        var envelope = Envelope(locations, book, Hash72.SignatureSize, out var final);
        return envelope.Length == 0 ? null : Hash72.Recover(final, envelope);
    }

    public static bool Verify(byte[] locations, byte[] book, ReadOnlySpan<byte> guid, Hash72Material? material)
    {
        if (material is not null) return Build(locations, guid, material).AsSpan().SequenceEqual(book);
        var envelope = Envelope(locations, book, HashAb.SignatureSize, out var final);
        return envelope.Length > 0 && HashAb.Verify(final, guid, envelope);
    }
}
