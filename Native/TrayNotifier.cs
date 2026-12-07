using System.Runtime.InteropServices;

namespace NovaCommander.Native;

/// <summary>
/// Windows notification without extra packages: a temporary tray icon shows a balloon, which Windows 10/11
/// displays as a regular notification. Clicking it brings the window back (see <see cref="IsClickMessage"/>).
/// Also flashes the taskbar button until the window is activated.
/// </summary>
internal static class TrayNotifier
{
    public const int CallbackMessage = 0x8000 + 0x4E; // WM_APP + 'N'
    private const int NIN_BALLOONUSERCLICK = 0x405;
    private const uint IconId = 1;

    private static IntPtr _hwnd;
    private static IntPtr _icon;
    private static bool _added;
    private static System.Threading.Timer? _remove;

    /// <summary>Shows a notification; the tray icon disappears again after 15 seconds</summary>
    public static void Show(IntPtr hwnd, string title, string text, bool warning)
    {
        try
        {
            _hwnd = hwnd;
            if (_icon == IntPtr.Zero && Environment.ProcessPath is { } exe)
                ExtractIconEx(exe, 0, IntPtr.Zero, out _icon, 1); // small icon of NovaCommander.exe

            var data = NewData();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_INFO;
            data.uCallbackMessage = CallbackMessage;
            data.hIcon = _icon;
            data.szTip = "Nova Commander";
            data.szInfoTitle = Trim(title, 63);
            data.szInfo = Trim(text, 255);
            data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_USER | NIIF_LARGE_ICON;
            if (!warning && _icon == IntPtr.Zero) data.dwInfoFlags = NIIF_INFO;

            lock (typeof(TrayNotifier))
            {
                _added = Shell_NotifyIcon(_added ? NIM_MODIFY : NIM_ADD, ref data) || _added;
                _remove?.Dispose();
                _remove = new System.Threading.Timer(_ => Remove(), null, 15_000, Timeout.Infinite);
            }

            var flash = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = hwnd,
                dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG, // until the window comes to the foreground
                uCount = 0,
                dwTimeout = 0
            };
            FlashWindowEx(ref flash);
        }
        catch { /* a notification is never worth an error */ }
    }

    /// <summary>True when the message is a click on our notification</summary>
    public static bool IsClickMessage(int msg, IntPtr lParam) =>
        msg == CallbackMessage && (lParam.ToInt64() & 0xFFFF) == NIN_BALLOONUSERCLICK;

    public static void Remove()
    {
        lock (typeof(TrayNotifier))
        {
            if (!_added) return;
            var data = NewData();
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
    }

    private static NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = IconId,
        szTip = "",
        szInfo = "",
        szInfoTitle = ""
    };

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
    private const uint NIIF_INFO = 0x1, NIIF_WARNING = 0x2, NIIF_USER = 0x4, NIIF_LARGE_ICON = 0x20;
    private const uint FLASHW_TRAY = 0x2, FLASHW_TIMERNOFG = 0xC;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);
}
