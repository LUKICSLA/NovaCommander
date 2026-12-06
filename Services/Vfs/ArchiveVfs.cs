using System.Formats.Tar;
using System.IO.Compression;
using NovaCommander.Models;

namespace NovaCommander.Services.Vfs;

/// <summary>ZIP / TAR / TAR.GZ as a read-only folder; index built once on open</summary>
public sealed class ArchiveVfs : IVfs
{
    private static readonly string[] ZipExt = { ".zip", ".jar", ".nupkg", ".vsix", ".apk", ".xpi", ".whl" };
    private static readonly string[] TarExt = { ".tar", ".tgz", ".tar.gz", ".gz" };

    private sealed class Node
    {
        public required string Name;
        public required string Inner;   // a/b/c (no trailing slash)
        public bool IsDir;
        public long Length;
        public DateTime Modified;
        public ZipArchiveEntry? Zip;
    }

    private readonly Dictionary<string, List<Node>> _dirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node> _all = new(StringComparer.OrdinalIgnoreCase);
    private ZipArchive? _zip;
    private readonly bool _isTar, _isGz;

    public static bool IsSupported(string path)
    {
        var p = path.ToLowerInvariant();
        return ZipExt.Any(p.EndsWith) || TarExt.Any(p.EndsWith);
    }

    private ArchiveVfs(string path)
    {
        Root = Path.GetFullPath(path);
        var p = Root.ToLowerInvariant();
        _isGz = p.EndsWith(".gz") || p.EndsWith(".tgz");
        _isTar = p.EndsWith(".tar") || p.EndsWith(".tgz") || p.EndsWith(".tar.gz");
    }

    /// <summary>Opens an archive; force = try ZIP for any extension</summary>
    public static ArchiveVfs Open(string path, bool force = false)
    {
        var a = new ArchiveVfs(path);
        _ = force;
        if (a._isTar) a.IndexTar();
        else
        {
            a._zip = ZipFile.OpenRead(a.Root);
            a.IndexZip();
        }
        return a;
    }

    public string Root { get; }
    public string DisplayName => Path.GetFileName(Root);
    public string Glyph => "";
    public bool IsRemote => false;
    public bool CanWrite => false;

    public bool Owns(string path) =>
        path.Equals(Root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);

    private string Inner(string path) => path.Length <= Root.Length ? "" : path[(Root.Length + 1)..].Replace('\\', '/').Trim('/');
    private string Outer(string inner) => inner.Length == 0 ? Root : Root + "\\" + inner.Replace('/', '\\');

    public string? GetParent(string path)
    {
        var inner = Inner(path);
        if (inner.Length == 0) return null;
        int i = inner.LastIndexOf('/');
        return Outer(i < 0 ? "" : inner[..i]);
    }

    public string Combine(string dir, string name) => dir.TrimEnd('\\') + "\\" + name;
    public string GetName(string path) { var t = path.TrimEnd('\\'); return t[(t.LastIndexOf('\\') + 1)..]; }

    // ---------------------------------------------------------------- index
    private static string Sanitize(string name)
    {
        var parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..");
        return string.Join('/', parts);
    }

    private void Add(string rawName, bool isDir, long len, DateTime modified, ZipArchiveEntry? zip)
    {
        var inner = Sanitize(rawName);
        if (inner.Length == 0) return;
        EnsureDir(ParentOf(inner));
        if (_all.TryGetValue(inner, out var existing))
        {
            if (!isDir) { existing.Length = len; existing.Modified = modified; existing.Zip = zip; existing.IsDir = false; }
            return;
        }
        var node = new Node { Name = NameOf(inner), Inner = inner, IsDir = isDir, Length = len, Modified = modified, Zip = zip };
        _all[inner] = node;
        Children(ParentOf(inner)).Add(node);
        if (isDir) Children(inner);
    }

    private void EnsureDir(string inner)
    {
        if (inner.Length == 0 || _all.ContainsKey(inner)) return;
        EnsureDir(ParentOf(inner));
        var node = new Node { Name = NameOf(inner), Inner = inner, IsDir = true, Modified = File.GetLastWriteTime(Root) };
        _all[inner] = node;
        Children(ParentOf(inner)).Add(node);
        Children(inner);
    }

    private List<Node> Children(string inner)
    {
        if (!_dirs.TryGetValue(inner, out var l)) _dirs[inner] = l = new List<Node>();
        return l;
    }

    private static string ParentOf(string inner) { int i = inner.LastIndexOf('/'); return i < 0 ? "" : inner[..i]; }
    private static string NameOf(string inner) => inner[(inner.LastIndexOf('/') + 1)..];

    private void IndexZip()
    {
        Children("");
        foreach (var e in _zip!.Entries)
        {
            bool dir = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
            DateTime mt;
            try { mt = e.LastWriteTime.LocalDateTime; } catch { mt = DateTime.MinValue; }
            Add(e.FullName, dir, dir ? 0 : e.Length, mt, dir ? null : e);
        }
    }

    private Stream OpenTarSource()
    {
        Stream fs = new FileStream(Root, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return _isGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
    }

    private void IndexTar()
    {
        Children("");
        if (!_isTar) // standalone .gz = a single file
        {
            var name = Path.GetFileNameWithoutExtension(Root);
            Add(name, false, -1, File.GetLastWriteTime(Root), null);
            return;
        }
        using var src = OpenTarSource();
        using var r = new TarReader(src);
        TarEntry? e;
        while ((e = r.GetNextEntry()) is not null)
        {
            if (e.EntryType == TarEntryType.Directory) Add(e.Name, true, 0, e.ModificationTime.LocalDateTime, null);
            else if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile)
                Add(e.Name, false, e.Length, e.ModificationTime.LocalDateTime, null);
        }
    }

    // ---------------------------------------------------------------- IVfs
    public Task<List<FileItem>> ListAsync(string path, bool showHidden, CancellationToken ct)
    {
        var inner = Inner(path);
        if (!_dirs.TryGetValue(inner, out var nodes)) throw new DirectoryNotFoundException(path);
        return Task.FromResult(nodes.Select(n => FileItem.Virtual(n.Name, Outer(n.Inner), n.IsDir, n.Length, n.Modified)).ToList());
    }

    public Task<List<VfsEntry>> WalkAsync(string root, CancellationToken ct)
    {
        var inner = Inner(root);
        var prefix = inner.Length == 0 ? "" : inner + "/";
        var list = _all.Values
            .Where(n => prefix.Length == 0 || n.Inner.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(n => new VfsEntry(Outer(n.Inner), n.Inner[prefix.Length..], n.IsDir, Math.Max(0, n.Length), n.Modified))
            .ToList();
        return Task.FromResult(list);
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        var inner = Inner(path);
        if (!_all.TryGetValue(inner, out var node) || node.IsDir) throw new FileNotFoundException(path);
        if (node.Zip is not null) return node.Zip.Open();
        if (!_isTar) return OpenTarSource(); // .gz

        // TAR is sequential: copy the entry to a temp stream
        using var src = OpenTarSource();
        using var r = new TarReader(src);
        TarEntry? e;
        while ((e = await r.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false)) is not null)
        {
            if (!string.Equals(Sanitize(e.Name), inner, StringComparison.OrdinalIgnoreCase) || e.DataStream is null) continue;
            Stream tmp = e.Length < 64L << 20
                ? new MemoryStream((int)Math.Max(0, e.Length))
                : new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            await e.DataStream.CopyToAsync(tmp, ct).ConfigureAwait(false);
            tmp.Position = 0;
            return tmp;
        }
        throw new FileNotFoundException(path);
    }

    private static Exception ReadOnly() => new NotSupportedException("Archives are read-only. Use Pack (Alt+F5) to create one.");
    public Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct) => throw ReadOnly();
    public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(_all.ContainsKey(Inner(path)));
    public Task CreateDirectoryAsync(string path, CancellationToken ct) => throw ReadOnly();
    public Task DeleteAsync(string path, bool isDirectory, CancellationToken ct) => throw ReadOnly();
    public Task RenameAsync(string from, string to, CancellationToken ct) => throw ReadOnly();
    public Task SetModifiedAsync(string path, DateTime time, CancellationToken ct) => Task.CompletedTask;

    public void Dispose() => _zip?.Dispose();
}
