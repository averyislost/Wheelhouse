// Ported from iOpenPod (src/iPodDB/iTunesDB/writer/signature.py: _hash58_key, sign_hash58, verify_hash58),
// Copyright (C) 2025-2026 John Gibbons, GPL-3.0-or-later.

using System.Security.Cryptography;

namespace Wheelhouse.IPod.ITunesDb;

/// <summary>
/// HASH58: the signature iPod classic (6G/7G) and nano 3G/4G check before accepting an iTunesDB.
/// It is an HMAC-SHA1 of the whole database (with a few root fields zeroed), keyed by a value derived
/// from the iPod's 8-byte FireWire GUID. The result goes in the root header at 0x58.
/// </summary>
public static class Hash58
{
    private const int DbIdOffset = 0x18, DbIdSize = 8;
    private const int SchemeOffset = 0x30, SchemeSize = 2;
    private const int Unk32Offset = 0x32, Unk32Size = 20;
    public const int SignatureOffset = 0x58, SignatureSize = 20;

    private static readonly byte[] SBox = BuildSBox();
    private static readonly byte[] Inverse = BuildInverse(SBox);
    private static readonly byte[] Seed = Convert.FromHexString("6723fe304533f890992107c1d012b2a10781");

    /// <summary>Return a signed copy of <paramref name="database"/> (hashing scheme set to 1, signature filled in).</summary>
    public static byte[] Sign(ReadOnlySpan<byte> database, ReadOnlySpan<byte> guid)
    {
        var key = DeriveKey(guid);
        var headerSize = CheckRoot(database);
        if (SignatureOffset + SignatureSize > headerSize)
            throw new ITunesDbFormatException("The database header is too short to hold a HASH58 signature.");

        var output = database.ToArray();
        var normalized = database.ToArray();
        normalized.AsSpan(DbIdOffset, DbIdSize).Clear();
        normalized.AsSpan(Unk32Offset, Unk32Size).Clear();
        normalized.AsSpan(SignatureOffset, SignatureSize).Clear();
        normalized[SchemeOffset] = 1; normalized[SchemeOffset + 1] = 0;
        output[SchemeOffset] = 1; output[SchemeOffset + 1] = 0;

        HMACSHA1.HashData(key, normalized).CopyTo(output.AsSpan(SignatureOffset, SignatureSize));
        return output;
    }

    /// <summary>True when the database's stored HASH58 is correct for this GUID.</summary>
    public static bool Verify(ReadOnlySpan<byte> database, ReadOnlySpan<byte> guid) =>
        CryptographicOperations.FixedTimeEquals(database, Sign(database, guid));

    /// <summary>HMAC key from the FireWire GUID (pairs of bytes → lcm → S-box/inverse bytes → SHA-1 with a fixed seed).</summary>
    public static byte[] DeriveKey(ReadOnlySpan<byte> guid)
    {
        if (guid.Length != 8) throw new ArgumentException("HASH58 needs exactly 8 FireWire GUID bytes.", nameof(guid));
        var derived = new byte[16];
        var n = 0;
        for (var i = 0; i < 8; i += 2)
        {
            int left = guid[i], right = guid[i + 1];
            var value = left != 0 && right != 0 ? Lcm(left, right) : 1;
            foreach (var part in new[] { (value >> 8) & 0xFF, value & 0xFF })
            {
                derived[n++] = SBox[part];
                derived[n++] = Inverse[part];
            }
        }
        return SHA1.HashData([.. Seed, .. derived]);
    }

    /// <summary>Parse a GUID written like "0x000A27001234ABCD" (SysInfo) into 8 bytes, in written order.</summary>
    public static byte[] ParseGuid(string text)
    {
        var hex = text.Trim().TrimEnd('\0');
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        if (hex.Length != 16) throw new FormatException($"A FireWire GUID has 16 hex digits; got '{text}'.");
        return Convert.FromHexString(hex);
    }

    private static int CheckRoot(ReadOnlySpan<byte> d)
    {
        if (d.Length < 12 || d[0] != (byte)'m' || d[1] != (byte)'h' || d[2] != (byte)'b' || d[3] != (byte)'d')
            throw new ITunesDbFormatException("HASH58 needs an iTunesDB root (mhbd).");
        var headerSize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
        if (headerSize > d.Length) throw new ITunesDbFormatException("The iTunesDB root header is truncated.");
        return headerSize;
    }

    private static int Lcm(int a, int b) => a / Gcd(a, b) * b;
    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    // The AES S-box, computed the same way as iOpenPod (GF(2^8) inverse + affine transform).
    private static int Multiply(int left, int right)
    {
        var value = 0;
        for (var i = 0; i < 8; i++)
        {
            if ((right & 1) != 0) value ^= left;
            left = ((left << 1) ^ ((left & 0x80) != 0 ? 0x11B : 0)) & 0xFF;
            right >>= 1;
        }
        return value;
    }

    private static byte[] BuildSBox()
    {
        var box = new byte[256];
        for (var v = 0; v < 256; v++)
        {
            var inverse = 0;
            if (v != 0)
            {
                inverse = 1;
                for (var i = 0; i < 254; i++) inverse = Multiply(inverse, v);
            }
            var result = inverse ^ 0x63;
            for (var shift = 1; shift < 5; shift++)
                result ^= ((inverse << shift) | (inverse >> (8 - shift))) & 0xFF;
            box[v] = (byte)result;
        }
        return box;
    }

    private static byte[] BuildInverse(byte[] box)
    {
        var inv = new byte[256];
        for (var i = 0; i < 256; i++) inv[box[i]] = (byte)i;
        return inv;
    }
}
