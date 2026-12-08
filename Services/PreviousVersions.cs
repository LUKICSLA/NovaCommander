using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace NovaCommander.Services;

/// <summary>Older versions of files and folders from Windows shadow copies (System Restore points, backup tools).
/// Shadow copies are reachable as \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\ without admin rights;
/// the files keep their own permissions.</summary>
public static class PreviousVersions
{
    public sealed record Version(string Path, int Snapshot, bool IsDirectory, long Size, DateTime Modified);

    public const string Prefix = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy";

    public static bool IsShadowPath(string path) => path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string rootPathName, IntPtr volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags, IntPtr fileSystemNameBuffer, int fileSystemNameSize);

    /// <summary>Volume serial number; a shadow copy has the same one as its original volume</summary>
    private static uint? Serial(string root)
    {
        try { return GetVolumeInformationW(root, IntPtr.Zero, 0, out var s, out _, out _, IntPtr.Zero, 0) ? s : null; }
        catch { return null; }
    }

    /// <summary>Existing shadow copies: (index, root with a trailing backslash, volume serial)</summary>
    public static List<(int Index, string Root, uint Serial)> Snapshots(int max = 512)
    {
        var found = new ConcurrentBag<(int, string, uint)>();
        Parallel.For(1, max + 1, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var root = Prefix + i + "\\";
            if (Serial(root) is { } s) found.Add((i, root, s));
        });
        return found.OrderBy(f => f.Item1).ToList();
    }

    /// <summary>Versions of a file or folder on a local drive; for files only the ones that differ from each other and from the current file</summary>
    public static List<Version> Find(string path, CancellationToken ct)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (IsShadowPath(full)) throw new NotSupportedException("This already is a previous version.");
        var root = Path.GetPathRoot(full);
        if (root is null || root.Length != 3 || root[1] != ':')
            throw new NotSupportedException("Previous versions are available only on local drives (C:, D:...), not on network or virtual locations.");
        if (full.Length == 2) full += "\\";
        string rel = full.Length > 3 ? full[3..] : "";
        bool isDir = rel.Length == 0 || Directory.Exists(full);
        uint? serial = Serial(root);

        var result = new List<Version>();
        foreach (var (index, shadowRoot, shadowSerial) in Snapshots())
        {
            ct.ThrowIfCancellationRequested();
            if (serial is not null && shadowSerial != serial) continue; // a snapshot of another drive
            var p = shadowRoot + rel;
            try
            {
                if (isDir)
                {
                    var di = new DirectoryInfo(p);
                    if (di.Exists) result.Add(new Version(Path.TrimEndingDirectorySeparator(p), index, true, -1, di.LastWriteTime));
                }
                else
                {
                    var fi = new FileInfo(p);
                    if (fi.Exists) result.Add(new Version(p, index, false, fi.Length, fi.LastWriteTime));
                }
            }
            catch { } // no access to this version
        }

        if (!isDir)
        {
            var cur = new FileInfo(full);
            result = result
                .GroupBy(v => (v.Size, v.Modified)).Select(g => g.MaxBy(v => v.Snapshot)!) // same content in several snapshots -> once
                .Where(v => !(cur.Exists && v.Size == cur.Length && v.Modified == cur.LastWriteTime))
                .ToList();
        }
        return result.OrderByDescending(v => v.Snapshot).ToList();
    }
}
