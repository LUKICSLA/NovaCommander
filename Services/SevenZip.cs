using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace NovaCommander.Services;

/// <summary>Packing to 7z (and encrypted ZIP) with the 7-Zip command-line tool, if installed</summary>
public static partial class SevenZip
{
    public static string? Exe { get; private set; }
    public static bool Available => Exe is not null;

    public static void Reset(string? customPath) => Exe = Find(customPath);

    private static string? Find(string? custom)
    {
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom)) return custom;
        var candidates = new List<string>();
        foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var dir = Environment.GetFolderPath(pf);
            if (dir.Length > 0) candidates.Add(Path.Combine(dir, "7-Zip", "7z.exe"));
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in new[] { "7z.exe", "7za.exe", "7zz.exe", "7z", "7zz" })
                candidates.Add(Path.Combine(dir.Trim(), name));
        return candidates.FirstOrDefault(File.Exists);
    }

    public sealed record RunResult(int ExitCode, string Output, string Error);

    /// <summary>Runs 7-Zip with any arguments (archive editing)</summary>
    public static async Task<RunResult> RunAsync(IEnumerable<string> args, string workDir, CancellationToken ct)
    {
        if (Exe is null) throw new InvalidOperationException("7-Zip is not installed. Install it from 7-zip.org or set its path in Settings.");
        var psi = new ProcessStartInfo(Exe)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("7-Zip could not be started");
        proc.StandardInput.Close();
        using var reg = ct.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });
        var outTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new RunResult(proc.ExitCode, (await outTask.ConfigureAwait(false)).Trim(), (await errTask.ConfigureAwait(false)).Trim());
    }

    [GeneratedRegex(@"(\d{1,3})%")]
    private static partial Regex Percent();

    /// <summary>Builds the 7-Zip argument list (separate for testing)</summary>
    public static List<string> BuildArgs(string type, bool maxCompression, string? password, string archive, IEnumerable<string> names)
    {
        var args = new List<string> { "a", "-t" + type, maxCompression ? "-mx=9" : "-mx=5", "-bsp1", "-bso0", "-bse2", "-y", "-ssw" };
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("-p" + password);
            if (type == "7z") args.Add("-mhe=on"); // hide file names too
            else args.Add("-mem=AES256");
        }
        args.Add("--");
        args.Add(archive);
        args.AddRange(names);
        return args;
    }

    /// <param name="type">"7z" or "zip"</param>
    public static async Task PackAsync(FileJob job, IReadOnlyList<string> sources, string archive, string type, bool maxCompression,
        string? password, CancellationToken ct)
    {
        if (Exe is null) throw new InvalidOperationException("7-Zip is not installed. Install it from 7-zip.org or set its path in Settings.");

        job.Phase = "Scanning...";
        foreach (var s in sources)
        {
            if (Directory.Exists(s)) foreach (var e in DirectoryReader.Walk(s)) { if (!e.IsDirectory) job.TotalBytes += e.Length; }
            else if (File.Exists(s)) job.TotalBytes += new FileInfo(s).Length;
        }

        string workDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(sources[0]))!;
        var names = sources.Select(s => Path.GetRelativePath(workDir, Path.TrimEndingDirectorySeparator(s)));
        var psi = new ProcessStartInfo(Exe)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in BuildArgs(type, maxCompression, password, archive, names)) psi.ArgumentList.Add(a);

        job.Phase = $"Packing with 7-Zip ({type.ToUpperInvariant()})...";
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("7-Zip could not be started");
        using var reg = ct.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);

        var buf = new char[256];
        int n;
        long total = Interlocked.Read(ref job.TotalBytes);
        while ((n = await proc.StandardOutput.ReadAsync(buf.AsMemory(), CancellationToken.None).ConfigureAwait(false)) > 0)
        {
            var matches = Percent().Matches(new string(buf, 0, n));
            if (matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, out int pct))
                Interlocked.Exchange(ref job.BytesDone, total * Math.Clamp(pct, 0, 100) / 100);
        }
        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        string err = (await errTask.ConfigureAwait(false)).Trim();

        if (ct.IsCancellationRequested)
        {
            try { File.Delete(archive); } catch { }
            throw new OperationCanceledException(ct);
        }
        switch (proc.ExitCode)
        {
            case 0: Interlocked.Exchange(ref job.BytesDone, total); break;
            case 1: job.AddError("7-Zip: some files could not be read (in use?) and were skipped. " + err); break;
            default:
                try { File.Delete(archive); } catch { }
                throw new IOException($"7-Zip failed (code {proc.ExitCode}): {(err.Length > 0 ? err : "unknown error")}");
        }
    }
}
