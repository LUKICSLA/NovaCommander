using NovaCommander.Models;
using Renci.SshNet;

namespace NovaCommander.Services.Vfs;

/// <summary>SFTP via SSH.NET; password or key, trust-on-first-use host key</summary>
public sealed class SftpVfs : RemoteVfsBase
{
    private readonly SftpClient _client;

    public SftpVfs(ServerProfile p, Func<string, bool> hostKeyPrompt) : base(p)
    {
        if (!string.IsNullOrWhiteSpace(p.KeyFile))
        {
            var key = string.IsNullOrEmpty(p.Password) ? new PrivateKeyFile(p.KeyFile) : new PrivateKeyFile(p.KeyFile, p.Password);
            _client = new SftpClient(p.Host, p.Port, p.User, key);
        }
        else _client = new SftpClient(p.Host, p.Port, p.User, p.Password);

        _client.HostKeyReceived += (_, e) =>
        {
            string fp = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = fp == p.TrustedFingerprint || hostKeyPrompt(fp);
            if (e.CanTrust) p.TrustedFingerprint = fp;
        };
    }

    public Task ConnectAsync(CancellationToken ct) => Task.Run(() => _client.Connect(), ct);

    private void Ensure()
    {
        if (!_client.IsConnected) _client.Connect();
    }

    public override Task<List<FileItem>> ListAsync(string path, bool showHidden, CancellationToken ct) => Task.Run(() =>
    {
        Ensure();
        var list = new List<FileItem>();
        foreach (var f in _client.ListDirectory(Inner(path)))
        {
            ct.ThrowIfCancellationRequested();
            if (f.Name is "." or "..") continue;
            if (!showHidden && f.Name.StartsWith('.')) continue;
            bool dir = f.IsDirectory || (f.IsSymbolicLink && SafeIsDir(f.FullName));
            list.Add(FileItem.Virtual(f.Name, Combine(path, f.Name), dir, dir ? -1 : f.Length, f.LastWriteTime));
        }
        return list;
    }, ct);

    private bool SafeIsDir(string p)
    {
        try { return _client.Get(p).IsDirectory; } catch { return false; }
    }

    public override Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
        Task.Run<Stream>(() => { Ensure(); return _client.OpenRead(Inner(path)); }, ct);

    public override Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct) =>
        Task.Run<Stream>(() => { Ensure(); return _client.Create(Inner(path)); }, ct);

    public override Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.Run(() => { Ensure(); return _client.Exists(Inner(path)); }, ct);

    public override Task CreateDirectoryAsync(string path, CancellationToken ct) => Task.Run(() =>
    {
        Ensure();
        var inner = Inner(path);
        if (!_client.Exists(inner)) _client.CreateDirectory(inner);
    }, ct);

    public override Task DeleteFileAsync(string path, CancellationToken ct) => Task.Run(() => { Ensure(); _client.DeleteFile(Inner(path)); }, ct);
    public override Task DeleteEmptyDirectoryAsync(string path, CancellationToken ct) => Task.Run(() => { Ensure(); _client.DeleteDirectory(Inner(path)); }, ct);
    public override Task RenameAsync(string from, string to, CancellationToken ct) => Task.Run(() => { Ensure(); _client.RenameFile(Inner(from), Inner(to)); }, ct);

    public override Task SetModifiedAsync(string path, DateTime time, CancellationToken ct) => Task.Run(() =>
    {
        try { _client.SetLastWriteTime(Inner(path), time); } catch { }
    }, ct);

    public override void Dispose()
    {
        try { if (_client.IsConnected) _client.Disconnect(); } catch { }
        _client.Dispose();
    }
}
