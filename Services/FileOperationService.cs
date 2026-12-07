using NovaCommander.Native;

namespace NovaCommander.Services;

public enum ConflictChoice { Overwrite, OverwriteAll, Skip, SkipAll, OverwriteOlderAll, Cancel }

/// <summary>
/// Multithreaded file operations:
/// - small files (&lt; 16 MB) in parallel
/// - large files sequentially via CopyFileEx with progress, or through a RAM buffer when enabled in settings
/// - huge files (&gt; 256 MB) unbuffered, bypassing the Windows file cache
/// - move on the same drive = instant rename
/// </summary>
public sealed partial class FileOperationService
{
    private const long SmallFileLimit = 16L * 1024 * 1024;
    private const long NoBufferLimit = 256L * 1024 * 1024;

    public int Parallelism { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    /// <summary>RAM buffer for large files (&gt;= 16 MB) in bytes; 0 = off (CopyFileEx)</summary>
    public static long RamBufferBytes { get; set; }

    public delegate Task<ConflictChoice> ConflictResolver(string source, string target);

    // ======================================================================= COPY / MOVE
    public Task CopyOrMoveAsync(FileJob job, IReadOnlyList<string> sources, string destDir, bool move, ConflictResolver resolver,
        bool verify = false)
        => Task.Run(async () =>
        {
            var ct = job.Cts.Token;
            try
            {
                await RunCopyAsync(job, sources, destDir, move, resolver, verify, ct).ConfigureAwait(false);
                job.Complete(cancelled: false);
            }
            catch (OperationCanceledException) { job.Complete(cancelled: true); }
            catch (Exception ex) { job.AddError(ex.Message); job.Complete(cancelled: false); }
        });

    internal sealed class ConflictState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public ConflictChoice? Global; // OverwriteAll / SkipAll / OverwriteOlderAll
    }

    private async Task RunCopyAsync(FileJob job, IReadOnlyList<string> sources, string destDir, bool move,
        ConflictResolver resolver, bool verify, CancellationToken ct)
    {
        long weight = verify ? 2 : 1;
        job.Phase = "Scanning files...";
        var files = new List<(string Src, string Dst, long Len)>(1024);
        var dirs = new List<string>();
        var sourceDirsToRemove = new List<string>();
        var conflicts = new ConflictState();

        foreach (var raw in sources)
        {
            ct.ThrowIfCancellationRequested();
            string src = Path.TrimEndingDirectorySeparator(raw);
            string name = Path.GetFileName(src);
            string dst = Path.Combine(destDir, name);
            bool isDir = Directory.Exists(src);

            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
            {
                job.AddError($"{name}: source and destination are the same.");
                continue;
            }
            if (isDir && (dst + "\\").StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase))
            {
                job.AddError($"{name}: a folder cannot be copied into itself.");
                continue;
            }

            // --- Fast path: move within the same drive = rename ---
            if (move && SameVolume(src, destDir))
            {
                try
                {
                    if (isDir && !Directory.Exists(dst)) { Directory.Move(src, dst); continue; }
                    if (!isDir)
                    {
                        if (File.Exists(dst))
                        {
                            var choice = await ResolveAsync(conflicts, resolver, src, dst).ConfigureAwait(false);
                            if (choice == ConflictChoice.Cancel) throw new OperationCanceledException();
                            if (!ShouldOverwrite(choice, src, dst)) continue;
                            ClearReadOnly(dst);
                        }
                        File.Move(src, dst, overwrite: true);
                        continue;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (IOException) { /* different mount point -> copy + delete */ }
            }

            if (isDir)
            {
                dirs.Add(dst);
                int prefix = src.Length + 1;
                foreach (var e in DirectoryReader.Walk(src))
                {
                    ct.ThrowIfCancellationRequested();
                    string target = Path.Combine(dst, e.FullPath[prefix..]);
                    if (e.IsDirectory) dirs.Add(target);
                    else
                    {
                        files.Add((e.FullPath, target, e.Length));
                        job.TotalBytes += e.Length * weight;
                        job.TotalFiles++;
                    }
                }
                if (move) sourceDirsToRemove.Add(src);
            }
            else if (File.Exists(src))
            {
                long len = new FileInfo(src).Length;
                files.Add((src, dst, len));
                job.TotalBytes += len * weight;
                job.TotalFiles++;
            }
        }

        // --- Folders (parents before children) ---
        job.Phase = "Creating folders...";
        foreach (var d in dirs)
        {
            ct.ThrowIfCancellationRequested();
            try { Directory.CreateDirectory(d); }
            catch (Exception ex) { job.AddError($"{d}: {ex.Message}"); }
        }

        job.Phase = (move ? "Moving" : "Copying") + (verify ? " and verifying..." : "...");

        // --- Small files in parallel ---
        var small = files.Where(f => f.Len < SmallFileLimit).ToList();
        var large = files.Where(f => f.Len >= SmallFileLimit).ToList();

        await Parallel.ForEachAsync(small,
            new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (f, token) => await CopyOneAsync(job, f.Src, f.Dst, f.Len, move, false, conflicts, resolver, token, verify).ConfigureAwait(false))
            .ConfigureAwait(false);

        // --- Large files sequentially (a sequential stream is fastest for the disk) ---
        foreach (var f in large)
        {
            ct.ThrowIfCancellationRequested();
            await CopyOneAsync(job, f.Src, f.Dst, f.Len, move, true, conflicts, resolver, ct, verify).ConfigureAwait(false);
        }

        // --- After a move, remove empty source folders (deepest first) ---
        if (move)
        {
            foreach (var root in sourceDirsToRemove)
            {
                var sub = DirectoryReader.Walk(root).Where(e => e.IsDirectory).Select(e => e.FullPath)
                    .OrderByDescending(p => p.Length).ToList();
                sub.Add(root);
                foreach (var d in sub)
                {
                    try { Directory.Delete(d, recursive: false); } catch { /* not empty (skipped files) */ }
                }
            }
        }
    }

    internal static async Task CopyOneAsync(FileJob job, string src, string dst, long len, bool move, bool withProgress,
        ConflictState conflicts, ConflictResolver resolver, CancellationToken ct, bool verify = false)
    {
        long weight = verify ? 2 : 1; // verification reads the file once more
        long accounted = 0;
        void Account(long n) { Interlocked.Add(ref accounted, n); Interlocked.Add(ref job.BytesDone, n); } // may run on 2 threads (RAM copy)
        try
        {
            await job.PausePointAsync(ct).ConfigureAwait(false);
            if (File.Exists(dst))
            {
                var choice = await ResolveAsync(conflicts, resolver, src, dst).ConfigureAwait(false);
                if (choice == ConflictChoice.Cancel) { job.Cts.Cancel(); throw new OperationCanceledException(); }
                if (!ShouldOverwrite(choice, src, dst))
                {
                    Account(len * weight);
                    Interlocked.Increment(ref job.FilesDone);
                    return;
                }
                ClearReadOnly(dst);
            }

            long ramBytes = RamBufferBytes;
            if (withProgress && ramBytes > 0 && len >= SmallFileLimit)
            {
                long copied = 0;
                try
                {
                    await RamBufferedCopy.CopyAsync(src, dst, len, ramBytes, SameVolume(src, dst), len >= NoBufferLimit,
                        n => { Interlocked.Add(ref copied, n); Account(n); }, job.PausePointAsync, ct).ConfigureAwait(false);
                }
                catch
                {
                    TryDelete(dst); // no half-written files
                    throw;
                }
                Account(len - Interlocked.Read(ref copied));
            }
            else
            {
                long reported = 0;
                Win32.CopyProgressRoutine? cb = null;
                if (withProgress)
                {
                    cb = (total, transferred, _, _, _, _, _, _, _) =>
                    {
                        long delta = transferred - reported;
                        reported = transferred;
                        Account(delta);
                        try { job.PausePoint(ct); } // blocking here pauses the kernel copy
                        catch (OperationCanceledException) { return Win32.PROGRESS_CANCEL; }
                        return ct.IsCancellationRequested ? Win32.PROGRESS_CANCEL : Win32.PROGRESS_CONTINUE;
                    };
                }

                uint flags = len >= NoBufferLimit ? Win32.COPY_FILE_NO_BUFFERING : 0;
                try
                {
                    Win32.CopyFile(src, dst, cb, flags);
                }
                catch (OperationCanceledException)
                {
                    TryDelete(dst); // no half-written files
                    throw;
                }
                GC.KeepAlive(cb);
                Account(len - reported);
            }

            if (verify)
            {
                await job.PausePointAsync(ct).ConfigureAwait(false);
                ulong a = Hashing.XxHashFile(src, ct);
                ulong b = Hashing.XxHashFileUncached(dst, ct);
                Account(len);
                if (a != b)
                {
                    TryDelete(dst);
                    throw new IOException("verification failed - the copy differs from the source and was removed");
                }
            }

            if (move)
            {
                ClearReadOnly(src);
                File.Delete(src);
            }
            Interlocked.Increment(ref job.FilesDone);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            job.AddError($"{src}: {LockInfo.Describe(ex, src, dst)}");
            Interlocked.Add(ref job.BytesDone, Math.Max(0, len * weight - accounted));
            Interlocked.Increment(ref job.FilesDone);
        }
    }

    private static async Task<ConflictChoice> ResolveAsync(ConflictState s, ConflictResolver resolver, string src, string dst)
    {
        if (s.Global is { } g) return g;
        await s.Gate.WaitAsync().ConfigureAwait(false); // one dialog at a time
        try
        {
            if (s.Global is { } g2) return g2;
            var choice = await resolver(src, dst).ConfigureAwait(false);
            if (choice is ConflictChoice.OverwriteAll or ConflictChoice.SkipAll or ConflictChoice.OverwriteOlderAll)
                s.Global = choice;
            return choice;
        }
        finally { s.Gate.Release(); }
    }

    private static bool ShouldOverwrite(ConflictChoice c, string src, string dst) => c switch
    {
        ConflictChoice.Overwrite or ConflictChoice.OverwriteAll => true,
        ConflictChoice.OverwriteOlderAll => File.GetLastWriteTimeUtc(dst) < File.GetLastWriteTimeUtc(src),
        _ => false
    };

    // ======================================================================= DELETE
    public Task DeleteAsync(FileJob job, IReadOnlyList<string> paths, bool permanent)
        => Task.Run(async () =>
        {
            var ct = job.Cts.Token;
            try
            {
                if (!permanent)
                {
                    job.Phase = "Moving to Recycle Bin...";
                    await RunSta(() => Win32.SendToRecycleBin(paths)).ConfigureAwait(false);
                }
                else
                {
                    DeletePermanent(job, paths, ct);
                }
                job.Complete(cancelled: false);
            }
            catch (OperationCanceledException) { job.Complete(cancelled: true); }
            catch (Exception ex) { job.AddError(ex.Message); job.Complete(cancelled: false); }
        });

    private void DeletePermanent(FileJob job, IReadOnlyList<string> paths, CancellationToken ct)
    {
        job.Phase = "Scanning...";
        var files = new List<string>();
        var dirs = new List<string>();

        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                bool isLink = (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0;
                if (!isLink)
                {
                    foreach (var e in DirectoryReader.Walk(p))
                    {
                        ct.ThrowIfCancellationRequested();
                        (e.IsDirectory ? dirs : files).Add(e.FullPath);
                    }
                }
                dirs.Add(p);
            }
            else files.Add(p);
        }

        job.TotalFiles = files.Count + dirs.Count;
        job.Phase = "Deleting...";

        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct }, f =>
        {
            job.PausePoint(ct);
            try { ClearReadOnly(f); File.Delete(f); }
            catch (Exception ex) { job.AddError($"{f}: {LockInfo.Describe(ex, f)}"); }
            Interlocked.Increment(ref job.FilesDone);
        });

        foreach (var d in dirs.OrderByDescending(x => x.Length))
        {
            job.PausePoint(ct);
            try
            {
                var di = new DirectoryInfo(d);
                if ((di.Attributes & FileAttributes.ReadOnly) != 0) di.Attributes &= ~FileAttributes.ReadOnly;
                di.Delete(false);
            }
            catch (Exception ex) { job.AddError($"{d}: {ex.Message}"); }
            Interlocked.Increment(ref job.FilesDone);
        }
    }

    // ======================================================================= helpers
    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void ClearReadOnly(string path)
    {
        try
        {
            var a = File.GetAttributes(path);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
        }
        catch { }
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    public static Task RunSta(Action action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }
}
