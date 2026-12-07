using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NovaCommander.Services;

/// <summary>Finds processes that hold a file open (Windows Restart Manager)</summary>
public static class LockInfo
{
    public sealed record Locker(int Pid, string Name, string? ExePath);

    private const int ErrorMoreData = 234;
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>Processes using any of the given files; empty if none or unknown</summary>
    public static IReadOnlyList<Locker> GetLockers(IEnumerable<string> paths)
    {
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0 || !OperatingSystem.IsWindows()) return Array.Empty<Locker>();

        var key = new StringBuilder(33);
        try
        {
            if (RmStartSession(out uint session, 0, key) != 0) return Array.Empty<Locker>();
            try
            {
                if (RmRegisterResources(session, (uint)files.Length, files, 0, null, 0, null) != 0) return Array.Empty<Locker>();

                uint needed = 0, count = 0, reasons = 0;
                RM_PROCESS_INFO[]? info = null;
                int r;
                do
                {
                    r = RmGetList(session, out needed, ref count, info, ref reasons);
                    if (r == ErrorMoreData) { count = needed; info = new RM_PROCESS_INFO[needed]; }
                } while (r == ErrorMoreData);
                if (r != 0 || info is null) return Array.Empty<Locker>();

                var list = new List<Locker>();
                for (int i = 0; i < count; i++)
                {
                    int pid = info[i].Process.dwProcessId;
                    string? exe = null;
                    try { using var p = Process.GetProcessById(pid); exe = p.MainModule?.FileName; } catch { }
                    string name = string.IsNullOrWhiteSpace(info[i].strAppName) ? Path.GetFileName(exe) ?? $"PID {pid}" : info[i].strAppName;
                    list.Add(new Locker(pid, name, exe));
                }
                return list;
            }
            finally { RmEndSession(session); }
        }
        catch { return Array.Empty<Locker>(); }
    }

    public static bool IsLockError(Exception ex) =>
        ex is IOException { HResult: SharingViolation or LockViolation } || ex is UnauthorizedAccessException;

    /// <summary>Error text, extended with the processes locking the file if that is the cause</summary>
    public static string Describe(Exception ex, params string[] paths)
    {
        if (!IsLockError(ex)) return ex.Message;
        var lockers = GetLockers(paths);
        return lockers.Count == 0
            ? ex.Message
            : $"{ex.Message} In use by: {string.Join(", ", lockers.Select(l => $"{l.Name} ({l.Pid})"))}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);
}
