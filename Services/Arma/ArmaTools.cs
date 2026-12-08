using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NovaCommander.Services.Arma;

/// <summary>Official Arma 3 Tools (Steam app 233800): CfgConvert, ImageToPAA, DSSignFile, DSCreateKey</summary>
public static partial class ArmaTools
{
    public static string? Root { get; private set; }
    public static string? CfgConvert { get; private set; }
    public static string? ImageToPaa { get; private set; }
    public static string? SignFile { get; private set; }
    public static string? CreateKey { get; private set; }
    public static bool Available => Root is not null;

    public const string NotFound = "Arma 3 Tools were not found. Install them free from Steam (Library > Tools > Arma 3 Tools) or set their folder in Settings > External programs.";

    public static void Reset(string? customPath)
    {
        Root = FindRoot(customPath);
        CfgConvert = FindExe("CfgConvert.exe");
        ImageToPaa = FindExe("ImageToPAA.exe");
        SignFile = FindExe("DSSignFile.exe");
        CreateKey = FindExe("DSCreateKey.exe");
    }

    // ---------------------------------------------------------------- detection
    private static string? FindRoot(string? custom)
    {
        if (!string.IsNullOrWhiteSpace(custom))
        {
            var c = custom.Trim().Trim('"');
            if (File.Exists(c)) c = Path.GetDirectoryName(c)!;
            if (Directory.Exists(c)) return c;
        }
        var candidates = new List<string>();
        foreach (var key in new[] { @"Software\Bohemia Interactive\arma 3 tools", @"Software\Bohemia Interactive\Arma 3 Tools" })
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key) ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
                if (k?.GetValue("path") is string p && p.Length > 0) candidates.Add(p);
            }
            catch { }
        }
        foreach (var lib in SteamLibraries()) candidates.Add(Path.Combine(lib, "steamapps", "common", "Arma 3 Tools"));
        return candidates.FirstOrDefault(Directory.Exists);
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();

    private static IEnumerable<string> SteamLibraries()
    {
        string? steam = null;
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            steam = (k?.GetValue("SteamPath") as string)?.Replace('/', '\\');
        }
        catch { }
        steam ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        var libs = new List<string> { steam };
        try
        {
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in VdfPath().Matches(File.ReadAllText(vdf)))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        catch { }
        return libs.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string? FindExe(string name)
    {
        if (Root is null) return null;
        try { return Directory.EnumerateFiles(Root, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault(); }
        catch { return null; }
    }

    // ---------------------------------------------------------------- running
    public sealed record ToolResult(int ExitCode, string Output);

    public static async Task<ToolResult> RunAsync(string exe, IEnumerable<string> args, string workDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true // tools that wait for a key ("press any key") get EOF
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException(Path.GetFileName(exe) + " could not be started");
        proc.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var reg = timeout.Token.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });
        var outTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested) throw new TimeoutException(Path.GetFileName(exe) + " did not finish in 5 minutes");
        var output = ((await outTask.ConfigureAwait(false)) + "\n" + (await errTask.ConfigureAwait(false))).Trim();
        return new ToolResult(proc.ExitCode, output);
    }

    private static string Require(string? exe, string name) => exe ?? throw new InvalidOperationException(Available ? $"{name} was not found in {Root}" : NotFound);

    /// <summary>Last meaningful lines of tool output for an error message</summary>
    private static string Tail(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "no output" : string.Join(" | ", lines.TakeLast(3));
    }

    private static void Check(ToolResult r, string target, DateTime startedUtc, string tool)
    {
        bool written = File.Exists(target) && File.GetLastWriteTimeUtc(target) >= startedUtc.AddSeconds(-2);
        if (!written) throw new IOException($"{tool} failed (code {r.ExitCode}): {Tail(r.Output)}");
    }

    // ---------------------------------------------------------------- operations
    /// <summary>config.cpp -> config.bin (CfgConvert runs the preprocessor: #include, #define)</summary>
    public static async Task BinarizeConfigAsync(string source, string target, CancellationToken ct)
    {
        var exe = Require(CfgConvert, "CfgConvert.exe");
        var t0 = DateTime.UtcNow;
        var r = await RunAsync(exe, new[] { "-bin", "-dst", target, source }, Path.GetDirectoryName(source)!, ct).ConfigureAwait(false);
        Check(r, target, t0, "CfgConvert");
    }

    /// <summary>PNG / TGA -> PAA, or PAA -> PNG / TGA (by the target extension)</summary>
    public static async Task ConvertImageAsync(string source, string target, CancellationToken ct)
    {
        var exe = Require(ImageToPaa, "ImageToPAA.exe");
        var t0 = DateTime.UtcNow;
        var r = await RunAsync(exe, new[] { source, target }, Path.GetDirectoryName(source)!, ct).ConfigureAwait(false);
        Check(r, target, t0, "ImageToPAA");
    }

    /// <summary>PAA as a cached PNG in %TEMP% for the preview; null without ImageToPAA</summary>
    public static async Task<string?> PaaPreviewAsync(string paa, CancellationToken ct)
    {
        if (ImageToPaa is null) return null;
        var fi = new FileInfo(paa);
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")))[..16];
        var dir = Path.Combine(Path.GetTempPath(), "NovaCommander", "paa");
        Directory.CreateDirectory(dir);
        var png = Path.Combine(dir, key + ".png");
        if (File.Exists(png)) return png;
        await ConvertImageAsync(fi.FullName, png, ct).ConfigureAwait(false);
        return png;
    }

    /// <summary>Signs a PBO -> name.pbo.authority.bisign next to it</summary>
    public static async Task SignAsync(string pbo, string privateKey, CancellationToken ct)
    {
        var exe = Require(SignFile, "DSSignFile.exe");
        var t0 = DateTime.UtcNow;
        var r = await RunAsync(exe, new[] { privateKey, pbo }, Path.GetDirectoryName(pbo)!, ct).ConfigureAwait(false);
        var authority = Path.GetFileNameWithoutExtension(privateKey);
        Check(r, pbo + "." + authority + ".bisign", t0, "DSSignFile");
    }

    /// <summary>Creates authority.biprivatekey + authority.bikey in a folder</summary>
    public static async Task CreateKeyAsync(string authority, string folder, CancellationToken ct)
    {
        var exe = Require(CreateKey, "DSCreateKey.exe");
        var t0 = DateTime.UtcNow;
        var r = await RunAsync(exe, new[] { authority }, folder, ct).ConfigureAwait(false);
        Check(r, Path.Combine(folder, authority + ".biprivatekey"), t0, "DSCreateKey");
    }

    /// <summary>Authority names may only use letters, digits, '_' and '-' (they become file names)</summary>
    public static bool IsValidAuthority(string name) => name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
