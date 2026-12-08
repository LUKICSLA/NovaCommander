using System.Text;

namespace NovaCommander.Services;

/// <summary>Text / hex loading for the viewer (no UI, so it can be tested)</summary>
public static class TextPreview
{
    public const int DefaultTextLimit = 8 * 1024 * 1024;
    public const int HexLimit = 1024 * 1024;

    static TextPreview()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    public sealed record EncodingChoice(string Name, int CodePage)
    {
        public override string ToString() => Name;
    }

    /// <summary>Code page 0 = detect automatically</summary>
    public static IReadOnlyList<EncodingChoice> Encodings { get; } = new[]
    {
        new EncodingChoice("Auto-detect", 0),
        new EncodingChoice("UTF-8", 65001),
        new EncodingChoice("UTF-16 LE", 1200),
        new EncodingChoice("UTF-16 BE", 1201),
        new EncodingChoice("Windows (ANSI) - this PC", -1),
        new EncodingChoice("Central European (1250)", 1250),
        new EncodingChoice("Cyrillic (1251)", 1251),
        new EncodingChoice("Western European (1252)", 1252),
        new EncodingChoice("DOS Central European (852)", 852),
        new EncodingChoice("DOS US (437)", 437)
    };

    public static Encoding Resolve(int codePage)
    {
        try
        {
            if (codePage == -1) return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
            return Encoding.GetEncoding(codePage);
        }
        catch { return Encoding.UTF8; }
    }

    /// <summary>True if the data looks like text (no NUL bytes, or a UTF-16 BOM)</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> probe)
    {
        if (probe.Length >= 2 && ((probe[0] == 0xFF && probe[1] == 0xFE) || (probe[0] == 0xFE && probe[1] == 0xFF))) return true;
        return probe.IndexOf((byte)0) < 0;
    }

    /// <summary>BOM, then valid UTF-8, otherwise the system ANSI code page</summary>
    public static Encoding Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) return new UTF8Encoding(true);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode;
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode;
        var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
        // a multi-byte character cut off by the read limit at the very end is fine
        for (int trim = 0; trim <= 3 && trim <= data.Length; trim++)
        {
            try { strict.GetCharCount(data[..(data.Length - trim)]); return new UTF8Encoding(false); }
            catch (DecoderFallbackException) { }
        }
        return Resolve(-1);
    }

    /// <summary>Note = what was converted for display (e.g. a binarized config)</summary>
    public sealed record TextResult(string Text, Encoding Encoding, bool Truncated, bool IsHex, string? Note = null);

    /// <summary>Reads text (or a hex dump for binary data) up to a limit</summary>
    public static TextResult Load(string path, int codePage, long limit, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        return Load(fs, codePage, limit, ct);
    }

    public static TextResult Load(Stream fs, int codePage, long limit, CancellationToken ct)
    {
        long length = fs.CanSeek ? fs.Length : -1;
        var probe = new byte[length >= 0 ? (int)Math.Min(8192, length) : 8192];
        int n = fs.ReadAtLeast(probe, probe.Length, throwOnEndOfStream: false);
        if (codePage == 0 && Arma.RapConfig.IsRapified(probe.AsSpan(0, n)) && length <= Arma.RapConfig.MaxSize)
            return LoadRapified(fs, probe, n, length, ct);
        bool text = codePage != 0 || LooksLikeText(probe.AsSpan(0, n));

        var buf = new byte[length >= 0 ? (int)Math.Min(text ? limit : HexLimit, length) : (int)(text ? limit : HexLimit)];
        Array.Copy(probe, buf, Math.Min(n, buf.Length));
        int read = Math.Min(n, buf.Length);
        while (read < buf.Length)
        {
            ct.ThrowIfCancellationRequested();
            int r = fs.Read(buf, read, buf.Length - read);
            if (r <= 0) break;
            read += r;
        }
        bool truncated = length < 0 ? fs.ReadByte() >= 0 : length > read;

        if (!text) return new TextResult(Hex(buf.AsSpan(0, read)), Encoding.ASCII, truncated, true);
        var enc = codePage == 0 ? Detect(buf.AsSpan(0, read)) : Resolve(codePage);
        int bom = enc.GetPreamble().Length;
        if (bom > 0 && !buf.AsSpan(0, Math.Min(read, bom)).SequenceEqual(enc.GetPreamble())) bom = 0;
        return new TextResult(enc.GetString(buf, bom, read - bom), enc, truncated, false);
    }

    /// <summary>Binarized Arma config (config.bin, .rvmat, mission.sqm...) as config text; hex if it can't be read</summary>
    private static TextResult LoadRapified(Stream fs, byte[] probe, int n, long length, CancellationToken ct)
    {
        var ms = new MemoryStream(length > 0 ? (int)length : 1 << 16);
        ms.Write(probe, 0, n);
        var buf = new byte[1 << 16];
        int r;
        while ((r = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            ms.Write(buf, 0, r);
            if (ms.Length > Arma.RapConfig.MaxSize) break;
        }
        var data = ms.ToArray();
        try { return new TextResult(Arma.RapConfig.ToText(data), Encoding.UTF8, false, false, "binarized config, shown as text"); }
        catch (InvalidDataException)
        {
            return new TextResult(Hex(data.AsSpan(0, Math.Min(data.Length, HexLimit))), Encoding.ASCII, data.Length > HexLimit, true);
        }
    }

    public static string Hex(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder(data.Length * 4 + 128);
        for (int off = 0; off < data.Length; off += 16)
        {
            sb.Append(off.ToString("X8")).Append("  ");
            for (int i = 0; i < 16; i++)
            {
                if (off + i < data.Length) sb.Append(data[off + i].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (int i = 0; i < 16 && off + i < data.Length; i++)
            {
                byte b = data[off + i];
                sb.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Next match from a position (wraps around); -1 if none</summary>
    public static int Find(string text, string query, int from, bool forward)
    {
        if (query.Length == 0 || text.Length == 0) return -1;
        from = Math.Clamp(from, 0, text.Length);
        if (forward)
        {
            int i = text.IndexOf(query, from, StringComparison.CurrentCultureIgnoreCase);
            return i >= 0 ? i : text.IndexOf(query, 0, StringComparison.CurrentCultureIgnoreCase);
        }
        int start = from - 1;
        int j = start >= 0 ? text.LastIndexOf(query, start, StringComparison.CurrentCultureIgnoreCase) : -1;
        return j >= 0 ? j : text.LastIndexOf(query, StringComparison.CurrentCultureIgnoreCase);
    }

    public static int CountMatches(string text, string query)
    {
        if (query.Length == 0) return 0;
        int count = 0, i = 0;
        while ((i = text.IndexOf(query, i, StringComparison.CurrentCultureIgnoreCase)) >= 0) { count++; i += query.Length; }
        return count;
    }
}
