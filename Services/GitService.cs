using System.Diagnostics;
using System.Text;

namespace NovaCommander.Services;

/// <summary>Branch and working tree state of a Git repository</summary>
public sealed record GitStatus(string Branch, int Ahead, int Behind, IReadOnlyList<SvnStatusEntry> Entries)
{
    public int Changes => Entries.Count(e => e.State is not SvnState.Ignored);
}

public sealed record GitResult(bool Ok, string Output, string Message);

/// <summary>Git through git.exe; states are mapped to the same states used for SVN</summary>
public static class GitService
{
    private static string? _exe;
    private static bool _searched;

    public static string? Exe
    {
        get
        {
            if (_searched) return _exe;
            _searched = true;
            _exe = Find();
            return _exe;
        }
    }

    public static bool Available => Exe is not null;

    private static string? Find()
    {
        string name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim('"'), name); if (File.Exists(p)) return p; } catch { }
        }
        foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
        {
            var b = Environment.GetFolderPath(pf);
            if (b.Length == 0) continue;
            foreach (var rel in new[] { @"Git\cmd\git.exe", @"Programs\Git\cmd\git.exe" })
            {
                var p = Path.Combine(b, rel);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    /// <summary>Repository root via the .git folder or file (worktrees, submodules), no process</summary>
    public static string? FindRepoRoot(string dir)
    {
        try
        {
            for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
            {
                var g = Path.Combine(d.FullName, ".git");
                if (Directory.Exists(g) || File.Exists(g)) return d.FullName;
            }
        }
        catch { }
        return null;
    }

    public static async Task<GitResult> RunAsync(string cwd, IEnumerable<string> args, CancellationToken ct = default)
    {
        var exe = Exe ?? throw new InvalidOperationException("git was not found. Install Git for Windows (git-scm.com).");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = cwd
        };
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never wait for a password prompt
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=false");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started.");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var errTask = p.StandardError.ReadToEndAsync(ct);
        var output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var error = await errTask.ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return new GitResult(p.ExitCode == 0, output, (error.Length > 0 ? error : output).Trim());
    }

    public static async Task<GitStatus> StatusAsync(string root, CancellationToken ct = default)
    {
        var r = await RunAsync(root, new[] { "status", "--porcelain=v1", "-z", "--branch", "--untracked-files=normal" }, ct).ConfigureAwait(false);
        if (!r.Ok) throw new InvalidOperationException(r.Message.Split('\n')[0]);
        return ParseStatus(root, r.Output);
    }

    /// <summary>Parses "git status --porcelain=v1 -z --branch"</summary>
    public static GitStatus ParseStatus(string root, string output)
    {
        string branch = "";
        int ahead = 0, behind = 0;
        var list = new List<SvnStatusEntry>();
        var parts = output.Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            var s = parts[i];
            if (s.Length < 3) continue;
            if (s.StartsWith("## "))
            {
                (branch, ahead, behind) = ParseBranch(s[3..]);
                continue;
            }
            char x = s[0], y = s[1];
            var rel = s[3..];
            if (x is 'R' or 'C') i++; // the original name follows
            var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            bool isDir = rel.EndsWith('/');
            list.Add(new SvnStatusEntry(Path.TrimEndingDirectorySeparator(full), Map(x, y), SvnState.None, false, isDir));
        }
        return new GitStatus(branch, ahead, behind, list);
    }

    private static (string, int, int) ParseBranch(string s)
    {
        int ahead = 0, behind = 0;
        int br = s.IndexOf(" [", StringComparison.Ordinal);
        if (br >= 0)
        {
            foreach (var part in s[(br + 2)..].TrimEnd(']').Split(", "))
            {
                if (part.StartsWith("ahead ")) int.TryParse(part[6..], out ahead);
                else if (part.StartsWith("behind ")) int.TryParse(part[7..], out behind);
            }
            s = s[..br];
        }
        if (s.StartsWith("No commits yet on ")) s = s[18..];
        else if (s.StartsWith("Initial commit on ")) s = s[18..];
        int dots = s.IndexOf("...", StringComparison.Ordinal);
        if (dots >= 0) s = s[..dots];
        if (s.StartsWith("HEAD (no branch)")) s = "detached HEAD";
        return (s, ahead, behind);
    }

    /// <summary>Two-letter porcelain code -> state</summary>
    public static SvnState Map(char x, char y)
    {
        if (x == '?' && y == '?') return SvnState.Unversioned;
        if (x == '!' && y == '!') return SvnState.Ignored;
        if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D')) return SvnState.Conflicted;
        if (x == 'A' && y != 'D') return SvnState.Added;
        if (x == 'D' || y == 'D') return x == 'A' ? SvnState.Missing : SvnState.Deleted;
        if (x is 'R' or 'C') return SvnState.Added;
        if (x == 'M' || y == 'M' || x == 'T' || y == 'T') return SvnState.Modified;
        return SvnState.Normal;
    }

    /// <summary>Saves the committed version (HEAD) of a file to a temp file for comparison</summary>
    public static async Task<string> ShowHeadToTempAsync(string root, string file, CancellationToken ct = default)
    {
        var rel = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
        var exe = Exe ?? throw new InvalidOperationException("git was not found.");
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
        psi.ArgumentList.Add("show"); psi.ArgumentList.Add("HEAD:" + rel);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started.");
        var dir = Path.Combine(Path.GetTempPath(), "NovaCommander", "git");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".HEAD" + Path.GetExtension(file));
        await using (var fs = File.Create(target)) await p.StandardOutput.BaseStream.CopyToAsync(fs, ct).ConfigureAwait(false);
        var err = await p.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        if (p.ExitCode != 0) throw new InvalidOperationException(err.Trim().Split('\n')[0]);
        return target;
    }

    public static Task<GitResult> FetchAsync(string root, CancellationToken ct = default) => RunAsync(root, new[] { "fetch", "--prune" }, ct);
    public static Task<GitResult> PullAsync(string root, CancellationToken ct = default) => RunAsync(root, new[] { "pull", "--ff-only" }, ct);

    public static Task<GitResult> StageAsync(string root, IEnumerable<string> paths, CancellationToken ct = default) =>
        RunAsync(root, new[] { "add", "--" }.Concat(paths.Select(p => Path.GetRelativePath(root, p))), ct);

    public static Task<GitResult> RestoreAsync(string root, IEnumerable<string> paths, CancellationToken ct = default) =>
        RunAsync(root, new[] { "restore", "--staged", "--worktree", "--source=HEAD", "--" }.Concat(paths.Select(p => Path.GetRelativePath(root, p))), ct);

    public static Task<GitResult> CommitAsync(string root, string message, bool all, CancellationToken ct = default) =>
        RunAsync(root, all ? new[] { "commit", "-a", "-m", message } : new[] { "commit", "-m", message }, ct);

    /// <summary>Local branches, the current one first</summary>
    public static async Task<List<string>> BranchesAsync(string root, CancellationToken ct = default)
    {
        var r = await RunAsync(root, new[] { "branch", "--format=%(HEAD)%(refname:short)" }, ct).ConfigureAwait(false);
        if (!r.Ok) throw new InvalidOperationException(r.Message.Split('\n')[0]);
        return r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .OrderByDescending(l => l.StartsWith('*')).Select(l => l.TrimStart('*', ' ').Trim()).Where(l => l.Length > 0).ToList();
    }

    public static Task<GitResult> SwitchAsync(string root, string branch, CancellationToken ct = default) =>
        RunAsync(root, new[] { "switch", branch }, ct);

    /// <summary>Short status line, for example "main  2 to push  -  3 changed"</summary>
    public static string Describe(GitStatus s)
    {
        var sb = new StringBuilder(s.Branch.Length > 0 ? s.Branch : "(no branch)");
        if (s.Ahead > 0) sb.Append($"  {s.Ahead} to push");
        if (s.Behind > 0) sb.Append($"  {s.Behind} to pull");
        sb.Append(s.Changes > 0 ? $"  -  {s.Changes} changed" : "  -  no changes");
        return sb.ToString();
    }
}
