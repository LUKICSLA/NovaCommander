using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using NovaCommander.Models;

namespace NovaCommander.Services.Vfs;

/// <summary>FTP/FTPS VFS; one locked connection, reconnects once after a drop</summary>
public sealed class FtpVfs : RemoteVfsBase
{
    private readonly FtpClient _client;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public FtpVfs(ServerProfile p, Func<X509Certificate?, SslPolicyErrors, bool>? certPrompt) : base(p)
    {
        _client = new FtpClient(p) { CertificateValidator = certPrompt };
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try { await _client.ConnectAsync(ct).ConfigureAwait(false); }
        finally { _lock.Release(); }
    }

    private async Task<T> WithReconnect<T>(Func<Task<T>> op, CancellationToken ct)
    {
        try
        {
            if (!_client.IsConnected) await _client.ConnectAsync(ct).ConfigureAwait(false);
            return await op().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException and not FtpException || ex is SocketException || ex is ObjectDisposedException)
        {
            ct.ThrowIfCancellationRequested();
            await _client.ConnectAsync(ct).ConfigureAwait(false);
            return await op().ConfigureAwait(false);
        }
    }

    private async Task<T> Run<T>(Func<Task<T>> op, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try { return await WithReconnect(op, ct).ConfigureAwait(false); }
        finally { _lock.Release(); }
    }

    private Task Run(Func<Task> op, CancellationToken ct) => Run(async () => { await op().ConfigureAwait(false); return true; }, ct);

    public override async Task<List<FileItem>> ListAsync(string path, bool showHidden, CancellationToken ct)
    {
        var dir = Inner(path);
        var entries = await Run(() => _client.ListAsync(dir, ct), ct).ConfigureAwait(false);
        return entries
            .Where(e => showHidden || !e.Name.StartsWith('.'))
            .Select(e => FileItem.Virtual(e.Name, Combine(path, e.Name), e.IsDirectory, e.Size, e.Modified))
            .ToList();
    }

    /// <summary>Stream holds the lock until closed (one transfer per connection)</summary>
    private async Task<Stream> OpenLocked(Func<Task<Stream>> open, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var s = await WithReconnect(open, ct).ConfigureAwait(false);
            return new ReleasingStream(s, () => _lock.Release());
        }
        catch
        {
            _lock.Release();
            throw;
        }
    }

    public override Task<Stream> OpenReadAsync(string path, CancellationToken ct) => OpenLocked(() => _client.RetrAsync(Inner(path), ct), ct);
    public override Task<Stream> CreateAsync(string path, long sizeHint, CancellationToken ct) => OpenLocked(() => _client.StorAsync(Inner(path), ct), ct);

    public override async Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        var size = await Run(() => _client.SizeAsync(Inner(path), ct), ct).ConfigureAwait(false);
        if (size is not null) return true;
        var parent = GetParent(path);
        if (parent is null) return true;
        var name = GetName(path);
        var list = await ListAsync(parent, true, ct).ConfigureAwait(false);
        return list.Any(i => string.Equals(i.Name, name, StringComparison.Ordinal));
    }

    public override Task CreateDirectoryAsync(string path, CancellationToken ct) => Run(() => _client.MkdAsync(Inner(path), ct), ct);
    public override Task DeleteFileAsync(string path, CancellationToken ct) => Run(() => _client.DeleAsync(Inner(path), ct), ct);
    public override Task DeleteEmptyDirectoryAsync(string path, CancellationToken ct) => Run(() => _client.RmdAsync(Inner(path), ct), ct);
    public override Task RenameAsync(string from, string to, CancellationToken ct) => Run(() => _client.RenameAsync(Inner(from), Inner(to), ct), ct);
    public override Task SetModifiedAsync(string path, DateTime time, CancellationToken ct) => Run(() => _client.SetModifiedAsync(Inner(path), time, ct), ct);

    public override void Dispose()
    {
        _client.Dispose();
        _lock.Dispose();
    }
}

/// <summary>Stream wrapper that runs a callback once on close</summary>
public sealed class ReleasingStream : Stream
{
    private readonly Stream _inner;
    private Action? _release;

    public ReleasingStream(Stream inner, Action release) { _inner = inner; _release = release; }

    private void ReleaseOnce() => Interlocked.Exchange(ref _release, null)?.Invoke();

    /// <summary>Completes a transfer and checks the 226 reply</summary>
    public async Task CompleteAsync(CancellationToken ct)
    {
        try
        {
            if (_inner is FtpClient.FtpDataStream ds) await ds.CompleteAsync(ct).ConfigureAwait(false);
            else await _inner.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            ReleaseOnce();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try { await _inner.DisposeAsync().ConfigureAwait(false); }
        finally { ReleaseOnce(); }
        GC.SuppressFinalize(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _inner.Dispose(); } finally { ReleaseOnce(); }
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanWrite => _inner.CanWrite;
    public override bool CanSeek => _inner.CanSeek;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);
}
