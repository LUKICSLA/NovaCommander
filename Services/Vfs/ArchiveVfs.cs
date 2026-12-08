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

/// <summary>Archives as a folder: ZIP and TAR built in, 7z / RAR / bz2 / xz / lz via SharpCompress; index built once on open.
/// ZIP, PBO and 7z (with 7-Zip) are writable: changes are buffered in the index and saved by CommitAsync</summary>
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
        /// <summary>New or replaced content waiting for CommitAsync (temp file)</summary>
        public string? Pending;
        /// <summary>Folder created after opening (ZIP and 7z store it as an entry)</summary>
        public bool IsNew;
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
    /// <summary>ZIP-like extension that SharpCompress had to open (Open as archive)</summary>
    private bool _sharpFallback;
    private bool _changed;
    private string? _editDir;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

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
                        a._sharpFallback = true;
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
    /// <summary>ZIP (built in), PBO, 7z with 7-Zip installed; not password-protected archives</summary>
    public bool CanWrite => _password is null && _kind switch
    {
        Kind.Zip => !_sharpFallback,
        Kind.Pbo => !PboFile.IsEncrypted(Root),
        Kind.Sharp => Root.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) && SevenZip.Available,
        _ => false
    };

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
        var inner = Sanitize(Inner(path));
        lock (_all)
        {
            if (!_dirs.TryGetValue(inner, out var nodes)) throw new DirectoryNotFoundException(path);
            return Task.FromResult(nodes.Select(n => FileItem.Virtual(n.Name, Outer(n.Inner), n.IsDir, n.Length, n.Modified)).ToList());
        }
    }

    public Task<List<VfsEntry>> WalkAsync(string root, CancellationToken ct)
    {
        var inner = Inner(root);
        var prefix = inner.Length == 0 ? "" : inner + "/";
        lock (_all)
        {
            var list = _all.Values
                .Where(n => prefix.Length == 0 || n.Inner.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(n => new VfsEntry(Outer(n.Inner), n.Inner[prefix.Length..], n.IsDir, Math.Max(0, n.Length), n.Modified))
                .ToList();
            return Task.FromResult(list);
        }
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        var inner = Sanitize(Inner(path));
        Node? node;
        lock (_all) if (!_all.TryGetValue(inner, out node) || node.IsDir) throw new FileNotFoundException(path);
        if (node.Pending is { } pending) return new FileStream(pending, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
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

    // ---------------------------------------------------------------- writing
    // Changes go into the index right away (new content in temp files) and are saved
    // into the archive by CommitAsync - once per operation, not once per file.

    public bool HasPendingChanges => _changed;

    private void RequireWritable()
    {
        if (CanWrite) return;
        throw new NotSupportedException(
            _password is not null ? "Password-protected archives are read-only."
            : _kind == Kind.Sharp && Root.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? "Writing into 7z archives needs 7-Zip (7-zip.org)."
            : "This archive type is read-only (RAR, TAR, GZ...). Use Pack (Alt+F5) to create a ZIP or 7z.");
    }

    private string EditDir()
    {
        if (_editDir is null)
        {
            _editDir = Path.Combine(Path.GetTempPath(), "NovaCommander", "archive-edit", Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(_editDir);
        }
        return _editDir;
    }

    private void CleanEditDir()
    {
        if (_editDir is null) return;
        try { Directory.Delete(_editDir, true); } catch { }
        _editDir = null;
    }

    private string NewTempFile() => Path.Combine(EditDir(), Guid.NewGuid().ToString("N"));

    private string InnerOf(string path)
    {
        var inner = Sanitize(Inner(path));
        if (inner.Length == 0) throw new IOException("Invalid name inside the archive");
        return inner;
    }

    /// <summary>A finished temp file becomes a new or replaced file in the index</summary>
    private void SetPending(string inner, string temp, DateTime modified)
    {
        lock (_all)
        {
            long len = new FileInfo(temp).Length;
            if (_all.TryGetValue(inner, out var n))
            {
                if (n.IsDir) throw new IOException($"A folder named \"{n.Name}\" already exists");
                n.Zip = null; n.Sharp = null; n.Pbo = null; n.Inline = null;
            }
            else n = AddNode(inner, false, len, modified) ?? throw new IOException("Invalid name inside the archive");
            n.Pending = temp;
            n.Length = len;
            n.Modified = modified;
            _changed = true;
        }
    }

    /// <summary>Removes a node and everything under it from the index</summary>
    private void RemoveTree(string inner)
    {
        if (_all.TryGetValue(inner, out var node)) Children(ParentOf(inner)).Remove(node);
        var prefix = inner + "/";
        foreach (var k in _all.Keys.Where(k => k.Equals(inner, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            _all.Remove(k);
        foreach (var k in _dirs.Keys.Where(k => k.Equals(inner, StringComparison.OrdinalIgnoreCase) || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            _dirs.Remove(k);
    }

    /// <summary>Creates a folder (and missing parents) marked as new</summary>
    private void AddNewDir(string inner, DateTime modified)
    {
        var created = new List<string>();
        for (var d = inner; d.Length > 0 && !_all.ContainsKey(d); d = ParentOf(d)) created.Add(d);
        EnsureDir(inner);
        foreach (var d in created) { _all[d].IsNew = true; _all[d].Modified = modified; }
    }

    /// <summary>Write target inside the archive: a temp file that joins the index only when completed</summary>
    public sealed class PendingStream : Stream
    {
        private readonly FileStream _file;
        private Action? _onComplete;

        internal PendingStream(string path, Action onComplete)
        {
            _file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            _onComplete = onComplete;
        }

        /// <summary>Without this the write is dropped (e.g. a failed copy)</summary>
        public async Task CompleteAsync(CancellationToken ct)
        {
            await _file.FlushAsync(ct).ConfigureAwait(false);
            await _file.DisposeAsync().ConfigureAwait(false);
            Interlocked.Exchange(ref _onComplete, null)?.Invoke();
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _file.Length;
        public override long Position { get => _file.Position; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => _file.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _file.Write(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _file.WriteAsync(buffer, offset, count, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _file.WriteAsync(buffer, ct);
        public override void Flush() => _file.Flush();
        public override Task FlushAsync(CancellationToken ct) => _file.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _file.Dispose(); base.Dispose(disposing); }
        public override ValueTask DisposeAsync() => _file.DisposeAsync();
    }

    public Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct)
    {
        RequireWritable();
        var inner = InnerOf(path);
        var temp = NewTempFile();
        return Task.FromResult<Stream>(new PendingStream(temp, () => SetPending(inner, temp, DateTime.Now)));
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        lock (_all) return Task.FromResult(_all.ContainsKey(Sanitize(Inner(path))));
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        RequireWritable();
        var inner = Sanitize(Inner(path));
        if (inner.Length == 0) return Task.CompletedTask;
        lock (_all)
        {
            if (_all.TryGetValue(inner, out var n))
            {
                if (!n.IsDir) throw new IOException($"A file named \"{n.Name}\" already exists");
                return Task.CompletedTask;
            }
            AddNewDir(inner, DateTime.Now);
            _changed = true;
        }
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, bool isDirectory, CancellationToken ct)
    {
        RequireWritable();
        var inner = InnerOf(path);
        lock (_all)
        {
            if (!_all.ContainsKey(inner)) throw new FileNotFoundException(path);
            RemoveTree(inner);
            _changed = true;
        }
        return Task.CompletedTask;
    }

    public async Task RenameAsync(string from, string to, CancellationToken ct)
    {
        RequireWritable();
        var src = InnerOf(from);
        var dst = InnerOf(to);
        if (dst.Equals(src, StringComparison.Ordinal)) return;
        bool caseOnly = dst.Equals(src, StringComparison.OrdinalIgnoreCase);
        if (dst.StartsWith(src + "/", StringComparison.OrdinalIgnoreCase)) throw new IOException("A folder can't be moved into itself");

        List<Node> nodes;
        lock (_all)
        {
            if (!_all.ContainsKey(src)) throw new FileNotFoundException(from);
            if (!caseOnly && _all.ContainsKey(dst)) throw new IOException($"\"{NameOf(dst)}\" already exists");
            nodes = _all.Values.Where(n => n.Inner.Equals(src, StringComparison.OrdinalIgnoreCase)
                                        || n.Inner.StartsWith(src + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        // content that is still only in the archive is copied out first
        var moves = new List<(string Inner, bool Dir, string? Temp, DateTime Modified)>();
        foreach (var n in nodes)
        {
            string target = dst + n.Inner[src.Length..];
            if (n.IsDir) { moves.Add((target, true, null, n.Modified)); continue; }
            string temp = n.Pending ?? NewTempFile();
            if (n.Pending is null)
            {
                await using var input = await OpenReadAsync(Outer(n.Inner), ct).ConfigureAwait(false);
                await using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            }
            moves.Add((target, false, temp, n.Modified));
        }
        lock (_all)
        {
            RemoveTree(src);
            foreach (var m in moves.OrderBy(m => m.Inner.Length))
            {
                if (m.Dir) { AddNewDir(m.Inner, m.Modified); continue; }
                var node = AddNode(m.Inner, false, new FileInfo(m.Temp!).Length, m.Modified)!;
                node.Pending = m.Temp;
            }
            _changed = true;
        }
    }

    public Task SetModifiedAsync(string path, DateTime time, CancellationToken ct)
    {
        lock (_all)
            if (_all.TryGetValue(Sanitize(Inner(path)), out var n) && (n.Pending is not null || n.IsNew)) n.Modified = time;
        return Task.CompletedTask;
    }

    public void DiscardChanges()
    {
        if (!_changed) return;
        try { Reload(); } catch { }
    }

    /// <summary>Writes the buffered changes into the archive (a temp copy replaces the original only when complete)</summary>
    public async Task CommitAsync(CancellationToken ct)
    {
        if (!_changed) return;
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_changed) return;
            try
            {
                switch (_kind)
                {
                    case Kind.Zip: await Task.Run(() => CommitZip(ct), ct).ConfigureAwait(false); break;
                    case Kind.Pbo: await Task.Run(() => CommitPbo(ct), ct).ConfigureAwait(false); break;
                    case Kind.Sharp: await Commit7zAsync(ct).ConfigureAwait(false); break;
                    default: throw new NotSupportedException("This archive type is read-only");
                }
            }
            catch
            {
                try { Reload(); } catch { } // the archive on disk is unchanged (or fully written by 7-Zip)
                throw;
            }
            Reload();
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>Re-reads the archive from disk; drops buffered changes</summary>
    private void Reload()
    {
        _zip?.Dispose(); _zip = null;
        _sharp?.Dispose(); _sharp = null;
        _pbo = null;
        lock (_all) { _all.Clear(); _dirs.Clear(); }
        _changed = false;
        CleanEditDir();
        switch (_kind)
        {
            case Kind.Tar: IndexTar(); break;
            case Kind.Sharp: IndexSharp(); break;
            case Kind.Single: IndexSingle(); break;
            case Kind.Pbo: IndexPbo(); break;
            default:
                if (_sharpFallback) IndexSharp();
                else { _zip = ZipFile.OpenRead(Root); IndexZip(); }
                break;
        }
    }

    private string TempArchivePath() => Root + ".nc-tmp";

    private void CommitZip(CancellationToken ct)
    {
        string tmp = TempArchivePath();
        _zip?.Dispose(); _zip = null; // release the file
        try
        {
            File.Copy(Root, tmp, true);
            using (var z = ZipFile.Open(tmp, ZipArchiveMode.Update))
            {
                var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in z.Entries.ToList())
                {
                    bool dir = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
                    var inner = Sanitize(e.FullName);
                    if (inner.Length == 0) continue;
                    if (!_all.TryGetValue(inner, out var n) || n.Pending is not null || n.IsDir != dir) e.Delete();
                    else kept.Add(inner);
                }
                foreach (var n in _all.Values.OrderBy(n => n.Inner, StringComparer.OrdinalIgnoreCase).ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    if (n.IsDir)
                    {
                        if (n.IsNew && !kept.Contains(n.Inner)) z.CreateEntry(n.Inner + "/");
                        continue;
                    }
                    if (n.Pending is null) continue;
                    var e = z.CreateEntry(n.Inner, CompressionLevel.Optimal);
                    if (n.Modified.Year is >= 1980 and <= 2107) e.LastWriteTime = n.Modified;
                    using var input = new FileStream(n.Pending, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                    using var output = e.Open();
                    input.CopyTo(output);
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, Root, true);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    private static uint UnixTime(DateTime t) =>
        t.Year < 1971 ? 0 : (uint)Math.Clamp(new DateTimeOffset(t.ToUniversalTime(), TimeSpan.Zero).ToUnixTimeSeconds(), 0, uint.MaxValue);

    private void CommitPbo(CancellationToken ct)
    {
        var pbo = _pbo ?? throw new InvalidOperationException("The PBO is not open");
        string tmp = TempArchivePath();
        var props = pbo.Properties.ToList();
        var files = _all.Values.Where(n => !n.IsDir).ToList();

        // the synthesized $PBOPREFIX$ is the header prefix, not a file
        bool realPrefixEntry = pbo.Entries.Any(e => PboFile.IsPrefixFile(e.Name));
        var prefixNode = realPrefixEntry ? null : files.FirstOrDefault(n => n.Inner.Equals("$PBOPREFIX$", StringComparison.OrdinalIgnoreCase));
        if (prefixNode is not null)
        {
            files.Remove(prefixNode);
            if (prefixNode.Pending is not null)
            {
                var parsed = PboFile.ParsePrefixFile(File.ReadAllText(prefixNode.Pending));
                props.RemoveAll(p => parsed.Any(q => q.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase)));
                props.InsertRange(0, parsed);
            }
        }
        else if (!realPrefixEntry) props.RemoveAll(p => p.Key.Equals("prefix", StringComparison.OrdinalIgnoreCase)); // deleted

        files = files.OrderBy(n => n.Pbo is null ? 1 : 0).ThenBy(n => n.Pbo?.Offset ?? 0).ToList();
        if (files.FirstOrDefault(n => n.Length > uint.MaxValue) is { } big) throw new IOException($"{big.Inner}: files over 4 GB can't be stored in a PBO");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var w = new PboWriter(fs);
                w.WriteHeader(props, files.Select(n => new PboWriteEntry(n.Inner.Replace('/', '\\'), (uint)n.Length,
                    n.Pbo is { Timestamp: > 0 } pe && n.Pending is null ? pe.Timestamp : UnixTime(n.Modified))).ToList());
                foreach (var n in files)
                {
                    ct.ThrowIfCancellationRequested();
                    long start = w.Written;
                    using (var s = n.Pending is not null ? File.OpenRead(n.Pending)
                                 : n.Inline is not null ? new MemoryStream(n.Inline, false)
                                 : n.Pbo is not null ? pbo.OpenEntry(n.Pbo)
                                 : throw new IOException($"{n.Inner}: no content"))
                        s.CopyTo(w.Body);
                    if (w.Written - start != n.Length) throw new IOException($"{n.Inner}: unexpected size");
                }
                w.Finish();
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, Root, true);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    /// <summary>7z via 7-Zip: delete removed / replaced entries, then add new files from a staging folder</summary>
    private async Task Commit7zAsync(CancellationToken ct)
    {
        var originals = _sharp?.Entries.Where(e => e.Key is not null).Select(e => (Key: e.Key!, Dir: e.IsDirectory)).ToList() ?? new();
        List<string> deletes;
        List<Node> adds;
        lock (_all)
        {
            deletes = originals.Where(o =>
            {
                var inner = Sanitize(o.Key);
                return inner.Length > 0 && (!_all.TryGetValue(inner, out var n) || n.Pending is not null || n.IsDir != o.Dir);
            }).Select(o => o.Key).Distinct().ToList();
            adds = _all.Values.Where(n => n.Pending is not null || (n.IsDir && n.IsNew)).ToList();
        }
        _sharp?.Dispose(); _sharp = null; // release the file for 7-Zip
        string work = EditDir();

        if (deletes.Count > 0)
        {
            var list = Path.Combine(work, "delete.txt");
            await File.WriteAllLinesAsync(list, deletes, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
            var r = await SevenZip.RunAsync(new[] { "d", "-y", "-scsUTF-8", Root, "@" + list }, work, ct).ConfigureAwait(false);
            if (r.ExitCode > 1) throw new IOException($"7-Zip could not delete from the archive (code {r.ExitCode}): {r.Error}");
        }
        if (adds.Count > 0)
        {
            var stage = Path.Combine(work, "stage");
            Directory.CreateDirectory(stage);
            foreach (var n in adds)
            {
                var target = Path.Combine(stage, n.Inner.Replace('/', Path.DirectorySeparatorChar));
                if (n.IsDir) { Directory.CreateDirectory(target); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(n.Pending!, target, true);
                try { File.SetLastWriteTime(target, n.Modified); } catch { }
            }
            var r = await SevenZip.RunAsync(new[] { "a", "-y", Root, "*" }, stage, ct).ConfigureAwait(false);
            if (r.ExitCode > 1) throw new IOException($"7-Zip could not add to the archive (code {r.ExitCode}): {r.Error}");
        }
    }

    public void Dispose()
    {
        _zip?.Dispose();
        _sharp?.Dispose();
        CleanEditDir();
    }
}
