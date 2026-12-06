using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace NovaCommander.Services.Vfs;

public sealed record FtpReply(int Code, string Message)
{
    public bool Success => Code is >= 100 and < 400;
}

public sealed class FtpException : IOException
{
    public FtpException(FtpReply r) : base($"FTP {r.Code}: {r.Message}") => Reply = r;
    public FtpReply Reply { get; }
}

public readonly record struct FtpListEntry(string Name, bool IsDirectory, long Size, DateTime Modified);

/// <summary>Built-in FTP/FTPS client (EPSV/PASV, MLSD/LIST, explicit/implicit TLS); not thread-safe, FtpVfs synchronizes</summary>
public sealed class FtpClient : IDisposable
{
    private readonly ServerProfile _p;
    private TcpClient? _tcp;
    private Stream? _stream;
    private StreamReader? _reader;
    private bool _tls, _protP, _mlsd, _epsvFailed;
    private readonly Encoding _enc = new UTF8Encoding(false);

    public Func<X509Certificate?, SslPolicyErrors, bool>? CertificateValidator { get; set; }

    public FtpClient(ServerProfile p) => _p = p;

    public bool IsConnected => _tcp?.Connected == true;

    // ===================================================================== connection
    public async Task ConnectAsync(CancellationToken ct)
    {
        Close();
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(_p.Host, _p.Port, ct).ConfigureAwait(false);
        _stream = _tcp.GetStream();

        if (_p.Protocol == ServerProtocol.FtpsImplicit)
        {
            _stream = await TlsAsync(_stream, ct).ConfigureAwait(false);
            _tls = true;
        }
        ResetReader();
        Expect(await ReadReplyAsync(ct).ConfigureAwait(false), 2);

        if (_p.Protocol == ServerProtocol.FtpsExplicit)
        {
            var r = await CmdAsync("AUTH TLS", ct).ConfigureAwait(false);
            if (r.Code != 234) throw new FtpException(r);
            _stream = await TlsAsync(_stream, ct).ConfigureAwait(false);
            _tls = true;
            ResetReader();
        }
        if (_tls)
        {
            await CmdAsync("PBSZ 0", ct).ConfigureAwait(false);
            _protP = (await CmdAsync("PROT P", ct).ConfigureAwait(false)).Code == 200;
        }

        string user = string.IsNullOrEmpty(_p.User) ? "anonymous" : _p.User;
        string pass = string.IsNullOrEmpty(_p.User) ? "anonymous@" : _p.Password;
        var login = await CmdAsync("USER " + user, ct).ConfigureAwait(false);
        if (login.Code == 331) login = await CmdAsync("PASS " + pass, ct).ConfigureAwait(false);
        if (login.Code is not (230 or 202)) throw new FtpException(login);

        var feat = await CmdAsync("FEAT", ct).ConfigureAwait(false);
        if (feat.Code == 211)
        {
            _mlsd = feat.Message.Contains("MLSD", StringComparison.OrdinalIgnoreCase) || feat.Message.Contains("MLST", StringComparison.OrdinalIgnoreCase);
            if (feat.Message.Contains("UTF8", StringComparison.OrdinalIgnoreCase))
                await CmdAsync("OPTS UTF8 ON", ct).ConfigureAwait(false);
        }
        Expect(await CmdAsync("TYPE I", ct).ConfigureAwait(false), 2);
    }

    private async Task<Stream> TlsAsync(Stream inner, CancellationToken ct)
    {
        var ssl = new SslStream(inner, false, ValidateCert);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = _p.Host }, ct).ConfigureAwait(false);
        return ssl;
    }

    private bool ValidateCert(object sender, X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None || _p.IgnoreCertificateErrors) return true;
        if (cert is not null && _p.TrustedFingerprint == cert.GetCertHashString()) return true;
        return CertificateValidator?.Invoke(cert, errors) ?? false;
    }

    private void ResetReader()
    {
        _reader = new StreamReader(_stream!, _enc, false, 4096, leaveOpen: true);
    }

    // ===================================================================== commands
    private async Task SendAsync(string cmd, CancellationToken ct)
    {
        var bytes = _enc.GetBytes(cmd + "\r\n");
        await _stream!.WriteAsync(bytes, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task<FtpReply> CmdAsync(string cmd, CancellationToken ct)
    {
        await SendAsync(cmd, ct).ConfigureAwait(false);
        return await ReadReplyAsync(ct).ConfigureAwait(false);
    }

    internal async Task<FtpReply> ReadReplyAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        string line = await _reader!.ReadLineAsync(ct).ConfigureAwait(false) ?? throw new IOException("The server closed the connection.");
        sb.AppendLine(line);
        if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int code))
            throw new IOException("Invalid server reply: " + line);
        if (line.Length > 3 && line[3] == '-')
        {
            string end = line[..3] + " ";
            while (true)
            {
                line = await _reader.ReadLineAsync(ct).ConfigureAwait(false) ?? throw new IOException("The server closed the connection.");
                sb.AppendLine(line);
                if (line.StartsWith(end, StringComparison.Ordinal)) break;
            }
        }
        return new FtpReply(code, sb.ToString().TrimEnd());
    }

    private static void Expect(FtpReply r, int cls)
    {
        if (r.Code / 100 != cls) throw new FtpException(r);
    }

    // ===================================================================== data connection
    private async Task<(string Host, int Port)> PassiveAsync(CancellationToken ct)
    {
        if (!_epsvFailed)
        {
            var r = await CmdAsync("EPSV", ct).ConfigureAwait(false);
            var m = Regex.Match(r.Message, @"\(\|\|\|(\d+)\|\)");
            if (r.Code == 229 && m.Success) return (_p.Host, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            _epsvFailed = true;
        }
        var pr = await CmdAsync("PASV", ct).ConfigureAwait(false);
        if (pr.Code != 227) throw new FtpException(pr);
        var pm = Regex.Match(pr.Message, @"(\d+),(\d+),(\d+),(\d+),(\d+),(\d+)");
        if (!pm.Success) throw new FtpException(pr);
        int G(int i) => int.Parse(pm.Groups[i].Value, CultureInfo.InvariantCulture);
        string ip = $"{G(1)}.{G(2)}.{G(3)}.{G(4)}";
        int port = G(5) * 256 + G(6);
        // NAT: replace an internal IP with the control connection address
        if (!IPAddress.TryParse(ip, out var addr) || IsPrivate(addr)) ip = _p.Host;
        return (ip, port);
    }

    private static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>Opens a data connection for LIST/RETR/STOR; disposing reads the final reply</summary>
    private async Task<FtpDataStream> OpenDataAsync(string command, CancellationToken ct)
    {
        var (host, port) = await PassiveAsync(ct).ConfigureAwait(false);
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);
            await SendAsync(command, ct).ConfigureAwait(false);
            var replyTask = ReadReplyAsync(ct);
            Stream data = tcp.GetStream();

            if (_protP)
            {
                var ssl = new SslStream(data, false, ValidateCert);
                var hs = ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = _p.Host }, ct);
                var first = await Task.WhenAny(hs, replyTask).ConfigureAwait(false);
                if (first == replyTask && replyTask.Result.Code >= 300)
                {
                    tcp.Dispose();
                    try { await hs.ConfigureAwait(false); } catch { }
                    throw new FtpException(replyTask.Result);
                }
                await hs.ConfigureAwait(false);
                data = ssl;
            }

            var reply = await replyTask.ConfigureAwait(false);
            if (reply.Code is not (125 or 150)) { tcp.Dispose(); throw new FtpException(reply); }
            return new FtpDataStream(this, tcp, data);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    // ===================================================================== operations
    public async Task<List<FtpListEntry>> ListAsync(string dir, CancellationToken ct)
    {
        var result = new List<FtpListEntry>();
        FtpDataStream ds;
        if (_mlsd)
        {
            try { ds = await OpenDataAsync("MLSD " + dir, ct).ConfigureAwait(false); }
            catch (FtpException ex) when (ex.Reply.Code is 500 or 501 or 502)
            {
                _mlsd = false;
                ds = await OpenListAsync(dir, ct).ConfigureAwait(false);
            }
        }
        else ds = await OpenListAsync(dir, ct).ConfigureAwait(false);

        await using (ds.ConfigureAwait(false))
        {
            using var sr = new StreamReader(ds, _enc, false, 1 << 16, leaveOpen: true);
            string? line;
            while ((line = await sr.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                var e = _mlsd ? FtpParser.ParseMlsd(line) : FtpParser.ParseList(line, DateTime.Now);
                if (e is { } v && v.Name != "." && v.Name != "..") result.Add(v);
            }
            await ds.CompleteAsync(ct).ConfigureAwait(false);
        }
        return result;
    }

    /// <summary>LIST -a with fallback to plain LIST</summary>
    private bool _listNoFlags;
    private async Task<FtpDataStream> OpenListAsync(string dir, CancellationToken ct)
    {
        if (!_listNoFlags)
        {
            try { return await OpenDataAsync("LIST -a " + dir, ct).ConfigureAwait(false); }
            catch (FtpException ex) when (ex.Reply.Code is 450 or 500 or 501 or 550) { _listNoFlags = true; }
        }
        return await OpenDataAsync("LIST " + dir, ct).ConfigureAwait(false);
    }

    public async Task<Stream> RetrAsync(string path, CancellationToken ct) => await OpenDataAsync("RETR " + path, ct).ConfigureAwait(false);
    public async Task<Stream> StorAsync(string path, CancellationToken ct) => await OpenDataAsync("STOR " + path, ct).ConfigureAwait(false);

    public async Task<long?> SizeAsync(string path, CancellationToken ct)
    {
        var r = await CmdAsync("SIZE " + path, ct).ConfigureAwait(false);
        if (r.Code == 213 && long.TryParse(r.Message[4..].Trim(), out var s)) return s;
        return null;
    }

    public async Task MkdAsync(string path, CancellationToken ct)
    {
        var r = await CmdAsync("MKD " + path, ct).ConfigureAwait(false);
        if (r.Code != 257 && r.Code != 550) throw new FtpException(r); // 550 = already exists
    }

    public async Task DeleAsync(string path, CancellationToken ct) => Expect(await CmdAsync("DELE " + path, ct).ConfigureAwait(false), 2);
    public async Task RmdAsync(string path, CancellationToken ct) => Expect(await CmdAsync("RMD " + path, ct).ConfigureAwait(false), 2);

    public async Task RenameAsync(string from, string to, CancellationToken ct)
    {
        var r = await CmdAsync("RNFR " + from, ct).ConfigureAwait(false);
        if (r.Code != 350) throw new FtpException(r);
        Expect(await CmdAsync("RNTO " + to, ct).ConfigureAwait(false), 2);
    }

    public async Task SetModifiedAsync(string path, DateTime local, CancellationToken ct)
    {
        try { await CmdAsync($"MFMT {local.ToUniversalTime():yyyyMMddHHmmss} {path}", ct).ConfigureAwait(false); } catch (FtpException) { }
    }

    private void Close()
    {
        try { _reader?.Dispose(); } catch { }
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _reader = null; _stream = null; _tcp = null;
        _tls = _protP = false;
    }

    public void Dispose()
    {
        try
        {
            if (IsConnected) SendAsync("QUIT", CancellationToken.None).Wait(1000);
        }
        catch { }
        Close();
    }

    // ===================================================================== data stream
    public sealed class FtpDataStream : Stream
    {
        private readonly FtpClient _owner;
        private readonly TcpClient _tcp;
        private readonly Stream _inner;
        private bool _completed;

        internal FtpDataStream(FtpClient owner, TcpClient tcp, Stream inner)
        {
            _owner = owner; _tcp = tcp; _inner = inner;
        }

        /// <summary>Closes the data connection and checks the 226 reply</summary>
        public async Task CompleteAsync(CancellationToken ct)
        {
            if (_completed) return;
            _completed = true;
            try { await _inner.FlushAsync(ct).ConfigureAwait(false); } catch { }
            _inner.Dispose();
            _tcp.Dispose();
            var r = await _owner.ReadReplyAsync(ct).ConfigureAwait(false);
            if (r.Code >= 400) throw new FtpException(r);
        }

        public override async ValueTask DisposeAsync()
        {
            try { await CompleteAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_completed)
            {
                try { CompleteAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanWrite => _inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Listing parsers: MLSD, Unix LIST, Windows/IIS LIST</summary>
public static class FtpParser
{
    public static FtpListEntry? ParseMlsd(string line)
    {
        int sp = line.IndexOf(' ');
        if (sp <= 0) return null;
        string name = line[(sp + 1)..];
        bool dir = false;
        long size = 0;
        DateTime mod = DateTime.MinValue;
        foreach (var fact in line[..sp].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = fact.IndexOf('=');
            if (eq < 0) continue;
            var key = fact[..eq].ToLowerInvariant();
            var val = fact[(eq + 1)..];
            switch (key)
            {
                case "type":
                    var t = val.ToLowerInvariant();
                    if (t is "cdir" or "pdir") return null;
                    dir = t == "dir" || t.StartsWith("os.unix=slink", StringComparison.Ordinal);
                    break;
                case "size":
                    long.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out size);
                    break;
                case "modify":
                    var v = val.Length >= 14 ? val[..14] : val;
                    if (DateTime.TryParseExact(v, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d))
                        mod = d.ToLocalTime();
                    break;
            }
        }
        return new FtpListEntry(name, dir, dir ? -1 : size, mod);
    }

    private static readonly Regex Unix = new(
        @"^([\-dlbcps])[rwxsStTl\-]{9}[+.@]?\s+\d+\s+\S+(?:\s+\S+)?\s+(\d+)\s+(\w{3})\s+(\d{1,2})\s+(\d{1,2}:\d{2}|\d{4})\s+(.+)$",
        RegexOptions.Compiled);
    private static readonly Regex Dos = new(
        @"^(\d{2})-(\d{2})-(\d{2,4})\s+(\d{1,2}):(\d{2})\s*(AM|PM)?\s+(<DIR>|\d+)\s+(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

    public static FtpListEntry? ParseList(string line, DateTime now)
    {
        var m = Unix.Match(line);
        if (m.Success)
        {
            char type = m.Groups[1].Value[0];
            long size = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int month = Array.IndexOf(Months, m.Groups[3].Value.ToLowerInvariant()) + 1;
            int day = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            string ty = m.Groups[5].Value;
            string name = m.Groups[6].Value;
            if (type == 'l')
            {
                int arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow > 0) name = name[..arrow];
            }
            DateTime mod = DateTime.MinValue;
            if (month > 0)
            {
                try
                {
                    if (ty.Contains(':'))
                    {
                        var hm = ty.Split(':');
                        mod = new DateTime(now.Year, month, day, int.Parse(hm[0]), int.Parse(hm[1]), 0);
                        if (mod > now.AddDays(1)) mod = mod.AddYears(-1);
                    }
                    else mod = new DateTime(int.Parse(ty), month, day);
                }
                catch { }
            }
            bool dir = type == 'd' || type == 'l';
            return new FtpListEntry(name, dir, dir ? -1 : size, mod);
        }

        m = Dos.Match(line);
        if (m.Success)
        {
            int mo = int.Parse(m.Groups[1].Value), d = int.Parse(m.Groups[2].Value), y = int.Parse(m.Groups[3].Value);
            if (y < 100) y += y < 70 ? 2000 : 1900;
            int h = int.Parse(m.Groups[4].Value), mi = int.Parse(m.Groups[5].Value);
            var ampm = m.Groups[6].Value.ToUpperInvariant();
            if (ampm == "PM" && h < 12) h += 12;
            if (ampm == "AM" && h == 12) h = 0;
            bool dir = m.Groups[7].Value.Equals("<DIR>", StringComparison.OrdinalIgnoreCase);
            long size = dir ? -1 : long.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture);
            DateTime mod;
            try { mod = new DateTime(y, mo, d, h, mi, 0); } catch { mod = DateTime.MinValue; }
            return new FtpListEntry(m.Groups[8].Value, dir, size, mod);
        }
        return null;
    }
}
