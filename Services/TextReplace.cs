using System.Text;
using System.Text.RegularExpressions;

namespace NovaCommander.Services;

/// <summary>Find and replace text in many files: preview first, keeps encoding and line endings, can be undone</summary>
public static class TextReplace
{
    public const long MaxFileSize = 50L * 1024 * 1024;

    public sealed record Options(string Find, string Replace, bool Regex, bool MatchCase, bool WholeWord);

    public sealed record LineChange(int Line, string Before, string After);

    public sealed record FileResult(string Path, int Count, IReadOnlyList<LineChange> Lines, string? Error = null);

    /// <summary>Files below the given paths that match the masks (e.g. "*.cs;*.txt", empty = all)</summary>
    public static List<string> CollectFiles(IEnumerable<string> paths, string masks, CancellationToken ct)
    {
        var maskList = masks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(m => m is not ("*" or "*.*")).ToArray();
        bool Match(string name) => maskList.Length == 0 || maskList.Any(m => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(m, name));
        var result = new List<string>();
        foreach (var p in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(p)) { result.Add(p); continue; }
            if (!Directory.Exists(p)) continue;
            foreach (var e in DirectoryReader.Walk(p))
            {
                ct.ThrowIfCancellationRequested();
                if (!e.IsDirectory && Match(Path.GetFileName(e.FullPath))) result.Add(e.FullPath);
            }
        }
        return result;
    }

    /// <summary>Replacement text for Regex.Replace: literal unless regex mode ($1 etc. allowed there)</summary>
    public static string ReplacementFor(Options o) => o.Regex ? o.Replace : o.Replace.Replace("$", "$$");

    public static Regex BuildRegex(Options o)
    {
        string pattern = o.Regex ? o.Find : System.Text.RegularExpressions.Regex.Escape(o.Find);
        if (o.WholeWord) pattern = $@"\b(?:{pattern})\b";
        var flags = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!o.MatchCase) flags |= RegexOptions.IgnoreCase;
        return new Regex(pattern, flags, TimeSpan.FromSeconds(5));
    }

    /// <summary>Reads a text file with its encoding; null for binary or too large files</summary>
    public static (string Text, Encoding Encoding, bool Bom)? ReadText(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length > MaxFileSize) return null;
        var bytes = File.ReadAllBytes(path);
        if (!TextPreview.LooksLikeText(bytes.AsSpan(0, Math.Min(bytes.Length, 8192)))) return null;
        var enc = TextPreview.Detect(bytes);
        var pre = enc.GetPreamble();
        bool bom = pre.Length > 0 && bytes.AsSpan().StartsWith(pre);
        return (enc.GetString(bytes, bom ? pre.Length : 0, bytes.Length - (bom ? pre.Length : 0)), enc, bom);
    }

    /// <summary>What would change in one file (does not write)</summary>
    public static FileResult Preview(string path, Regex rx, string replacement, int maxLines = 200)
    {
        try
        {
            var t = ReadText(path);
            if (t is null) return new FileResult(path, 0, Array.Empty<LineChange>());
            var text = t.Value.Text;
            var matches = rx.Matches(text);
            if (matches.Count == 0) return new FileResult(path, 0, Array.Empty<LineChange>());

            var lines = new List<LineChange>();
            var lineStarts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++) if (text[i] == '\n') lineStarts.Add(i + 1);
            int lastLine = -1;
            foreach (Match m in matches)
            {
                int line = lineStarts.BinarySearch(m.Index);
                if (line < 0) line = ~line - 1;
                if (line == lastLine) continue;
                lastLine = line;
                int start = lineStarts[line];
                int end = line + 1 < lineStarts.Count ? lineStarts[line + 1] : text.Length;
                string before = text[start..end].TrimEnd('\r', '\n');
                lines.Add(new LineChange(line + 1, before, rx.Replace(before, replacement)));
                if (lines.Count >= maxLines) break;
            }
            return new FileResult(path, matches.Count, lines);
        }
        catch (Exception ex) { return new FileResult(path, 0, Array.Empty<LineChange>(), ex.Message); }
    }

    /// <summary>Replaces in place, keeping encoding, BOM and line endings; the original is copied to the backup folder first</summary>
    public static int Apply(string path, Regex rx, string replacement, string backupFolder)
    {
        var t = ReadText(path) ?? throw new IOException("not a text file");
        var newText = rx.Replace(t.Text, replacement);
        int count = rx.Matches(t.Text).Count;
        if (count == 0 || newText == t.Text) return 0;

        Directory.CreateDirectory(backupFolder);
        File.Copy(path, BackupPath(backupFolder, path), overwrite: true);

        var body = t.Encoding.GetBytes(newText);
        var pre = t.Bom ? t.Encoding.GetPreamble() : Array.Empty<byte>();
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(pre);
            fs.Write(body);
        }
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs);
        return count;
    }

    /// <summary>Unique backup file name for a path</summary>
    public static string BackupPath(string backupFolder, string path)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12];
        return Path.Combine(backupFolder, hash + "_" + Path.GetFileName(path));
    }

    /// <summary>Puts the backed-up originals back</summary>
    public static int Restore(IEnumerable<string> paths, string backupFolder)
    {
        int n = 0;
        foreach (var p in paths)
        {
            var b = BackupPath(backupFolder, p);
            if (!File.Exists(b)) continue;
            var attrs = File.Exists(p) ? File.GetAttributes(p) : FileAttributes.Normal;
            if (File.Exists(p) && (attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(p, attrs & ~FileAttributes.ReadOnly);
            File.Copy(b, p, overwrite: true);
            n++;
        }
        return n;
    }
}
