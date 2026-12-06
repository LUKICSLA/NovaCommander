using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NovaCommander.Services;

public enum SvnState { None, Normal, Modified, Added, Deleted, Replaced, Conflicted, Missing, Unversioned, Ignored, External, Obstructed }

public sealed record SvnInfo(string WcRoot, string Url, string RelativeUrl, string RepositoryRoot, long Revision, string? LastAuthor, DateTime? LastDate);
public sealed record SvnStatusEntry(string Path, SvnState State, SvnState PropState, bool TreeConflict, bool IsDirectory);
public sealed record SvnChangedPath(string Action, string Path, string Kind, string? CopyFrom);
public sealed record SvnLogEntry(long Revision, string Author, DateTime Date, string Message, IReadOnlyList<SvnChangedPath> Paths)
{
    public string FirstLine => Message.Split('\n')[0].Trim();
    public string DateText => Format.Date(Date);
}

public sealed record SvnCredentials(string User, string Password, bool Save);

public sealed record SvnResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
    /// <summary>Server requires (valid) credentials</summary>
    public bool AuthRequired => !Ok && Regex.IsMatch(Error, @"E170001|E215004|E170013.*(auth|Authentication)|Authentication failed|authorization failed", RegexOptions.IgnoreCase);
    /// <summary>Untrusted HTTPS server certificate</summary>
    public bool CertificateRejected => !Ok && Regex.IsMatch(Error, @"E230001|certificate verification failed", RegexOptions.IgnoreCase);
    public string Message => (Error.Length > 0 ? Error : Output).Trim();

    /// <summary>Parses "Updated to / At / Committed / Checked out revision N"</summary>
    public long? Revision
    {
        get
        {
            var m = Regex.Matches(Output, @"revision (\d+)\.", RegexOptions.IgnoreCase);
            return m.Count > 0 ? long.Parse(m[^1].Groups[1].Value, CultureInfo.InvariantCulture) : null;
        }
    }

    /// <summary>Conflict lines ("C    path") after update</summary>
    public IReadOnlyList<string> Conflicts =>
        Output.Split('\n').Where(l => l.Length > 5 && (l[0] == 'C' || l[1] == 'C' || l[3] == 'C') && l[4] == ' ').Select(l => l[5..].Trim()).ToList();
}

/// <summary>SVN via the svn command-line client; output parsed as XML (--xml), independent of client language</summary>
public static class SvnService
{
    private static string? _exe;
    private static bool _searched;

    public static string? ConfiguredPath { get; set; }

    public static string? Exe
    {
        get
        {
            if (!_searched) { _exe = Locate(ConfiguredPath); _searched = true; }
            return _exe;
        }
    }

    public static bool Available => Exe is not null;

    public static void Reset(string? configured) { ConfiguredPath = configured; _searched = false; }

    public static string? Locate(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var names = OperatingSystem.IsWindows() ? new[] { "svn.exe" } : new[] { "svn" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names)
            {
                try { var p = Path.Combine(dir.Trim('"'), n); if (File.Exists(p)) return p; } catch { }
            }
        if (OperatingSystem.IsWindows())
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            foreach (var c in new[]
            {
                Path.Combine(pf, "TortoiseSVN", "bin", "svn.exe"),
                Path.Combine(pf, "SlikSvn", "bin", "svn.exe"),
                Path.Combine(pf, "VisualSVN Server", "bin", "svn.exe"),
                Path.Combine(pf, "VisualSVN", "bin", "svn.exe"),
                Path.Combine(pf86, "Subversion", "bin", "svn.exe"),
                Path.Combine(pf, "CollabNet", "Subversion Client", "svn.exe"),
            })
                if (File.Exists(c)) return c;
        }
        return null;
    }

    /// <summary>TortoiseProc.exe for the repository browser, if installed</summary>
    public static string? TortoiseProc
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return null;
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TortoiseSVN", "bin", "TortoiseProc.exe");
            return File.Exists(p) ? p : null;
        }
    }

    /// <summary>Working copy root via the .svn folder (SVN 1.7+), no process</summary>
    public static string? FindWorkingCopyRoot(string dir)
    {
        try
        {
            for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, ".svn"))) return d.FullName;
        }
        catch { }
        return null;
    }

    // ===================================================================== running svn
    public static async Task<SvnResult> RunAsync(IEnumerable<string> args, string? cwd = null, SvnCredentials? cred = null,
        bool trustCert = false, CancellationToken ct = default, Stream? rawOutput = null)
    {
        var exe = Exe ?? throw new InvalidOperationException("svn.exe was not found. Install TortoiseSVN (with \"command line client tools\") or SlikSVN.");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory
        };
        if (rawOutput is null) psi.StandardOutputEncoding = Encoding.UTF8;
        psi.Environment["LC_MESSAGES"] = "C";     // English messages -> reliable parsing
        psi.Environment["LANGUAGE"] = "en";
        psi.ArgumentList.Add("--non-interactive");
        if (cred is not null)
        {
            psi.ArgumentList.Add("--username"); psi.ArgumentList.Add(cred.User);
            psi.ArgumentList.Add("--password"); psi.ArgumentList.Add(cred.Password);
            if (!cred.Save) psi.ArgumentList.Add("--no-auth-cache");
        }
        if (trustCert) psi.ArgumentList.Add("--trust-server-cert-failures=unknown-ca,cn-mismatch,expired,not-yet-valid,other");
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("svn could not be started.");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var errTask = p.StandardError.ReadToEndAsync(ct);
        string output = "";
        if (rawOutput is not null) await p.StandardOutput.BaseStream.CopyToAsync(rawOutput, ct).ConfigureAwait(false);
        else output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        string error = await errTask.ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return new SvnResult(p.ExitCode, output, error);
    }

    private static string Full(string p) => Path.GetFullPath(p);

    // ===================================================================== info / status / log
    public static async Task<SvnInfo?> InfoAsync(string path, SvnCredentials? cred = null, CancellationToken ct = default)
    {
        var r = await RunAsync(new[] { "info", "--xml", path }, null, cred, false, ct).ConfigureAwait(false);
        return r.Ok ? ParseInfo(r.Output) : null;
    }

    public static SvnInfo? ParseInfo(string xml)
    {
        var e = XDocument.Parse(xml).Root?.Element("entry");
        if (e is null) return null;
        var commit = e.Element("commit");
        DateTime? date = DateTime.TryParse(commit?.Element("date")?.Value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d.ToLocalTime() : null;
        return new SvnInfo(
            e.Element("wc-info")?.Element("wcroot-abspath")?.Value is { } root ? Full(root) : "",
            e.Element("url")?.Value ?? "",
            e.Element("relative-url")?.Value ?? "",
            e.Element("repository")?.Element("root")?.Value ?? "",
            long.TryParse(e.Attribute("revision")?.Value, out var rev) ? rev : 0,
            commit?.Element("author")?.Value,
            date);
    }

    public static async Task<List<SvnStatusEntry>> StatusAsync(string path, bool includeIgnored = true, CancellationToken ct = default)
    {
        var args = new List<string> { "status", "--xml" };
        if (includeIgnored) args.Add("--no-ignore");
        args.Add(Full(path));
        var r = await RunAsync(args, null, null, false, ct).ConfigureAwait(false);
        if (!r.Ok) throw new IOException(r.Message);
        return ParseStatus(r.Output);
    }

    public static SvnState ParseState(string? s) => s switch
    {
        "normal" => SvnState.Normal,
        "modified" or "merged" => SvnState.Modified,
        "added" => SvnState.Added,
        "deleted" => SvnState.Deleted,
        "replaced" => SvnState.Replaced,
        "conflicted" => SvnState.Conflicted,
        "missing" or "incomplete" => SvnState.Missing,
        "unversioned" => SvnState.Unversioned,
        "ignored" => SvnState.Ignored,
        "external" => SvnState.External,
        "obstructed" => SvnState.Obstructed,
        _ => SvnState.None
    };

    public static List<SvnStatusEntry> ParseStatus(string xml)
    {
        var list = new List<SvnStatusEntry>();
        foreach (var e in XDocument.Parse(xml).Descendants("entry"))
        {
            var ws = e.Element("wc-status");
            if (ws is null) continue;
            var path = e.Attribute("path")?.Value;
            if (path is null) continue;
            var full = Full(path);
            list.Add(new SvnStatusEntry(full, ParseState(ws.Attribute("item")?.Value), ParseState(ws.Attribute("props")?.Value),
                ws.Attribute("tree-conflicted")?.Value == "true", Directory.Exists(full)));
        }
        return list;
    }

    private static int Priority(SvnState s) => s switch
    {
        SvnState.Conflicted => 9,
        SvnState.Missing or SvnState.Obstructed => 8,
        SvnState.Modified or SvnState.Replaced => 7,
        SvnState.Deleted => 6,
        SvnState.Added => 5,
        SvnState.Unversioned => 3,
        SvnState.External => 2,
        SvnState.Ignored => 1,
        _ => 0
    };

    /// <summary>Item states of one folder; a folder with changed content is Modified, unversioned items inside are ignored</summary>
    public static Dictionary<string, SvnState> Aggregate(string dir, IEnumerable<SvnStatusEntry> entries)
    {
        dir = Path.TrimEndingDirectorySeparator(Full(dir));
        var own = new Dictionary<string, SvnState>(StringComparer.OrdinalIgnoreCase);
        var inner = new Dictionary<string, SvnState>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!e.Path.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = e.Path[(dir.Length + 1)..];
            int sep = rel.IndexOf(Path.DirectorySeparatorChar);
            var state = e.TreeConflict ? SvnState.Conflicted
                : e.State is SvnState.Normal or SvnState.None && e.PropState is SvnState.Modified or SvnState.Conflicted ? e.PropState
                : e.State;
            if (sep < 0) { own[rel] = state; continue; }
            // ignored/unversioned/external descendants do not mark the folder
            if (state is SvnState.Unversioned or SvnState.Ignored or SvnState.External or SvnState.Normal or SvnState.None) continue;
            var name = rel[..sep];
            var mapped = state == SvnState.Conflicted ? SvnState.Conflicted : SvnState.Modified;
            if (!inner.TryGetValue(name, out var cur) || Priority(mapped) > Priority(cur)) inner[name] = mapped;
        }
        var result = new Dictionary<string, SvnState>(own, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, st) in inner)
        {
            // own state (added/deleted/replaced) wins, a conflict inside wins over all
            if (!result.TryGetValue(name, out var cur) || st == SvnState.Conflicted || cur is SvnState.Normal or SvnState.None)
                result[name] = st;
        }
        return result;
    }

    public static async Task<List<SvnLogEntry>> LogAsync(string target, int limit, long? startRevision = null, SvnCredentials? cred = null,
        bool trustCert = false, CancellationToken ct = default)
    {
        var args = new List<string> { "log", "--xml", "-v", "-l", limit.ToString(CultureInfo.InvariantCulture) };
        if (startRevision is { } s) { args.Add("-r"); args.Add($"{s}:1"); }
        args.Add(target);
        var r = await RunAsync(args, null, cred, trustCert, ct).ConfigureAwait(false);
        if (!r.Ok) throw new SvnException(r);
        return ParseLog(r.Output);
    }

    public static List<SvnLogEntry> ParseLog(string xml)
    {
        var list = new List<SvnLogEntry>();
        foreach (var e in XDocument.Parse(xml).Descendants("logentry"))
        {
            DateTime.TryParse(e.Element("date")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d);
            var paths = e.Element("paths")?.Elements("path").Select(p => new SvnChangedPath(
                p.Attribute("action")?.Value ?? "?", p.Value, p.Attribute("kind")?.Value ?? "", p.Attribute("copyfrom-path")?.Value)).ToList()
                ?? new List<SvnChangedPath>();
            list.Add(new SvnLogEntry(long.Parse(e.Attribute("revision")?.Value ?? "0", CultureInfo.InvariantCulture),
                e.Element("author")?.Value ?? "", d.ToLocalTime(), (e.Element("msg")?.Value ?? "").Replace("\r\n", "\n"), paths));
        }
        return list;
    }

    // ===================================================================== operations
    public static Task<SvnResult> UpdateAsync(IEnumerable<string> paths, SvnCredentials? cred, bool trust, CancellationToken ct) =>
        RunAsync(new[] { "update" }.Concat(paths.Select(Full)), null, cred, trust, ct);

    public static Task<SvnResult> CheckoutAsync(string url, string dest, SvnCredentials? cred, bool trust, CancellationToken ct) =>
        RunAsync(new[] { "checkout", url, Full(dest) }, null, cred, trust, ct);

    /// <summary>Commits only the selected paths (--depth empty)</summary>
    public static async Task<SvnResult> CommitAsync(IReadOnlyList<string> paths, string message, SvnCredentials? cred, bool trust, CancellationToken ct)
    {
        var msgFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(msgFile, message, new UTF8Encoding(false), ct).ConfigureAwait(false);
            var args = new List<string> { "commit", "--depth", "empty", "-F", msgFile, "--encoding", "UTF-8" };
            args.AddRange(paths.Select(Full));
            return await RunAsync(args, null, cred, trust, ct).ConfigureAwait(false);
        }
        finally { try { File.Delete(msgFile); } catch { } }
    }

    public sealed record CommitSelection(string Path, bool IsDirectory, SvnState State);

    /// <summary>Prepares a commit: adds unversioned, deletes missing, returns all targets for "commit --depth empty"</summary>
    public static async Task<List<string>> PrepareCommitAsync(string wcRoot, IReadOnlyList<CommitSelection> selected, CancellationToken ct = default)
    {
        var toAdd = selected.Where(r => r.State == SvnState.Unversioned).Select(r => r.Path).ToList();
        var toDelete = selected.Where(r => r.State == SvnState.Missing).Select(r => r.Path).ToList();
        if (toAdd.Count > 0) { var r = await AddAsync(toAdd, ct).ConfigureAwait(false); if (!r.Ok) throw new SvnException(r); }
        if (toDelete.Count > 0) { var r = await DeleteAsync(toDelete, ct).ConfigureAwait(false); if (!r.Ok) throw new SvnException(r); }

        char sep = Path.DirectorySeparatorChar;
        var targets = new HashSet<string>(selected.Select(r => Full(r.Path)), StringComparer.OrdinalIgnoreCase);
        var dirs = selected.Where(r => r.IsDirectory).Select(r => Path.TrimEndingDirectorySeparator(Full(r.Path)) + sep).ToList();
        var added = (await StatusAsync(wcRoot, includeIgnored: false, ct).ConfigureAwait(false))
            .Where(x => x.State is SvnState.Added or SvnState.Replaced or SvnState.Deleted).Select(x => x.Path).ToList();
        foreach (var a in added)
        {
            bool underSelectedDir = dirs.Any(d => a.StartsWith(d, StringComparison.OrdinalIgnoreCase));
            var aDir = Path.TrimEndingDirectorySeparator(a) + sep;
            bool parentOfTarget = targets.Any(t => t.StartsWith(aDir, StringComparison.OrdinalIgnoreCase));
            if (underSelectedDir || parentOfTarget) targets.Add(a);
        }
        return targets.OrderBy(t => t.Length).ToList();
    }

    public static Task<SvnResult> AddAsync(IEnumerable<string> paths, CancellationToken ct = default) =>
        RunAsync(new[] { "add", "--force", "--parents" }.Concat(paths.Select(Full)), null, null, false, ct);

    public static Task<SvnResult> DeleteAsync(IEnumerable<string> paths, CancellationToken ct = default) =>
        RunAsync(new[] { "delete", "--force" }.Concat(paths.Select(Full)), null, null, false, ct);

    public static Task<SvnResult> RevertAsync(IEnumerable<string> paths, CancellationToken ct = default) =>
        RunAsync(new[] { "revert", "--depth", "infinity" }.Concat(paths.Select(Full)), null, null, false, ct);

    public static Task<SvnResult> ResolveAsync(IEnumerable<string> paths, string accept = "working", CancellationToken ct = default) =>
        RunAsync(new[] { "resolve", "--accept", accept, "--depth", "infinity" }.Concat(paths.Select(Full)), null, null, false, ct);

    public static Task<SvnResult> CleanupAsync(string wcRoot, CancellationToken ct = default) =>
        RunAsync(new[] { "cleanup", Full(wcRoot) }, null, null, false, ct);

    public static Task<SvnResult> RenameAsync(string from, string to, CancellationToken ct = default) =>
        RunAsync(new[] { "move", Full(from), Full(to) }, null, null, false, ct);

    /// <summary>Adds names to svn:ignore of the parent</summary>
    public static async Task<SvnResult> IgnoreAsync(string dir, IEnumerable<string> names, CancellationToken ct = default)
    {
        var cur = await RunAsync(new[] { "propget", "svn:ignore", Full(dir) }, null, null, false, ct).ConfigureAwait(false);
        var lines = (cur.Ok ? cur.Output : "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var n in names) if (!lines.Contains(n)) lines.Add(n);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, string.Join("\n", lines) + "\n", new UTF8Encoding(false), ct).ConfigureAwait(false);
            return await RunAsync(new[] { "propset", "svn:ignore", "-F", file, Full(dir) }, null, null, false, ct).ConfigureAwait(false);
        }
        finally { try { File.Delete(file); } catch { } }
    }

    /// <summary>Saves a file at a revision (BASE, HEAD, number), binary-safe</summary>
    public static async Task<string> CatToTempAsync(string target, string revision, SvnCredentials? cred = null, bool trust = false,
        CancellationToken ct = default)
    {
        string name = target.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        int at = name.IndexOf('@');
        if (at > 0) name = name[..at];
        var dir = Path.Combine(Path.GetTempPath(), "NovaCommander", "svn", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"r{revision}_{name}");
        await using (var fs = File.Create(file))
        {
            var r = await RunAsync(new[] { "cat", "-r", revision, target }, null, cred, trust, ct, fs).ConfigureAwait(false);
            if (!r.Ok) throw new SvnException(r);
        }
        return file;
    }

    public static string Letter(SvnState s) => s switch
    {
        SvnState.Modified => "M",
        SvnState.Added => "A",
        SvnState.Deleted => "D",
        SvnState.Replaced => "R",
        SvnState.Conflicted => "C",
        SvnState.Missing => "!",
        SvnState.Unversioned => "?",
        SvnState.Ignored => "I",
        SvnState.External => "X",
        SvnState.Obstructed => "~",
        _ => ""
    };

    public static string Describe(SvnState s) => s switch
    {
        SvnState.Normal => "unchanged",
        SvnState.Modified => "modified",
        SvnState.Added => "added",
        SvnState.Deleted => "deleted",
        SvnState.Replaced => "replaced",
        SvnState.Conflicted => "conflict",
        SvnState.Missing => "missing",
        SvnState.Unversioned => "unversioned",
        SvnState.Ignored => "ignored",
        SvnState.External => "external",
        SvnState.Obstructed => "obstructed",
        _ => ""
    };
}

public sealed class SvnException : IOException
{
    public SvnException(SvnResult r) : base(r.Message) => Result = r;
    public SvnResult Result { get; }
}
