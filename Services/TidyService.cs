using System.Globalization;

namespace NovaCommander.Services;

public enum TidyMode { ByType, ByMonth, ByExtension }

/// <summary>One planned move: a file into a subfolder of its folder</summary>
public sealed record TidyMove(string Source, string Folder, string Target);

/// <summary>Sorts the loose files of a folder into subfolders (Images, Documents... or 2026-12...)</summary>
public static class TidyService
{
    public static readonly IReadOnlyDictionary<string, string[]> Categories = new Dictionary<string, string[]>
    {
        ["Images"] = new[] { "jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff", "heic", "svg", "ico", "raw", "cr2", "nef", "arw", "dng", "psd" },
        ["Videos"] = new[] { "mp4", "mkv", "avi", "mov", "wmv", "webm", "m4v", "flv", "mpg", "mpeg", "3gp" },
        ["Music"] = new[] { "mp3", "flac", "wav", "ogg", "m4a", "aac", "wma", "opus", "mid" },
        ["Documents"] = new[] { "pdf", "doc", "docx", "odt", "rtf", "txt", "md", "xls", "xlsx", "ods", "csv", "ppt", "pptx", "odp", "epub", "pages", "numbers", "key" },
        ["Archives"] = new[] { "zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz", "zst", "cab", "iso", "img" },
        ["Programs"] = new[] { "exe", "msi", "msix", "appx", "bat", "cmd", "ps1", "jar", "apk", "dmg" },
        ["Code"] = new[] { "cs", "xaml", "js", "ts", "py", "java", "c", "cpp", "h", "hpp", "go", "rs", "html", "css", "json", "xml", "yml", "yaml", "sql", "sh", "php", "rb", "kt", "swift" },
        ["Fonts"] = new[] { "ttf", "otf", "woff", "woff2" },
    };

    private static readonly Dictionary<string, string> ByExt = Categories
        .SelectMany(kv => kv.Value.Select(e => (e, kv.Key)))
        .ToDictionary(x => x.e, x => x.Key, StringComparer.OrdinalIgnoreCase);

    public const string Other = "Other";

    public static string CategoryOf(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.');
        return ByExt.TryGetValue(ext, out var c) ? c : Other;
    }

    /// <summary>Plans the moves; hidden and system files, partial downloads and shortcuts stay where they are</summary>
    public static List<TidyMove> Plan(string dir, TidyMode mode)
    {
        var moves = new List<TidyMove>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            var ext = f.Extension.TrimStart('.').ToLowerInvariant();
            if (ext is "lnk" or "url" or "ini" or "crdownload" or "part" or "partial" or "tmp" or "download") continue;
            string folder = mode switch
            {
                TidyMode.ByMonth => f.LastWriteTime.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                TidyMode.ByExtension => ext.Length > 0 ? ext.ToUpperInvariant() : "No extension",
                _ => CategoryOf(f.Name)
            };
            var targetDir = Path.Combine(dir, folder);
            if (File.Exists(targetDir)) continue; // a file has the folder's name
            var target = UniqueName(Path.Combine(targetDir, f.Name), taken);
            taken.Add(target);
            moves.Add(new TidyMove(f.FullName, folder, target));
        }
        return moves;
    }

    /// <summary>"name.ext" -> "name (2).ext" while the target exists</summary>
    public static string UniqueName(string path, ISet<string>? taken = null)
    {
        bool Used(string p) => File.Exists(p) || Directory.Exists(p) || (taken?.Contains(p) ?? false);
        if (!Used(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!Used(p)) return p;
        }
    }

    /// <summary>Runs the moves; returns the ones done (for undo) and the first error</summary>
    public static (List<TidyMove> Done, string? Error) Apply(IEnumerable<TidyMove> moves)
    {
        var done = new List<TidyMove>();
        string? error = null;
        foreach (var m in moves)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(m.Target)!);
                File.Move(m.Source, m.Target);
                done.Add(m);
            }
            catch (Exception ex) { error ??= $"{Path.GetFileName(m.Source)}: {ex.Message}"; }
        }
        return (done, error);
    }

    /// <summary>Moves files back and removes folders left empty</summary>
    public static string? Undo(IEnumerable<TidyMove> done)
    {
        string? error = null;
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in done.Reverse())
        {
            try
            {
                if (File.Exists(m.Source)) { error ??= $"{Path.GetFileName(m.Source)} already exists"; continue; }
                File.Move(m.Target, m.Source);
                dirs.Add(Path.GetDirectoryName(m.Target)!);
            }
            catch (Exception ex) { error ??= $"{Path.GetFileName(m.Target)}: {ex.Message}"; }
        }
        foreach (var d in dirs)
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        return error;
    }
}
