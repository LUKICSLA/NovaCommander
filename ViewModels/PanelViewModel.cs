using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Windows.Input;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Mvvm;
using NovaCommander.Services;
using NovaCommander.Services.Vfs;

namespace NovaCommander.ViewModels;

public sealed class PanelViewModel : ObservableObject, IDisposable
{
    private readonly Dispatcher _ui;
    private readonly Func<bool> _showHidden;

    private List<FileItem> _all = new();
    private IReadOnlyList<FileItem> _items = Array.Empty<FileItem>();
    private FileItem? _selected;
    private string _currentPath = "";
    private string _pathInput = "";
    private string _filter = "";
    private bool _isActive, _isLoading, _isCurrentTab, _isVirtualList;
    private string _status = "", _notice = "", _freeSpace = "";
    private double _usedPercent;
    private IVfs? _vfs;
    private ArchiveVfs? _pendingArchive;
    private string _virtualReturn = "";
    private string? _wcRoot;
    private string _svnText = "";
    private CancellationTokenSource? _svnCts;

    private readonly List<string> _back = new();
    private readonly Stack<string> _forward = new();

    private CancellationTokenSource? _loadCts, _sizeCts;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _watchDebounce;
    private DateTime _watchPendingSince = DateTime.MaxValue;

    public PanelViewModel(MainViewModel main, ObservableCollection<DriveItem> drives, Func<bool> showHidden)
    {
        Main = main;
        Drives = drives;
        _showHidden = showHidden;
        _ui = Dispatcher.CurrentDispatcher;

        _watchDebounce = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(350) };
        _watchDebounce.Tick += async (_, _) =>
        {
            _watchDebounce.Stop();
            _watchPendingSince = DateTime.MaxValue;
            await RefreshAsync();
        };

        NavigateDriveCommand = new RelayCommand(p => { if (p is string root) _ = NavigateAsync(root); });
        BackCommand = new RelayCommand(GoBack, () => _back.Count > 0);
        ForwardCommand = new RelayCommand(GoForward, () => _forward.Count > 0);
        UpCommand = new RelayCommand(GoUp);
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
    }

    public MainViewModel Main { get; }
    public ObservableCollection<DriveItem> Drives { get; }
    public ICommand NavigateDriveCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand ForwardCommand { get; }
    public ICommand UpCommand { get; }
    public ICommand RefreshCommand { get; }

    public event Action<FileItem?>? FocusItemRequested;

    public SortColumn SortColumn { get; private set; } = SortColumn.Name;
    public bool SortAscending { get; private set; } = true;

    public IReadOnlyList<FileItem> Items { get => _items; private set => Set(ref _items, value); }
    public IReadOnlyList<FileItem> AllItems => _all;
    public FileItem? SelectedItem { get => _selected; set => Set(ref _selected, value); }
    public string PathInput { get => _pathInput; set => Set(ref _pathInput, value); }
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    public bool IsCurrentTab { get => _isCurrentTab; set => Set(ref _isCurrentTab, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public string StatusText { get => _status; private set => Set(ref _status, value); }
    public string Notice { get => _notice; set => Set(ref _notice, value); }
    public string FreeSpaceText { get => _freeSpace; private set => Set(ref _freeSpace, value); }
    public double UsedPercent { get => _usedPercent; private set => Set(ref _usedPercent, value); }

    /// <summary>Current VFS; null = local disk</summary>
    public IVfs? Vfs { get => _vfs; private set { if (Set(ref _vfs, value)) { OnPropertyChanged(nameof(IsLocal)); OnPropertyChanged(nameof(LocationGlyph)); } } }
    public bool IsLocal => _vfs is null;
    public string LocationGlyph => _vfs?.Glyph ?? (IsVirtualList ? "" : "");

    /// <summary>Search results or branch view with items from many folders</summary>
    public bool IsVirtualList { get => _isVirtualList; private set { if (Set(ref _isVirtualList, value)) OnPropertyChanged(nameof(LocationGlyph)); } }

    public string CurrentPath
    {
        get => _currentPath;
        private set { if (Set(ref _currentPath, value)) OnPropertyChanged(nameof(TabTitle)); }
    }

    public string TabTitle
    {
        get
        {
            if (IsVirtualList) return "🔍 " + PathInput;
            if (_vfs is not null && _vfs.GetParent(CurrentPath) is null) return _vfs.DisplayName;
            var t = CurrentPath.TrimEnd('\\', '/');
            int i = Math.Max(t.LastIndexOf('\\'), t.LastIndexOf('/'));
            return i >= 0 && i < t.Length - 1 ? t[(i + 1)..] : CurrentPath;
        }
    }

    /// <summary>SVN working copy root, if any</summary>
    public string? WcRoot => _wcRoot;
    public bool IsSvn => _wcRoot is not null;
    public string SvnText { get => _svnText; private set => Set(ref _svnText, value); }

    private void SetWcRoot(string? root)
    {
        if (string.Equals(root, _wcRoot, StringComparison.OrdinalIgnoreCase)) return;
        _wcRoot = root;
        OnPropertyChanged(nameof(WcRoot));
        OnPropertyChanged(nameof(IsSvn));
        if (root is null) SvnText = "";
    }

    /// <summary>Loads SVN status of the current folder in the background</summary>
    private async Task RefreshSvnAsync(string path, IReadOnlyList<FileItem> items)
    {
        _svnCts?.Cancel();
        var root = _vfs is null && !IsVirtualList && SvnService.Available ? SvnService.FindWorkingCopyRoot(path) : null;
        SetWcRoot(root);
        if (root is null) return;
        var cts = new CancellationTokenSource();
        _svnCts = cts;
        try
        {
            var statusTask = SvnService.StatusAsync(path, true, cts.Token);
            var infoTask = SvnService.InfoAsync(path, null, cts.Token);
            var status = await statusTask;
            var info = await infoTask;
            if (cts.IsCancellationRequested) return;

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var self = status.FirstOrDefault(e => string.Equals(Path.TrimEndingDirectorySeparator(e.Path), full, StringComparison.OrdinalIgnoreCase));
            var fallback = self?.State is SvnState.Unversioned or SvnState.Ignored ? self.State : SvnState.Normal;
            var agg = SvnService.Aggregate(path, status);
            foreach (var it in items)
                if (!it.IsParent) it.Svn = agg.TryGetValue(it.Name, out var st) ? st : fallback;

            int changes = status.Count(e => e.TreeConflict || e.PropState is SvnState.Modified or SvnState.Conflicted ||
                e.State is SvnState.Modified or SvnState.Added or SvnState.Deleted or SvnState.Replaced or SvnState.Conflicted or SvnState.Missing);
            SvnText = $"r{info?.Revision} • {info?.RelativeUrl}" + (changes > 0 ? $" • {changes} changed" : " • no changes");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SvnText = "SVN: " + ex.Message.Split('\n')[0]; }
    }

    public IReadOnlyList<string> History => _back.AsEnumerable().Reverse().Take(25).ToList();

    public string Filter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value)) return;
            var keep = SelectedItem;
            ApplyFilter();
            SelectedItem = keep is not null && Items.Contains(keep) ? keep : Items.FirstOrDefault(i => !i.IsParent) ?? Items.FirstOrDefault();
            FocusItemRequested?.Invoke(SelectedItem);
        }
    }

    // ===================================================================== Navigation
    private IVfs? ResolveVfs(string path)
    {
        var remote = Main.ResolveVfs(path);
        if (remote is not null) return remote;
        if (_vfs is ArchiveVfs a && a.Owns(path)) return a;
        if (_pendingArchive is not null && _pendingArchive.Owns(path)) return _pendingArchive;
        return null;
    }

    public async Task NavigateAsync(string path, string? selectName = null, bool addHistory = true, int? fallbackIndex = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        path = path.Trim().Trim('"');
        var vfs = ResolveVfs(path);

        if (vfs is null)
        {
            if (path.Contains("://"))
            {
                Notice = "⚠ Connect to the server first (Ctrl+N).";
                PathInput = CurrentPath;
                return;
            }
            try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)); }
            catch (Exception ex) { Notice = ex.Message; return; }
            if (path.Length == 2 && path[1] == ':') path += "\\";

            // archive path -> open as folder
            if (File.Exists(path) && ArchiveVfs.IsSupported(path)) { await OpenArchiveAsync(path); return; }
        }

        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        bool sameDir = !IsVirtualList && string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase);
        var markedNames = sameDir ? _all.Where(i => i.IsMarked).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        var knownSizes = sameDir ? _all.Where(i => i.IsDirectory && i.Size >= 0 && !i.IsParent)
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Size, StringComparer.OrdinalIgnoreCase) : null;

        bool hidden = _showHidden();
        var comparer = new FileItemComparer(SortColumn, SortAscending);

        var task = Task.Run(async () =>
        {
            List<FileItem> list;
            string? parent;
            if (vfs is null)
            {
                list = DirectoryReader.Read(path, hidden, cts.Token);
                parent = Directory.GetParent(path)?.FullName;
            }
            else
            {
                list = await vfs.ListAsync(path, hidden, cts.Token).ConfigureAwait(false);
                parent = vfs.GetParent(path) ?? (vfs is ArchiveVfs av ? Path.GetDirectoryName(av.Root) : null);
            }
            if (parent is not null) list.Add(FileItem.Parent(parent));
            list.Sort(comparer);
            foreach (var it in list)
            {
                if (markedNames is not null && markedNames.Contains(it.Name)) it.IsMarked = true;
                if (knownSizes is not null && it.IsDirectory && knownSizes.TryGetValue(it.Name, out var s)) it.Size = s;
                IconCache.Assign(it, cts.Token);
            }
            return list;
        }, cts.Token);

        try
        {
            if (await Task.WhenAny(task, Task.Delay(120)) != task) IsLoading = true;
            var list = await task;
            if (cts != _loadCts) return;

            if (!sameDir)
            {
                if (addHistory && CurrentPath.Length > 0 && !IsVirtualList)
                {
                    _back.Remove(CurrentPath);
                    _back.Add(CurrentPath);
                    if (_back.Count > 100) _back.RemoveAt(0);
                    _forward.Clear();
                }
                _sizeCts?.Cancel();
                _sizeCts = null;
                _filter = "";
                OnPropertyChanged(nameof(Filter));
            }

            // switching VFS: close the old one, adopt the pending one
            if (!ReferenceEquals(_vfs, vfs) && _vfs is ArchiveVfs old) old.Dispose();
            if (ReferenceEquals(vfs, _pendingArchive)) _pendingArchive = null;
            Vfs = vfs;
            IsVirtualList = false;

            CurrentPath = path;
            PathInput = path;
            Notice = "";
            _all = list;
            ApplyFilter();

            FileItem? sel = null;
            if (selectName is not null)
                sel = Items.FirstOrDefault(i => string.Equals(i.Name, selectName, StringComparison.OrdinalIgnoreCase));
            if (sel is null && fallbackIndex is int fi && Items.Count > 0)
                sel = Items[Math.Clamp(fi, 0, Items.Count - 1)];
            SelectedItem = sel ?? Items.FirstOrDefault();

            if (vfs is null) { if (!sameDir) SetupWatcher(path); }
            else { _watcher?.Dispose(); _watcher = null; }
            UpdateStatus();
            _ = UpdateFreeSpaceAsync(path);
            OnPropertyChanged(nameof(TabTitle));
            FocusItemRequested?.Invoke(SelectedItem);
            _ = RefreshSvnAsync(path, list);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts == _loadCts) Notice = "⚠ " + ex.Message;
            PathInput = IsVirtualList ? PathInput : CurrentPath;
            if (_pendingArchive is not null && ReferenceEquals(vfs, _pendingArchive)) { _pendingArchive.Dispose(); _pendingArchive = null; }
        }
        finally
        {
            if (cts == _loadCts) IsLoading = false;
        }
    }

    public async Task OpenArchiveAsync(string path, bool force = false)
    {
        try
        {
            var a = await Task.Run(() => ArchiveVfs.Open(path, force));
            _pendingArchive?.Dispose();
            _pendingArchive = a;
            await NavigateAsync(a.Root);
        }
        catch (Exception ex) { Notice = "⚠ The archive cannot be opened: " + ex.Message; }
    }

    public Task RefreshAsync(int? fallbackIndex = null)
    {
        if (IsVirtualList)
        {
            // search results: drop items that no longer exist
            var keep = _all.Where(i => i.IsParent || File.Exists(i.FullPath) || Directory.Exists(i.FullPath)).ToList();
            if (keep.Count != _all.Count) { _all = keep; ApplyFilter(); UpdateStatus(); }
            return Task.CompletedTask;
        }
        return CurrentPath.Length == 0 ? Task.CompletedTask : NavigateAsync(CurrentPath, SelectedItem?.Name, false, fallbackIndex ?? SelectedIndex);
    }

    public int SelectedIndex
    {
        get
        {
            if (SelectedItem is null) return 0;
            for (int i = 0; i < Items.Count; i++) if (ReferenceEquals(Items[i], SelectedItem)) return i;
            return 0;
        }
    }

    public void GoUp()
    {
        if (IsVirtualList) { _ = NavigateAsync(_virtualReturn); return; }
        string? parent;
        string name;
        if (_vfs is not null)
        {
            parent = _vfs.GetParent(CurrentPath);
            name = _vfs.GetName(CurrentPath);
            if (parent is null && _vfs is ArchiveVfs a)
            {
                parent = Path.GetDirectoryName(a.Root);
                name = Path.GetFileName(a.Root);
            }
        }
        else
        {
            parent = Directory.GetParent(CurrentPath)?.FullName;
            name = Path.GetFileName(Path.TrimEndingDirectorySeparator(CurrentPath));
        }
        if (parent is not null) _ = NavigateAsync(parent, name);
    }

    public void GoBack()
    {
        if (_back.Count == 0) return;
        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _forward.Push(CurrentPath);
        _ = NavigateAsync(target, addHistory: false);
    }

    public void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Add(CurrentPath);
        _ = NavigateAsync(_forward.Pop(), addHistory: false);
    }

    public void Open(FileItem? item)
    {
        if (item is null) return;
        if (item.IsParent) { GoUp(); return; }
        if (item.IsDirectory) { _ = NavigateAsync(item.FullPath); return; }
        if (_vfs is not null) { _ = Main.OpenVirtualFileAsync(this, item); return; }
        if (ArchiveVfs.IsSupported(item.FullPath)) { _ = OpenArchiveAsync(item.FullPath); return; }
        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(item.FullPath) });
        }
        catch (Exception ex) { Notice = "⚠ " + ex.Message; }
    }

    /// <summary>Shows search results or branch view as a virtual folder</summary>
    public void LoadVirtual(string title, List<FileItem> items, Func<FileItem, bool>? marked = null, string? svnRoot = null)
    {
        _loadCts?.Cancel();
        _svnCts?.Cancel();
        SetWcRoot(svnRoot);
        if (!IsVirtualList) _virtualReturn = CurrentPath;
        _watcher?.Dispose();
        _watcher = null;
        items.Sort(new FileItemComparer(SortColumn, SortAscending));
        items.Insert(0, FileItem.Parent(_virtualReturn));
        foreach (var it in items)
        {
            if (marked is not null && !it.IsParent) it.IsMarked = marked(it);
            IconCache.Assign(it, CancellationToken.None);
        }
        IsVirtualList = true;
        _all = items;
        _filter = "";
        OnPropertyChanged(nameof(Filter));
        PathInput = title;
        ApplyFilter();
        SelectedItem = Items.Count > 1 ? Items[1] : Items.FirstOrDefault();
        UpdateStatus();
        OnPropertyChanged(nameof(TabTitle));
        FocusItemRequested?.Invoke(SelectedItem);
    }

    // ===================================================================== Filter / sorting
    private void ApplyFilter()
    {
        var f = _filter.Trim();
        if (f.Length == 0) { Items = _all; return; }
        bool wildcard = f.Contains('*') || f.Contains('?');
        Items = _all.Where(i => i.IsParent ||
            (wildcard ? FileSystemName.MatchesSimpleExpression(f, i.Name) : i.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public void Sort(SortColumn col)
    {
        if (SortColumn == col) SortAscending = !SortAscending;
        else { SortColumn = col; SortAscending = col is SortColumn.Name or SortColumn.Extension; }
        var keep = SelectedItem;
        _all.Sort(new FileItemComparer(SortColumn, SortAscending));
        _all = new List<FileItem>(_all);
        ApplyFilter();
        SelectedItem = keep;
        FocusItemRequested?.Invoke(keep);
        OnPropertyChanged(nameof(SortColumn));
    }

    // ===================================================================== Selection
    public void ToggleMark(FileItem? item)
    {
        if (item is null || item.IsParent) return;
        item.IsMarked = !item.IsMarked;
        UpdateStatus();
    }

    public void MarkRange(int from, int to)
    {
        if (from > to) (from, to) = (to, from);
        for (int i = Math.Max(0, from); i <= to && i < Items.Count; i++)
            if (!Items[i].IsParent) Items[i].IsMarked = true;
        UpdateStatus();
    }

    public void MarkAll(bool mark)
    {
        foreach (var i in Items) if (!i.IsParent) i.IsMarked = mark;
        UpdateStatus();
    }

    public void InvertMarks()
    {
        foreach (var i in Items) if (!i.IsParent) i.IsMarked = !i.IsMarked;
        UpdateStatus();
    }

    /// <summary>Masks separated by ";", exclusions after "|", e.g. "*.cs;*.xaml | *.g.cs"</summary>
    public int MarkByMask(string mask, bool mark, bool includeDirs = false)
    {
        var parts = mask.Split('|', 2);
        var inc = parts[0].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var exc = parts.Length > 1 ? parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
        int n = 0;
        foreach (var i in Items)
        {
            if (i.IsParent || (i.IsDirectory && !includeDirs)) continue;
            string name = i.Name;
            bool match = inc.Any(m => m == "*.*" || FileSystemName.MatchesSimpleExpression(m, name)) &&
                         !exc.Any(m => FileSystemName.MatchesSimpleExpression(m, name));
            if (match) { i.IsMarked = mark; n++; }
        }
        UpdateStatus();
        return n;
    }

    public List<FileItem> GetTargets()
    {
        var marked = Items.Where(i => i.IsMarked).ToList();
        if (marked.Count > 0) return marked;
        return SelectedItem is { IsParent: false } s ? new List<FileItem> { s } : new List<FileItem>();
    }

    // ===================================================================== Folder sizes
    public void CalculateSizes(IEnumerable<FileItem> dirs)
    {
        var list = dirs.Where(d => d.IsDirectory && !d.IsParent && !d.IsCalculating).ToList();
        if (list.Count == 0) return;
        _sizeCts ??= new CancellationTokenSource();
        var ct = _sizeCts.Token;
        var vfs = _vfs;
        foreach (var d in list) d.IsCalculating = true;

        _ = Task.Run(async () =>
        {
            await Parallel.ForEachAsync(list, new ParallelOptions { MaxDegreeOfParallelism = vfs is null ? 4 : 1 }, async (d, _) =>
            {
                try
                {
                    d.Size = vfs is null
                        ? DirectoryReader.DirectorySize(d.FullPath, ct)
                        : (await vfs.WalkAsync(d.FullPath, ct).ConfigureAwait(false)).Where(e => !e.IsDirectory).Sum(e => e.Length);
                }
                catch { }
                finally { d.IsCalculating = false; }
            });
            _ = _ui.BeginInvoke(UpdateStatus);
        });
    }

    // ===================================================================== Status
    public void UpdateStatus()
    {
        long files = 0, dirs = 0, size = 0, mFiles = 0, mDirs = 0, mSize = 0;
        foreach (var i in _all)
        {
            if (i.IsParent) continue;
            long s = Math.Max(0, i.Size);
            if (i.IsDirectory) dirs++; else files++;
            size += i.IsDirectory ? 0 : s;
            if (i.IsMarked)
            {
                if (i.IsDirectory) mDirs++; else mFiles++;
                mSize += s;
            }
        }
        StatusText = mFiles + mDirs > 0
            ? $"Selected: {Format.Size(mSize)}  •  {Format.Number(mFiles)}/{Format.Number(files)} files, {Format.Number(mDirs)}/{Format.Number(dirs)} folders"
            : $"{Format.Number(files)} files ({Format.Size(size)}), {Format.Number(dirs)} folders";
    }

    private async Task UpdateFreeSpaceAsync(string path)
    {
        if (_vfs is not null)
        {
            FreeSpaceText = _vfs.IsRemote ? "🌐 " + _vfs.DisplayName : "📦 " + _vfs.DisplayName;
            UsedPercent = 0;
            return;
        }
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return;
            var (free, total) = await Task.Run(() => { var d = new DriveInfo(root); return (d.AvailableFreeSpace, d.TotalSize); });
            if (!string.Equals(Path.GetPathRoot(CurrentPath), root, StringComparison.OrdinalIgnoreCase)) return;
            FreeSpaceText = $"{Format.Size(free)} free of {Format.Size(total)}";
            UsedPercent = total > 0 ? (total - free) * 100.0 / total : 0;
        }
        catch { FreeSpaceText = ""; UsedPercent = 0; }
    }

    // ===================================================================== Auto-refresh
    private void SetupWatcher(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            var w = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024
            };
            FileSystemEventHandler h = (_, _) => ScheduleRefresh();
            w.Created += h; w.Deleted += h; w.Changed += h;
            w.Renamed += (_, _) => ScheduleRefresh();
            w.Error += (_, _) => ScheduleRefresh();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { }
    }

    private void ScheduleRefresh() => _ui.BeginInvoke(() =>
    {
        if (_watchPendingSince == DateTime.MaxValue) _watchPendingSince = DateTime.UtcNow;
        if (DateTime.UtcNow - _watchPendingSince > TimeSpan.FromSeconds(1.5))
        {
            _watchDebounce.Stop();
            _watchPendingSince = DateTime.MaxValue;
            _ = RefreshAsync();
            return;
        }
        _watchDebounce.Stop();
        _watchDebounce.Start();
    });

    /// <summary>On server disconnect, returns the panel to a local drive</summary>
    public void LeaveVfs(string localPath)
    {
        Vfs = null;
        _ = NavigateAsync(localPath);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _loadCts?.Cancel();
        _sizeCts?.Cancel();
        _svnCts?.Cancel();
        if (_vfs is ArchiveVfs a) a.Dispose();
        _pendingArchive?.Dispose();
    }
}
