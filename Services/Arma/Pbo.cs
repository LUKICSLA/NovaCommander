using System.Security.Cryptography;
using System.Text;

namespace NovaCommander.Services.Arma;

/// <summary>One file in a PBO; Offset = start of its data in the PBO</summary>
public sealed record PboEntry(string Name, uint Method, uint OriginalSize, uint Timestamp, uint DataSize, long Offset)
{
    /// <summary>"Cprs", or OFP-style method 0 with a larger original size</summary>
    public bool Compressed => Method == PboFile.Cprs || (Method == 0 && OriginalSize > DataSize);
    public long Length => Compressed ? OriginalSize : DataSize;
    public DateTime Modified => Timestamp == 0 ? DateTime.MinValue : DateTimeOffset.FromUnixTimeSeconds(Timestamp).LocalDateTime;
}

/// <summary>Bohemia Interactive PBO (OFP / Arma 1-3 / DayZ): header list + raw data + SHA1</summary>
public sealed class PboFile
{
    public const uint Vers = 0x56657273, Cprs = 0x43707273, Enco = 0x456E6372;
    private const int MaxName = 1024;

    private PboFile(string path, List<PboEntry> entries, List<KeyValuePair<string, string>> props)
    {
        Path = path;
        Entries = entries;
        Properties = props;
    }

    public string Path { get; }
    public IReadOnlyList<PboEntry> Entries { get; }
    /// <summary>Header extension (prefix, product, version, ...)</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Properties { get; }
    public string? Prefix => Properties.FirstOrDefault(p => p.Key.Equals("prefix", StringComparison.OrdinalIgnoreCase)).Value;

    public static bool IsEncrypted(string path) => path.EndsWith(".ebo", StringComparison.OrdinalIgnoreCase);

    public static PboFile Read(string path)
    {
        if (IsEncrypted(path))
            throw new NotSupportedException("EBO is protected official Bohemia Interactive content (DLC / CDLC) - it can't be opened or extracted.");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
        var props = new List<KeyValuePair<string, string>>();
        var heads = new List<(string Name, uint Method, uint Orig, uint Time, uint Size)>();
        try
        {
            bool first = true;
            while (true)
            {
                string name = ReadAsciiz(br);
                uint method = br.ReadUInt32(), orig = br.ReadUInt32();
                br.ReadUInt32(); // reserved
                uint time = br.ReadUInt32(), size = br.ReadUInt32();
                if (name.Length == 0)
                {
                    if (method == Enco) throw new NotSupportedException("This PBO is protected and can't be opened.");
                    if (method == Vers && first)
                    {
                        while (true)
                        {
                            string k = ReadAsciiz(br);
                            if (k.Length == 0) break;
                            props.Add(new(k, ReadAsciiz(br)));
                        }
                        first = false;
                        continue;
                    }
                    // end of the header list; a non-empty first header means this isn't a PBO
                    if (heads.Count == 0 && props.Count == 0 && (method | orig | time | size) != 0) throw new InvalidDataException("Not a PBO file");
                    break;
                }
                first = false;
                heads.Add((name, method, orig, time, size));
                if (heads.Count > 2_000_000) throw new InvalidDataException("Not a PBO file");
            }
        }
        catch (EndOfStreamException) { throw new InvalidDataException("Not a PBO file (truncated header)"); }

        var entries = new List<PboEntry>(heads.Count);
        long offset = fs.Position;
        foreach (var h in heads)
        {
            entries.Add(new PboEntry(h.Name, h.Method, h.Orig, h.Time, h.Size, offset));
            offset += h.Size;
        }
        if (offset > fs.Length) throw new InvalidDataException("The PBO is truncated or damaged");
        return new PboFile(path, entries, props);
    }

    private static string ReadAsciiz(BinaryReader br)
    {
        Span<byte> buf = stackalloc byte[MaxName];
        int n = 0;
        while (true)
        {
            byte b = br.ReadByte();
            if (b == 0) break;
            if (n == MaxName) throw new InvalidDataException("Not a PBO file (name too long)");
            buf[n++] = b;
        }
        return Encoding.UTF8.GetString(buf[..n]);
    }

    /// <summary>Readable stream with the (decompressed) entry data</summary>
    public Stream OpenEntry(PboEntry e)
    {
        var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            fs.Position = e.Offset;
            if (!e.Compressed) return new SubStream(fs, e.DataSize);
            var packed = new byte[e.DataSize];
            fs.ReadExactly(packed);
            fs.Dispose();
            return new MemoryStream(Lzss.Decompress(packed, (int)e.OriginalSize), false);
        }
        catch { fs.Dispose(); throw; }
    }

    /// <summary>Read-only window over a file; owns the file stream</summary>
    private sealed class SubStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _start, _length;
        private long _pos;
        public SubStream(Stream inner, long length) { _inner = inner; _start = inner.Position; _length = length; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _pos; set => _pos = Math.Clamp(value, 0, _length); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n = (int)Math.Min(buffer.Length, _length - _pos);
            if (n <= 0) return 0;
            _inner.Position = _start + _pos;
            n = _inner.Read(buffer[..n]);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => _length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }

    // ------------------------------------------------------------ $PBOPREFIX$
    /// <summary>"x\tag\addons\main" or key=value lines (prefix=..., product=...)</summary>
    public static List<KeyValuePair<string, string>> ParsePrefixFile(string text)
    {
        var props = new List<KeyValuePair<string, string>>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith("//")) continue;
            int eq = line.IndexOf('=');
            if (eq > 0) props.Add(new(line[..eq].Trim(), line[(eq + 1)..].Trim()));
            else if (!props.Any(p => p.Key.Equals("prefix", StringComparison.OrdinalIgnoreCase))) props.Insert(0, new("prefix", line));
        }
        return props;
    }

    public static bool IsPrefixFile(string relative) =>
        relative.Equals("$PBOPREFIX$", StringComparison.OrdinalIgnoreCase) || relative.Equals("$PBOPREFIX$.txt", StringComparison.OrdinalIgnoreCase);
}

public sealed record PboWriteEntry(string Name, uint Size, uint Timestamp);

/// <summary>Writes an Arma 3 PBO: header, then each entry's data through Body, then Finish() (SHA1)</summary>
public sealed class PboWriter
{
    private readonly Stream _out;
    private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);

    public PboWriter(Stream output)
    {
        _out = output;
        Body = new HashingStream(this);
    }

    /// <summary>Write entry data here, in the order given to WriteHeader</summary>
    public Stream Body { get; }
    public long Written { get; private set; }

    private void Put(ReadOnlySpan<byte> data)
    {
        _out.Write(data);
        _sha.AppendData(data);
        Written += data.Length;
    }

    private void PutAsciiz(string s)
    {
        if (s.Contains('\0')) throw new ArgumentException("Invalid name: " + s);
        Put(Encoding.UTF8.GetBytes(s));
        Put(stackalloc byte[1]);
    }

    private void PutHeader(uint method, uint orig, uint time, uint size)
    {
        Span<byte> b = stackalloc byte[20];
        BitConverter.TryWriteBytes(b[0..], method);
        BitConverter.TryWriteBytes(b[4..], orig);
        BitConverter.TryWriteBytes(b[8..], 0u);
        BitConverter.TryWriteBytes(b[12..], time);
        BitConverter.TryWriteBytes(b[16..], size);
        Put(b);
    }

    public void WriteHeader(IEnumerable<KeyValuePair<string, string>> properties, IReadOnlyList<PboWriteEntry> entries)
    {
        PutAsciiz("");
        PutHeader(PboFile.Vers, 0, 0, 0);
        foreach (var p in properties)
        {
            PutAsciiz(p.Key);
            PutAsciiz(p.Value);
        }
        PutAsciiz("");
        foreach (var e in entries)
        {
            PutAsciiz(e.Name);
            PutHeader(0, 0, e.Timestamp, e.Size);
        }
        PutAsciiz("");
        PutHeader(0, 0, 0, 0);
    }

    /// <summary>0x00 + SHA1 of everything before it</summary>
    public void Finish()
    {
        _out.WriteByte(0);
        _out.Write(_sha.GetHashAndReset());
        _out.Flush();
    }

    private sealed class HashingStream : Stream
    {
        private readonly PboWriter _w;
        public HashingStream(PboWriter w) => _w = w;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _w.Written; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => _w.Put(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer) => _w.Put(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) { _w.Put(buffer.AsSpan(offset, count)); return Task.CompletedTask; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { _w.Put(buffer.Span); return ValueTask.CompletedTask; }
        public override void Flush() => _w._out.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { } // the writer owns the output
    }
}

/// <summary>BI LZSS (4 KB window, spaces before the start) used by compressed PBO entries</summary>
public static class Lzss
{
    public static byte[] Decompress(byte[] src, int outLen)
    {
        var dst = new byte[outLen];
        int s = 0, d = 0;
        try
        {
            while (d < outLen)
            {
                int flags = src[s++];
                for (int bit = 0; bit < 8 && d < outLen; bit++, flags >>= 1)
                {
                    if ((flags & 1) != 0) { dst[d++] = src[s++]; continue; }
                    int rpos = src[s] | ((src[s + 1] & 0xF0) << 4);
                    int rlen = (src[s + 1] & 0x0F) + 3;
                    s += 2;
                    int from = d - rpos;
                    for (int i = 0; i < rlen && d < outLen; i++, from++)
                        dst[d++] = from < 0 ? (byte)0x20 : dst[from];
                }
            }
        }
        catch (IndexOutOfRangeException) { throw new InvalidDataException("Damaged compressed PBO entry"); }
        return dst;
    }
}
