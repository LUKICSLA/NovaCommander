using System.Globalization;
using System.Text;

namespace NovaCommander.Services.Arma;

/// <summary>Rapified (binarized) Real Virtuality configs - config.bin, binarized .rvmat, mission.sqm, .bisurf... - to readable text</summary>
public static class RapConfig
{
    private const int MaxDepth = 512;
    public const int MaxSize = 128 << 20;

    /// <summary>"\0raP" signature</summary>
    public static bool IsRapified(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == 0 && data[1] == (byte)'r' && data[2] == (byte)'a' && data[3] == (byte)'P';

    public static string ToText(byte[] data)
    {
        if (!IsRapified(data)) throw new InvalidDataException("Not a binarized config (raP)");
        var r = new Reader(data);
        var sb = new StringBuilder(data.Length * 2);
        try
        {
            r.Pos = 12;
            uint enumOffset = r.U32();
            if (enumOffset > 16 && enumOffset < data.Length) WriteEnums(r, enumOffset, sb);
            r.Pos = 16;
            r.Asciiz(); // root has no parent
            WriteBody(r, r.CInt(), sb, 0, new HashSet<uint>());
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("The binarized config is damaged");
        }
        return sb.ToString();
    }

    private static void WriteEnums(Reader r, uint offset, StringBuilder sb)
    {
        r.Pos = (int)offset;
        uint count = r.U32();
        if (count == 0 || count > 100_000) return;
        sb.Append("enum\n{\n");
        for (uint i = 0; i < count; i++)
        {
            string name = r.Asciiz();
            sb.Append('\t').Append(name).Append(" = ").Append(r.I32().ToString(CultureInfo.InvariantCulture)).Append(i + 1 < count ? ",\n" : "\n");
        }
        sb.Append("};\n");
    }

    private static void Indent(StringBuilder sb, int depth) => sb.Append('\t', depth);

    private static void WriteBody(Reader r, int count, StringBuilder sb, int depth, HashSet<uint> seen)
    {
        if (depth > MaxDepth) throw new InvalidDataException("The binarized config is damaged (nesting)");
        for (int i = 0; i < count; i++)
        {
            byte type = r.U8();
            switch (type)
            {
                case 0: // class
                {
                    string name = r.Asciiz();
                    uint offset = r.U32();
                    if (!seen.Add(offset)) throw new InvalidDataException("The binarized config is damaged (loop)");
                    int back = r.Pos;
                    r.Pos = (int)offset;
                    string parent = r.Asciiz();
                    int n = r.CInt();
                    Indent(sb, depth);
                    sb.Append("class ").Append(name);
                    if (parent.Length > 0) sb.Append(": ").Append(parent);
                    if (n == 0) sb.Append(" {};\n");
                    else
                    {
                        sb.Append('\n'); Indent(sb, depth); sb.Append("{\n");
                        WriteBody(r, n, sb, depth + 1, seen);
                        Indent(sb, depth); sb.Append("};\n");
                    }
                    r.Pos = back;
                    break;
                }
                case 1: // value
                {
                    byte sub = r.U8();
                    string name = r.Asciiz();
                    Indent(sb, depth);
                    sb.Append(name).Append(" = ");
                    AppendScalar(r, sub, sb);
                    sb.Append(";\n");
                    break;
                }
                case 2: // array
                case 5: // array +=
                {
                    if (type == 5) r.U32(); // flags
                    string name = r.Asciiz();
                    Indent(sb, depth);
                    sb.Append(name).Append(type == 5 ? "[] +=" : "[] =");
                    AppendArray(r, sb, depth, 0, true);
                    sb.Append(";\n");
                    break;
                }
                case 3: Indent(sb, depth); sb.Append("class ").Append(r.Asciiz()).Append(";\n"); break;
                case 4: Indent(sb, depth); sb.Append("delete ").Append(r.Asciiz()).Append(";\n"); break;
                default: throw new InvalidDataException($"The binarized config is damaged (entry type {type})");
            }
        }
    }

    private static void AppendScalar(Reader r, byte sub, StringBuilder sb)
    {
        switch (sub)
        {
            case 0: AppendString(sb, r.Asciiz()); break;
            case 1: sb.Append(r.F32().ToString(CultureInfo.InvariantCulture)); break;
            case 2: sb.Append(r.I32().ToString(CultureInfo.InvariantCulture)); break;
            case 4: sb.Append(r.Asciiz()); break; // expression / variable
            case 6: sb.Append(r.I64().ToString(CultureInfo.InvariantCulture)); break;
            default: throw new InvalidDataException($"The binarized config is damaged (value type {sub})");
        }
    }

    private static void AppendArray(Reader r, StringBuilder sb, int depth, int level, bool space)
    {
        if (level > MaxDepth) throw new InvalidDataException("The binarized config is damaged (nesting)");
        int n = r.CInt();
        var items = new List<string>(Math.Min(n, 4096));
        bool nested = false;
        var tmp = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            byte t = r.U8();
            tmp.Clear();
            if (t == 3) { nested = true; AppendArray(r, tmp, depth + 1, level + 1, false); }
            else AppendScalar(r, t, tmp);
            items.Add(tmp.ToString());
        }
        int total = items.Sum(s => s.Length + 2);
        if (!nested && total <= 100 || n == 0) { sb.Append(space ? " {" : "{").Append(string.Join(", ", items)).Append('}'); return; }
        // long or nested arrays: one item per line
        sb.Append("\n"); Indent(sb, depth); sb.Append("{\n");
        for (int i = 0; i < items.Count; i++)
        {
            Indent(sb, depth + 1);
            sb.Append(items[i].TrimStart('\n', '\t'));
            sb.Append(i + 1 < items.Count ? ",\n" : "\n");
        }
        Indent(sb, depth); sb.Append('}');
    }

    private static void AppendString(StringBuilder sb, string s) => sb.Append('"').Append(s.Replace("\"", "\"\"")).Append('"');

    private sealed class Reader
    {
        private readonly byte[] _d;
        public int Pos;
        public Reader(byte[] d) => _d = d;
        public byte U8() => _d[Pos++];
        public uint U32() { var v = BitConverter.ToUInt32(_d, Pos); Pos += 4; return v; }
        public int I32() { var v = BitConverter.ToInt32(_d, Pos); Pos += 4; return v; }
        public long I64() { var v = BitConverter.ToInt64(_d, Pos); Pos += 8; return v; }
        public float F32() { var v = BitConverter.ToSingle(_d, Pos); Pos += 4; return v; }

        public string Asciiz()
        {
            int end = Array.IndexOf(_d, (byte)0, Pos);
            if (end < 0) throw new InvalidDataException("The binarized config is damaged (string)");
            var s = Encoding.UTF8.GetString(_d, Pos, end - Pos);
            Pos = end + 1;
            return s;
        }

        /// <summary>7-bit variable-length integer</summary>
        public int CInt()
        {
            int v = 0, shift = 0;
            while (true)
            {
                byte b = U8();
                v |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return v >= 0 ? v : throw new InvalidDataException("The binarized config is damaged (count)");
                shift += 7;
                if (shift > 28) throw new InvalidDataException("The binarized config is damaged (count)");
            }
        }
    }
}
