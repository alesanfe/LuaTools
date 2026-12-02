using System.IO;
using System.Text;

namespace LuaTools.Domain.AppInfo;

/// <summary>
/// Reads/writes binary VDF. In appinfo v29 (<c>0x07564429</c>) every KEY is a u32 index into a shared
/// string table rather than an inline string; older versions inline them.
/// </summary>
public static class BinaryVdf
{
    /// <summary>TEST-002: table-nesting cap. Real appinfo.vdf nests ~10 deep; a crafted file can
    /// recurse the parser into a StackOverflowException — which cannot be caught and kills the
    /// process. 128 is far beyond any legitimate depth.</summary>
    private const int MaxDepth = 128;

    /// <summary>Parse one object and everything nested under it. The stream is left just past its
    /// terminator.</summary>
    public static VdfTable Read(Stream s, IReadOnlyList<string> strings, bool indexedKeys)
        => Read(s, strings, indexedKeys, 0);

    private static VdfTable Read(Stream s, IReadOnlyList<string> strings, bool indexedKeys, int depth)
    {
        var table = new VdfTable();
        while (true)
        {
            int marker = s.ReadByte();
            if (marker < 0 || marker == (int)VdfType.End || marker == (int)VdfType.EndAlt) return table;

            var type = (VdfType)marker;
            string name = indexedKeys ? strings[(int)ReadUInt32(s)] : ReadCString(s);

            object value = type switch
            {
                VdfType.Table => depth >= MaxDepth
                    ? throw new InvalidDataException("VDF nesting exceeds the safe depth cap")
                    : Read(s, strings, indexedKeys, depth + 1),
                VdfType.String => ReadCStringBytes(s),
                VdfType.Int32 or VdfType.Pointer or VdfType.Color => ReadInt32(s),
                VdfType.UInt64 => ReadUInt64(s),
                VdfType.Int64 => ReadInt64(s),
                VdfType.Float => BitConverter.ToSingle(ReadExactly(s, 4)),
                _ => throw new InvalidDataException($"Unsupported VDF value type 0x{marker:X2}"),
            };
            table.Items.Add(new VdfProperty(name, type, value));
        }
    }

    /// <summary>Serialize an object. <paramref name="intern"/> maps a key to its string-table index
    /// (v29) and is ignored when keys are inline.</summary>
    public static void Write(Stream s, VdfTable table, Func<string, uint> intern, bool indexedKeys)
    {
        foreach (var p in table.Items)
        {
            s.WriteByte((byte)p.Type);
            if (indexedKeys) WriteUInt32(s, intern(p.Name));
            else WriteCString(s, Encoding.UTF8.GetBytes(p.Name));

            switch (p.Type)
            {
                case VdfType.Table:
                    Write(s, (VdfTable)p.Value, intern, indexedKeys);
                    break;
                case VdfType.String:
                    WriteCString(s, (byte[])p.Value);
                    break;
                case VdfType.Int32 or VdfType.Pointer or VdfType.Color:
                    WriteInt32(s, (int)p.Value);
                    break;
                case VdfType.UInt64:
                    s.Write(BitConverter.GetBytes((ulong)p.Value));
                    break;
                case VdfType.Int64:
                    s.Write(BitConverter.GetBytes((long)p.Value));
                    break;
                case VdfType.Float:
                    s.Write(BitConverter.GetBytes((float)p.Value));
                    break;
                default:
                    throw new InvalidDataException($"Can't serialize VDF type {p.Type}");
            }
        }
        s.WriteByte((byte)VdfType.End);
    }

    // ── primitives ──────────────────────────────────────────────────

    public static byte[] ReadExactly(Stream s, int count)
    {
        var buffer = new byte[count];
        s.ReadExactly(buffer);
        return buffer;
    }

    public static uint ReadUInt32(Stream s) => BitConverter.ToUInt32(ReadExactly(s, 4));
    public static int ReadInt32(Stream s) => BitConverter.ToInt32(ReadExactly(s, 4));
    public static ulong ReadUInt64(Stream s) => BitConverter.ToUInt64(ReadExactly(s, 8));
    public static long ReadInt64(Stream s) => BitConverter.ToInt64(ReadExactly(s, 8));

    public static void WriteUInt32(Stream s, uint v) => s.Write(BitConverter.GetBytes(v));
    public static void WriteInt32(Stream s, int v) => s.Write(BitConverter.GetBytes(v));

    /// <summary>
    /// Read a NUL-terminated string as RAW BYTES. Not decoded: a handful of old apps (17390, 42990,
    /// 96800…) carry text that isn't valid UTF-8, and decoding with replacement turns each bad byte
    /// into U+FFFD, which re-encodes to three bytes and silently changes the blob's length.
    /// </summary>
    public static byte[] ReadCStringBytes(Stream s)
    {
        using var buffer = new MemoryStream();
        int b;
        while ((b = s.ReadByte()) > 0) buffer.WriteByte((byte)b);
        return buffer.ToArray();
    }

    public static string ReadCString(Stream s) => Encoding.UTF8.GetString(ReadCStringBytes(s));

    public static void WriteCString(Stream s, byte[] raw)
    {
        s.Write(raw);
        s.WriteByte(0);
    }
}
