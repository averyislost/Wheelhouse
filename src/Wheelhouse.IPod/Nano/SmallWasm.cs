using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Wheelhouse.IPod.Nano;

/// <summary>
/// Just enough of a WebAssembly machine to run calcHashAB (whole numbers, one memory, no imports). The program can reach only its
/// own memory in here: no files, no network, nothing of Wheelhouse's. Anything it isn't made for is refused.
/// </summary>
internal sealed class SmallWasm
{
    private const int PageSize = 65536;
    private readonly byte[] _module;
    private readonly List<(int Params, int Results)> _types = [];
    private readonly List<int> _functionTypes = [];
    private readonly List<(int Start, int End, int Locals)> _bodies = [];
    private readonly Dictionary<string, int> _exports = [];
    private readonly List<long> _globals = [];
    private readonly Dictionary<int, (int Else, int End)> _blocks = [];
    private readonly long[] _stack = new long[4096];
    private int _top;

    public byte[] Memory { get; private set; } = [];

    public SmallWasm(byte[] module)
    {
        _module = module;
        if (module.Length < 8 || !module.AsSpan(0, 8).SequenceEqual((ReadOnlySpan<byte>)[0, (byte)'a', (byte)'s', (byte)'m', 1, 0, 0, 0])) throw Unsupported("header");
        var at = 8;
        while (at < module.Length)
        {
            var section = module[at++];
            var size = U(ref at);
            var next = at + size;
            ReadSection(section, at);
            at = next;
        }
    }

    private static InvalidDataException Unsupported(string what) => new($"The signature program uses something unexpected ({what}).");

    /// <summary>Runs an exported function and gives its result (0 when it has none).</summary>
    public int Call(string name)
    {
        var function = _exports[name];
        _top = 0;
        Run(function, 0);
        return _types[_functionTypes[function]].Results > 0 ? (int)_stack[--_top] : 0;
    }

    private void ReadSection(int section, int at)
    {
        if (section is not (1 or 2 or 3 or 5 or 6 or 7 or 8 or 9 or 10 or 11)) return;      // names and other extras
        if (section is 2 or 8 or 9) throw Unsupported($"section {section}");
        var count = U(ref at);
        for (var i = 0; i < count; i++)
            switch (section)
            {
                case 1:
                    if (_module[at++] != 0x60) throw Unsupported("type");
                    var parameters = U(ref at); at += parameters;
                    var results = U(ref at); at += results;
                    _types.Add((parameters, results));
                    break;
                case 3: _functionTypes.Add(U(ref at)); break;
                case 5:
                    var limited = _module[at++] != 0;
                    Memory = new byte[U(ref at) * PageSize];
                    if (limited) U(ref at);
                    break;
                case 6: at += 2; _globals.Add(Constant(ref at)); break;
                case 7:
                    var length = U(ref at);
                    var name = Encoding.UTF8.GetString(_module, at, length);
                    at += length;
                    var kind = _module[at++];
                    var index = U(ref at);
                    if (kind == 0) _exports[name] = index;
                    break;
                case 10:
                    var size = U(ref at);
                    var end = at + size;
                    var locals = 0;
                    for (var groups = U(ref at); groups > 0; groups--) { locals += U(ref at); at++; }
                    _bodies.Add((at, end, locals));
                    FindBlocks(at, end);
                    at = end;
                    break;
                case 11:
                    if (U(ref at) != 0) throw Unsupported("data");
                    var target = (int)Constant(ref at);
                    var bytes = U(ref at);
                    _module.AsSpan(at, bytes).CopyTo(Memory.AsSpan(target));
                    at += bytes;
                    break;
            }
    }

    private long Constant(ref int at)
    {
        if (_module[at++] != 0x41) throw Unsupported("constant");
        var value = (uint)S(ref at);
        if (_module[at++] != 0x0B) throw Unsupported("constant");
        return value;
    }

    private int U(ref int at)
    {
        uint value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = _module[at++];
            value |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return (int)value;
        }
    }

    private long S(ref int at)
    {
        long value = 0;
        var shift = 0;
        while (true)
        {
            var b = _module[at++];
            value |= (long)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) != 0) continue;
            return shift < 64 && (b & 0x40) != 0 ? value | (-1L << shift) : value;
        }
    }

    /// <summary>Steps over what follows an instruction.</summary>
    private void Skip(byte op, ref int at)
    {
        switch (op)
        {
            case 0x02 or 0x03 or 0x04: at++; break;
            case 0x0C or 0x0D or 0x10 or (>= 0x20 and <= 0x24): U(ref at); break;
            case 0x0E: for (var n = U(ref at) + 1; n > 0; n--) U(ref at); break;
            case >= 0x28 and <= 0x3E: U(ref at); U(ref at); break;
            case 0x3F or 0x40: at++; break;
            case 0x41 or 0x42: S(ref at); break;
            case 0x00 or 0x01 or 0x05 or 0x0B or 0x0F or 0x1A or 0x1B: break;
            case 0xFC:
                switch (U(ref at)) { case 10: at += 2; break; case 11: at++; break; default: throw Unsupported("0xFC"); }
                break;
            case >= 0x45 and <= 0x5A or >= 0x67 and <= 0x8A or 0xA7 or 0xAC or 0xAD or >= 0xC0 and <= 0xC4: break;
            default: throw Unsupported($"instruction {op:X2}");
        }
    }

    private void FindBlocks(int at, int end)
    {
        var open = new Stack<(int Start, int Else)>();
        while (at < end)
        {
            var here = at;
            var op = _module[at++];
            if (op is 0x02 or 0x03 or 0x04)
            {
                if (_module[at] is not (0x40 or 0x7F or 0x7E)) throw Unsupported("block type");
                open.Push((here, 0));
            }
            else if (op == 0x05) open.Push((open.Pop().Start, at));
            else if (op == 0x0B && open.Count > 0) { var b = open.Pop(); _blocks[b.Start] = (b.Else, at); }
            Skip(op, ref at);
        }
    }

    private readonly record struct Label(int Target, int Keeps, int Height, bool Loop);

    private void Run(int function, int depth)
    {
        if (depth > 200) throw Unsupported("depth");
        var (parameters, results) = _types[_functionTypes[function]];
        var (at, end, more) = _bodies[function];
        var locals = new long[parameters + more];
        _top -= parameters;
        Array.Copy(_stack, _top, locals, 0, parameters);
        var labels = new List<Label> { new(end, results, _top, false) };

        long Pop() => _stack[--_top];
        void Push(long v) => _stack[_top++] = v;
        uint U32() => (uint)_stack[--_top];
        void Push32(uint v) => _stack[_top++] = v;
        int Address(int size)
        {
            U(ref at);
            var offset = (uint)U(ref at);
            var address = (ulong)U32() + offset;
            if (address + (ulong)size > (ulong)Memory.Length) throw Unsupported("memory");
            return (int)address;
        }
        void Branch(int n)
        {
            var label = labels[^(n + 1)];
            Array.Copy(_stack, _top - label.Keeps, _stack, label.Height, label.Keeps);
            _top = label.Height + label.Keeps;
            at = label.Target;
            labels.RemoveRange(labels.Count - n - (label.Loop ? 0 : 1), n + (label.Loop ? 0 : 1));
        }

        while (at < end)
        {
            var here = at;
            var op = _module[at++];
            switch (op)
            {
                case 0x00: throw Unsupported("stop");
                case 0x01: break;
                case 0x02 or 0x03 or 0x04:
                {
                    var keeps = _module[at++] == 0x40 ? 0 : 1;
                    var (otherwise, after) = _blocks[here];
                    var enter = op != 0x04 || U32() != 0;
                    if (!enter && otherwise == 0) { at = after; break; }
                    if (!enter) at = otherwise;
                    labels.Add(op == 0x03 ? new Label(at, 0, _top, true) : new Label(after, keeps, _top, false));
                    break;
                }
                case 0x05: Branch(0); break;                   // the end of an if's first half
                case 0x0B: if (labels.Count > 1) labels.RemoveAt(labels.Count - 1); break;
                case 0x0C: Branch(U(ref at)); break;
                case 0x0D: { var n = U(ref at); if (U32() != 0) Branch(n); break; }
                case 0x0E:
                {
                    var targets = new int[U(ref at) + 1];
                    for (var i = 0; i < targets.Length; i++) targets[i] = U(ref at);
                    var pick = U32();
                    Branch(targets[(int)Math.Min(pick, (uint)targets.Length - 1)]);
                    break;
                }
                case 0x0F: Branch(labels.Count - 1); break;
                case 0x10: Run(U(ref at), depth + 1); break;
                case 0x1A: _top--; break;
                case 0x1B: { var c = U32(); var b = Pop(); if (c == 0) _stack[_top - 1] = b; break; }
                case 0x20: Push(locals[U(ref at)]); break;
                case 0x21: locals[U(ref at)] = Pop(); break;
                case 0x22: locals[U(ref at)] = _stack[_top - 1]; break;
                case 0x23: Push(_globals[U(ref at)]); break;
                case 0x24: _globals[U(ref at)] = Pop(); break;
                case 0x28 or 0x35: Push(BinaryPrimitives.ReadUInt32LittleEndian(Memory.AsSpan(Address(4)))); break;
                case 0x29: Push(BinaryPrimitives.ReadInt64LittleEndian(Memory.AsSpan(Address(8)))); break;
                case 0x2C: Push32((uint)(sbyte)Memory[Address(1)]); break;
                case 0x2D or 0x31: Push(Memory[Address(1)]); break;
                case 0x2E: Push32((uint)BinaryPrimitives.ReadInt16LittleEndian(Memory.AsSpan(Address(2)))); break;
                case 0x2F or 0x33: Push(BinaryPrimitives.ReadUInt16LittleEndian(Memory.AsSpan(Address(2)))); break;
                case 0x36 or 0x3E: { var v = (uint)Pop(); BinaryPrimitives.WriteUInt32LittleEndian(Memory.AsSpan(Address(4)), v); break; }
                case 0x37: { var v = Pop(); BinaryPrimitives.WriteInt64LittleEndian(Memory.AsSpan(Address(8)), v); break; }
                case 0x3A or 0x3C: { var v = (byte)Pop(); Memory[Address(1)] = v; break; }
                case 0x3B or 0x3D: { var v = (ushort)Pop(); BinaryPrimitives.WriteUInt16LittleEndian(Memory.AsSpan(Address(2)), v); break; }
                case 0x41: Push32((uint)S(ref at)); break;
                case 0x42: Push(S(ref at)); break;
                case 0x45: Push(U32() == 0 ? 1 : 0); break;
                case >= 0x46 and <= 0x4F: { uint b = U32(), a = U32(); Push(Compare(op - 0x46, (int)a, (int)b, a, b) ? 1 : 0); break; }
                case 0x50: Push(Pop() == 0 ? 1 : 0); break;
                case >= 0x51 and <= 0x5A: { long b = Pop(), a = Pop(); Push(Compare(op - 0x51, a, b, (ulong)a, (ulong)b) ? 1 : 0); break; }
                case 0x67: Push(BitOperations.LeadingZeroCount(U32())); break;
                case 0x68: Push(BitOperations.TrailingZeroCount(U32())); break;
                case 0x69: Push(BitOperations.PopCount(U32())); break;
                case >= 0x6A and <= 0x78:
                {
                    uint b = U32(), a = U32();
                    Push32(op switch
                    {
                        0x6A => a + b, 0x6B => a - b, 0x6C => a * b, 0x6D => (uint)((int)a / (int)b), 0x6E => a / b,
                        0x6F => (uint)((int)a % (int)b), 0x70 => a % b, 0x71 => a & b, 0x72 => a | b, 0x73 => a ^ b,
                        0x74 => a << (int)b, 0x75 => (uint)((int)a >> (int)b), 0x76 => a >> (int)b,
                        0x77 => BitOperations.RotateLeft(a, (int)b), _ => BitOperations.RotateRight(a, (int)b),
                    });
                    break;
                }
                case 0x79: Push(BitOperations.LeadingZeroCount((ulong)Pop())); break;
                case 0x7A: Push(BitOperations.TrailingZeroCount((ulong)Pop())); break;
                case 0x7B: Push(BitOperations.PopCount((ulong)Pop())); break;
                case >= 0x7C and <= 0x8A:
                {
                    long b = Pop(), a = Pop();
                    Push(op switch
                    {
                        0x7C => a + b, 0x7D => a - b, 0x7E => a * b, 0x7F => a / b, 0x80 => (long)((ulong)a / (ulong)b),
                        0x81 => a % b, 0x82 => (long)((ulong)a % (ulong)b), 0x83 => a & b, 0x84 => a | b, 0x85 => a ^ b,
                        0x86 => a << (int)b, 0x87 => a >> (int)b, 0x88 => (long)((ulong)a >> (int)b),
                        0x89 => (long)BitOperations.RotateLeft((ulong)a, (int)b), _ => (long)BitOperations.RotateRight((ulong)a, (int)b),
                    });
                    break;
                }
                case 0xA7 or 0xAD: Push32((uint)Pop()); break;
                case 0xAC: Push((int)U32()); break;
                case 0xC0: Push32((uint)(sbyte)U32()); break;
                case 0xC1: Push32((uint)(short)U32()); break;
                case 0xFC when _module[at] is 10 or 11:
                {
                    var copy = _module[at++] == 10;
                    at += copy ? 2 : 1;
                    uint n = U32(), from = U32(), to = U32();
                    if (copy) Memory.AsSpan((int)from, (int)n).CopyTo(Memory.AsSpan((int)to));
                    else Memory.AsSpan((int)to, (int)n).Fill((byte)from);
                    break;
                }
                default: throw Unsupported($"instruction {op:X2}");
            }
        }
        // The results are on top; drop anything left below them.
        var height = labels[0].Height;
        if (_top != height + results)
        {
            Array.Copy(_stack, _top - results, _stack, height, results);
            _top = height + results;
        }
    }

    /// <summary>eq, ne, lt_s, lt_u, gt_s, gt_u, le_s, le_u, ge_s, ge_u: the order WebAssembly numbers them in.</summary>
    private static bool Compare(int which, long a, long b, ulong ua, ulong ub) => which switch
    {
        0 => a == b, 1 => a != b, 2 => a < b, 3 => ua < ub, 4 => a > b, 5 => ua > ub, 6 => a <= b, 7 => ua <= ub, 8 => a >= b, _ => ua >= ub,
    };
}
