using NovaCommander.Models;

namespace NovaCommander.Services.Vfs;

/// <summary>Local disk as VFS for transfers with archives and servers</summary>
public sealed class LocalVfs : IVfs
{
    public static readonly LocalVfs Instance = new();
    private LocalVfs() { }

    public string Root => "";
    public string DisplayName => "Local disk";
    public string Glyph => "";
    public bool IsRemote => false;
    public bool CanWrite => true;

    public bool Owns(string path) => !path.Contains("://");
    public string? GetParent(string path) => Directory.GetParent(path)?.FullName;
    public string Combine(string dir, string name) => Path.Combine(dir, name);
    public string GetName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path));

    public Task<List<FileItem>> ListAsync(string path, bool showHidden, CancellationToken ct)
        => Task.Run(() => DirectoryReader.Read(path, showHidden, ct), ct);

    public Task<List<VfsEntry>> WalkAsync(string root, CancellationToken ct) => Task.Run(() =>
    {
        int prefix = Path.TrimEndingDirectorySeparator(root).Length + 1;
        var list = new List<VfsEntry>();
        foreach (var e in DirectoryReader.Walk(root))
        {
            ct.ThrowIfCancellationRequested();
            DateTime mt;
            try { mt = File.GetLastWriteTime(e.FullPath); } catch { mt = DateTime.Now; }
            list.Add(new VfsEntry(e.FullPath, e.FullPath[prefix..].Replace('\\', '/'), e.IsDirectory, e.Length, mt));
        }
        return list;
    }, ct);

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
        Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan));

    public Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct) =>
        Task.FromResult<Stream>(new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 1,
            PreallocationSize = Math.Max(0, sizeHint) // less fragmentation
        }));

    public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(File.Exists(path) || Directory.Exists(path));
    public Task CreateDirectoryAsync(string path, CancellationToken ct) { Directory.CreateDirectory(path); return Task.CompletedTask; }

    public Task DeleteAsync(string path, bool isDirectory, CancellationToken ct)
    {
        if (isDirectory) Directory.Delete(path, true);
        else
        {
            var a = File.GetAttributes(path);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
        return Task.CompletedTask;
    }

    public Task RenameAsync(string from, string to, CancellationToken ct)
    {
        if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to, true);
        return Task.CompletedTask;
    }

    public Task SetModifiedAsync(string path, DateTime time, CancellationToken ct)
    {
        try { if (time > DateTime.MinValue) File.SetLastWriteTime(path, time); } catch { }
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
