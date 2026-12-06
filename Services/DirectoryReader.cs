using System.IO.Enumeration;
using NovaCommander.Models;
using NovaCommander.Native;

namespace NovaCommander.Services;

/// <summary>Directory listing via FileSystemEnumerable with a 64 KB buffer, no FileInfo allocations</summary>
public static class DirectoryReader
{
    private static readonly EnumerationOptions FlatOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024
    };

    private static readonly EnumerationOptions DeepOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = true,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024
    };

    public static List<FileItem> Read(string path, bool showHidden, CancellationToken ct)
    {
        var enumerable = new FileSystemEnumerable<FileItem>(path,
            (ref FileSystemEntry e) => new FileItem(
                e.FileName.ToString(),
                e.ToFullPath(),
                e.IsDirectory,
                e.IsDirectory ? -1 : e.Length,
                e.LastWriteTimeUtc.LocalDateTime,
                e.Attributes),
            FlatOptions)
        {
            ShouldIncludePredicate = showHidden
                ? null
                : (ref FileSystemEntry e) => (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0
        };

        var list = new List<FileItem>(512);
        foreach (var item in enumerable)
        {
            ct.ThrowIfCancellationRequested();
            list.Add(item);
        }
        return list;
    }

    public readonly record struct Entry(string FullPath, bool IsDirectory, long Length, FileAttributes Attributes);

    /// <summary>Recursive walk, skips junctions and symlinked folders</summary>
    public static IEnumerable<Entry> Walk(string root)
    {
        return new FileSystemEnumerable<Entry>(root,
            (ref FileSystemEntry e) => new Entry(e.ToFullPath(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.Attributes),
            DeepOptions)
        {
            ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0
        };
    }

    /// <summary>Folder size, several folders in parallel</summary>
    public static long DirectorySize(string root, CancellationToken ct)
    {
        long total = 0;
        var e = new FileSystemEnumerable<long>(root, (ref FileSystemEntry x) => x.IsDirectory ? 0 : x.Length, DeepOptions)
        {
            ShouldRecursePredicate = (ref FileSystemEntry x) => (x.Attributes & FileAttributes.ReparsePoint) == 0
        };
        foreach (var len in e)
        {
            total += len;
            if ((total & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
        }
        ct.ThrowIfCancellationRequested();
        return total;
    }
}

public enum SortColumn { Name, Extension, Size, Date }

public sealed class FileItemComparer : IComparer<FileItem>
{
    private readonly SortColumn _col;
    private readonly int _dir;

    public FileItemComparer(SortColumn col, bool ascending)
    {
        _col = col;
        _dir = ascending ? 1 : -1;
    }

    public int Compare(FileItem? a, FileItem? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        if (a.IsParent) return -1;
        if (b.IsParent) return 1;
        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;

        int r = _col switch
        {
            SortColumn.Extension => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            SortColumn.Size => a.Size.CompareTo(b.Size),
            SortColumn.Date => a.Modified.CompareTo(b.Modified),
            _ => 0
        };
        if (r == 0) r = Win32.StrCmpLogicalW(a.Name, b.Name);
        return r * _dir;
    }
}
