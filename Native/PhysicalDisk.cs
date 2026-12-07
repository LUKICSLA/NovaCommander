using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NovaCommander.Native;

/// <summary>Which physical disk a path is on and whether it is a spinning hard drive</summary>
internal static class PhysicalDisk
{
    /// <param name="Id">device type + device number; the same for all partitions of one disk</param>
    /// <param name="SeekPenalty">true = hard drive, false = SSD, null = unknown</param>
    public readonly record struct Disk(long Id, bool? SeekPenalty);

    private static readonly ConcurrentDictionary<string, Disk?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Disk? Of(string path)
    {
        string? root;
        try { root = Path.GetPathRoot(Path.GetFullPath(path)); }
        catch { return null; }
        if (root is null || root.Length < 2 || root[1] != ':') return null; // network share
        return Cache.GetOrAdd(root[..2].ToUpperInvariant(), Query);
    }

    /// <summary>Both paths are on the same hard drive (also two partitions of it): reading and writing at once makes it seek</summary>
    public static bool SameHardDisk(string a, string b)
        => Of(a) is { } x && Of(b) is { } y && x.Id == y.Id && x.SeekPenalty == true;

    /// <summary>Short text for the progress line, e.g. "HDD -> SSD"</summary>
    public static string Describe(string path) => Of(path)?.SeekPenalty switch
    {
        true => "HDD",
        false => "SSD",
        _ => "drive"
    };

    private static Disk? Query(string drive)
    {
        try
        {
            using var h = CreateFile(@"\\.\" + drive, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return null;
            if (!DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0,
                    out STORAGE_DEVICE_NUMBER num, Marshal.SizeOf<STORAGE_DEVICE_NUMBER>(), out _, IntPtr.Zero))
                return null; // e.g. a volume spanning several disks

            bool? seek = null;
            var q = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = 0 };
            if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, ref q, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    out DEVICE_SEEK_PENALTY_DESCRIPTOR d, Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(), out _, IntPtr.Zero))
                seek = d.IncursSeekPenalty != 0;

            return new Disk(((long)num.DeviceType << 32) | num.DeviceNumber, seek);
        }
        catch { return null; }
    }

    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D1080;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_NUMBER { public uint DeviceType; public uint DeviceNumber; public uint PartitionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public byte AdditionalParameters; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR { public uint Version; public uint Size; public byte IncursSeekPenalty; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize,
        out STORAGE_DEVICE_NUMBER outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref STORAGE_PROPERTY_QUERY inBuf, int inSize,
        out DEVICE_SEEK_PENALTY_DESCRIPTOR outBuf, int outSize, out int returned, IntPtr overlapped);
}
