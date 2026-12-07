using System.Text;

namespace NovaCommander.Services;

/// <summary>
/// Daily text logs in DataFolder\Logs (nova-2026-12-07.log): finished operations, copy speed of large files
/// and unexpected errors. Each line is flushed at once, so the last lines survive a crash.
/// Logging never throws; logs older than <see cref="KeepDays"/> are deleted at start.
/// </summary>
public static class Log
{
    public static string Folder { get; } = Path.Combine(Settings.DataFolder, "Logs");
    public static bool Enabled { get; set; } = true;
    public static int KeepDays { get; set; } = 30;

    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static string? _path;
    private static DateTime _day;

    /// <summary>File this process writes to today (null before the first line)</summary>
    public static string? CurrentFile { get { lock (Gate) return _path; } }

    /// <summary>Milliseconds since the process started (startup timing)</summary>
    public static long SinceStart
    {
        get
        {
            try { return (long)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds; }
            catch { return -1; }
        }
    }

    public static void Info(string category, string message) => Write("INFO ", category, message);
    public static void Warn(string category, string message) => Write("WARN ", category, message);
    public static void Error(string category, string message, Exception? ex = null)
        => Write("ERROR", category, ex is null ? message : message + "\n" + ex);

    private static void Write(string level, string category, string message)
    {
        if (!Enabled) return;
        try
        {
            var now = DateTime.Now;
            // continuation lines are indented so one entry stays readable
            string body = message.Replace("\r\n", "\n").Replace("\n", Environment.NewLine + "        ");
            string line = $"{now:HH:mm:ss.fff} {level} [{category}] {body}";
            lock (Gate)
            {
                if (_writer is null || now.Date != _day) Open(now);
                _writer!.WriteLine(line);
            }
        }
        catch { /* logging must never break the program */ }
    }

    private static void Open(DateTime now)
    {
        _writer?.Dispose();
        _writer = null;
        Directory.CreateDirectory(Folder);
        string baseName = Path.Combine(Folder, $"nova-{now:yyyy-MM-dd}");
        FileStream fs;
        try
        {
            _path = baseName + ".log";
            fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
        }
        catch (IOException)
        {
            // another NovaCommander window writes the shared file: use our own so the lines don't overwrite each other
            _path = $"{baseName}-{Environment.ProcessId}.log";
            fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
        }
        _writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
        _day = now.Date;
    }

    /// <summary>Deletes logs older than KeepDays (in the background)</summary>
    public static void Cleanup() => Task.Run(() =>
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            var limit = DateTime.Now.Date.AddDays(-Math.Max(1, KeepDays));
            foreach (var f in Directory.EnumerateFiles(Folder, "nova-*.log"))
            {
                try { if (File.GetLastWriteTime(f) < limit) File.Delete(f); } catch { }
            }
        }
        catch { }
    });

    public static void Close()
    {
        lock (Gate)
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }
}
