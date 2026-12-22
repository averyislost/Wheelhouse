using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Wheelhouse.IPod.Nano;

/// <summary>
/// Reads Apple property lists, as text (XML) or binary: dictionaries, lists (List&lt;object&gt;), text and whole numbers (Int128, as both
/// signed and unsigned 64-bit ones occur). Anything else in one is kept as an <see cref="Other"/>.
/// </summary>
internal static class Plist
{
    /// <summary>A date, a fraction, data or yes/no: nothing Wheelhouse uses.</summary>
    public sealed record Other;
    private const int MaxDepth = 32;

    /// <summary>The list's content, or null when it can't be read.</summary>
    public static object? TryRead(byte[] data)
    {
        try { return data.AsSpan().StartsWith("bplist00"u8) ? new Binary(data).Read() : ReadXml(data); }
        catch (Exception e) when (e is XmlException or FormatException or OverflowException or ArgumentException or IndexOutOfRangeException or InvalidDataException) { return null; }
    }

    private static object ReadXml(byte[] data)
    {
        // The usual DOCTYPE is skipped, never fetched, and entities it defines aren't known.
        using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        var root = XDocument.Load(reader).Root!;
        if (root.Name.LocalName != "plist") throw new FormatException();
        return Value(root.Elements().Single(), 0);

        static object Value(XElement e, int depth)
        {
            if (depth > MaxDepth) throw new FormatException();
            switch (e.Name.LocalName)
            {
                case "string": return e.Value;
                case "integer":
                    var text = e.Value.Trim();
                    return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? (Int128)ulong.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                        : Int128.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                case "array": return e.Elements().Select(x => Value(x, depth + 1)).ToList();
                case "dict":
                    var items = e.Elements().ToList();
                    if (items.Count % 2 != 0) throw new FormatException();
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    for (var i = 0; i < items.Count; i += 2)
                        dict[items[i].Name.LocalName == "key" ? items[i].Value : throw new FormatException()] = Value(items[i + 1], depth + 1);
                    return dict;
                default: return new Other();
            }
        }
    }

    private sealed class Binary(byte[] data)
    {
        private int _offsetSize, _refSize;
        private long _count, _table;

        public object Read()
        {
            if (data.Length < 40) throw new InvalidDataException();
            _offsetSize = data[^26];
            _refSize = data[^25];
            _count = Number(data.Length - 24, 8);
            var top = Number(data.Length - 16, 8);
            _table = Number(data.Length - 8, 8);
            if (_offsetSize is < 1 or > 8 || _refSize is < 1 or > 8 || _count > data.Length || _table > data.Length) throw new InvalidDataException();
            return Object(top, 0);
        }

        private long Number(long at, int size)
        {
            ulong value = 0;
            for (var i = 0; i < size; i++) value = (value << 8) | data[checked((int)(at + i))];
            return checked((long)value);
        }

        private object Object(long index, int depth)
        {
            if (index >= _count || depth > MaxDepth) throw new InvalidDataException();
            var at = Number(_table + index * _offsetSize, _offsetSize);
            var kind = data[checked((int)at)] >> 4;
            var size = data[at++] & 15;
            if (kind == 1)
            {
                // One to four bytes are never negative, eight are signed, sixteen hold the big unsigned ones.
                var bytes = data.AsSpan((int)at, 1 << size);
                return bytes.Length switch
                {
                    8 => (Int128)BinaryPrimitives.ReadInt64BigEndian(bytes),
                    16 => BinaryPrimitives.ReadInt128BigEndian(bytes),
                    <= 4 => (Int128)Number(at, bytes.Length),
                    _ => throw new InvalidDataException(),
                };
            }
            if (kind is not (5 or 6 or 10 or 13)) return new Other();
            long length = size;
            if (size == 15)
            {
                var width = 1 << (data[at++] & 15);
                length = Number(at, width);
                at += width;
            }
            if (length > data.Length) throw new InvalidDataException();
            object Item(long n) => Object(Number(at + n * _refSize, _refSize), depth + 1);
            switch (kind)
            {
                case 5: return Encoding.ASCII.GetString(data, (int)at, (int)length);
                case 6: return Encoding.BigEndianUnicode.GetString(data, (int)at, (int)length * 2);
                case 10: return Enumerable.Range(0, (int)length).Select(i => Item(i)).ToList();
                default:
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    for (var i = 0; i < length; i++) dict[Item(i) as string ?? throw new InvalidDataException()] = Item(length + i);
                    return dict;
            }
        }
    }
}
