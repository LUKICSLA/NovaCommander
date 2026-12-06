using NovaCommander.Mvvm;

namespace NovaCommander.Services;

public enum SyncAction { Equal, LeftToRight, RightToLeft, Conflict, Skip }

public sealed class SyncItem : ObservableObject
{
    private SyncAction _action;

    public required string Relative { get; init; }
    public long? LeftSize { get; init; }
    public DateTime? LeftTime { get; init; }
    public long? RightSize { get; init; }
    public DateTime? RightTime { get; init; }
    public SyncAction Original { get; init; }

    public SyncAction Action
    {
        get => _action;
        set { if (Set(ref _action, value)) OnPropertyChanged(nameof(Glyph)); }
    }

    public string Glyph => Action switch
    {
        SyncAction.Equal => "=",
        SyncAction.LeftToRight => "->",
        SyncAction.RightToLeft => "<-",
        SyncAction.Conflict => "!=",
        _ => "x"
    };

    public string LeftSizeText => LeftSize is { } s ? Format.Size(s) : "";
    public string RightSizeText => RightSize is { } s ? Format.Size(s) : "";
    public string LeftTimeText => LeftTime is { } t ? Format.Date(t) : "";
    public string RightTimeText => RightTime is { } t ? Format.Date(t) : "";

    /// <summary>Cycles the direction: -> &lt;- x</summary>
    public void Cycle() => Action = Action switch
    {
        SyncAction.LeftToRight => SyncAction.RightToLeft,
        SyncAction.RightToLeft => SyncAction.Skip,
        SyncAction.Skip => Original is SyncAction.Equal ? SyncAction.Equal : SyncAction.LeftToRight,
        SyncAction.Equal => SyncAction.LeftToRight,
        _ => SyncAction.LeftToRight
    };
}

public static class SyncService
{
    private sealed record Info(long Size, DateTime Time, string Full);

    private static Dictionary<string, Info> Scan(string root, bool recursive, CancellationToken ct)
    {
        var d = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
        int prefix = Path.TrimEndingDirectorySeparator(root).Length + 1;
        IEnumerable<DirectoryReader.Entry> entries = recursive
            ? DirectoryReader.Walk(root)
            : DirectoryReader.Read(root, true, ct).Where(i => !i.IsParent)
                .Select(i => new DirectoryReader.Entry(i.FullPath, i.IsDirectory, Math.Max(0, i.Size), i.Attributes));
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsDirectory) continue;
            DateTime t;
            try { t = File.GetLastWriteTime(e.FullPath); } catch { continue; }
            d[e.FullPath[prefix..]] = new Info(e.Length, t, e.FullPath);
        }
        return d;
    }

    public static Task<List<SyncItem>> CompareAsync(string left, string right, bool recursive, bool byContent, bool ignoreDate,
        CancellationToken ct) => Task.Run(() =>
    {
        var l = Scan(left, recursive, ct);
        var r = Scan(right, recursive, ct);
        var all = l.Keys.Union(r.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        var result = new List<SyncItem>();

        foreach (var rel in all)
        {
            ct.ThrowIfCancellationRequested();
            l.TryGetValue(rel, out var li);
            r.TryGetValue(rel, out var ri);
            SyncAction a;
            if (li is null) a = SyncAction.RightToLeft;
            else if (ri is null) a = SyncAction.LeftToRight;
            else
            {
                bool sameSize = li.Size == ri.Size;
                bool sameTime = Math.Abs((li.Time - ri.Time).TotalSeconds) <= 2; // FAT has 2 s resolution
                if (byContent && sameSize)
                    a = Hashing.XxHashFile(li.Full, ct) == Hashing.XxHashFile(ri.Full, ct) ? SyncAction.Equal : Newer(li, ri);
                else if (sameSize && (sameTime || ignoreDate)) a = SyncAction.Equal;
                else if (sameTime) a = SyncAction.Conflict;
                else a = Newer(li, ri);
            }
            result.Add(new SyncItem
            {
                Relative = rel,
                LeftSize = li?.Size, LeftTime = li?.Time,
                RightSize = ri?.Size, RightTime = ri?.Time,
                Original = a, Action = a
            });
        }
        return result;
    }, ct);

    private static SyncAction Newer(Info l, Info r) =>
        l.Time > r.Time ? SyncAction.LeftToRight : r.Time > l.Time ? SyncAction.RightToLeft : SyncAction.Conflict;
}
