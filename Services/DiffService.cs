using System.Text;

namespace NovaCommander.Services;

public enum DiffKind { Equal, Removed, Added }

public sealed record DiffLine(DiffKind Kind, int? Left, int? Right, string Text);

public sealed class DiffResult
{
    public List<DiffLine> Lines { get; } = new();
    public int Added { get; set; }
    public int Removed { get; set; }
    public bool Binary { get; set; }
    public string? BinaryReport { get; set; }
    public bool Truncated { get; set; }
}

/// <summary>Text files: line-based Myers diff; binary files: byte by byte</summary>
public static class DiffService
{
    private const int MaxD = 4000;

    public static async Task<DiffResult> CompareFilesAsync(string a, string b, CancellationToken ct) => await Task.Run(() =>
    {
        if (IsBinary(a) || IsBinary(b)) return CompareBinary(a, b, ct);
        var left = ReadLines(a);
        var right = ReadLines(b);
        return Diff(left, right, ct);
    }, ct).ConfigureAwait(false);

    private static string[] ReadLines(string p)
    {
        using var sr = new StreamReader(p, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var list = new List<string>();
        string? l;
        while ((l = sr.ReadLine()) is not null) list.Add(l);
        return list.ToArray();
    }

    private static bool IsBinary(string p)
    {
        using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buf = new byte[8192];
        int n = fs.Read(buf, 0, buf.Length);
        if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return false;
        return buf.AsSpan(0, n).IndexOf((byte)0) >= 0;
    }

    private static DiffResult CompareBinary(string a, string b, CancellationToken ct)
    {
        var r = new DiffResult { Binary = true };
        using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        var ba = new byte[1 << 20];
        var bb = new byte[1 << 20];
        long offset = 0, first = -1, diffs = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int na = fa.ReadAtLeast(ba, ba.Length, false), nb = fb.ReadAtLeast(bb, bb.Length, false);
            int n = Math.Min(na, nb);
            if (first < 0)
            {
                int i = ba.AsSpan(0, n).CommonPrefixLength(bb.AsSpan(0, n));
                if (i < n) first = offset + i;
            }
            if (first >= 0) for (int i = 0; i < n; i++) if (ba[i] != bb[i]) diffs++;
            offset += n;
            if (na == 0 || nb == 0 || na != nb) break;
        }
        r.BinaryReport = fa.Length != fb.Length
            ? $"The files differ in size: {Format.Number(fa.Length)} B vs {Format.Number(fb.Length)} B." +
              (first >= 0 ? $"\nFirst difference at offset 0x{first:X} ({Format.Number(first)})." : "\nThe shorter file is the beginning of the longer one.")
            : first < 0
                ? "The files are binary identical."
                : $"First difference at offset 0x{first:X} ({Format.Number(first)}).\nDifferent bytes: {Format.Number(diffs)}.";
        return r;
    }

    /// <summary>Myers O((N+M)*D) with common prefix/suffix trimming</summary>
    public static DiffResult Diff(string[] a, string[] b, CancellationToken ct = default)
    {
        var res = new DiffResult();
        int start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        int endA = a.Length, endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

        for (int i = 0; i < start; i++) res.Lines.Add(new DiffLine(DiffKind.Equal, i + 1, i + 1, a[i]));

        // lines -> numbers for fast comparison
        var ids = new Dictionary<string, int>();
        int Id(string s) { if (!ids.TryGetValue(s, out var v)) ids[s] = v = ids.Count; return v; }
        int n = endA - start, m = endB - start;
        var x = new int[n];
        var y = new int[m];
        for (int i = 0; i < n; i++) x[i] = Id(a[start + i]);
        for (int i = 0; i < m; i++) y[i] = Id(b[start + i]);

        var script = MyersScript(x, y, ct);
        if (script is null)
        {
            // too many changes -> simplified output
            res.Truncated = true;
            for (int i = 0; i < n; i++) res.Lines.Add(new DiffLine(DiffKind.Removed, start + i + 1, null, a[start + i]));
            for (int i = 0; i < m; i++) res.Lines.Add(new DiffLine(DiffKind.Added, null, start + i + 1, b[start + i]));
            res.Removed = n; res.Added = m;
        }
        else
        {
            int ia = 0, ib = 0;
            foreach (var op in script)
            {
                if (op == 0) { res.Lines.Add(new DiffLine(DiffKind.Equal, start + ia + 1, start + ib + 1, a[start + ia])); ia++; ib++; }
                else if (op < 0) { res.Lines.Add(new DiffLine(DiffKind.Removed, start + ia + 1, null, a[start + ia])); ia++; res.Removed++; }
                else { res.Lines.Add(new DiffLine(DiffKind.Added, null, start + ib + 1, b[start + ib])); ib++; res.Added++; }
            }
        }

        for (int i = 0; i < a.Length - endA; i++)
            res.Lines.Add(new DiffLine(DiffKind.Equal, endA + i + 1, endB + i + 1, a[endA + i]));
        return res;
    }

    /// <summary>Edit script: 0 = same, -1 = removed from A, +1 = added from B; null if D &gt; MaxD</summary>
    private static List<int>? MyersScript(int[] a, int[] b, CancellationToken ct)
    {
        int n = a.Length, m = b.Length, max = n + m;
        if (max == 0) return new List<int>();
        int off = max;
        var v = new int[2 * max + 2];
        var trace = new List<int[]>();

        for (int d = 0; d <= max; d++)
        {
            if (d > MaxD) return null;
            if ((d & 63) == 0) ct.ThrowIfCancellationRequested();
            // keep only k in [-d, d]
            var snap = new int[2 * d + 1];
            for (int k = -d; k <= d; k++) snap[k + d] = v[off + k];
            trace.Add(snap);

            for (int k = -d; k <= d; k += 2)
            {
                int xx = (k == -d || (k != d && v[off + k - 1] < v[off + k + 1])) ? v[off + k + 1] : v[off + k - 1] + 1;
                int yy = xx - k;
                while (xx < n && yy < m && a[xx] == b[yy]) { xx++; yy++; }
                v[off + k] = xx;
                if (xx >= n && yy >= m) return Backtrack(trace, a, b, d, n, m);
            }
        }
        return null;
    }

    private static List<int> Backtrack(List<int[]> trace, int[] a, int[] b, int dEnd, int n, int m)
    {
        var ops = new List<int>();
        int x = n, y = m;
        for (int d = dEnd; d > 0; d--)
        {
            var v = trace[d]; // state before step d, indexed by k + d
            int V(int k) => (k < -d || k > d) ? -1 : v[k + d];
            int k = x - y;
            int prevK = (k == -d || (k != d && V(k - 1) < V(k + 1))) ? k + 1 : k - 1;
            int prevX = V(prevK);
            int prevY = prevX - prevK;
            while (x > prevX && y > prevY) { ops.Add(0); x--; y--; }
            ops.Add(x == prevX ? 1 : -1);
            x = prevX; y = prevY;
        }
        while (x > 0 && y > 0) { ops.Add(0); x--; y--; }
        ops.Reverse();
        return ops;
    }
}
