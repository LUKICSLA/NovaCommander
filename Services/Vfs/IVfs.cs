using NovaCommander.Models;

namespace NovaCommander.Services.Vfs;

/// <summary>Recursive walk entry; Relative uses '/'</summary>
public sealed record VfsEntry(string Path, string Relative, bool IsDirectory, long Length, DateTime Modified);

/// <summary>Virtual file system (archive, FTP, SFTP, local for transfers); local panels use a faster direct path</summary>
public interface IVfs : IDisposable
{
    string Root { get; }
    string DisplayName { get; }
    string Glyph { get; }
    bool IsRemote { get; }
    bool CanWrite { get; }

    bool Owns(string path);
    string? GetParent(string path);
    string Combine(string dir, string name);
    string GetName(string path);

    Task<List<FileItem>> ListAsync(string path, bool showHidden, CancellationToken ct);
    Task<List<VfsEntry>> WalkAsync(string root, CancellationToken ct);
    Task<Stream> OpenReadAsync(string path, CancellationToken ct);
    Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct);
    Task<bool> ExistsAsync(string path, CancellationToken ct);
    Task CreateDirectoryAsync(string path, CancellationToken ct);
    Task DeleteAsync(string path, bool isDirectory, CancellationToken ct);
    Task RenameAsync(string from, string to, CancellationToken ct);
    Task SetModifiedAsync(string path, DateTime time, CancellationToken ct);

    /// <summary>True when writes are buffered and still have to be saved (archives)</summary>
    bool HasPendingChanges => false;
    /// <summary>Saves buffered writes; call after an operation (copy, delete, rename...) finishes</summary>
    Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
    /// <summary>Drops buffered writes (operation cancelled or failed)</summary>
    void DiscardChanges() { }
}

public static class VfsExtensions
{
    /// <summary>Joins a '/'-separated relative path to a target folder</summary>
    public static string CombineRelative(this IVfs vfs, string dir, string relative)
    {
        foreach (var part in relative.Split('/', StringSplitOptions.RemoveEmptyEntries)) dir = vfs.Combine(dir, part);
        return dir;
    }
}

/// <summary>Base for remote VFS with scheme://user@host[:port]/path</summary>
public abstract class RemoteVfsBase : IVfs
{
    protected RemoteVfsBase(ServerProfile profile)
    {
        Profile = profile;
        string scheme = profile.Protocol == ServerProtocol.Sftp ? "sftp" : "ftp";
        string port = profile.Port == profile.DefaultPort ? "" : ":" + profile.Port;
        Root = $"{scheme}://{(string.IsNullOrEmpty(profile.User) ? "anonymous" : profile.User)}@{profile.Host}{port}";
    }

    public ServerProfile Profile { get; }
    public string Root { get; }
    public string DisplayName => Profile.Name;
    public string Glyph => "";
    public bool IsRemote => true;
    public bool CanWrite => true;

    public bool Owns(string path) =>
        path.Equals(Root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Root + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Server path ("/" = root)</summary>
    protected string Inner(string path)
    {
        var s = path.Length > Root.Length ? path[Root.Length..] : "/";
        return s.Length == 0 ? "/" : s;
    }

    protected string Outer(string inner) => Root + (inner.StartsWith('/') ? inner : "/" + inner);

    public string? GetParent(string path)
    {
        var inner = Inner(path).TrimEnd('/');
        if (inner.Length == 0) return null;
        int i = inner.LastIndexOf('/');
        return Outer(i <= 0 ? "/" : inner[..i]);
    }

    public string Combine(string dir, string name) => dir.TrimEnd('/') + "/" + name;
    public string GetName(string path) { var t = path.TrimEnd('/'); return t[(t.LastIndexOf('/') + 1)..]; }

    public abstract Task<List<FileItem>> ListAsync(string path, bool showHidden, CancellationToken ct);
    public abstract Task<Stream> OpenReadAsync(string path, CancellationToken ct);
    public abstract Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct);
    public abstract Task<bool> ExistsAsync(string path, CancellationToken ct);
    public abstract Task CreateDirectoryAsync(string path, CancellationToken ct);
    public abstract Task DeleteFileAsync(string path, CancellationToken ct);
    public abstract Task DeleteEmptyDirectoryAsync(string path, CancellationToken ct);
    public abstract Task RenameAsync(string from, string to, CancellationToken ct);
    public virtual Task SetModifiedAsync(string path, DateTime time, CancellationToken ct) => Task.CompletedTask;
    public abstract void Dispose();

    public async Task<List<VfsEntry>> WalkAsync(string root, CancellationToken ct)
    {
        var result = new List<VfsEntry>();
        var queue = new Queue<(string Path, string Rel)>();
        queue.Enqueue((root, ""));
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, rel) = queue.Dequeue();
            foreach (var it in await ListAsync(dir, true, ct).ConfigureAwait(false))
            {
                if (it.IsParent) continue;
                string r = rel.Length == 0 ? it.Name : rel + "/" + it.Name;
                result.Add(new VfsEntry(it.FullPath, r, it.IsDirectory, Math.Max(0, it.Size), it.Modified));
                if (it.IsDirectory) queue.Enqueue((it.FullPath, r));
            }
        }
        return result;
    }

    public async Task DeleteAsync(string path, bool isDirectory, CancellationToken ct)
    {
        if (!isDirectory) { await DeleteFileAsync(path, ct).ConfigureAwait(false); return; }
        var entries = await WalkAsync(path, ct).ConfigureAwait(false);
        foreach (var f in entries.Where(e => !e.IsDirectory)) await DeleteFileAsync(f.Path, ct).ConfigureAwait(false);
        foreach (var d in entries.Where(e => e.IsDirectory).OrderByDescending(e => e.Relative.Length))
            await DeleteEmptyDirectoryAsync(d.Path, ct).ConfigureAwait(false);
        await DeleteEmptyDirectoryAsync(path, ct).ConfigureAwait(false);
    }
}
