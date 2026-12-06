using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using NovaCommander.Models;

namespace NovaCommander.Services;

public sealed class SearchOptions
{
    public required string Root { get; init; }
    public string[] Masks { get; init; } = Array.Empty<string>();
    public Regex? NameRegex { get; init; }
    public string? Text { get; init; }
    public bool TextCaseSensitive { get; init; }
    public bool TextRegex { get; init; }
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public bool IncludeHidden { get; init; } = true;
    public bool IncludeDirectories { get; init; }
    public int Workers { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 16);
}

/// <summary>Parallel search; workers share a folder queue (work stealing via Channel)</summary>
public static class SearchService
{
    private sealed record Entry(string Name, string FullPath, bool IsDir, long Length, DateTime Modified, FileAttributes Attr);

    private static readonly EnumerationOptions Flat = new()
    {
        IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false, BufferSize = 64 * 1024
    };

    public static async Task SearchAsync(SearchOptions o, Action<FileItem> onFound, Action<string>? onDirectory, CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<string>();
        int pending = 1;
        channel.Writer.TryWrite(o.Root);

        Regex? textRegex = null;
        if (!string.IsNullOrEmpty(o.Text) && o.TextRegex)
            textRegex = new Regex(o.Text, RegexOptions.Compiled | (o.TextCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase));

        async Task Worker()
        {
            await foreach (var dir in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    onDirectory?.Invoke(dir);
                    var en = new FileSystemEnumerable<Entry>(dir,
                        (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), e.ToFullPath(), e.IsDirectory,
                            e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.LocalDateTime, e.Attributes), Flat);
                    foreach (var e in en)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!o.IncludeHidden && (e.Attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (e.IsDir && (e.Attr & FileAttributes.ReparsePoint) == 0)
                        {
                            Interlocked.Increment(ref pending);
                            channel.Writer.TryWrite(e.FullPath);
                        }
                        if (e.IsDir && !o.IncludeDirectories) continue;
                        if (!Matches(o, e)) continue;
                        if (!e.IsDir && !string.IsNullOrEmpty(o.Text) && !ContainsText(e.FullPath, o, textRegex, ct)) continue;
                        onFound(new FileItem(e.Name, e.FullPath, e.IsDir, e.Length, e.Modified, e.Attr)
                        {
                            DisplayName = Path.GetRelativePath(o.Root, e.FullPath)
                        });
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* no access */ }
                finally
                {
                    if (Interlocked.Decrement(ref pending) == 0) channel.Writer.TryComplete();
                }
            }
        }

        await Task.WhenAll(Enumerable.Range(0, o.Workers).Select(_ => Task.Run(Worker, ct))).ConfigureAwait(false);
    }

    private static bool Matches(SearchOptions o, Entry e)
    {
        if (o.NameRegex is not null) { if (!o.NameRegex.IsMatch(e.Name)) return false; }
        else if (o.Masks.Length > 0 && !o.Masks.Any(m => FileSystemName.MatchesSimpleExpression(m, e.Name))) return false;
        if (!e.IsDir)
        {
            if (o.MinSize is { } min && e.Length < min) return false;
            if (o.MaxSize is { } max && e.Length > max) return false;
        }
        if (o.From is { } f && e.Modified < f) return false;
        if (o.To is { } t && e.Modified > t) return false;
        return true;
    }

    private static bool ContainsText(string path, SearchOptions o, Regex? rx, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1 << 16);
            var cmp = o.TextCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            string? line;
            int n = 0;
            while ((line = sr.ReadLine()) is not null)
            {
                if ((++n & 1023) == 0) ct.ThrowIfCancellationRequested();
                if (rx is not null ? rx.IsMatch(line) : line.Contains(o.Text!, cmp)) return true;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return false;
    }

    // ======================================================================= duplicates
    /// <summary>Duplicates in 3 stages: size -> xxHash of first+last 64 KB -> xxHash of the whole file</summary>
    public static async Task<List<List<FileItem>>> FindDuplicatesAsync(IReadOnlyList<FileItem> files, int parallel,
        Action<string>? progress, CancellationToken ct)
    {
        var bySize = files.Where(f => !f.IsDirectory && f.Size > 0).GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
        progress?.Invoke($"Candidates by size: {bySize.Sum(g => g.Count())}");
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallel), CancellationToken = ct };

        var partial = new ConcurrentDictionary<FileItem, ulong>();
        await Parallel.ForEachAsync(bySize.SelectMany(g => g), opts, (f, t) =>
        {
            try { partial[f] = PartialHash(f.FullPath, f.Size, t); } catch { }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var stage2 = bySize.SelectMany(g => g.Where(partial.ContainsKey).GroupBy(f => partial[f]).Where(x => x.Count() > 1)).ToList();
        progress?.Invoke($"Candidates after partial hash: {stage2.Sum(g => g.Count())}");

        var full = new ConcurrentDictionary<FileItem, ulong>();
        await Parallel.ForEachAsync(stage2.SelectMany(g => g).Where(f => f.Size > 128 * 1024), opts, (f, t) =>
        {
            try { full[f] = Hashing.XxHashFile(f.FullPath, t); } catch { }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var result = new List<List<FileItem>>();
        foreach (var g in stage2)
        {
            if (g.First().Size <= 128 * 1024) { result.Add(g.OrderBy(f => f.Modified).ToList()); continue; }
            foreach (var fg in g.Where(full.ContainsKey).GroupBy(f => full[f]).Where(x => x.Count() > 1))
                result.Add(fg.OrderBy(f => f.Modified).ToList());
        }
        return result.OrderByDescending(g => g[0].Size * (g.Count - 1)).ToList();
    }

    private static ulong PartialHash(string path, long size, CancellationToken ct)
    {
        const int Block = 64 * 1024;
        var h = new XxHash64Hasher();
        var buf = new byte[Block];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1);
        int n = fs.Read(buf, 0, Block);
        h.Append(buf.AsSpan(0, n));
        if (size > 2 * Block)
        {
            ct.ThrowIfCancellationRequested();
            fs.Seek(-Block, SeekOrigin.End);
            n = fs.Read(buf, 0, Block);
            h.Append(buf.AsSpan(0, n));
        }
        else if (size > Block)
        {
            n = fs.Read(buf, 0, Block);
            h.Append(buf.AsSpan(0, n));
        }
        return h.FinishValue();
    }
}
