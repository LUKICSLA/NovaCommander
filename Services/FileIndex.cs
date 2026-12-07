using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;

namespace NovaCommander.Services;

public sealed record IndexHit(string FullPath, string Name, bool IsDirectory, long Size, DateTime Modified);

public sealed record UsageEntry(string Name, string FullPath, bool IsDirectory, long Size, long Files);

/// <summary>Index of all files on local drives: in memory, cached on disk, kept live by FileSystemWatcher</summary>
public sealed class FileIndex : IDisposable
{
    public static FileIndex Instance { get; } = new();

    private readonly ConcurrentDictionary<string, DriveSlot> _slots = new(StringComparer.OrdinalIgnoreCase);
    private string _cacheDir = "";
    private CancellationTokenSource _cts = new();

    /// <summary>Raised from worker threads when the state of any drive changes</summary>
    public event Action? StatusChanged;

    public bool IsRunning => !_slots.IsEmpty;
    public bool IsReady => _slots.Values.Any(s => s.Index is not null);
    public long Count => _slots.Values.Sum(s => s.Index?.LiveCount ?? 0);
    public IReadOnlyList<string> Roots => _slots.Keys.OrderBy(k => k).ToList();

    public string Status
    {
        get
        {
            if (_slots.IsEmpty) return "Index is off";
            var parts = _slots.Values.OrderBy(s => s.Root).Select(s => $"{s.Root.TrimEnd('\\')} {s.State}");
            return $"{Format.Number(Count)} items indexed  •  {string.Join("  •  ", parts)}";
        }
    }

    /// <summary>Default drives: all ready fixed drives</summary>
    public static List<string> DefaultRoots() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
        .Select(d => d.RootDirectory.FullName)
        .ToList();

    private int _bulk;

    /// <summary>True while the app runs file operations: index updates wait and are applied in one batch</summary>
    public bool InBulk => Volatile.Read(ref _bulk) > 0;

    public void BeginBulk() => Interlocked.Increment(ref _bulk);

    public void EndBulk()
    {
        if (Interlocked.Decrement(ref _bulk) > 0) return;
        foreach (var s in _slots.Values) _ = Task.Run(s.Flush);
    }

    /// <param name="checkAfterHours">0 = always check the cached index at startup; otherwise only if older</param>
    /// <param name="fastNtfs">Drives without a saved index get a quick names-only index from the NTFS master file table first</param>
    public void Start(IEnumerable<string> roots, string cacheDir, TimeSpan rescanDelay, double checkAfterHours = 0, bool fastNtfs = false)
    {
        Stop();
        _cts = new CancellationTokenSource();
        _cacheDir = cacheDir;
        var ct = _cts.Token;
        var list = roots.Select(NormalizeRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var needQuick = fastNtfs ? list.Where(r => !File.Exists(CacheFile(r)) && Native.NtfsMft.IsNtfs(r)).ToList() : new List<string>();
        foreach (var r in list)
        {
            var slot = new DriveSlot(this, r);
            _slots[r] = slot;
            _ = Task.Run(() => slot.RunAsync(rescanDelay, checkAfterHours, ct));
        }
        if (needQuick.Count > 0) _ = Task.Run(() => QuickIndexAsync(needQuick, ct));
        StatusChanged?.Invoke();
    }

    /// <summary>Reads the master file tables (in-process when elevated, otherwise via one elevated helper run)</summary>
    private async Task QuickIndexAsync(List<string> roots, CancellationToken ct)
    {
        var records = new Dictionary<string, List<Native.MftRecord>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Native.NtfsMft.IsAdministrator())
            {
                foreach (var r in roots) if (Native.NtfsMft.Enumerate(r, ct) is { } l) records[r] = l;
            }
            else if (Environment.ProcessPath is { } exe)
            {
                var files = roots.ToDictionary(r => r, r => Path.Combine(Path.GetTempPath(), $"nc-mft-{Guid.NewGuid():N}.bin"));
                var psi = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Verb = "runas", // one administrator prompt, only while there is no saved index
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                    Arguments = "--index-mft " + string.Join(" ", files.Select(kv => $"\"{kv.Key}={kv.Value}\""))
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p is not null)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    try { await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                }
                foreach (var (r, f) in files)
                {
                    if (Native.NtfsMft.ReadDump(f) is { } l) records[r] = l;
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { /* prompt declined or no access: the normal scan builds the index */ }

        foreach (var (root, list) in records)
        {
            if (ct.IsCancellationRequested || !_slots.TryGetValue(root, out var slot) || slot.Index is not null) continue;
            var quick = DriveIndex.FromMft(root, list);
            if (slot.Index is null) slot.SetQuickIndex(quick);
        }
    }

    public void Stop()
    {
        _cts.Cancel();
        foreach (var s in _slots.Values) s.Dispose();
        _slots.Clear();
        StatusChanged?.Invoke();
    }

    /// <summary>Saves changed drive caches; waits at most maxWait so closing the app stays fast</summary>
    public void SaveAll(TimeSpan? maxWait = null)
    {
        var tasks = _slots.Values.Select(s => Task.Run(s.Save)).ToArray();
        try { Task.WaitAll(tasks, maxWait ?? TimeSpan.FromSeconds(1.5)); } catch { }
    }

    public void Rebuild()
    {
        foreach (var s in _slots.Values) s.RequestRescan();
    }

    public void Dispose() { SaveAll(); Stop(); }

    internal void Notify() => StatusChanged?.Invoke();
    internal string CacheFile(string root) => Path.Combine(_cacheDir, root.TrimEnd('\\', ':').Replace(':', '_') + ".idx");
    internal bool IsCachePath(string path) => _cacheDir.Length > 0 && path.StartsWith(_cacheDir, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRoot(string r) => Path.GetPathRoot(Path.GetFullPath(r)) ?? r;

    private DriveIndex? IndexFor(string path)
    {
        var root = Path.GetPathRoot(path);
        return root is not null && _slots.TryGetValue(root, out var s) ? s.Index : null;
    }

    // ===================================================================== queries
    /// <summary>Search all drives; see <see cref="IndexQuery"/> for the syntax</summary>
    public List<IndexHit> Search(string query, int limit, CancellationToken ct, string? under = null) => Search(query, limit, ct, under, out _);

    /// <summary>Search with the exact number of all matches</summary>
    public List<IndexHit> Search(string query, int limit, CancellationToken ct, string? under, out long total)
    {
        total = 0;
        var q = IndexQuery.Parse(query);
        if (q.IsEmpty) return new List<IndexHit>();
        var all = new List<IndexHit>();
        foreach (var s in _slots.Values.OrderBy(s => s.Root))
        {
            if (under is not null && !string.Equals(Path.GetPathRoot(under), s.Root, StringComparison.OrdinalIgnoreCase)) continue;
            if (s.Index is { } idx) { all.AddRange(idx.Search(q, limit, ct, under, out long t)); total += t; }
        }
        return IndexQuery.Rank(all, q).Take(limit).ToList();
    }

    /// <summary>Total size of a folder from the index; null if the folder is not indexed</summary>
    public long? FolderSize(string path) => IndexFor(path)?.FolderSize(path);

    /// <summary>Largest files below a folder</summary>
    public List<IndexHit>? Largest(string folder, int limit) => IndexFor(folder)?.Largest(folder, limit);

    /// <summary>Most recently modified files below a folder</summary>
    public List<IndexHit>? Newest(string folder, int limit) => IndexFor(folder)?.Newest(folder, limit);

    /// <summary>Folders below a folder that contain no files at all (top-most ones only)</summary>
    public List<IndexHit>? EmptyFolders(string folder) => IndexFor(folder)?.EmptyFolders(folder);

    /// <summary>Direct content of a folder with total sizes and file counts</summary>
    public List<UsageEntry>? Usage(string folder) => IndexFor(folder)?.Usage(folder);

    /// <summary>Files below a folder that share their size with another file (duplicate candidates)</summary>
    public List<FileCandidate>? SameSizeFiles(string folder, long minSize) => IndexFor(folder)?.SameSizeFiles(folder, minSize);
}

/// <summary>Search syntax: words (all must match the name), wildcards (*.pdf), path parts (src\views), ext:pdf,docx, size:&gt;10M, modified:&lt;7d, folder: / file:</summary>
public sealed class IndexQuery
{
    public List<string> Words { get; } = new();
    public List<string> Wildcards { get; } = new();
    public List<string> PathWords { get; } = new();
    public HashSet<string>? Extensions { get; private set; }
    public long MinSize { get; private set; } = -1;
    public long MaxSize { get; private set; } = long.MaxValue;
    public bool? Folders { get; private set; }
    /// <summary>UTC ticks; 0 / MaxValue = no limit</summary>
    public long ModifiedAfter { get; private set; }
    public long ModifiedBefore { get; private set; } = long.MaxValue;
    public string Raw { get; private set; } = "";

    public bool IsEmpty => Words.Count == 0 && Wildcards.Count == 0 && PathWords.Count == 0 && Extensions is null && MinSize < 0 && MaxSize == long.MaxValue
        && ModifiedAfter == 0 && ModifiedBefore == long.MaxValue;
    public bool NeedsPath => PathWords.Count > 0;

    public static IndexQuery Parse(string text)
    {
        var q = new IndexQuery { Raw = text.Trim() };
        foreach (var raw in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim();
            if (t.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
            {
                q.Extensions ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in t[4..].Split(',', ';', StringSplitOptions.RemoveEmptyEntries)) q.Extensions.Add(e.TrimStart('.'));
            }
            else if (t.StartsWith("size:", StringComparison.OrdinalIgnoreCase))
            {
                var v = t[5..];
                bool less = v.StartsWith('<');
                var n = Format.ParseSize(v.TrimStart('<', '>', '='));
                if (n is null) continue;
                if (less) q.MaxSize = n.Value; else q.MinSize = n.Value;
            }
            else if (t.StartsWith("modified:", StringComparison.OrdinalIgnoreCase))
            {
                var v = t[9..];
                if (v.Equals("today", StringComparison.OrdinalIgnoreCase)) { q.ModifiedAfter = DateTime.Today.ToUniversalTime().Ticks; continue; }
                bool older = v.StartsWith('>');
                if (ParseAge(v.TrimStart('<', '>', '=')) is not TimeSpan age) continue;
                long edge = (DateTime.UtcNow - age).Ticks;
                if (older) q.ModifiedBefore = edge; else q.ModifiedAfter = edge;
            }
            else if (t.Equals("folder:", StringComparison.OrdinalIgnoreCase) || t.Equals("dir:", StringComparison.OrdinalIgnoreCase)) q.Folders = true;
            else if (t.Equals("file:", StringComparison.OrdinalIgnoreCase)) q.Folders = false;
            else if (t.Contains('\\') || t.Contains('/')) q.PathWords.Add(t.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar));
            else if (t.Contains('*') || t.Contains('?')) q.Wildcards.Add(t);
            else q.Words.Add(t);
        }
        if (q.Extensions is not null || q.MinSize >= 0 || q.MaxSize != long.MaxValue || q.ModifiedAfter > 0 || q.ModifiedBefore != long.MaxValue)
            q.Folders ??= false;
        return q;
    }

    /// <summary>Ages like 30m, 12h, 7d, 2w, 6mo, 1y</summary>
    public static TimeSpan? ParseAge(string s)
    {
        s = s.Trim().ToLowerInvariant();
        int i = 0;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        if (i == 0 || !int.TryParse(s[..i], out int n)) return null;
        return s[i..] switch
        {
            "m" or "min" => TimeSpan.FromMinutes(n),
            "h" => TimeSpan.FromHours(n),
            "" or "d" => TimeSpan.FromDays(n),
            "w" => TimeSpan.FromDays(7 * n),
            "mo" => TimeSpan.FromDays(30 * n),
            "y" => TimeSpan.FromDays(365 * n),
            _ => null
        };
    }

    public bool MatchesName(string name, bool isDir, long size, long mtimeUtcTicks = 0)
    {
        if (Folders is bool f && f != isDir) return false;
        if (mtimeUtcTicks < ModifiedAfter || mtimeUtcTicks > ModifiedBefore) return false;
        foreach (var w in Words) if (!name.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var w in Wildcards) if (!FileSystemName.MatchesSimpleExpression(w, name, ignoreCase: true)) return false;
        if (Extensions is not null)
        {
            int dot = name.LastIndexOf('.');
            if (dot < 0 || !Extensions.Contains(name[(dot + 1)..])) return false;
        }
        if (!isDir && (size < MinSize || size > MaxSize)) return false;
        return true;
    }

    public bool MatchesPath(string fullPath)
    {
        foreach (var w in PathWords) if (!fullPath.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Exact name, then prefix, then folders and short paths first</summary>
    public static IEnumerable<IndexHit> Rank(IEnumerable<IndexHit> hits, IndexQuery q)
    {
        string first = q.Words.FirstOrDefault() ?? "";
        int Score(IndexHit h)
        {
            if (first.Length == 0) return 2;
            string baseName = h.IsDirectory ? h.Name : Path.GetFileNameWithoutExtension(h.Name);
            if (baseName.Equals(first, StringComparison.OrdinalIgnoreCase) || h.Name.Equals(first, StringComparison.OrdinalIgnoreCase)) return 0;
            if (h.Name.StartsWith(first, StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }
        return hits.OrderBy(Score).ThenBy(h => h.IsDirectory ? 0 : 1).ThenBy(h => h.FullPath.Length).ThenBy(h => h.FullPath, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>One indexed drive: loads the cache, scans, watches and saves</summary>
internal sealed class DriveSlot : IDisposable
{
    private const int LargeBatch = 300;        // above this, changed folders are re-listed instead of single paths
    private const int MaxQueued = 200_000;     // above this, a rescan is cheaper than replaying events
    private const int MaxDelayMs = 3000;       // flush at least this often while changes keep coming

    private readonly FileIndex _owner;
    private FileSystemWatcher? _watcher;
    private readonly ConcurrentQueue<string> _events = new();
    private readonly ConcurrentQueue<string> _duringScan = new();
    private int _queued;
    private long _firstPending;
    private volatile bool _scanning;
    private volatile bool _rescanRequested;
    private Timer? _debounce;
    private Timer? _autosave;
    private readonly object _flushGate = new();
    private readonly SemaphoreSlim _rescanSignal = new(0);
    private volatile bool _dirty;

    public DriveSlot(FileIndex owner, string root)
    {
        _owner = owner;
        Root = root;
        IsHdd = DiskInfo.HasSeekPenalty(root) == true;
    }

    public string Root { get; }
    public bool IsHdd { get; }
    public volatile DriveIndex? Index;
    public string State { get; private set; } = "starting";

    private void SetState(string s) { State = s; _owner.Notify(); }

    public async Task RunAsync(TimeSpan rescanDelay, double checkAfterHours, CancellationToken ct)
    {
        try
        {
            SetState("loading");
            var cached = await Task.Run(() => DriveIndex.TryLoad(_owner.CacheFile(Root), Root), ct).ConfigureAwait(false);
            StartWatcher();
            _autosave = new Timer(_ => AutoSave(), null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(3));

            bool skipCheck = false;
            if (cached is not null)
            {
                Index = cached;
                skipCheck = checkAfterHours > 0 && (DateTime.UtcNow - cached.SavedUtc).TotalHours < checkAfterHours;
                SetState(skipCheck ? "ready, live (from cache)" : "ready (from cache, checking soon)");
                if (!skipCheck) await Task.Delay(rescanDelay, ct).ConfigureAwait(false);
            }

            while (!ct.IsCancellationRequested)
            {
                if (!skipCheck) await ScanAsync(ct).ConfigureAwait(false);
                skipCheck = false;
                // wait for an explicit or overflow-triggered rescan
                await _rescanSignal.WaitAsync(ct).ConfigureAwait(false);
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetState("error: " + ex.Message); }
    }

    /// <summary>Quick names-only index while the full scan is still running</summary>
    public void SetQuickIndex(DriveIndex quick)
    {
        Index = quick;
        SetState($"ready (names only, {Format.Number(quick.LiveCount)} items - measuring sizes...)");
    }

    public void RequestRescan()
    {
        if (_rescanRequested) return;
        _rescanRequested = true;
        _rescanSignal.Release();
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        _rescanRequested = false;
        _scanning = true;
        while (_duringScan.TryDequeue(out _)) { }
        SetState(Index is null ? "scanning..." : "ready (checking)");
        var sw = Stopwatch.StartNew();
        int workers = IsHdd ? 1 : Math.Clamp(Environment.ProcessorCount / 2, 2, 6); // one reader avoids seek storms on HDDs
        var fresh = await Task.Run(() => DriveIndex.Scan(Root, ct, n => { if (Index is null) SetState($"scanning... {Format.Number(n)}"); }, workers), ct)
            .ConfigureAwait(false);
        Index = fresh;
        _scanning = false;
        // replay changes that happened while scanning
        var replay = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_duringScan.TryDequeue(out var p)) replay.Add(p);
        Apply(fresh, replay);
        SetState($"ready, live ({sw.Elapsed.TotalSeconds:0.#} s scan{(IsHdd ? ", HDD" : "")})");
        _dirty = true;
        Save();
    }

    private void StartWatcher()
    {
        try
        {
            _debounce = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(Root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite
            };
            _watcher.Created += (_, e) => Queue(e.FullPath);
            _watcher.Deleted += (_, e) => Queue(e.FullPath);
            _watcher.Changed += (_, e) => Queue(e.FullPath);
            _watcher.Renamed += (_, e) => { Queue(e.OldFullPath); Queue(e.FullPath); };
            _watcher.Error += (_, _) => RequestRescan(); // buffer overflow: changes were lost
            _watcher.EnableRaisingEvents = true;
        }
        catch { /* drive without change notifications: rescans only */ }
    }

    private void Queue(string path)
    {
        if (_owner.IsCachePath(path)) return;
        if (_scanning) _duringScan.Enqueue(path);
        if (Interlocked.Increment(ref _queued) > MaxQueued)
        {
            // too many changes to replay one by one
            while (_events.TryDequeue(out _)) { }
            Interlocked.Exchange(ref _queued, 0);
            RequestRescan();
            return;
        }
        _events.Enqueue(path);
        long now = Environment.TickCount64;
        Interlocked.CompareExchange(ref _firstPending, now, 0);
        // keep postponing while changes arrive, but never longer than MaxDelayMs
        if (now - Interlocked.Read(ref _firstPending) < MaxDelayMs) _debounce?.Change(400, Timeout.Infinite);
    }

    /// <summary>Applies queued changes; waits while the app runs a file operation</summary>
    internal void Flush()
    {
        if (_owner.InBulk) { _debounce?.Change(1000, Timeout.Infinite); return; }
        if (!Monitor.TryEnter(_flushGate)) { _debounce?.Change(500, Timeout.Infinite); return; }
        try
        {
            Interlocked.Exchange(ref _firstPending, 0);
            var idx = Index;
            var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (_events.TryDequeue(out var p)) { batch.Add(p); Interlocked.Decrement(ref _queued); }
            if (idx is null || batch.Count == 0) return;
            Apply(idx, batch);
            _dirty = true;
        }
        catch { }
        finally { Monitor.Exit(_flushGate); }
        if (!_events.IsEmpty) _debounce?.Change(400, Timeout.Infinite);
    }

    private static void Apply(DriveIndex idx, HashSet<string> paths)
    {
        if (paths.Count <= LargeBatch)
        {
            // parents first, so new folders exist before their content
            foreach (var p in paths.OrderBy(p => p.Length)) idx.Refresh(p);
            return;
        }
        // many changes: re-list each affected folder once
        var dirs = paths.Select(Path.GetDirectoryName).Where(d => d is not null).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs.OrderBy(d => d!.Length)) idx.Reconcile(d!);
    }

    private void AutoSave()
    {
        if (_dirty && !_scanning && !_owner.InBulk) Save();
    }

    public void Save()
    {
        if (!_dirty) return;
        try { _dirty = false; Index?.Save(_owner.CacheFile(Root)); }
        catch { _dirty = true; }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
        _autosave?.Dispose();
    }
}

/// <summary>Disk type detection (HDDs get a single scan thread)</summary>
internal static class DiskInfo
{
    /// <summary>True for rotating disks, null if unknown</summary>
    public static bool? HasSeekPenalty(string root)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var letter = root.TrimEnd('\\');
            using var h = CreateFile(@"\\.\" + letter, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) return null;
            var query = new StoragePropertyQuery { PropertyId = 7 /* StorageDeviceSeekPenaltyProperty */, QueryType = 0 };
            if (!DeviceIoControl(h, 0x002D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, ref query, System.Runtime.InteropServices.Marshal.SizeOf<StoragePropertyQuery>(),
                    out SeekPenaltyDescriptor d, System.Runtime.InteropServices.Marshal.SizeOf<SeekPenaltyDescriptor>(), out _, IntPtr.Zero))
                return null;
            return d.IncursSeekPenalty != 0;
        }
        catch { return null; }
    }

    /// <summary>Lowers CPU and I/O priority of the calling thread (Windows background mode)</summary>
    public static void EnterBackgroundMode()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { SetThreadPriority(GetCurrentThread(), 0x00010000 /* THREAD_MODE_BACKGROUND_BEGIN */); } catch { }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;
        public int AdditionalParameters;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, ref StoragePropertyQuery input, int inputSize,
        out SeekPenaltyDescriptor output, int outputSize, out int returned, IntPtr overlapped);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}

/// <summary>Index of one drive; parents always precede children, deleted entries are tombstones</summary>
internal sealed class DriveIndex
{
    private const int Version = 2;
    private const byte FlagDir = 1, FlagDeleted = 2;

    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly List<string> _name = new();
    private readonly List<int> _parent = new();
    private readonly List<long> _size = new();
    private readonly List<long> _mtime = new();
    private readonly List<byte> _flags = new();
    private readonly Dictionary<int, string> _dirPath = new();
    private readonly Dictionary<string, int> _dirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, List<int>> _children = new();
    private readonly Dictionary<int, Dictionary<string, int>> _byName = new(); // only for large folders
    private const int NameMapThreshold = 32;

    public string Root { get; }
    public long LiveCount { get; private set; }
    /// <summary>When the cache was written (MinValue for a fresh scan)</summary>
    public DateTime SavedUtc { get; private set; } = DateTime.MinValue;
    /// <summary>False for a quick index built from the NTFS master file table (names only, sizes follow with the full scan)</summary>
    public bool HasSizes { get; private set; } = true;

    /// <summary>Names-only index from master file table records (parents are linked by reference number)</summary>
    public static DriveIndex FromMft(string root, IReadOnlyList<Native.MftRecord> records)
    {
        var idx = new DriveIndex(root) { HasSizes = false };
        var children = new Dictionary<long, List<int>>(records.Count / 4);
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.Id < 16 || r.Id == r.ParentId) continue; // NTFS system files and the root itself
            if (!children.TryGetValue(r.ParentId, out var l)) children[r.ParentId] = l = new List<int>();
            l.Add(i);
        }
        // breadth first from the root, so parents are always added before their content
        var queue = new Queue<(long Id, int Index)>();
        queue.Enqueue((Native.NtfsMft.RootId, 0));
        while (queue.Count > 0)
        {
            var (id, at) = queue.Dequeue();
            if (!children.TryGetValue(id, out var list)) continue;
            foreach (var ri in list)
            {
                var r = records[ri];
                int added = idx.AddUnlocked(at, r.Name, r.IsDirectory, 0, 0, r.IsDirectory ? Path.Combine(idx._dirPath[at], r.Name) : null);
                if (r.IsDirectory) queue.Enqueue((r.Id, added));
            }
        }
        return idx;
    }

    private DriveIndex(string root)
    {
        Root = root;
        AddUnlocked(-1, "", true, 0, 0, root);
    }

    // ---- building
    private int AddUnlocked(int parent, string name, bool isDir, long size, long mtime, string? dirPath = null)
    {
        int i = _name.Count;
        _name.Add(name);
        _parent.Add(parent);
        _size.Add(isDir ? 0 : size);
        _mtime.Add(mtime);
        _flags.Add(isDir ? FlagDir : (byte)0);
        if (parent >= 0)
        {
            if (!_children.TryGetValue(parent, out var ch)) _children[parent] = ch = new List<int>();
            ch.Add(i);
            if (_byName.TryGetValue(parent, out var map)) map[name] = i;
        }
        if (isDir)
        {
            dirPath ??= Path.Combine(_dirPath[parent], name);
            _dirPath[i] = dirPath;
            _dirs[Key(dirPath)] = i;
        }
        if (parent >= 0) LiveCount++;
        return i;
    }

    private readonly record struct Raw(string Name, bool IsDir, long Size, long Mtime, bool Descend);

    private static List<Raw> List(string dir)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            BufferSize = 64 * 1024,
            ReturnSpecialDirectories = false
        };
        try
        {
            var e = new FileSystemEnumerable<Raw>(dir, (ref FileSystemEntry x) => new Raw(
                x.FileName.ToString(), x.IsDirectory, x.Length, x.LastWriteTimeUtc.UtcTicks,
                x.IsDirectory && (x.Attributes & FileAttributes.ReparsePoint) == 0), opts);
            return e.ToList();
        }
        catch { return new List<Raw>(); }
    }

    /// <summary>Full scan with several low-priority threads</summary>
    public static DriveIndex Scan(string root, CancellationToken ct, Action<long>? progress = null, int workers = 0)
    {
        var idx = new DriveIndex(root);
        var work = new BlockingCollection<string>(new ConcurrentQueue<string>());
        var output = new BlockingCollection<(string Dir, List<Raw> Items)>(new ConcurrentQueue<(string, List<Raw>)>());
        int pending = 1;
        work.Add(root);

        if (workers <= 0) workers = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        var threads = new List<Thread>();
        int alive = workers;
        for (int w = 0; w < workers; w++)
        {
            var t = new Thread(() =>
            {
                DiskInfo.EnterBackgroundMode(); // low CPU and I/O priority: other programs keep the disk
                try
                {
                    foreach (var dir in work.GetConsumingEnumerable(ct))
                    {
                        var items = List(dir);
                        output.Add((dir, items)); // before queuing subfolders: parents reach the consumer first
                        foreach (var it in items)
                            if (it.Descend) { Interlocked.Increment(ref pending); work.Add(Path.Combine(dir, it.Name)); }
                        if (Interlocked.Decrement(ref pending) == 0) work.CompleteAdding();
                    }
                }
                catch (OperationCanceledException) { }
                finally { if (Interlocked.Decrement(ref alive) == 0) output.CompleteAdding(); }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Index scan" };
            threads.Add(t);
            t.Start();
        }

        long lastReport = 0;
        foreach (var (dir, items) in output.GetConsumingEnumerable(ct))
        {
            if (!idx._dirs.TryGetValue(Key(dir), out int p)) continue;
            foreach (var it in items) idx.AddUnlocked(p, it.Name, it.IsDir, it.Size, it.Mtime, it.IsDir ? Path.Combine(dir, it.Name) : null);
            if (idx.LiveCount - lastReport > 50_000) { lastReport = idx.LiveCount; progress?.Invoke(lastReport); }
        }
        ct.ThrowIfCancellationRequested();
        return idx;
    }

    private static string Key(string dir)
    {
        var k = dir.TrimEnd('\\');
        return k.Length > 2 ? k : dir; // "C:\" stays as is
    }

    // ---- live updates
    /// <summary>Brings one path in sync with the disk (idempotent)</summary>
    public void Refresh(string path)
    {
        string? parentDir = Path.GetDirectoryName(path);
        if (parentDir is null) return;
        string name = Path.GetFileName(path);

        bool isDir = Directory.Exists(path);
        bool isFile = !isDir && File.Exists(path);
        long size = 0, mtime = 0;
        bool reparse = false;
        if (isDir || isFile)
        {
            try
            {
                FileSystemInfo fi = isDir ? new DirectoryInfo(path) : new FileInfo(path);
                mtime = fi.LastWriteTimeUtc.Ticks;
                if (fi is FileInfo f) size = f.Length;
                reparse = (fi.Attributes & FileAttributes.ReparsePoint) != 0;
            }
            catch { }
        }

        _lock.EnterWriteLock();
        try
        {
            if (!_dirs.TryGetValue(Key(parentDir), out int p)) return; // parent not indexed (e.g. behind a junction)
            int existing = FindChild(p, name);
            if (!isDir && !isFile) { if (existing >= 0) RemoveUnlocked(existing); return; }

            if (existing >= 0 && ((_flags[existing] & FlagDir) != 0) != isDir)
            {
                RemoveUnlocked(existing);
                existing = -1;
            }
            if (existing >= 0)
            {
                _name[existing] = name;
                _mtime[existing] = mtime;
                if (isFile) _size[existing] = size;
                return;
            }
            int added = AddUnlocked(p, name, isDir, size, mtime, isDir ? Path.Combine(_dirPath[p], name) : null);
            if (isDir && !reparse) AddSubtreeUnlocked(added, path);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Syncs the direct content of one folder with the disk (used for large batches of changes)</summary>
    public void Reconcile(string dirPath)
    {
        int d;
        _lock.EnterReadLock();
        try { if (!_dirs.TryGetValue(Key(dirPath), out d)) d = -1; }
        finally { _lock.ExitReadLock(); }
        if (d < 0 || !Directory.Exists(dirPath)) { Refresh(dirPath); return; }

        var listing = List(dirPath); // read the disk outside the lock
        var onDisk = new Dictionary<string, Raw>(listing.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var r in listing) onDisk[r.Name] = r;

        _lock.EnterWriteLock();
        try
        {
            if (!_dirs.TryGetValue(Key(dirPath), out d)) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_children.TryGetValue(d, out var ch))
            {
                foreach (var c in ch.ToList())
                {
                    if ((_flags[c] & FlagDeleted) != 0) continue;
                    bool isDir = (_flags[c] & FlagDir) != 0;
                    if (!onDisk.TryGetValue(_name[c], out var r) || r.IsDir != isDir) { RemoveUnlocked(c); continue; }
                    seen.Add(r.Name);
                    _name[c] = r.Name;
                    _mtime[c] = r.Mtime;
                    if (!isDir) _size[c] = r.Size;
                }
            }
            foreach (var r in listing)
            {
                if (seen.Contains(r.Name)) continue;
                string? sub = r.IsDir ? Path.Combine(dirPath, r.Name) : null;
                int i = AddUnlocked(d, r.Name, r.IsDir, r.Size, r.Mtime, sub);
                if (r.Descend) AddSubtreeUnlocked(i, sub!);
            }
        }
        finally { _lock.ExitWriteLock(); }
    }

    private void AddSubtreeUnlocked(int dirIdx, string dirPath)
    {
        var stack = new Stack<(int, string)>();
        stack.Push((dirIdx, dirPath));
        while (stack.Count > 0)
        {
            var (d, path) = stack.Pop();
            foreach (var it in List(path))
            {
                string? sub = it.IsDir ? Path.Combine(path, it.Name) : null;
                int i = AddUnlocked(d, it.Name, it.IsDir, it.Size, it.Mtime, sub);
                if (it.Descend) stack.Push((i, sub!));
            }
        }
    }

    private int FindChild(int parent, string name)
    {
        if (!_children.TryGetValue(parent, out var ch)) return -1;
        if (ch.Count > NameMapThreshold)
        {
            // large folder: hash lookup instead of a linear scan
            if (!_byName.TryGetValue(parent, out var map))
            {
                map = new Dictionary<string, int>(ch.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var c in ch) if ((_flags[c] & FlagDeleted) == 0) map[_name[c]] = c;
                _byName[parent] = map;
            }
            return map.TryGetValue(name, out int hit) ? hit : -1;
        }
        foreach (var c in ch)
            if ((_flags[c] & FlagDeleted) == 0 && string.Equals(_name[c], name, StringComparison.OrdinalIgnoreCase)) return c;
        return -1;
    }

    private void RemoveUnlocked(int i)
    {
        if (_children.TryGetValue(_parent[i], out var siblings)) siblings.Remove(i);
        if (_byName.TryGetValue(_parent[i], out var map) && map.TryGetValue(_name[i], out int m) && m == i) map.Remove(_name[i]);
        var stack = new Stack<int>();
        stack.Push(i);
        while (stack.Count > 0)
        {
            int x = stack.Pop();
            if ((_flags[x] & FlagDeleted) != 0) continue;
            _flags[x] |= FlagDeleted;
            LiveCount--;
            if ((_flags[x] & FlagDir) != 0)
            {
                if (_dirPath.Remove(x, out var dp)) _dirs.Remove(Key(dp));
                if (_children.Remove(x, out var ch)) foreach (var c in ch) stack.Push(c);
                _byName.Remove(x);
            }
        }
    }

    // ---- queries
    public List<IndexHit> Search(IndexQuery q, int limit, CancellationToken ct, string? under) => Search(q, limit, ct, under, out _);

    /// <summary>Matches (at most a few times limit, for ranking) and the exact number of all matches</summary>
    public List<IndexHit> Search(IndexQuery q, int limit, CancellationToken ct, string? under, out long total)
    {
        total = 0;
        _lock.EnterReadLock();
        try
        {
            int n = _name.Count;
            int scopeDir = -1;
            if (under is not null && !_dirs.TryGetValue(Key(under), out scopeDir)) return new List<IndexHit>();
            int cap = Math.Max(limit * 4, 2000);
            var found = new ConcurrentBag<int>();
            long count = 0, stored = 0;
            const int chunk = 64 * 1024;
            var names = _name; var flags = _flags; var sizes = _size; var times = _mtime;
            Parallel.For(0, (n - 1 + chunk - 1) / chunk, new ParallelOptions { CancellationToken = ct }, c =>
            {
                int from = 1 + c * chunk, to = Math.Min(n, from + chunk);
                long local = 0;
                for (int i = from; i < to; i++)
                {
                    byte f = flags[i];
                    if ((f & FlagDeleted) != 0) continue;
                    if (!q.MatchesName(names[i], (f & FlagDir) != 0, sizes[i], times[i])) continue;
                    if (scopeDir >= 0 && !IsBelow(i, scopeDir)) continue;
                    if (q.NeedsPath && !q.MatchesPath(PathOf(i))) continue;
                    local++;
                    // keep counting all matches, but store only enough for ranking
                    if (Interlocked.Read(ref stored) < cap && Interlocked.Increment(ref stored) <= cap) found.Add(i);
                }
                Interlocked.Add(ref count, local);
            });
            total = count;
            return found.Select(Hit).ToList();
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>True if the entry lies somewhere below the folder (walks up the parent chain)</summary>
    private bool IsBelow(int i, int dir)
    {
        for (int p = _parent[i]; p >= 0; p = _parent[p]) if (p == dir) return true;
        return false;
    }

    public long? FolderSize(string path)
    {
        if (!HasSizes) return null;
        _lock.EnterReadLock();
        try
        {
            if (!_dirs.TryGetValue(Key(path), out int d)) return null;
            long sum = 0;
            foreach (var i in Subtree(d)) if ((_flags[i] & FlagDir) == 0) sum += _size[i];
            return sum;
        }
        finally { _lock.ExitReadLock(); }
    }

    public List<IndexHit>? Newest(string folder, int limit)
    {
        if (!HasSizes) return null;
        _lock.EnterReadLock();
        try
        {
            if (!_dirs.TryGetValue(Key(folder), out int d)) return null;
            var heap = new PriorityQueue<int, long>();
            foreach (var i in Subtree(d))
            {
                if ((_flags[i] & FlagDir) != 0) continue;
                heap.Enqueue(i, _mtime[i]);
                if (heap.Count > limit) heap.Dequeue();
            }
            var list = new List<IndexHit>(heap.Count);
            while (heap.Count > 0) list.Add(Hit(heap.Dequeue()));
            list.Reverse();
            return list;
        }
        finally { _lock.ExitReadLock(); }
    }

    public List<IndexHit>? EmptyFolders(string folder)
    {
        _lock.EnterReadLock();
        try
        {
            if (!_dirs.TryGetValue(Key(folder), out int d)) return null;
            // pre-order list of folders, then bottom-up: does the folder contain any file?
            var dirs = new List<int>();
            var hasFile = new Dictionary<int, bool>();
            foreach (var i in Subtree(d)) // parents are always yielded before their content
            {
                if ((_flags[i] & FlagDir) != 0) { dirs.Add(i); hasFile[i] = false; }
                else if (_parent[i] != d) hasFile[_parent[i]] = true;
            }
            for (int k = dirs.Count - 1; k >= 0; k--)
            {
                int x = dirs[k];
                if (hasFile[x] && _parent[x] != d) hasFile[_parent[x]] = true;
            }
            // report only the top-most empty folders
            return dirs.Where(x => !hasFile[x] && (_parent[x] == d || hasFile[_parent[x]])).Select(Hit).ToList();
        }
        finally { _lock.ExitReadLock(); }
    }

    public List<UsageEntry>? Usage(string folder)
    {
        if (!HasSizes) return null;
        _lock.EnterReadLock();
        try
        {
            if (!_dirs.TryGetValue(Key(folder), out int d)) return null;
            var list = new List<UsageEntry>();
            if (!_children.TryGetValue(d, out var ch)) return list;
            foreach (var c in ch)
            {
                if ((_flags[c] & FlagDeleted) != 0) continue;
                if ((_flags[c] & FlagDir) == 0) { list.Add(new UsageEntry(_name[c], PathOf(c), false, _size[c], 1)); continue; }
                long size = 0, files = 0;
                foreach (var i in Subtree(c)) if ((_flags[i] & FlagDir) == 0) { size += _size[i]; files++; }
                list.Add(new UsageEntry(_name[c], PathOf(c), true, size, files));
            }
            return list;
        }
        finally { _lock.ExitReadLock(); }
    }

    public List<FileCandidate>? SameSizeFiles(string folder, long minSize)
    {
        if (!HasSizes) return null;
        _lock.EnterReadLock();
        try
        {
            if (!_dirs.TryGetValue(Key(folder), out int d)) return null;
            var bySize = new Dictionary<long, List<int>>();
            foreach (var i in Subtree(d))
            {
                if ((_flags[i] & FlagDir) != 0 || _size[i] < Math.Max(1, minSize)) continue;
                if (!bySize.TryGetValue(_size[i], out var l)) bySize[_size[i]] = l = new List<int>(2);
                l.Add(i);
            }
            var list = new List<FileCandidate>();
            foreach (var l in bySize.Values)
            {
                if (l.Count < 2) continue;
                foreach (var i in l) { var h = Hit(i); list.Add(new FileCandidate(h.FullPath, h.Size, h.Modified)); }
            }
            return list;
        }
        finally { _lock.ExitReadLock(); }
    }

    public List<IndexHit>? Largest(string folder, int limit)
    {
        if (!HasSizes) return null;
        _lock.EnterReadLock();
        try
        {
            if (!_dirs.TryGetValue(Key(folder), out int d)) return null;
            var heap = new PriorityQueue<int, long>();
            foreach (var i in Subtree(d))
            {
                if ((_flags[i] & FlagDir) != 0) continue;
                heap.Enqueue(i, _size[i]);
                if (heap.Count > limit) heap.Dequeue();
            }
            var list = new List<IndexHit>(heap.Count);
            while (heap.Count > 0) list.Add(Hit(heap.Dequeue()));
            list.Reverse();
            return list;
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>All live entries below a folder (not including it)</summary>
    private IEnumerable<int> Subtree(int dir)
    {
        var stack = new Stack<int>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            int x = stack.Pop();
            if (!_children.TryGetValue(x, out var ch)) continue;
            foreach (var c in ch)
            {
                if ((_flags[c] & FlagDeleted) != 0) continue;
                yield return c;
                if ((_flags[c] & FlagDir) != 0) stack.Push(c);
            }
        }
    }

    private string PathOf(int i) =>
        (_flags[i] & FlagDir) != 0 && _dirPath.TryGetValue(i, out var dp) ? dp : Path.Combine(_dirPath[_parent[i]], _name[i]);

    private IndexHit Hit(int i)
    {
        bool isDir = (_flags[i] & FlagDir) != 0;
        var mt = _mtime[i] > 0 ? new DateTime(_mtime[i], DateTimeKind.Utc).ToLocalTime() : DateTime.MinValue;
        return new IndexHit(PathOf(i), _name[i], isDir, isDir ? -1 : _size[i], mt);
    }

    // ---- cache file
    public void Save(string file)
    {
        if (!HasSizes) return; // a quick names-only index is never cached
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + ".tmp";
        _lock.EnterReadLock();
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var w = new BinaryWriter(fs))
            {
                w.Write("NCIX");
                w.Write(Version);
                w.Write(Root);
                w.Write(DateTime.UtcNow.Ticks);
                var map = new int[_name.Count];
                int live = 0;
                for (int i = 0; i < _name.Count; i++) if (i == 0 || (_flags[i] & FlagDeleted) == 0) map[i] = live++; else map[i] = -1;
                w.Write(live);
                for (int i = 0; i < _name.Count; i++)
                {
                    if (map[i] < 0) continue;
                    w.Write(i == 0 ? -1 : map[_parent[i]]);
                    w.Write(_name[i]);
                    w.Write(_flags[i]);
                    w.Write(_size[i]);
                    w.Write(_mtime[i]);
                }
            }
        }
        finally { _lock.ExitReadLock(); }
        File.Move(tmp, file, overwrite: true);
    }

    public static DriveIndex? TryLoad(string file, string root)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            using var r = new BinaryReader(fs);
            if (r.ReadString() != "NCIX" || r.ReadInt32() != Version) return null;
            if (!string.Equals(r.ReadString(), root, StringComparison.OrdinalIgnoreCase)) return null;
            var saved = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            int count = r.ReadInt32();
            var idx = new DriveIndex(root) { SavedUtc = saved };
            // entry 0 (root) is created by the constructor
            r.ReadInt32(); r.ReadString(); r.ReadByte(); r.ReadInt64(); r.ReadInt64();
            for (int i = 1; i < count; i++)
            {
                int parent = r.ReadInt32();
                string name = r.ReadString();
                byte flags = r.ReadByte();
                long size = r.ReadInt64();
                long mtime = r.ReadInt64();
                if (parent < 0 || parent >= i || !idx._dirPath.ContainsKey(parent)) return null; // corrupt
                idx.AddUnlocked(parent, name, (flags & FlagDir) != 0, size, mtime);
            }
            return idx;
        }
        catch { return null; }
    }
}
