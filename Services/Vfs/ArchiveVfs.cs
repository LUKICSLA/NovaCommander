using System.Formats.Tar;
using System.IO.Compression;
using NovaCommander.Models;
using NovaCommander.Services.Arma;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace NovaCommander.Services.Vfs;

/// <summary>The archive is encrypted and needs a (different) password</summary>
public sealed class ArchivePasswordException : Exception
{
    public ArchivePasswordException(bool wrong) : base(wrong ? "Wrong password" : "The archive is password protected") => WrongPassword = wrong;
    public bool WrongPassword { get; }
}

/// <summary>Archives as a read-only folder: ZIP and TAR built in, 7z / RAR / bz2 / xz / lz via SharpCompress; index built once on open</summary>
public sealed class ArchiveVfs : IVfs
{
    private static readonly string[] ZipExt = { ".zip", ".jar", ".nupkg", ".vsix", ".apk", ".xpi", ".whl", ".cbz" };
    private static readonly string[] TarExt = { ".tar", ".tgz", ".tar.gz", ".gz" };
    /// <summary>Random-access archives read by SharpCompress</summary>
    private static readonly string[] SharpExt = { ".7z", ".rar", ".cb7", ".cbr" };
    /// <summary>TAR compressed with bzip2 / xz / lzip (decompressed by SharpCompress)</summary>
    private static readonly string[] SharpTarExt = { ".tar.bz2", ".tbz2", ".tbz", ".tar.xz", ".txz", ".tar.lz", ".tlz" };
    /// <summary>A single compressed file</summary>
    private static readonly string[] SingleExt = { ".bz2", ".xz", ".lz" };
    /// <summary>Bohemia Interactive PBO (Arma, DayZ); EBO = encrypted, recognized only to explain it can't be opened</summary>
    private static readonly string[] PboExt = { ".pbo", ".ebo" };

    private enum Kind { Zip, Tar, Sharp, Single, Pbo }

    /// <summary>All file extensions that can be opened, for display</summary>
    public static string SupportedText => "ZIP, 7Z, RAR, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, GZ, BZ2, XZ, PBO";

    public static bool IsPbo(string path) => PboExt.Any(path.ToLowerInvariant().EndsWith);
    public static bool IsSharpArchive(string path) => SharpExt.Any(path.ToLowerInvariant().EndsWith);
    public static bool IsSharpTar(string path) => SharpTarExt.Any(path.ToLowerInvariant().EndsWith);
    public static bool IsSingleCompressed(string path) => !IsSharpTar(path) && SingleExt.Any(path.ToLowerInvariant().EndsWith);

    private sealed class Node
    {
        public required string Name;
        public required string Inner;   // a/b/c (no trailing slash)
        public bool IsDir;
        public long Length;
        public DateTime Modified;
        public ZipArchiveEntry? Zip;
        public IArchiveEntry? Sharp;
        public PboEntry? Pbo;
        /// <summary>Synthesized content (the $PBOPREFIX$ of a PBO)</summary>
        public byte[]? Inline;
    }

    private readonly Dictionary<string, List<Node>> _dirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node> _all = new(StringComparer.OrdinalIgnoreCase);
    private ZipArchive? _zip;
    private IArchive? _sharp;
    private PboFile? _pbo;
    private readonly object _sharpLock = new();
    private readonly string? _password;
    private readonly Kind _kind;
    private readonly bool _isTar, _isGz;

    public static bool IsSupported(string path)
    {
        var p = path.ToLowerInvariant();
        return ZipExt.Any(p.EndsWith) || TarExt.Any(p.EndsWith) || SharpExt.Any(p.EndsWith) || SharpTarExt.Any(p.EndsWith) || SingleExt.Any(p.EndsWith) || PboExt.Any(p.EndsWith);
    }

    private ArchiveVfs(string path, string? password)
    {
        Root = Path.GetFullPath(path);
        _password = password;
        var p = Root.ToLowerInvariant();
        _isGz = p.EndsWith(".gz") || p.EndsWith(".tgz");
        _isTar = p.EndsWith(".tar") || p.EndsWith(".tgz") || p.EndsWith(".tar.gz") || IsSharpTar(p);
        _kind = IsPbo(p) ? Kind.Pbo
              : IsSharpArchive(p) ? Kind.Sharp
              : IsSingleCompressed(p) ? Kind.Single
              : _isTar || _isGz ? Kind.Tar
              : Kind.Zip;
    }

    private ReaderOptions Options => new() { Password = _password, LeaveStreamOpen = false };

    /// <summary>Opens an archive; force = try any format for an unknown extension</summary>
    public static ArchiveVfs Open(string path, bool force = false, string? password = null)
    {
        var a = new ArchiveVfs(path, password);
        try
        {
            switch (a._kind)
            {
                case Kind.Tar: a.IndexTar(); break;
                case Kind.Sharp: a.IndexSharp(); break;
                case Kind.Single: a.IndexSingle(); break;
                case Kind.Pbo: a.IndexPbo(); break;
                default:
                    try
                    {
                        a._zip = ZipFile.OpenRead(a.Root);
                        a.IndexZip();
                    }
                    catch (InvalidDataException) when (force)
                    {
                        a._zip?.Dispose();
                        a._zip = null;
                        a.IndexSharp(); // unknown format: let SharpCompress detect it
                    }
                    break;
            }
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            a.Dispose();
            throw new ArchivePasswordException(password is not null);
        }
        catch { a.Dispose(); throw; }
        return a;
    }

    internal static bool IsPasswordError(Exception ex) =>
        ex is ArchivePasswordException or SharpCompress.Common.CryptographicException ||
        ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the archive can't be read without a password</summary>
    public static bool NeedsPassword(string path)
    {
        try { using var a = Open(path); return false; }
        catch (ArchivePasswordException) { return true; }
        catch { return false; }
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
        var node = AddNode(rawName, isDir, len, modified);
        if (node is not null && !isDir) node.Zip = zip;
    }

    private Node? AddNode(string rawName, bool isDir, long len, DateTime modified)
    {
        var inner = Sanitize(rawName);
        if (inner.Length == 0) return null;
        EnsureDir(ParentOf(inner));
        if (_all.TryGetValue(inner, out var existing))
        {
            if (!isDir) { existing.Length = len; existing.Modified = modified; existing.IsDir = false; }
            return existing;
        }
        var node = new Node { Name = NameOf(inner), Inner = inner, IsDir = isDir, Length = len, Modified = modified };
        _all[inner] = node;
        Children(ParentOf(inner)).Add(node);
        if (isDir) Children(inner);
        return node;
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
        if (!_isTar) return new GZipStream(fs, CompressionMode.Decompress); // standalone .gz
        var d = TarDecompress(fs, Root);
        return ReferenceEquals(d, fs) ? fs : new OwningStream(d, fs);
    }

    /// <summary>Disposes the decompressor and the file under it</summary>
    private sealed class OwningStream : Stream
    {
        private readonly Stream _inner, _owned;
        public OwningStream(Stream inner, Stream owned) { _inner = inner; _owned = owned; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { _inner.Dispose(); _owned.Dispose(); } base.Dispose(disposing); }
    }

    private void IndexSharp()
    {
        Children("");
        bool encrypted = false;
        try
        {
            _sharp = ArchiveFactory.Open(Root, Options);
            foreach (var e in _sharp.Entries)
            {
                if (e.Key is null) continue;
                encrypted |= e.IsEncrypted;
                var mt = e.LastModifiedTime ?? File.GetLastWriteTime(Root);
                var node = AddNode(e.Key, e.IsDirectory, e.IsDirectory ? 0 : e.Size, mt);
                if (node is not null && !e.IsDirectory) node.Sharp = e;
            }
        }
        catch (Exception ex) when (ex is not ArchivePasswordException && (IsPasswordError(ex) || _password is not null))
        {
            // encrypted file names: a wrong password shows up as garbage data
            throw new ArchivePasswordException(_password is not null);
        }
        if (encrypted && _password is null) throw new ArchivePasswordException(false);
        if (encrypted)
        {
            // check the password on the first file instead of failing later
            var first = _sharp!.Entries.FirstOrDefault(e => !e.IsDirectory && e.IsEncrypted && e.Size > 0);
            if (first is not null)
                try { using var s = first.OpenEntryStream(); s.ReadByte(); }
                catch { throw new ArchivePasswordException(true); }
        }
    }

    private Stream OpenFile() => new FileStream(Root, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);

    /// <summary>Decompressor for TAR files by extension (.tar = none)</summary>
    public static Stream TarDecompress(Stream fs, string path)
    {
        var p = path.ToLowerInvariant();
        if (p.EndsWith(".gz") || p.EndsWith(".tgz")) return new GZipStream(fs, CompressionMode.Decompress, leaveOpen: true);
        if (p.EndsWith(".bz2") || p.EndsWith(".tbz2") || p.EndsWith(".tbz"))
            return new SharpCompress.Compressors.BZip2.BZip2Stream(fs, SharpCompress.Compressors.CompressionMode.Decompress, true);
        if (p.EndsWith(".xz") || p.EndsWith(".txz")) return new SharpCompress.Compressors.Xz.XZStream(fs);
        if (p.EndsWith(".lz") || p.EndsWith(".tlz")) return new SharpCompress.Compressors.LZMA.LZipStream(fs, SharpCompress.Compressors.CompressionMode.Decompress);
        return fs;
    }

    private void IndexSingle()
    {
        Children("");
        Add(Path.GetFileNameWithoutExtension(Root), false, -1, File.GetLastWriteTime(Root), null);
    }

    private void IndexPbo()
    {
        Children("");
        _pbo = PboFile.Read(Root);
        var fallback = File.GetLastWriteTime(Root);
        foreach (var e in _pbo.Entries)
        {
            var node = AddNode(e.Name, false, e.Length, e.Timestamp == 0 ? fallback : e.Modified);
            if (node is not null) node.Pbo = e;
        }
        // the prefix lives in the PBO header: show it as $PBOPREFIX$, so files copied out can be packed again
        if (_pbo.Prefix is { Length: > 0 } prefix && !_all.ContainsKey("$PBOPREFIX$"))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(prefix);
            var node = AddNode("$PBOPREFIX$", false, bytes.Length, fallback);
            if (node is not null) node.Inline = bytes;
        }
    }

    /// <summary>Decompresses a single .bz2 / .xz / .lz file</summary>
    public static Stream OpenSingle(Stream fs, string path)
    {
        var p = path.ToLowerInvariant();
        if (p.EndsWith(".bz2")) return new SharpCompress.Compressors.BZip2.BZip2Stream(fs, SharpCompress.Compressors.CompressionMode.Decompress, true);
        if (p.EndsWith(".xz")) return new SharpCompress.Compressors.Xz.XZStream(fs);
        return new SharpCompress.Compressors.LZMA.LZipStream(fs, SharpCompress.Compressors.CompressionMode.Decompress);
    }

    private static Stream TempStream(long size) => size >= 0 && size < 64L << 20
        ? new MemoryStream((int)Math.Max(0, size))
        : new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);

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
        if (node.Inline is { } inline) return new MemoryStream(inline, false);
        if (node.Pbo is { } pe) return await Task.Run(() => _pbo!.OpenEntry(pe), ct).ConfigureAwait(false);
        if (node.Zip is not null) return node.Zip.Open();
        if (node.Sharp is { } se)
        {
            // one entry at a time: 7z / RAR streams share the archive decoder
            return await Task.Run(() =>
            {
                lock (_sharpLock)
                {
                    var tmp = TempStream(se.Size);
                    using (var s = se.OpenEntryStream()) s.CopyTo(tmp);
                    tmp.Position = 0;
                    return tmp;
                }
            }, ct).ConfigureAwait(false);
        }
        if (_kind == Kind.Single) { var f = OpenFile(); return new OwningStream(OpenSingle(f, Root), f); }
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

    public void Dispose()
    {
        _zip?.Dispose();
        _sharp?.Dispose();
    }
}
