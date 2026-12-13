using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NovaCommander.Native;

/// <summary>P/Invoke only where native is faster or has no .NET equivalent</summary>
internal static class Win32
{
    // ---------- Memory status (free physical RAM for the copy buffer) ----------
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    public static bool TryGetMemoryStatus(out long totalPhys, out long availPhys)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        bool ok = GlobalMemoryStatusEx(ref m);
        totalPhys = ok ? (long)m.ullTotalPhys : 0;
        availPhys = ok ? (long)m.ullAvailPhys : 0;
        return ok;
    }

    // ---------- Natural sort order (file2 < file10) ----------
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int StrCmpLogicalW(string x, string y);

    // ---------- Icons ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    public const uint SHGFI_ICON = 0x100;
    public const uint SHGFI_SMALLICON = 0x1;
    public const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    // ---------- CopyFileEx ----------
    public delegate uint CopyProgressRoutine(long totalFileSize, long totalBytesTransferred, long streamSize,
        long streamBytesTransferred, uint dwStreamNumber, uint dwCallbackReason, IntPtr hSourceFile,
        IntPtr hDestinationFile, IntPtr lpData);

    public const uint PROGRESS_CONTINUE = 0;
    public const uint PROGRESS_CANCEL = 1;
    public const uint COPY_FILE_ALLOW_DECRYPTED_DESTINATION = 0x8;
    public const uint COPY_FILE_NO_BUFFERING = 0x1000;
    public const int ERROR_REQUEST_ABORTED = 1235;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CopyFileExW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileExNative(string lpExistingFileName, string lpNewFileName,
        CopyProgressRoutine? lpProgressRoutine, IntPtr lpData, ref int pbCancel, uint dwCopyFlags);

    public static void CopyFile(string src, string dst, CopyProgressRoutine? progress, uint flags)
    {
        int cancel = 0;
        if (!CopyFileExNative(LongPath(src), LongPath(dst), progress, IntPtr.Zero, ref cancel, flags | COPY_FILE_ALLOW_DECRYPTED_DESTINATION))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_REQUEST_ABORTED) throw new OperationCanceledException();
            throw new Win32Exception(err);
        }
    }

    // ---------- Recycle Bin (SHFileOperation) ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    /// <summary>Moves paths to the Recycle Bin in one shell call</summary>
    public static void SendToRecycleBin(IEnumerable<string> paths)
    {
        string from = string.Join('\0', paths) + "\0\0";
        IntPtr pFrom = Marshal.StringToHGlobalUni(from);
        try
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = pFrom,
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
            };
            int r = SHFileOperation(ref op);
            if (r != 0 && !op.fAnyOperationsAborted) throw new IOException($"Moving to the Recycle Bin failed (code 0x{r:X}).");
            if (op.fAnyOperationsAborted) throw new OperationCanceledException();
        }
        finally { Marshal.FreeHGlobal(pFrom); }
    }

    // ---------- File properties (Alt+Enter) ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

    public static void ShowProperties(string path)
    {
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
            fMask = 0x0000000C // SEE_MASK_INVOKEIDLIST
        };
        ShellExecuteEx(ref info);
    }

    // ---------- DWM (dark frame, rounded corners) ----------
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyWindowStyle(IntPtr hwnd, bool dark)
    {
        try
        {
            int v = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int));        // DWMWA_USE_IMMERSIVE_DARK_MODE
            int round = 2;
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));    // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
        }
        catch { /* older Windows */ }
    }

    public const int WM_DEVICECHANGE = 0x0219;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkNative(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    public static void CreateHardLink(string link, string existing)
    {
        if (!CreateHardLinkNative(link, existing, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // ---------- Helpers ----------
    public static string LongPath(string p)
    {
        if (p.Length < 248 || p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
        if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p[2..];
        return @"\\?\" + p;
    }
}
