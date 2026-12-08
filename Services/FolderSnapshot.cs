using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NovaCommander.Services;

/// <summary>Saved state of a folder tree (names, sizes, dates) to see later what was added, changed or removed -
/// e.g. what an installer or a game update wrote. One snapshot per folder, stored compressed in the settings folder.</summary>
public static class FolderSnapshot
{
    /// <summary>Path is relative to the snapshot root; Ticks = last write time (UTC) for files</summary>
    public sealed record Entry(string Path, bool Dir, long Size, long Ticks);
    public sealed record Snapshot(string Root, DateTime Taken, List<Entry> Entries);
    public sealed record Diff(List<Entry> Added, List<Entry> Changed, List<Entry> Removed);

    public const int MaxEntries = 5_000_000;

    public static string Folder => Path.Combine(Settings.DataFolder, "snapshots");

    private static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private static string FileFor(string root) =>
        Path.Combine(Folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Normalize(root).ToLowerInvariant())))[..16] + ".json.gz");

    public static Snapshot Take(string root, CancellationToken ct)
    {
        root = Normalize(root);
        var list = new List<Entry>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint // no loops through junctions / symlinks
        };
        foreach (var fsi in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            bool dir = (fsi.Attributes & FileAttributes.Directory) != 0;
            long size = 0, ticks = 0;
            if (!dir)
            {
                try { size = ((FileInfo)fsi).Length; ticks = fsi.LastWriteTimeUtc.Ticks; } catch { }
            }
            list.Add(new Entry(Path.GetRelativePath(root, fsi.FullName), dir, size, ticks));
            if (list.Count > MaxEntries) throw new IOException($"Too many files for a snapshot (over {MaxEntries:N0}) - pick a smaller folder.");
        }
        return new Snapshot(root, DateTime.Now, list);
    }

    public static void Save(Snapshot s)
    {
        Directory.CreateDirectory(Folder);
        var file = FileFor(s.Root);
        var tmp = file + ".tmp";
        using (var fs = File.Create(tmp))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            JsonSerializer.Serialize(gz, s);
        File.Move(tmp, file, true);
    }

    public static Snapshot? Load(string root)
    {
        var file = FileFor(root);
        if (!File.Exists(file)) return null;
        using var fs = File.OpenRead(file);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Snapshot>(gz);
    }

    /// <summary>When the snapshot of a folder was taken; null = none yet</summary>
    public static DateTime? TakenAt(string root)
    {
        var file = FileFor(root);
        return File.Exists(file) ? File.GetLastWriteTime(file) : null;
    }

    public static void Delete(string root)
    {
        try { File.Delete(FileFor(root)); } catch { }
    }

    /// <summary>Added / changed (size or date) / removed; inside a new or removed folder only the folder itself is listed</summary>
    public static Diff Compare(Snapshot before, Snapshot now)
    {
        static Dictionary<string, Entry> Map(IEnumerable<Entry> e) =>
            e.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var a = Map(before.Entries);
        var b = Map(now.Entries);

        var added = b.Values.Where(e => !a.ContainsKey(e.Path)).ToList();
        var removed = a.Values.Where(e => !b.ContainsKey(e.Path)).ToList();
        var changed = b.Values.Where(e => !e.Dir && a.TryGetValue(e.Path, out var o) && !o.Dir && (o.Size != e.Size || o.Ticks != e.Ticks))
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new Diff(TopMost(added), changed, TopMost(removed));
    }

    /// <summary>Drops entries that lie inside a folder that is itself in the list</summary>
    private static List<Entry> TopMost(List<Entry> entries)
    {
        var dirs = new HashSet<string>(entries.Where(e => e.Dir).Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        bool InsideListedDir(string p)
        {
            for (var parent = Path.GetDirectoryName(p); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (dirs.Contains(parent)) return true;
            return false;
        }
        return entries.Where(e => !InsideListedDir(e.Path)).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
