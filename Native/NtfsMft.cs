using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NovaCommander.Native;

/// <summary>One file or folder from the NTFS master file table (reference numbers are the low 48 bits)</summary>
public readonly record struct MftRecord(long Id, long ParentId, bool IsDirectory, string Name);

/// <summary>Reads all names of an NTFS volume straight from the master file table - a whole drive in seconds (needs administrator rights)</summary>
public static class NtfsMft
{
    public const long RootId = 5;
    private const long IdMask = 0x0000FFFFFFFFFFFF;

    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    public static bool IsNtfs(string root)
    {
        try { return string.Equals(new DriveInfo(root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>All records of the volume, or null without access</summary>
    public static List<MftRecord>? Enumerate(string root, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string volume = @"\\.\" + root.TrimEnd('\\');
        using var h = CreateFile(volume, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;

        var list = new List<MftRecord>(1 << 20);
        var med = new MFT_ENUM_DATA_V0 { StartFileReferenceNumber = 0, LowUsn = 0, HighUsn = long.MaxValue };
        const int BufSize = 1 << 20;
        IntPtr buf = Marshal.AllocHGlobal(BufSize);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!DeviceIoControl(h, FSCTL_ENUM_USN_DATA, ref med, Marshal.SizeOf<MFT_ENUM_DATA_V0>(), buf, BufSize, out int returned, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_HANDLE_EOF) break;
                    return list.Count > 0 ? list : null;
                }
                if (returned <= 8) break;
                med.StartFileReferenceNumber = Marshal.ReadInt64(buf); // where the next call continues
                int offset = 8;
                while (offset < returned)
                {
                    IntPtr rec = buf + offset;
                    int length = Marshal.ReadInt32(rec);
                    if (length <= 0) break;
                    short major = Marshal.ReadInt16(rec, 4);
                    if (major == 2)
                    {
                        // USN_RECORD_V2
                        long frn = Marshal.ReadInt64(rec, 8) & IdMask;
                        long parent = Marshal.ReadInt64(rec, 16) & IdMask;
                        int attrs = Marshal.ReadInt32(rec, 52);
                        short nameLen = Marshal.ReadInt16(rec, 56);
                        short nameOff = Marshal.ReadInt16(rec, 58);
                        string name = Marshal.PtrToStringUni(rec + nameOff, nameLen / 2);
                        list.Add(new MftRecord(frn, parent, (attrs & 0x10) != 0, name));
                    }
                    offset += length;
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    // ---- dump file used to pass records from the elevated helper to the app
    public static void WriteDump(string file, IReadOnlyList<MftRecord> records)
    {
        using var w = new BinaryWriter(new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16), Encoding.UTF8);
        w.Write("NCMFT1");
        w.Write(records.Count);
        foreach (var r in records)
        {
            w.Write(r.Id);
            w.Write(r.ParentId);
            w.Write(r.IsDirectory);
            w.Write(r.Name);
        }
    }

    public static List<MftRecord>? ReadDump(string file)
    {
        try
        {
            using var r = new BinaryReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16), Encoding.UTF8);
            if (r.ReadString() != "NCMFT1") return null;
            int n = r.ReadInt32();
            var list = new List<MftRecord>(n);
            for (int i = 0; i < n; i++) list.Add(new MftRecord(r.ReadInt64(), r.ReadInt64(), r.ReadBoolean(), r.ReadString()));
            return list;
        }
        catch { return null; }
    }

    /// <summary>Entry point of the elevated helper: --index-mft "C:\=file" "D:\=file"</summary>
    public static int RunHelper(IEnumerable<string> pairs)
    {
        int ok = 0;
        foreach (var p in pairs)
        {
            int eq = p.IndexOf('=');
            if (eq <= 0) continue;
            try
            {
                var records = Enumerate(p[..eq]);
                if (records is null) continue;
                WriteDump(p[(eq + 1)..], records);
                ok++;
            }
            catch { }
        }
        return ok > 0 ? 0 : 1;
    }

    private const uint GENERIC_READ = 0x80000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private const uint FSCTL_ENUM_USN_DATA = 0x000900B3;
    private const int ERROR_HANDLE_EOF = 38;

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_ENUM_DATA_V0
    {
        public long StartFileReferenceNumber;
        public long LowUsn;
        public long HighUsn;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref MFT_ENUM_DATA_V0 input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
