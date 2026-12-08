using System.Buffers;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using NovaCommander.Services.Arma;
using NovaCommander.Services.Vfs;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace NovaCommander.Services;

public enum ArchiveFormat { Zip, Tar, TarGz, TarBz2, Pbo }

public sealed partial class FileOperationService
{
    private const int StreamBuffer = 1 << 20;

    private static Task RunJob(FileJob job, Func<CancellationToken, Task> work) => Task.Run(async () =>
    {
        try
        {
            await work(job.Cts.Token).ConfigureAwait(false);
            job.Complete(cancelled: false);
        }
        catch (OperationCanceledException) { job.Complete(cancelled: true); }
        catch (Exception ex) { job.AddError(ex.Message); job.Complete(cancelled: false); }
    });

    /// <summary>Runs work that reports into the job itself (e.g. an external tool)</summary>
    public Task RunExternalAsync(FileJob job, Func<CancellationToken, Task> work) => RunJob(job, work);

    private static async Task CopyStreamAsync(Stream input, Stream output, FileJob job, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(StreamBuffer);
        try
        {
            int n;
            while ((n = await input.ReadAsync(buf.AsMemory(0, StreamBuffer), ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                Interlocked.Add(ref job.BytesDone, n);
                await job.PausePointAsync(ct).ConfigureAwait(false);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    // ======================================================================= transfers between VFSs (FTP/SFTP/archive/local)
    public Task TransferAsync(FileJob job, IVfs src, IReadOnlyList<(string Path, bool IsDir)> sources, IVfs dst, string destDir,
        bool move, ConflictResolver resolver) => RunJob(job, async ct =>
    {
        try { await TransferCoreAsync(job, src, sources, dst, destDir, move, resolver, ct).ConfigureAwait(false); }
        catch
        {
            dst.DiscardChanges();
            src.DiscardChanges();
            throw;
        }
        await CommitVfsAsync(job, dst, ct).ConfigureAwait(false);
        if (!ReferenceEquals(src, dst)) await CommitVfsAsync(job, src, ct).ConfigureAwait(false);
    });

    /// <summary>Saves buffered archive changes at the end of an operation</summary>
    private static async Task CommitVfsAsync(FileJob job, IVfs vfs, CancellationToken ct)
    {
        if (!vfs.HasPendingChanges) return;
        job.Phase = "Saving " + vfs.DisplayName + "...";
        try { await vfs.CommitAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            job.AddError($"{vfs.DisplayName}: the changes could not be saved - {ex.Message}");
        }
    }

    private async Task TransferCoreAsync(FileJob job, IVfs src, IReadOnlyList<(string Path, bool IsDir)> sources, IVfs dst, string destDir,
        bool move, ConflictResolver resolver, CancellationToken ct)
    {
        job.Phase = "Scanning...";
        var files = new List<(string Src, string Dst, long Len, DateTime Mod)>();
        var dirs = new List<string>();
        var rootsToDelete = new List<string>();
        var conflicts = new ConflictState();
        bool sameRemote = ReferenceEquals(src, dst) && src.IsRemote;

        foreach (var (path, isDir) in sources)
        {
            ct.ThrowIfCancellationRequested();
            string name = src.GetName(path);
            string target = dst.Combine(destDir, name);

            if (move && ReferenceEquals(src, dst) && src.CanWrite)
            {
                await src.RenameAsync(path, target, ct).ConfigureAwait(false); // move on the same server = rename
                continue;
            }
            if (isDir)
            {
                dirs.Add(target);
                foreach (var e in await src.WalkAsync(path, ct).ConfigureAwait(false))
                {
                    var t = dst.CombineRelative(target, e.Relative);
                    if (e.IsDirectory) dirs.Add(t);
                    else
                    {
                        files.Add((e.Path, t, e.Length, e.Modified));
                        job.TotalBytes += e.Length;
                        job.TotalFiles++;
                    }
                }
                if (move) rootsToDelete.Add(path);
            }
            else
            {
                long len = 0;
                DateTime mod = DateTime.MinValue;
                var parent = src.GetParent(path);
                if (parent is not null)
                {
                    try
                    {
                        var info = (await src.ListAsync(parent, true, ct).ConfigureAwait(false)).FirstOrDefault(i => i.Name == name);
                        if (info is not null) { len = Math.Max(0, info.Size); mod = info.Modified; }
                    }
                    catch { }
                }
                files.Add((path, target, len, mod));
                job.TotalBytes += len;
                job.TotalFiles++;
            }
        }

        job.Phase = "Creating folders...";
        foreach (var d in dirs)
        {
            try { await dst.CreateDirectoryAsync(d, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{d}: {ex.Message}"); }
        }

        job.Phase = move ? "Moving..." : "Transferring...";
        int failed = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await dst.ExistsAsync(f.Dst, ct).ConfigureAwait(false))
                {
                    var choice = await ResolveAsync(conflicts, resolver, f.Src, f.Dst).ConfigureAwait(false);
                    if (choice == ConflictChoice.Cancel) throw new OperationCanceledException();
                    bool overwrite = choice is ConflictChoice.Overwrite or ConflictChoice.OverwriteAll ||
                                     (choice == ConflictChoice.OverwriteOlderAll && dst is LocalVfs && File.GetLastWriteTime(f.Dst) < f.Mod);
                    if (!overwrite)
                    {
                        Interlocked.Add(ref job.BytesDone, f.Len);
                        Interlocked.Increment(ref job.FilesDone);
                        failed++;
                        continue;
                    }
                }

                if (sameRemote)
                {
                    // same FTP connection: copy via a temp file
                    var tmp = Path.GetTempFileName();
                    try
                    {
                        await using (var i = await src.OpenReadAsync(f.Src, ct).ConfigureAwait(false))
                        await using (var o = File.Create(tmp))
                            await CopyStreamAsync(i, o, job, ct).ConfigureAwait(false);
                        Interlocked.Add(ref job.BytesDone, -f.Len);
                        await using var i2 = File.OpenRead(tmp);
                        var o2 = await dst.CreateAsync(f.Dst, f.Len, ct).ConfigureAwait(false);
                        await CopyStreamAsync(i2, o2, job, ct).ConfigureAwait(false);
                        await FinishWrite(o2, ct).ConfigureAwait(false);
                    }
                    finally { File.Delete(tmp); }
                }
                else
                {
                    await using (var input = await src.OpenReadAsync(f.Src, ct).ConfigureAwait(false))
                    {
                        var output = await dst.CreateAsync(f.Dst, f.Len, ct).ConfigureAwait(false);
                        try { await CopyStreamAsync(input, output, job, ct).ConfigureAwait(false); }
                        catch { await output.DisposeAsync().ConfigureAwait(false); throw; }
                        await FinishWrite(output, ct).ConfigureAwait(false);
                    }
                }
                if (f.Mod > DateTime.MinValue) await dst.SetModifiedAsync(f.Dst, f.Mod, ct).ConfigureAwait(false);
                if (move && src.CanWrite) await src.DeleteAsync(f.Src, false, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                job.AddError($"{f.Src}: {ex.Message}");
            }
            Interlocked.Increment(ref job.FilesDone);
        }

        if (move && failed == 0 && src.CanWrite)
            foreach (var r in rootsToDelete)
                try { await src.DeleteAsync(r, true, ct).ConfigureAwait(false); } catch (Exception ex) { job.AddError($"{r}: {ex.Message}"); }
    }

    private static async Task FinishWrite(Stream s, CancellationToken ct)
    {
        if (s is ReleasingStream rs) await rs.CompleteAsync(ct).ConfigureAwait(false);
        else if (s is ArchiveVfs.PendingStream ps) await ps.CompleteAsync(ct).ConfigureAwait(false);
        else
        {
            await s.FlushAsync(ct).ConfigureAwait(false);
            await s.DisposeAsync().ConfigureAwait(false);
        }
    }

    public Task VfsDeleteAsync(FileJob job, IVfs vfs, IReadOnlyList<(string Path, bool IsDir)> items) => RunJob(job, async ct =>
    {
        job.TotalFiles = items.Count;
        job.Phase = "Deleting...";
        try
        {
            foreach (var (p, d) in items)
            {
                await job.PausePointAsync(ct).ConfigureAwait(false);
                try { await vfs.DeleteAsync(p, d, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{p}: {ex.Message}"); }
                Interlocked.Increment(ref job.FilesDone);
            }
        }
        catch { vfs.DiscardChanges(); throw; }
        await CommitVfsAsync(job, vfs, ct).ConfigureAwait(false);
    });

    /// <summary>Copies source/target pairs for sync, small files in parallel</summary>
    public Task CopyPairsAsync(FileJob job, IReadOnlyList<(string Src, string Dst)> pairs, ConflictResolver resolver) => RunJob(job, async ct =>
    {
        var list = new List<(string Src, string Dst, long Len)>();
        foreach (var (s, d) in pairs)
        {
            long len = new FileInfo(s).Length;
            list.Add((s, d, len));
            job.TotalBytes += len;
            job.TotalFiles++;
        }
        foreach (var dir in list.Select(p => Path.GetDirectoryName(p.Dst)!).Distinct(StringComparer.OrdinalIgnoreCase))
            Directory.CreateDirectory(dir);
        job.Phase = "Synchronizing...";
        var conflicts = new ConflictState();
        int parallel = list.Count > 0 ? EffectiveParallelism(list[0].Src, list[0].Dst) : Parallelism;
        await Parallel.ForEachAsync(list.Where(f => f.Len < SmallFileLimit),
            new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct },
            async (f, t) => await CopyOneAsync(job, f.Src, f.Dst, f.Len, false, false, conflicts, resolver, t).ConfigureAwait(false))
            .ConfigureAwait(false);
        foreach (var f in list.Where(f => f.Len >= SmallFileLimit))
            await CopyOneAsync(job, f.Src, f.Dst, f.Len, false, true, conflicts, resolver, ct).ConfigureAwait(false);
    });

    // ======================================================================= packing
    public Task PackAsync(FileJob job, IReadOnlyList<string> sources, string archive, ArchiveFormat fmt, CompressionLevel level) => RunJob(job, async ct =>
    {
        job.Phase = "Scanning...";
        var entries = new List<(string Full, string Rel, bool Dir, long Len)>();
        // a PBO of one folder holds the folder's contents (the addon root)
        bool flat = fmt == ArchiveFormat.Pbo && sources.Count == 1;
        foreach (var s in sources)
        {
            var src = Path.TrimEndingDirectorySeparator(s);
            var name = Path.GetFileName(src);
            if (Directory.Exists(src))
            {
                if (!flat) entries.Add((src, name, true, 0));
                int prefix = src.Length + 1;
                foreach (var e in DirectoryReader.Walk(src))
                {
                    var rel = e.FullPath[prefix..].Replace('\\', '/');
                    entries.Add((e.FullPath, flat ? rel : name + "/" + rel, e.IsDirectory, e.Length));
                    if (!e.IsDirectory) { job.TotalBytes += e.Length; job.TotalFiles++; }
                }
            }
            else
            {
                long len = new FileInfo(src).Length;
                entries.Add((src, name, false, len));
                job.TotalBytes += len;
                job.TotalFiles++;
            }
        }

        job.Phase = "Packing...";
        try
        {
            await using var fs = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            if (fmt == ArchiveFormat.Pbo)
                await WritePboAsync(fs, entries, job, ct).ConfigureAwait(false);
            else if (fmt == ArchiveFormat.Zip)
            {
                using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true);
                foreach (var e in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.Dir) { zip.CreateEntry(e.Rel + "/"); continue; }
                    try
                    {
                        var entry = zip.CreateEntry(e.Rel, level);
                        var mt = File.GetLastWriteTime(e.Full);
                        if (mt.Year is >= 1980 and <= 2107) entry.LastWriteTime = mt;
                        await using var input = new FileStream(e.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
                        await using var output = entry.Open();
                        await CopyStreamAsync(input, output, job, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{e.Full}: {ex.Message}"); }
                    Interlocked.Increment(ref job.FilesDone);
                }
            }
            else
            {
                Stream target = fmt switch
                {
                    ArchiveFormat.TarGz => new GZipStream(fs, level, leaveOpen: true),
                    ArchiveFormat.TarBz2 => new SharpCompress.Compressors.BZip2.BZip2Stream(fs, SharpCompress.Compressors.CompressionMode.Compress, false),
                    _ => fs
                };
                bool compressed = fmt is ArchiveFormat.TarGz or ArchiveFormat.TarBz2;
                await using (var tw = new TarWriter(target, TarEntryFormat.Pax, leaveOpen: !compressed))
                {
                    foreach (var e in entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (e.Dir)
                        {
                            await tw.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, e.Rel + "/"), ct).ConfigureAwait(false);
                            continue;
                        }
                        try
                        {
                            await using var input = new FileStream(e.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
                            var counting = new ProgressStream(input, job);
                            var entry = new PaxTarEntry(TarEntryType.RegularFile, e.Rel)
                            {
                                DataStream = counting,
                                ModificationTime = File.GetLastWriteTimeUtc(e.Full)
                            };
                            await tw.WriteEntryAsync(entry, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{e.Full}: {ex.Message}"); }
                        Interlocked.Increment(ref job.FilesDone);
                    }
                }
                if (compressed) target.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(archive); } catch { }
            throw;
        }
        catch (Exception) when (fmt == ArchiveFormat.Pbo)
        {
            try { File.Delete(archive); } catch { } // a PBO with a broken entry would crash the game
            throw;
        }
    });

    /// <summary>Arma 3 PBO: $PBOPREFIX$ (prefix or key=value lines) goes to the header, files stored uncompressed</summary>
    private static async Task WritePboAsync(Stream fs, List<(string Full, string Rel, bool Dir, long Len)> entries, FileJob job, CancellationToken ct)
    {
        var files = entries.Where(e => !e.Dir).ToList();
        var props = new List<KeyValuePair<string, string>>();
        foreach (var pf in files.Where(f => PboFile.IsPrefixFile(f.Rel)).ToList())
        {
            if (props.Count == 0) props = PboFile.ParsePrefixFile(await File.ReadAllTextAsync(pf.Full, ct).ConfigureAwait(false));
            files.Remove(pf);
            Interlocked.Add(ref job.BytesDone, pf.Len);
            Interlocked.Increment(ref job.FilesDone);
        }
        var big = files.FirstOrDefault(f => f.Len > uint.MaxValue);
        if (big.Full is not null) throw new IOException($"{big.Full}: files over 4 GB can't be stored in a PBO");

        var w = new PboWriter(fs);
        w.WriteHeader(props, files.Select(f => new PboWriteEntry(f.Rel.Replace('/', '\\'), (uint)f.Len,
            (uint)Math.Clamp(new DateTimeOffset(File.GetLastWriteTimeUtc(f.Full)).ToUnixTimeSeconds(), 0, uint.MaxValue))).ToList());
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            long start = w.Written;
            await using (var input = new FileStream(f.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan))
                await CopyStreamAsync(input, w.Body, job, ct).ConfigureAwait(false);
            // the header already holds the size
            if (w.Written - start != f.Len) throw new IOException($"{f.Full}: the file changed while packing");
            Interlocked.Increment(ref job.FilesDone);
        }
        w.Finish();
    }

    // ======================================================================= extracting
    private static string? SafeTarget(string destRoot, string entryName)
    {
        char sep = Path.DirectorySeparatorChar;
        var rel = entryName.Replace('/', sep).Replace('\\', sep).TrimStart(sep);
        if (rel.Length == 0) return null;
        var full = Path.GetFullPath(Path.Combine(destRoot, rel));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destRoot)) + sep;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null; // zip slip protection
    }

    /// <summary>"name.tar.bz2" -> "name"</summary>
    public static string ArchiveBaseName(string fileName)
    {
        foreach (var e in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.lz" })
            if (fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return fileName[..^e.Length];
        return Path.GetFileNameWithoutExtension(fileName);
    }

    public Task ExtractAsync(FileJob job, IReadOnlyList<string> archives, string destDir, bool subfolder, ConflictResolver resolver,
        IReadOnlyDictionary<string, string>? passwords = null) => RunJob(job, async ct =>
    {
        var conflicts = new ConflictState();
        foreach (var a in archives) job.TotalBytes += new FileInfo(a).Length;

        foreach (var archive in archives)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(archive);
            string baseName = ArchiveBaseName(name);
            string root = subfolder ? Path.Combine(destDir, baseName) : destDir;
            Directory.CreateDirectory(root);
            long archiveLen = new FileInfo(archive).Length;
            long before = Interlocked.Read(ref job.BytesDone);
            job.Phase = "Extracting " + name + "...";

            async Task<bool> PrepareTarget(string target, string source)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target)) return true;
                var c = await ResolveAsync(conflicts, resolver, source, target).ConfigureAwait(false);
                if (c == ConflictChoice.Cancel) throw new OperationCanceledException();
                return c is ConflictChoice.Overwrite or ConflictChoice.OverwriteAll or ConflictChoice.OverwriteOlderAll;
            }

            if (ArchiveVfs.IsSharpArchive(archive) || ArchiveVfs.IsSingleCompressed(archive))
            {
                string? pw = passwords is not null && passwords.TryGetValue(archive, out var p) ? p : null;
                await ExtractSharpAsync(job, archive, root, before, archiveLen, pw, PrepareTarget, ct).ConfigureAwait(false);
                Interlocked.Exchange(ref job.BytesDone, before + archiveLen);
                continue;
            }

            if (ArchiveVfs.IsPbo(archive))
            {
                await ExtractPboAsync(job, archive, root, before, archiveLen, PrepareTarget, ct).ConfigureAwait(false);
                Interlocked.Exchange(ref job.BytesDone, before + archiveLen);
                continue;
            }

            await using var fs = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            var lower = name.ToLowerInvariant();
            if (lower.EndsWith(".tar") || lower.EndsWith(".tgz") || lower.EndsWith(".tar.gz") || ArchiveVfs.IsSharpTar(lower))
            {
                Stream s = ArchiveVfs.TarDecompress(fs, lower);
                using var reader = new TarReader(s);
                TarEntry? e;
                while ((e = await reader.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false)) is not null)
                {
                    var target = SafeTarget(root, e.Name);
                    if (target is null) { job.AddError($"{e.Name}: unsafe path - skipped"); continue; }
                    if (e.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(target); continue; }
                    if (e.DataStream is null || e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile)) continue;
                    if (!await PrepareTarget(target, archive + "\\" + e.Name).ConfigureAwait(false)) continue;
                    await using (var o = File.Create(target)) await e.DataStream.CopyToAsync(o, ct).ConfigureAwait(false);
                    try { File.SetLastWriteTime(target, e.ModificationTime.LocalDateTime); } catch { }
                    Interlocked.Exchange(ref job.BytesDone, before + Math.Min(fs.Position, archiveLen));
                    Interlocked.Increment(ref job.FilesDone);
                }
            }
            else
            {
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
                long total = Math.Max(1, zip.Entries.Sum(x => x.Length));
                long done = 0;
                foreach (var e in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = SafeTarget(root, e.FullName);
                    if (target is null) { job.AddError($"{e.FullName}: unsafe path - skipped"); continue; }
                    if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
                    if (await PrepareTarget(target, archive + "\\" + e.FullName).ConfigureAwait(false))
                    {
                        try
                        {
                            await using (var i = e.Open())
                            await using (var o = File.Create(target))
                                await i.CopyToAsync(o, StreamBuffer, ct).ConfigureAwait(false);
                            File.SetLastWriteTime(target, e.LastWriteTime.LocalDateTime);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{e.FullName}: {ex.Message}"); }
                    }
                    done += e.Length;
                    Interlocked.Exchange(ref job.BytesDone, before + (long)((double)done / total * archiveLen));
                    Interlocked.Increment(ref job.FilesDone);
                }
            }
            Interlocked.Exchange(ref job.BytesDone, before + archiveLen);
        }
    });

    // ======================================================================= split / combine (.001 + .crc)
    public Task SplitAsync(FileJob job, string file, string destDir, long partSize) => RunJob(job, async ct =>
    {
        var info = new FileInfo(file);
        job.TotalBytes = info.Length;
        int parts = (int)Math.Max(1, (info.Length + partSize - 1) / partSize);
        job.TotalFiles = parts;
        job.Phase = "Splitting...";
        var crc = new Crc32Hasher();
        var buf = ArrayPool<byte>.Shared.Rent(StreamBuffer);
        try
        {
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            for (int p = 1; p <= parts; p++)
            {
                string partPath = Path.Combine(destDir, $"{info.Name}.{p:D3}");
                await using var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 1);
                long left = partSize;
                int n;
                while (left > 0 && (n = await input.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), ct).ConfigureAwait(false)) > 0)
                {
                    crc.Append(buf.AsSpan(0, n));
                    await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    left -= n;
                    Interlocked.Add(ref job.BytesDone, n);
                    await job.PausePointAsync(ct).ConfigureAwait(false);
                }
                Interlocked.Increment(ref job.FilesDone);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
        await File.WriteAllTextAsync(Path.Combine(destDir, Path.GetFileNameWithoutExtension(info.Name) + ".crc"),
            $"filename={info.Name}\r\nsize={info.Length}\r\ncrc32={crc.FinishValue():X8}\r\n", ct).ConfigureAwait(false);
    });

    /// <summary>Combines name.001, .002, ... and verifies the .crc file if present</summary>
    public Task CombineAsync(FileJob job, string firstPart, string destDir) => RunJob(job, async ct =>
    {
        string baseName = Path.GetFileNameWithoutExtension(firstPart);
        string dir = Path.GetDirectoryName(firstPart)!;
        var parts = new List<string>();
        for (int i = 1; ; i++)
        {
            var p = Path.Combine(dir, $"{baseName}.{i:D3}");
            if (!File.Exists(p)) break;
            parts.Add(p);
        }
        if (parts.Count == 0) throw new FileNotFoundException("Parts .001, .002 ... were not found.");

        string? expectedName = null; long? expectedSize = null; string? expectedCrc = null;
        var crcFile = Path.Combine(dir, Path.GetFileNameWithoutExtension(baseName) + ".crc");
        if (File.Exists(crcFile))
            foreach (var line in await File.ReadAllLinesAsync(crcFile, ct).ConfigureAwait(false))
            {
                var kv = line.Split('=', 2);
                if (kv.Length != 2) continue;
                switch (kv[0].Trim().ToLowerInvariant())
                {
                    case "filename": expectedName = kv[1].Trim(); break;
                    case "size": if (long.TryParse(kv[1].Trim(), out var s)) expectedSize = s; break;
                    case "crc32": expectedCrc = kv[1].Trim(); break;
                }
            }

        string target = Path.Combine(destDir, expectedName ?? baseName);
        job.TotalBytes = parts.Sum(p => new FileInfo(p).Length);
        job.TotalFiles = parts.Count;
        job.Phase = "Combining...";
        var crc = new Crc32Hasher();
        var buf = ArrayPool<byte>.Shared.Rent(StreamBuffer);
        try
        {
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
            foreach (var p in parts)
            {
                await using var input = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
                int n;
                while ((n = await input.ReadAsync(buf.AsMemory(0, buf.Length), ct).ConfigureAwait(false)) > 0)
                {
                    crc.Append(buf.AsSpan(0, n));
                    await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    Interlocked.Add(ref job.BytesDone, n);
                    await job.PausePointAsync(ct).ConfigureAwait(false);
                }
                Interlocked.Increment(ref job.FilesDone);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }

        long size = new FileInfo(target).Length;
        if (expectedSize is not null && expectedSize != size) job.AddError($"Size mismatch: {size} != {expectedSize}");
        if (expectedCrc is not null && !string.Equals(expectedCrc, crc.FinishValue().ToString("X8"), StringComparison.OrdinalIgnoreCase))
            job.AddError($"CRC32 mismatch: {crc.FinishValue():X8} != {expectedCrc}");
    });

    // ======================================================================= secure delete
    public Task WipeAsync(FileJob job, IReadOnlyList<string> paths, int passes) => RunJob(job, async ct =>
    {
        var files = new List<string>();
        var dirs = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                foreach (var e in DirectoryReader.Walk(p)) (e.IsDirectory ? dirs : files).Add(e.FullPath);
                dirs.Add(p);
            }
            else files.Add(p);
        }
        foreach (var f in files) job.TotalBytes += new FileInfo(f).Length * passes;
        job.TotalFiles = files.Count;
        job.Phase = "Overwriting...";
        var buf = new byte[StreamBuffer];

        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                File.SetAttributes(f, FileAttributes.Normal);
                long len = new FileInfo(f).Length;
                for (int pass = 0; pass < passes; pass++)
                {
                    await using var fs = new FileStream(f, FileMode.Open, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough);
                    long left = len;
                    while (left > 0)
                    {
                        int n = (int)Math.Min(buf.Length, left);
                        if (pass == passes - 1) Array.Clear(buf, 0, n); else RandomNumberGenerator.Fill(buf.AsSpan(0, n));
                        await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        left -= n;
                        Interlocked.Add(ref job.BytesDone, n);
                        await job.PausePointAsync(ct).ConfigureAwait(false);
                    }
                    await fs.FlushAsync(ct).ConfigureAwait(false);
                }
                // hide the name and size
                var renamed = Path.Combine(Path.GetDirectoryName(f)!, Guid.NewGuid().ToString("N"));
                File.Move(f, renamed);
                await using (new FileStream(renamed, FileMode.Truncate)) { }
                File.Delete(renamed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{f}: {ex.Message}"); }
            Interlocked.Increment(ref job.FilesDone);
        }
        foreach (var d in dirs.OrderByDescending(d => d.Length))
            try { Directory.Delete(d, false); } catch (Exception ex) { job.AddError($"{d}: {ex.Message}"); }
    });

    /// <summary>PBO: files plus $PBOPREFIX$ from the header (so the folder can be packed again)</summary>
    private static async Task ExtractPboAsync(FileJob job, string archive, string root, long before, long archiveLen,
        Func<string, string, Task<bool>> prepare, CancellationToken ct)
    {
        PboFile pbo;
        try { pbo = PboFile.Read(archive); }
        catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{Path.GetFileName(archive)}: {ex.Message}"); return; }

        if (pbo.Prefix is { Length: > 0 } prefix && !pbo.Entries.Any(e => PboFile.IsPrefixFile(e.Name)))
        {
            var t = Path.Combine(root, "$PBOPREFIX$");
            if (await prepare(t, archive + "\\$PBOPREFIX$").ConfigureAwait(false)) await File.WriteAllTextAsync(t, prefix, ct).ConfigureAwait(false);
        }
        long total = Math.Max(1, pbo.Entries.Sum(e => (long)e.DataSize)), done = 0;
        foreach (var e in pbo.Entries)
        {
            await job.PausePointAsync(ct).ConfigureAwait(false);
            var target = SafeTarget(root, e.Name);
            if (target is null) { job.AddError($"{e.Name}: unsafe path - skipped"); continue; }
            if (await prepare(target, archive + "\\" + e.Name).ConfigureAwait(false))
            {
                try
                {
                    await using (var i = pbo.OpenEntry(e))
                    await using (var o = File.Create(target))
                        await i.CopyToAsync(o, StreamBuffer, ct).ConfigureAwait(false);
                    if (e.Timestamp != 0) try { File.SetLastWriteTime(target, e.Modified); } catch { }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    TryDelete(target);
                    job.AddError($"{e.Name}: {ex.Message}");
                }
            }
            done += e.DataSize;
            Interlocked.Exchange(ref job.BytesDone, before + (long)((double)done / total * archiveLen));
            Interlocked.Increment(ref job.FilesDone);
        }
    }

    /// <summary>7z / RAR / compressed TAR / single .bz2 .xz .lz via SharpCompress, in archive order (fast for solid archives)</summary>
    private static async Task ExtractSharpAsync(FileJob job, string archive, string root, long before, long archiveLen, string? password,
        Func<string, string, Task<bool>> prepare, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(StreamBuffer);
        try
        {
            if (ArchiveVfs.IsSingleCompressed(archive))
            {
                string target = Path.Combine(root, Path.GetFileNameWithoutExtension(archive));
                if (!await prepare(target, archive).ConfigureAwait(false)) return;
                await using var fs1 = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                await using var input = ArchiveVfs.OpenSingle(fs1, archive);
                await using var output = File.Create(target);
                int n;
                while ((n = input.Read(buf, 0, StreamBuffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                    Interlocked.Exchange(ref job.BytesDone, before + Math.Min(fs1.Position, archiveLen));
                    await job.PausePointAsync(ct).ConfigureAwait(false);
                }
                Interlocked.Increment(ref job.FilesDone);
                return;
            }

            var opts = new ReaderOptions { Password = password, LeaveStreamOpen = false };
            IArchive arc;
            try { arc = ArchiveFactory.Open(archive, opts); }
            catch (Exception ex) when (password is not null && ex is not OperationCanceledException) { throw new ArchivePasswordException(true); }
            long total = Math.Max(1, arc.TotalUncompressSize);
            IReader reader = arc.ExtractAllEntries();

            long done = 0;
            try
            {
                while (reader.MoveToNextEntry())
                {
                    await job.PausePointAsync(ct).ConfigureAwait(false);
                    var e = reader.Entry;
                    if (e.Key is null) continue;
                    var target = SafeTarget(root, e.Key);
                    if (target is null) { job.AddError($"{e.Key}: unsafe path - skipped"); continue; }
                    if (e.IsDirectory) { Directory.CreateDirectory(target); continue; }
                    if (!await prepare(target, archive + "\\" + e.Key).ConfigureAwait(false)) { done += e.Size; continue; }
                    try
                    {
                        using (var es = reader.OpenEntryStream())
                        using (var o = File.Create(target))
                        {
                            int n;
                            while ((n = es.Read(buf, 0, StreamBuffer)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                o.Write(buf, 0, n);
                                done += n;
                                Interlocked.Exchange(ref job.BytesDone, before + Math.Min((long)((double)done / total * archiveLen), archiveLen));
                            }
                        }
                        if (e.LastModifiedTime is { } mt) try { File.SetLastWriteTime(target, mt); } catch { }
                        Interlocked.Increment(ref job.FilesDone);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        TryDelete(target);
                        // with a wrong password, encrypted data decodes as garbage
                        if (ArchiveVfs.IsPasswordError(ex) || (e.IsEncrypted && password is not null)) throw new ArchivePasswordException(password is not null);
                        if (e.IsEncrypted) throw new ArchivePasswordException(false);
                        job.AddError($"{e.Key}: {ex.Message}");
                    }
                }
            }
            finally
            {
                reader.Dispose();
                arc.Dispose();
            }
        }
        catch (ArchivePasswordException ex) { job.AddError($"{Path.GetFileName(archive)}: {ex.Message}"); }
        catch (Exception ex) when (ex is not OperationCanceledException && ArchiveVfs.IsPasswordError(ex))
        {
            job.AddError($"{Path.GetFileName(archive)}: {(password is null ? "the archive is password protected" : "wrong password")}");
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>Reports read bytes as job progress (for TarWriter)</summary>
    private sealed class ProgressStream : Stream
    {
        private readonly Stream _inner;
        private readonly FileJob _job;
        public ProgressStream(Stream inner, FileJob job) { _inner = inner; _job = job; }
        public override bool CanRead => true;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            _job.PausePoint(_job.Cts.Token);
            int n = _inner.Read(buffer, offset, count);
            Interlocked.Add(ref _job.BytesDone, n);
            return n;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await _job.PausePointAsync(ct).ConfigureAwait(false);
            int n = await _inner.ReadAsync(buffer, ct).ConfigureAwait(false);
            Interlocked.Add(ref _job.BytesDone, n);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
