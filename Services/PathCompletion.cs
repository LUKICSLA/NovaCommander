namespace NovaCommander.Services;

/// <summary>Tab completion of paths for the path box and the command line</summary>
public static class PathCompletion
{
    /// <summary>Completions for a typed path (relative paths start at baseDir); folders end with a separator</summary>
    public static List<string> Complete(string typed, string baseDir, bool foldersOnly, int max = 300)
    {
        var result = new List<string>();
        try
        {
            char sep = Path.DirectorySeparatorChar;
            string text = typed.Replace(sep == '\\' ? '/' : '\\', sep);
            int cut = text.LastIndexOf(sep);
            string dirPart = cut >= 0 ? text[..(cut + 1)] : "";
            string prefix = cut >= 0 ? text[(cut + 1)..] : text;
            string dir = dirPart.Length == 0 ? baseDir
                : Path.IsPathRooted(dirPart) ? dirPart
                : Path.Combine(baseDir, dirPart);
            if (!Directory.Exists(dir)) return result;

            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System, MatchType = MatchType.Simple };
            var dirs = Directory.EnumerateDirectories(dir, prefix + "*", opts).Select(d => dirPart + Path.GetFileName(d) + sep);
            var files = foldersOnly ? Enumerable.Empty<string>() : Directory.EnumerateFiles(dir, prefix + "*", opts).Select(f => dirPart + Path.GetFileName(f));
            result.AddRange(dirs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(max));
            if (result.Count < max) result.AddRange(files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(max - result.Count));
        }
        catch { }
        return result;
    }

    /// <summary>Splits a command line into the part before the last argument and the argument itself (quotes allowed)</summary>
    public static (string Head, string Last) SplitLast(string line)
    {
        bool quoted = false;
        int start = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ' ' && !quoted) start = i + 1;
        }
        return (line[..start], line[start..].Trim('"'));
    }

    /// <summary>Quotes an argument that contains spaces</summary>
    public static string Quote(string arg) => arg.Contains(' ') ? "\"" + arg + "\"" : arg;
}
