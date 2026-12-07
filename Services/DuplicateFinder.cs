namespace NovaCommander.Services;

public sealed record FileCandidate(string Path, long Size, DateTime Modified);

/// <summary>A set of files with identical content</summary>
public sealed record DuplicateGroup(long Size, IReadOnlyList<FileCandidate> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

/// <summary>Finds identical files: same size -> same first 64 KB -> same full hash</summary>
public static class DuplicateFinder
{
    private const long QuickBytes = 64 * 1024;

    /// <summary>Candidates come from the file index or a folder walk; progress reports bytes hashed</summary>
    public static List<DuplicateGroup> Find(IEnumerable<FileCandidate> files, long minSize, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        var bySize = files.Where(f => f.Size >= Math.Max(1, minSize))
            .GroupBy(f => f.Size).Where(g => g.Count() > 1)
            .Select(g => g.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList())
            .Where(g => g.Count > 1).ToList();

        long total = bySize.Sum(g => g.Count * Math.Min(g[0].Size, QuickBytes));
        long done = 0;
        var stage2 = new List<List<FileCandidate>>();
        foreach (var g in bySize)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var sub in GroupByHash(g, QuickBytes, ct, ref done, progress, ref total))
                stage2.Add(sub);
        }

        // files up to 64 KB are already fully compared
        var result = new List<DuplicateGroup>();
        var needFull = stage2.Where(g => g[0].Size > QuickBytes).ToList();
        total += needFull.Sum(g => g.Count * g[0].Size);
        foreach (var g in stage2.Where(g => g[0].Size <= QuickBytes)) result.Add(Make(g));
        foreach (var g in needFull)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var sub in GroupByHash(g, long.MaxValue, ct, ref done, progress, ref total))
                result.Add(Make(sub));
        }
        return result.OrderByDescending(r => r.Wasted).ThenBy(r => r.Files[0].Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static DuplicateGroup Make(List<FileCandidate> g) =>
        new(g[0].Size, g.OrderBy(f => f.Modified).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList());

    private static List<List<FileCandidate>> GroupByHash(List<FileCandidate> g, long maxBytes, CancellationToken ct,
        ref long done, IProgress<(long, long)>? progress, ref long total)
    {
        var map = new Dictionary<ulong, List<FileCandidate>>();
        foreach (var f in g)
        {
            ct.ThrowIfCancellationRequested();
            long bytes = Math.Min(f.Size, maxBytes);
            ulong h;
            try { h = Hashing.XxHashFile(f.Path, ct, maxBytes); }
            catch (OperationCanceledException) { throw; }
            catch { total -= bytes; continue; } // unreadable or locked file
            done += bytes;
            progress?.Report((done, total));
            if (!map.TryGetValue(h, out var list)) map[h] = list = new List<FileCandidate>();
            list.Add(f);
        }
        return map.Values.Where(l => l.Count > 1).ToList();
    }

    /// <summary>Candidates by walking a folder (when there is no index)</summary>
    public static IEnumerable<FileCandidate> Walk(string root, CancellationToken ct)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            yield return new FileCandidate(f.FullName, f.Length, f.LastWriteTime);
        }
    }
}
