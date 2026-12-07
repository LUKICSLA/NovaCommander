using NovaCommander.Models;
using NovaCommander.Native;

namespace NovaCommander.Services;

/// <summary>Loads shell thumbnails on one STA thread; the most recently requested (visible) items first</summary>
public static class ThumbnailLoader
{
    public const int Size = 160;
    private static readonly object Gate = new();
    private static readonly Stack<FileItem> Pending = new();
    private static readonly SemaphoreSlim Signal = new(0);

    static ThumbnailLoader()
    {
        var t = new Thread(Worker) { IsBackground = true, Name = "ThumbnailWorker", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Queues a thumbnail for an item that just became visible</summary>
    public static void Request(FileItem item)
    {
        if (item.ThumbnailRequested || item.IsParent || item.IsVirtual) return;
        item.ThumbnailRequested = true;
        lock (Gate)
        {
            Pending.Push(item);
            // keep the queue short: items scrolled past long ago are dropped and requested again when visible
            if (Pending.Count > 400)
            {
                var keep = Pending.Take(200).Reverse().ToList();
                foreach (var dropped in Pending.Skip(200)) dropped.ThumbnailRequested = false;
                Pending.Clear();
                foreach (var k in keep) Pending.Push(k);
            }
        }
        Signal.Release();
    }

    private static void Worker()
    {
        while (true)
        {
            Signal.Wait();
            FileItem? item;
            lock (Gate) { if (!Pending.TryPop(out item)) continue; }
            try
            {
                var bmp = ShellThumbnail.Get(item.FullPath, Size, thumbnailOnly: false);
                if (bmp is not null) item.Thumbnail = bmp;
            }
            catch { }
        }
    }
}
