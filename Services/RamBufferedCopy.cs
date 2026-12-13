using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using NovaCommander.Native;

namespace NovaCommander.Services;

/// <summary>
/// Copies a large file through a block of RAM: the source is read in big sequential blocks
/// into memory and written to the target from there.
/// - different drives: reading and writing run at the same time, the reader stays up to the whole buffer ahead
/// - same hard drive (also two partitions of it): the buffer is filled first and then flushed,
///   so the disk does not seek between reading and writing; SSDs always read and write at once
/// Blocks are sector-aligned, so files &gt;= 256 MB can bypass the Windows cache (like COPY_FILE_NO_BUFFERING).
/// </summary>
internal static class RamBufferedCopy
{
    public const int BlockSize = 8 * 1024 * 1024;
    private const int Align = 4096;
    private const FileOptions NoBuffering = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING

    private sealed class Block
    {
        public readonly Memory<byte> Memory;
        public int Length;

        public Block()
        {
            // pinned array + offset = aligned memory without unsafe code
            var raw = GC.AllocateUninitializedArray<byte>(BlockSize + Align, pinned: true);
            long addr = Marshal.UnsafeAddrOfPinnedArrayElement(raw, 0).ToInt64();
            int offset = (int)((Align - addr % Align) % Align);
            Memory = raw.AsMemory(offset, BlockSize);
        }
    }

    // Blocks are reused between files and released after a short idle time
    private static readonly ConcurrentStack<Block> Pool = new();
    private static readonly Timer Trim = new(_ => TrimPool(), null, Timeout.Infinite, Timeout.Infinite);

    // Only ONE RAM-buffered copy runs at a time in the whole process. Other transfers running at the same time
    // ("Start now", drag & drop, several jobs) use CopyFileEx instead of allocating their own buffer,
    // so the total RAM used never exceeds the setting.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Free physical memory that must stay untouched (the larger of 1 GB and 15 % of RAM)</summary>
    private const long MinReserve = 1L << 30;

    /// <summary>Tries to take the RAM buffer for one copy; false = another copy is using it, fall back to CopyFileEx</summary>
    public static bool TryEnter() => Gate.Wait(0);

    public static void Exit() => Gate.Release();

    private static Block Rent() => Pool.TryPop(out var b) ? b : new Block();

    private static void Return(List<Block> blocks, long maxBlocks)
    {
        foreach (var b in blocks)
        {
            if (Pool.Count < maxBlocks) Pool.Push(b); // never keep more than one buffer's worth
        }
        blocks.Clear();
        Trim.Change(15_000, Timeout.Infinite);
    }

    private static void TrimPool()
    {
        if (Pool.IsEmpty) return;
        Pool.Clear();
        // pinned blocks live on the pinned object heap and are freed only by a gen2 collection;
        // without it the memory stays committed long after the copy finished
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }

    /// <summary>Blocks that fit into free physical memory right now, keeping a reserve for Windows and other apps</summary>
    private static long AffordableBlocks()
    {
        if (!Win32.TryGetMemoryStatus(out long totalPhys, out long availPhys)) return long.MaxValue;
        long reserve = Math.Max(MinReserve, totalPhys / 100 * 15);
        long pooled = (long)Pool.Count * BlockSize; // already allocated, reusing them costs nothing
        return Math.Max(0, (availPhys - reserve + pooled) / BlockSize);
    }

    /// <summary>Usable buffer size in bytes: the setting, at most a quarter of the physical memory, whole blocks</summary>
    public static long EffectiveBytes(int settingMb)
    {
        long want = (long)Math.Max(settingMb, 1) * 1024 * 1024;
        long total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (total > 0) want = Math.Min(want, total / 4);
        return Math.Max(BlockSize, want / BlockSize * BlockSize);
    }

    /// <summary>
    /// Copies <paramref name="src"/> to <paramref name="dst"/> (overwrites), keeps timestamps and basic attributes.
    /// <paramref name="progress"/> counts written bytes only, so the speed shown is the real one from the start;
    /// what is read ahead shows in the job as "RAM x/y".
    /// </summary>
    public static async Task CopyAsync(FileJob job, string src, string dst, long len, long bufferBytes, bool sameHardDisk, bool unbuffered,
        Action<long> progress, CancellationToken ct)
    {
        Func<CancellationToken, Task> pausePoint = job.PausePointAsync;
        var attrs = File.GetAttributes(src);
        var created = File.GetCreationTimeUtc(src);
        var written = File.GetLastWriteTimeUtc(src);

        long maxBlocks = Math.Max(1, bufferBytes / BlockSize);
        int count = (int)Math.Max(1, (Math.Min(bufferBytes, len) + BlockSize - 1) / BlockSize);
        long affordable = AffordableBlocks();
        if (affordable < count)
        {
            Log.Info("Copy", $"RAM buffer reduced from {Format.Size((long)count * BlockSize)} to {Format.Size(Math.Max(affordable, 1) * BlockSize)}: low free memory");
            count = (int)Math.Max(1, affordable); // at least one block, a single 8 MB block is always fine
        }
        var blocks = new List<Block>(count);
        Interlocked.Exchange(ref job.RamBuffered, 0);
        job.RamMode = sameHardDisk ? "same HDD" : $"{PhysicalDisk.Describe(src)}→{PhysicalDisk.Describe(dst)}";
        Interlocked.Exchange(ref job.RamCapacity, (long)count * BlockSize);
        bool targetTouched = false; // the target is deleted on failure only after we started replacing it
        var stats = new Stats();
        long started = Stopwatch.GetTimestamp();
        try
        {
            for (int i = 0; i < count; i++) blocks.Add(Rent());

            using (var input = Open(src, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan, unbuffered, 0, out bool inNoBuf))
            {
                if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal); // a hidden target cannot be replaced
                using var output = Open(dst, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, unbuffered, len, out bool outNoBuf);
                targetTouched = true; // from here the old target is gone
                var writer = new Writer(output, outNoBuf, stats);
                stats.Uncached = (inNoBuf ? "read" : "") + (inNoBuf && outNoBuf ? "+" : "") + (outNoBuf ? "write" : "");

                // read/write counters for the "RAM x / y" display
                Action<long> onRead = n => Interlocked.Add(ref job.RamBuffered, n);
                Action<long> onWritten = n => { Interlocked.Add(ref job.RamBuffered, -n); progress(n); };

                if (sameHardDisk)
                    await FillThenFlushAsync(input, inNoBuf, writer, blocks, len, onRead, onWritten, pausePoint, stats, ct).ConfigureAwait(false);
                else
                    await PipelineAsync(input, inNoBuf, writer, blocks, len, onRead, onWritten, pausePoint, stats, ct).ConfigureAwait(false);

                output.Dispose(); // close before the cached handle writes the last partial sector
                writer.WriteTail(dst);
            }

            File.SetCreationTimeUtc(dst, created);
            File.SetLastWriteTimeUtc(dst, written);
            const FileAttributes keep = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System |
                                        FileAttributes.Archive | FileAttributes.NotContentIndexed;
            var a = attrs & keep;
            File.SetAttributes(dst, a == 0 ? FileAttributes.Normal : a);

            LogResult(src, dst, len, (long)count * BlockSize, sameHardDisk, stats, Stopwatch.GetElapsedTime(started).TotalSeconds);
        }
        catch
        {
            if (targetTouched) { try { File.Delete(dst); } catch { } } // no half-written files
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref job.RamCapacity, 0);
            Interlocked.Exchange(ref job.RamBuffered, 0);
            Return(blocks, maxBlocks);
        }
    }

    // ------------------------------------------------------------------ same drive: fill RAM, then write it all
    private static async Task FillThenFlushAsync(SafeFileHandle input, bool inNoBuf, Writer writer, List<Block> blocks, long len,
        Action<long> onRead, Action<long> onWritten, Func<CancellationToken, Task> pausePoint, Stats stats, CancellationToken ct)
    {
        long pos = 0;
        bool eof = false;
        while (!eof && pos < len)
        {
            int filled = 0;
            while (filled < blocks.Count && pos < len)
            {
                ct.ThrowIfCancellationRequested();
                await pausePoint(ct).ConfigureAwait(false);
                var b = blocks[filled];
                b.Length = Fill(input, b, pos, len, inNoBuf, stats);
                if (b.Length == 0) { eof = true; break; }
                pos += b.Length;
                onRead(b.Length);
                filled++;
                if (b.Length < BlockSize) { eof = true; break; }
            }
            for (int i = 0; i < filled; i++)
            {
                ct.ThrowIfCancellationRequested();
                await pausePoint(ct).ConfigureAwait(false);
                var b = blocks[i];
                writer.Write(b);
                onWritten(b.Length);
            }
        }
    }

    // ------------------------------------------------------------------ different drives: read and write at the same time
    private static async Task PipelineAsync(SafeFileHandle input, bool inNoBuf, Writer writer, List<Block> blocks, long len,
        Action<long> onRead, Action<long> onWritten, Func<CancellationToken, Task> pausePoint, Stats stats, CancellationToken ct)
    {
        var free = Channel.CreateUnbounded<Block>();
        var full = Channel.CreateUnbounded<Block>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        foreach (var b in blocks) free.Writer.TryWrite(b);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = linked.Token;

        var reader = Task.Run(async () =>
        {
            try
            {
                long pos = 0;
                while (pos < len)
                {
                    await pausePoint(token).ConfigureAwait(false);
                    var b = await free.Reader.ReadAsync(token).ConfigureAwait(false);
                    b.Length = Fill(input, b, pos, len, inNoBuf, stats);
                    if (b.Length == 0) break; // the file got shorter
                    pos += b.Length;
                    onRead(b.Length);
                    full.Writer.TryWrite(b);
                    if (b.Length < BlockSize) break;
                }
                full.Writer.TryComplete();
            }
            catch (Exception ex) { full.Writer.TryComplete(ex); }
        }, token);

        try
        {
            await foreach (var b in full.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await pausePoint(token).ConfigureAwait(false);
                writer.Write(b);
                onWritten(b.Length);
                free.Writer.TryWrite(b);
            }
            await reader.ConfigureAwait(false);
        }
        catch
        {
            linked.Cancel();
            try { await reader.ConfigureAwait(false); } catch { /* already reported */ }
            throw;
        }
    }

    // ------------------------------------------------------------------ helpers
    /// <summary>Reads one block from <paramref name="pos"/>; fewer bytes only at the end of the file</summary>
    private static int Fill(SafeFileHandle input, Block b, long pos, long len, bool noBuf, Stats stats)
    {
        long t0 = Stopwatch.GetTimestamp();
        try { return FillCore(input, b, pos, len, noBuf); }
        finally { stats.ReadTicks += Stopwatch.GetTimestamp() - t0; } // only the reader thread adds here
    }

    private static int FillCore(SafeFileHandle input, Block b, long pos, long len, bool noBuf)
    {
        var span = b.Memory.Span;
        int want = (int)Math.Min(BlockSize, len - pos);
        if (noBuf) want = (want + Align - 1) / Align * Align; // unbuffered reads must be whole sectors
        int filled = 0;
        while (filled < want)
        {
            int n = RandomAccess.Read(input, span[filled..want], pos + filled);
            if (n <= 0) break;
            filled += n;
            if (noBuf && filled % Align != 0) break; // end of file
        }
        return (int)Math.Min(filled, len - pos);
    }

    private static SafeFileHandle Open(string path, FileMode mode, FileAccess access, FileShare share, FileOptions options,
        bool tryUnbuffered, long prealloc, out bool unbuffered)
    {
        if (tryUnbuffered)
        {
            try
            {
                unbuffered = true;
                return File.OpenHandle(path, mode, access, share, options | NoBuffering, prealloc);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { /* fall back to cached I/O */ }
        }
        unbuffered = false;
        return File.OpenHandle(path, mode, access, share, options, prealloc);
    }

    /// <summary>Time spent reading and writing (each counter has one thread only)</summary>
    private sealed class Stats
    {
        public long ReadTicks;
        public long WriteTicks;
        public string Uncached = "";
    }

    /// <summary>
    /// Log line for comparing with CopyFileEx: total speed plus how fast each side was while busy.
    /// The side that was busy almost all the time is the bottleneck.
    /// </summary>
    private static void LogResult(string src, string dst, long len, long buffer, bool sameHardDisk, Stats s, double secs)
    {
        double read = (double)s.ReadTicks / Stopwatch.Frequency, write = (double)s.WriteTicks / Stopwatch.Frequency;
        string mode = sameHardDisk ? "same HDD, fill then write" : $"{PhysicalDisk.Describe(src)}->{PhysicalDisk.Describe(dst)}, parallel";
        static string Side(string name, long len, double busy, double total) =>
            $"{name} {Format.Speed(len / Math.Max(busy, 0.001))} (busy {Math.Min(100, busy / Math.Max(total, 0.001) * 100):0}%)";
        Log.Info("Copy", $"RAM {Format.Size(len)} {src} -> {dst} | {secs:0.0} s, {Format.Speed(len / Math.Max(secs, 0.001))}" +
                         $" | {mode} | buffer {Format.Size(buffer)}" + (s.Uncached.Length > 0 ? $" | uncached {s.Uncached}" : "") +
                         $" | {Side("read", len, read, secs)}, {Side("write", len, write, secs)}");
    }

    /// <summary>Sequential writer; with unbuffered output the last partial sector is written afterwards through the cache</summary>
    private sealed class Writer
    {
        private readonly SafeFileHandle _h;
        private readonly bool _noBuf;
        private long _pos;
        private byte[]? _tail;
        private long _tailPos;

        private readonly Stats _stats;

        public Writer(SafeFileHandle h, bool noBuf, Stats stats) { _h = h; _noBuf = noBuf; _stats = stats; }

        public void Write(Block b)
        {
            long t0 = Stopwatch.GetTimestamp();
            try { WriteCore(b); }
            finally { _stats.WriteTicks += Stopwatch.GetTimestamp() - t0; } // only the writer thread adds here
        }

        private void WriteCore(Block b)
        {
            var data = b.Memory[..b.Length];
            if (_noBuf && b.Length % Align != 0)
            {
                int head = b.Length / Align * Align;
                if (head > 0) RandomAccess.Write(_h, data.Span[..head], _pos);
                _tail = data[head..].ToArray();
                _tailPos = _pos + head;
            }
            else RandomAccess.Write(_h, data.Span, _pos);
            _pos += b.Length;
        }

        public void WriteTail(string path)
        {
            if (_tail is null) return;
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.None);
            RandomAccess.Write(h, _tail, _tailPos);
        }
    }
}
