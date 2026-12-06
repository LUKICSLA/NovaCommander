using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NovaCommander.Models;
using NovaCommander.Native;

namespace NovaCommander.Services;

/// <summary>Icons loaded on one STA thread and cached per extension; exe/lnk/ico get per-file icons</summary>
public static class IconCache
{
    private static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "lnk", "ico", "url", "cur", "ani", "scr", "msc", "appref-ms", "cpl"
    };

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<(FileItem Item, string Key, CancellationToken Ct)> Queue = new();

    static IconCache()
    {
        var t = new Thread(Worker) { IsBackground = true, Name = "IconWorker", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private static string KeyFor(FileItem item)
    {
        if (item.IsParent) return "<parent>";
        if (item.IsDirectory) return "<dir>";
        if (item.Extension.Length == 0) return "<noext>";
        return PerFileExtensions.Contains(item.Extension) && !item.IsVirtual ? item.FullPath : "." + item.Extension;
    }

    /// <summary>Uses a cached icon or queues loading</summary>
    public static void Assign(FileItem item, CancellationToken ct)
    {
        var key = KeyFor(item);
        if (Cache.TryGetValue(key, out var img)) { item.Icon = img; return; }
        Queue.Add((item, key, ct));
    }

    private static void Worker()
    {
        foreach (var (item, key, ct) in Queue.GetConsumingEnumerable())
        {
            if (ct.IsCancellationRequested) continue;
            if (!Cache.TryGetValue(key, out var img))
            {
                img = Load(item, key);
                if (!PerFileExtensions.Contains(item.Extension) || item.IsDirectory) Cache[key] = img;
                else if (Cache.Count < 20_000) Cache[key] = img;
            }
            item.Icon = img; // PropertyChanged off the UI thread is safe for WPF bindings
        }
    }

    private static ImageSource? Load(FileItem item, string key)
    {
        var info = new Win32.SHFILEINFO();
        uint flags = Win32.SHGFI_ICON | Win32.SHGFI_SMALLICON;
        string path;
        uint attrs;

        if (key == "<dir>" || key == "<parent>")
        {
            path = "folder"; attrs = Win32.FILE_ATTRIBUTE_DIRECTORY; flags |= Win32.SHGFI_USEFILEATTRIBUTES;
        }
        else if (key.StartsWith('.') && !key.Contains('\\') || key == "<noext>")
        {
            path = "file" + (key == "<noext>" ? "" : key); attrs = Win32.FILE_ATTRIBUTE_NORMAL; flags |= Win32.SHGFI_USEFILEATTRIBUTES;
        }
        else
        {
            path = item.FullPath; attrs = 0;
        }

        IntPtr r = Win32.SHGetFileInfo(path, attrs, ref info, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(), flags);
        if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze(); // frozen: shareable across threads
            return src;
        }
        catch { return null; }
        finally { Win32.DestroyIcon(info.hIcon); }
    }
}
