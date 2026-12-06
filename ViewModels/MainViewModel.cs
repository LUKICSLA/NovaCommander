using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Mvvm;
using NovaCommander.Services;
using NovaCommander.Services.Vfs;

namespace NovaCommander.ViewModels;

public interface IDialogService
{
    string? Prompt(string title, string message, string initial, string okText, int selectLength = -1);
    int Ask(string title, string message, int defaultIndex, int cancelIndex, params string[] buttons);
    void Info(string title, string message);
    (string Text, int Choice, bool Check)? PromptEx(string title, string message, string? initial, string[]? choices, int choice,
        string? checkText, bool check, string okText);
    void QuickView(string path);
    void ShowChecksums(IReadOnlyList<(string Path, string Relative)> files, string baseDir, string suggestedName);
    void ShowVerify(string checksumFile);
    void ShowSearch(string root);
    void ShowMultiRename(IReadOnlyList<FileItem> items, PanelViewModel panel);
    void ShowSync(string left, string right);
    void ShowDiff(string left, string right);
    void ShowAttributes(IReadOnlyList<FileItem> items, PanelViewModel panel);
    ServerProfile? ShowConnections();
    void ShowMenu(IReadOnlyList<MenuEntry> entries);
    void ShowCommandPalette();
    (string User, string Password, bool Save)? Login(string title, string message, string user);
    void ShowSvnCommit(IReadOnlyList<string> paths, string wcRoot);
    void ShowSvnLog(string target);
}

public sealed class MainViewModel : ObservableObject
{
    private readonly FileOperationService _ops = new();
    private readonly DispatcherTimer _jobTimer;
    private readonly Dispatcher _ui;
    private readonly List<IVfs> _remotes = new();
    private PanelSide _activeSide;
    private bool _isDark, _showHidden;
    private string _commandText = "";
    private string? _updateVersion;
    private readonly Dictionary<string, SvnCredentials> _svnCreds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _svnTrust = new(StringComparer.OrdinalIgnoreCase);

    public MainViewModel(Settings settings)
    {
        Settings = settings;
        _ui = Dispatcher.CurrentDispatcher;
        _isDark = settings.DarkTheme;
        _showHidden = settings.ShowHidden;
        _ops.Parallelism = Math.Clamp(settings.Parallelism, 1, 32);
        SvnService.Reset(settings.SvnPath);
        Updates = new UpdateService(settings.EffectiveUpdateFeed);

        LeftSide = new PanelSide(CreatePanel());
        RightSide = new PanelSide(CreatePanel());
        LeftSide.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PanelSide.Current)) OnPropertyChanged(nameof(Left)); };
        RightSide.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PanelSide.Current)) OnPropertyChanged(nameof(Right)); };
        _activeSide = LeftSide;
        Left.IsActive = true;

        _jobTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(150) };
        _jobTimer.Tick += (_, _) =>
        {
            foreach (var j in Jobs) j.Tick();
            if (Jobs.All(j => j.IsDone)) _jobTimer.Stop();
        };
        Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasJobs));

        RelayCommand C(Action a) => new(a);
        RelayCommand A(Func<Task> a) => new(() => _ = a());

        CopyCommand = A(() => CopyOrMoveAsync(false));
        MoveCommand = A(() => CopyOrMoveAsync(true));
        DeleteCommand = A(() => DeleteAsync(false));
        DeletePermanentCommand = A(() => DeleteAsync(true));
        MkDirCommand = A(MakeDirectoryAsync);
        RenameCommand = A(RenameAsync);
        ViewCommand = A(ViewAsync);
        EditCommand = A(EditAsync);
        OpenCommand = C(() => Active.Open(Active.SelectedItem));
        RefreshCommand = C(() => { _ = Left.RefreshAsync(); _ = Right.RefreshAsync(); RefreshDrives(); });
        SwapCommand = C(Swap);
        ToggleThemeCommand = C(() => IsDark = !IsDark);
        ToggleHiddenCommand = C(() => ShowHidden = !ShowHidden);
        PropertiesCommand = C(() => { if (Active.IsLocal && Active.SelectedItem is { IsParent: false } i) Native.Win32.ShowProperties(i.FullPath); });
        CopyPathCommand = C(() => CopyToClipboard(true));
        CopyNamesCommand = C(() => CopyToClipboard(false));
        ExplorerCommand = C(OpenInExplorer);
        TerminalCommand = C(OpenTerminal);
        CalcSizeCommand = C(() => Active.CalculateSizes(Active.GetTargets()));
        DismissJobCommand = new RelayCommand(p => { if (p is FileJob j) Jobs.Remove(j); });
        ShowJobErrorsCommand = new RelayCommand(p => { if (p is FileJob j) ShowErrors(j); });

        NewTabCommand = C(NewTab);
        CloseTabCommand = new RelayCommand(p => CloseTab(p as PanelViewModel ?? Active));
        SelectTabCommand = new RelayCommand(p => { if (p is PanelViewModel t) { SetActive(t); FocusRequested?.Invoke(); } });
        NextTabCommand = C(() => CycleTab(1));
        PrevTabCommand = C(() => CycleTab(-1));

        ChecksumCreateCommand = A(CreateChecksumsAsync);
        ChecksumVerifyCommand = C(VerifyChecksums);
        SearchCommand = C(() => { if (RequireLocal()) Dialogs.ShowSearch(Active.IsVirtualList ? Active.CurrentPath : Active.CurrentPath); });
        MultiRenameCommand = C(MultiRenameCmd);
        SyncCommand = C(() => { if (Left.IsLocal && Right.IsLocal) Dialogs.ShowSync(Left.CurrentPath, Right.CurrentPath); else Active.Notice = "⚠ Synchronization works between local folders."; });
        CompareDirsCommand = C(CompareDirectories);
        DiffCommand = C(DiffFiles);
        BranchViewCommand = A(BranchViewAsync);
        SelectMaskCommand = C(() => SelectByMask(true));
        UnselectMaskCommand = C(() => SelectByMask(false));
        SelectSameExtCommand = C(SelectSameExtension);
        MarkAllCommand = C(() => Active.MarkAll(true));
        UnmarkAllCommand = C(() => Active.MarkAll(false));
        InvertMarksCommand = C(() => Active.InvertMarks());
        HotlistCommand = C(ShowHotlist);
        HistoryCommand = C(ShowHistory);
        PackCommand = A(PackAsync);
        UnpackCommand = A(UnpackAsync);
        OpenAsArchiveCommand = C(() => { if (Active.IsLocal && Active.SelectedItem is { IsDirectory: false } i) _ = Active.OpenArchiveAsync(i.FullPath, true); });
        SplitCommand = A(SplitAsync);
        CombineCommand = A(CombineAsync);
        WipeCommand = A(WipeAsync);
        LinkCommand = C(CreateLink);
        AttributesCommand = C(() => { if (RequireLocal()) { var t = Active.GetTargets(); if (t.Count > 0) Dialogs.ShowAttributes(t, Active); } });
        ConnectCommand = A(async () => { var p = Dialogs.ShowConnections(); if (p is not null) await ConnectAsync(p); });
        DisconnectCommand = C(Disconnect);
        PaletteCommand = C(() => Dialogs.ShowCommandPalette());
        MenuCommand = C(ShowMainMenu);
        RunCommandLineCommand = new RelayCommand(p => RunCommandLine(p is true));
        EqualizePanelsCommand = C(() => _ = Inactive.NavigateAsync(Active.CurrentPath));

        SvnUpdateCommand = A(SvnUpdateAsync);
        SvnCommitCommand = C(SvnCommit);
        SvnLogCommand = C(SvnLog);
        SvnDiffCommand = A(SvnDiffAsync);
        SvnAddCommand = A(() => SvnSimpleAsync("Added to SVN", t => SvnService.AddAsync(t)));
        SvnRevertCommand = A(SvnRevertAsync);
        SvnDeleteCommand = A(SvnDeleteAsync);
        SvnResolveCommand = A(() => SvnSimpleAsync("Marked as resolved", t => SvnService.ResolveAsync(t)));
        SvnCleanupCommand = A(SvnCleanupAsync);
        SvnIgnoreCommand = A(SvnIgnoreAsync);
        SvnCheckoutCommand = A(SvnCheckoutAsync);
        SvnChangesCommand = A(SvnChangesAsync);
        SvnCopyUrlCommand = A(SvnCopyUrlAsync);
        SvnTortoiseCommand = C(SvnOpenTortoise);
        SvnSettingsCommand = C(SvnSettings);

        CheckUpdatesCommand = A(() => CheckUpdatesAsync(manual: true));
        UpdateNowCommand = A(UpdateNowAsync);
        AboutCommand = C(ShowAbout);

        Commands = BuildCommandList();
    }

    public Settings Settings { get; }
    public IDialogService Dialogs { get; set; } = null!;
    public FileOperationService Operations => _ops;

    /// <summary>Asks MainWindow to focus the active panel</summary>
    public event Action? FocusRequested;
    /// <summary>Asks MainWindow to focus the command line</summary>
    public event Action? CommandLineFocusRequested;

    public PanelSide LeftSide { get; }
    public PanelSide RightSide { get; }
    public PanelViewModel Left => LeftSide.Current;
    public PanelViewModel Right => RightSide.Current;
    public PanelViewModel Active => _activeSide.Current;
    public PanelViewModel Inactive => (ReferenceEquals(_activeSide, LeftSide) ? RightSide : LeftSide).Current;
    public bool IsLeftActive => ReferenceEquals(_activeSide, LeftSide);

    public ObservableCollection<DriveItem> Drives { get; } = new();
    public ObservableCollection<FileJob> Jobs { get; } = new();
    public bool HasJobs => Jobs.Count > 0;
    public IReadOnlyList<CommandInfo> Commands { get; }

    public string CommandText { get => _commandText; set => Set(ref _commandText, value); }

    // ---- commands
    public ICommand CopyCommand { get; }
    public ICommand MoveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand DeletePermanentCommand { get; }
    public ICommand MkDirCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand ViewCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand SwapCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand ToggleHiddenCommand { get; }
    public ICommand PropertiesCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand CopyNamesCommand { get; }
    public ICommand ExplorerCommand { get; }
    public ICommand TerminalCommand { get; }
    public ICommand CalcSizeCommand { get; }
    public ICommand DismissJobCommand { get; }
    public ICommand ShowJobErrorsCommand { get; }
    public ICommand NewTabCommand { get; }
    public ICommand CloseTabCommand { get; }
    public ICommand SelectTabCommand { get; }
    public ICommand NextTabCommand { get; }
    public ICommand PrevTabCommand { get; }
    public ICommand ChecksumCreateCommand { get; }
    public ICommand ChecksumVerifyCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand MultiRenameCommand { get; }
    public ICommand SyncCommand { get; }
    public ICommand CompareDirsCommand { get; }
    public ICommand DiffCommand { get; }
    public ICommand BranchViewCommand { get; }
    public ICommand SelectMaskCommand { get; }
    public ICommand UnselectMaskCommand { get; }
    public ICommand SelectSameExtCommand { get; }
    public ICommand MarkAllCommand { get; }
    public ICommand UnmarkAllCommand { get; }
    public ICommand InvertMarksCommand { get; }
    public ICommand HotlistCommand { get; }
    public ICommand HistoryCommand { get; }
    public ICommand PackCommand { get; }
    public ICommand UnpackCommand { get; }
    public ICommand OpenAsArchiveCommand { get; }
    public ICommand SplitCommand { get; }
    public ICommand CombineCommand { get; }
    public ICommand WipeCommand { get; }
    public ICommand LinkCommand { get; }
    public ICommand AttributesCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand PaletteCommand { get; }
    public ICommand MenuCommand { get; }
    public ICommand RunCommandLineCommand { get; }
    public ICommand EqualizePanelsCommand { get; }
    public ICommand SvnUpdateCommand { get; }
    public ICommand SvnCommitCommand { get; }
    public ICommand SvnLogCommand { get; }
    public ICommand SvnDiffCommand { get; }
    public ICommand SvnAddCommand { get; }
    public ICommand SvnRevertCommand { get; }
    public ICommand SvnDeleteCommand { get; }
    public ICommand SvnResolveCommand { get; }
    public ICommand SvnCleanupCommand { get; }
    public ICommand SvnIgnoreCommand { get; }
    public ICommand SvnCheckoutCommand { get; }
    public ICommand SvnChangesCommand { get; }
    public ICommand SvnCopyUrlCommand { get; }
    public ICommand SvnTortoiseCommand { get; }
    public ICommand SvnSettingsCommand { get; }
    public ICommand CheckUpdatesCommand { get; }
    public ICommand UpdateNowCommand { get; }
    public ICommand AboutCommand { get; }

    public UpdateService Updates { get; private set; }

    /// <summary>Available update version, shown in the title bar</summary>
    public string? UpdateVersion
    {
        get => _updateVersion;
        private set { if (Set(ref _updateVersion, value)) OnPropertyChanged(nameof(HasUpdate)); }
    }
    public bool HasUpdate => _updateVersion is not null;

    private List<CommandInfo> BuildCommandList() => new()
    {
        new("File", "Open", "\uE8E5", "Enter", OpenCommand),
        new("File", "Quick view", "\uE890", "F3", ViewCommand),
        new("File", "Edit", "\uE70F", "F4", EditCommand),
        new("File", "Copy", "\uE8C8", "F5", CopyCommand),
        new("File", "Move", "\uE8DE", "F6", MoveCommand),
        new("File", "Rename", "\uE8AC", "F2", RenameCommand),
        new("File", "New folder", "\uE8F4", "F7", MkDirCommand),
        new("File", "Delete to Recycle Bin", "\uE74D", "F8", DeleteCommand),
        new("File", "Delete permanently", "\uE74D", "Shift+F8", DeletePermanentCommand),
        new("File", "Secure delete (overwrite)", "\uE7BA", "Alt+Del", WipeCommand),
        new("File", "Multi-rename", "\uE8AC", "Ctrl+M", MultiRenameCommand),
        new("File", "Attributes and date", "\uE7C3", "Alt+A", AttributesCommand),
        new("File", "Create link (symlink / hard link)", "\uE71B", "Ctrl+Shift+F5", LinkCommand),
        new("File", "Split file", "\uE8C6", "", SplitCommand),
        new("File", "Combine files (.001)", "\uE8C5", "", CombineCommand),
        new("File", "Properties", "\uE946", "Alt+Enter", PropertiesCommand),
        new("File", "Copy full paths", "\uE71B", "Ctrl+Shift+C", CopyPathCommand),
        new("File", "Copy names", "\uE8C8", "Ctrl+Alt+C", CopyNamesCommand),

        new("Select", "Select by mask", "\uE710", "Num +", SelectMaskCommand),
        new("Select", "Deselect by mask", "\uE738", "Num -", UnselectMaskCommand),
        new("Select", "Select same extension", "\uE710", "Alt+Num +", SelectSameExtCommand),
        new("Select", "Select all", "\uE8B3", "Ctrl+A", MarkAllCommand),
        new("Select", "Deselect all", "\uE8E6", "Ctrl+Shift+A", UnmarkAllCommand),
        new("Select", "Invert selection", "\uE8AB", "Num *", InvertMarksCommand),
        new("Select", "Compare folders (selects differences)", "\uE9D5", "Shift+F2", CompareDirsCommand),

        new("Checksums", "Create checksums", "\uE73E", "Ctrl+Shift+H", ChecksumCreateCommand),
        new("Checksums", "Verify checksums", "\uE9D5", "Ctrl+Shift+V", ChecksumVerifyCommand),

        new("Archives", "Pack (ZIP / TAR / TAR.GZ)", "\uF012", "Alt+F5", PackCommand),
        new("Archives", "Extract", "\uF012", "Alt+F9", UnpackCommand),
        new("Archives", "Open as archive", "\uF012", "Ctrl+PgDn", OpenAsArchiveCommand),

        new("Tools", "Find files / duplicates", "\uE721", "Alt+F7", SearchCommand),
        new("Tools", "Synchronize folders", "\uE895", "Ctrl+Shift+S", SyncCommand),
        new("Tools", "Compare file contents", "\uE9D5", "Ctrl+Shift+D", DiffCommand),
        new("Tools", "Branch view (all files)", "\uE8FD", "Ctrl+B", BranchViewCommand),
        new("Tools", "Calculate size", "\uE9D9", "Space", CalcSizeCommand),
        new("Tools", "Terminal here", "\uE756", "Ctrl+`", TerminalCommand),
        new("Tools", "Show in File Explorer", "\uEC50", "", ExplorerCommand),

        new("Network", "Connect (FTP / FTPS / SFTP)", "\uE774", "Ctrl+N", ConnectCommand),
        new("Network", "Disconnect", "\uE711", "Ctrl+Shift+F", DisconnectCommand),

        new("SVN", "Update", "\uE896", "Ctrl+Shift+U", SvnUpdateCommand),
        new("SVN", "Commit...", "\uE898", "Ctrl+Shift+K", SvnCommitCommand),
        new("SVN", "Show log", "\uE81C", "Ctrl+Shift+L", SvnLogCommand),
        new("SVN", "Compare with BASE", "\uE9D5", "Ctrl+Alt+D", SvnDiffCommand),
        new("SVN", "Working copy changes", "\uE7C3", "", SvnChangesCommand),
        new("SVN", "Add", "\uE710", "", SvnAddCommand),
        new("SVN", "Revert changes", "\uE7A7", "", SvnRevertCommand),
        new("SVN", "Delete from SVN", "\uE74D", "", SvnDeleteCommand),
        new("SVN", "Mark conflict as resolved", "\uE73E", "", SvnResolveCommand),
        new("SVN", "Ignore (svn:ignore)", "\uE7B3", "", SvnIgnoreCommand),
        new("SVN", "Cleanup", "\uE894", "", SvnCleanupCommand),
        new("SVN", "Checkout...", "\uE896", "", SvnCheckoutCommand),
        new("SVN", "Copy repository URL", "\uE71B", "", SvnCopyUrlCommand),
        new("SVN", "Repository browser (TortoiseSVN)", "\uE8B7", "", SvnTortoiseCommand),
        new("SVN", "Path to svn.exe...", "\uE713", "", SvnSettingsCommand),

        new("View", "New tab", "\uE710", "Ctrl+T", NewTabCommand),
        new("View", "Close tab", "\uE711", "Ctrl+W", CloseTabCommand),
        new("View", "Next tab", "\uE72A", "Ctrl+Tab", NextTabCommand),
        new("View", "Favorite folders", "\uE734", "Ctrl+D", HotlistCommand),
        new("View", "Folder history", "\uE81C", "Alt+Down", HistoryCommand),
        new("View", "Swap panels", "\uE8AB", "Ctrl+U", SwapCommand),
        new("View", "Same folder in other panel", "\uE8A0", "Ctrl+=", EqualizePanelsCommand),
        new("View", "Refresh", "\uE72C", "Ctrl+R", RefreshCommand),
        new("View", "Hidden files", "\uE7B3", "Ctrl+H", ToggleHiddenCommand),
        new("View", "Light / dark theme", "\uE706", "Alt+T", ToggleThemeCommand),
        new("View", "Command palette", "\uE721", "Ctrl+Shift+P", PaletteCommand),

        new("Help", "Check for updates", "\uE895", "", CheckUpdatesCommand),
        new("Help", "About", "\uE946", "", AboutCommand),
    };

    // ===================================================================== Panels and tabs
    private PanelViewModel CreatePanel() => new(this, Drives, () => ShowHidden);

    public void SetActive(PanelViewModel p)
    {
        var side = LeftSide.Tabs.Contains(p) ? LeftSide : RightSide;
        bool changed = !ReferenceEquals(_activeSide, side) || !ReferenceEquals(side.Current, p);
        _activeSide = side;
        side.Current = p;
        foreach (var t in LeftSide.Tabs.Concat(RightSide.Tabs)) t.IsActive = ReferenceEquals(t, p);
        if (changed)
        {
            OnPropertyChanged(nameof(Active));
            OnPropertyChanged(nameof(IsLeftActive));
        }
    }

    private void NewTab()
    {
        var src = Active;
        var t = CreatePanel();
        _activeSide.Tabs.Insert(_activeSide.Tabs.IndexOf(src) + 1, t);
        SetActive(t);
        _ = t.NavigateAsync(src.IsVirtualList || !src.IsLocal ? Settings.LeftPath : src.CurrentPath);
        FocusRequested?.Invoke();
    }

    private void CloseTab(PanelViewModel p)
    {
        var side = LeftSide.Tabs.Contains(p) ? LeftSide : RightSide;
        if (side.Tabs.Count <= 1) return;
        int i = side.Tabs.IndexOf(p);
        side.Tabs.Remove(p);
        if (ReferenceEquals(side.Current, p)) side.Current = side.Tabs[Math.Min(i, side.Tabs.Count - 1)];
        p.Dispose();
        SetActive(side.Current);
        FocusRequested?.Invoke();
    }

    private void CycleTab(int dir)
    {
        var tabs = _activeSide.Tabs;
        if (tabs.Count < 2) return;
        int i = (tabs.IndexOf(Active) + dir + tabs.Count) % tabs.Count;
        SetActive(tabs[i]);
        FocusRequested?.Invoke();
    }

    public bool IsDark
    {
        get => _isDark;
        set { if (Set(ref _isDark, value)) ThemeManager.Apply(value); }
    }

    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (!Set(ref _showHidden, value)) return;
            _ = Left.RefreshAsync();
            _ = Right.RefreshAsync();
        }
    }

    public async Task InitializeAsync()
    {
        RefreshDrives();
        await Task.WhenAll(RestoreTabs(LeftSide, Settings.LeftTabs, Settings.LeftTab, Settings.LeftPath),
                           RestoreTabs(RightSide, Settings.RightTabs, Settings.RightTab, Settings.RightPath));
        if (Settings.AutoCheckUpdates && Updates.IsInstalled)
        {
            await Task.Delay(4000);
            await CheckUpdatesAsync(manual: false);
        }
    }

    private async Task RestoreTabs(PanelSide side, List<string> paths, int index, string fallback)
    {
        var valid = paths.Where(Directory.Exists).ToList();
        if (valid.Count == 0) valid.Add(Directory.Exists(fallback) ? fallback : "C:\\");
        var tasks = new List<Task> { side.Tabs[0].NavigateAsync(valid[0]) };
        for (int i = 1; i < valid.Count; i++)
        {
            var t = CreatePanel();
            side.Tabs.Add(t);
            tasks.Add(t.NavigateAsync(valid[i]));
        }
        var current = side.Tabs[Math.Clamp(index, 0, side.Tabs.Count - 1)];
        side.Current = current;
        if (ReferenceEquals(side, _activeSide)) SetActive(current);
        await Task.WhenAll(tasks);
    }

    public void SaveSettings(Window w)
    {
        PersistState(w);
        foreach (var t in LeftSide.Tabs.Concat(RightSide.Tabs)) t.Dispose();
        foreach (var r in _remotes) r.Dispose();
    }

    private void PersistState(Window? w)
    {
        static string LocalPath(PanelViewModel p) => p.IsLocal && !p.IsVirtualList ? p.CurrentPath : "";
        Settings.DarkTheme = IsDark;
        Settings.ShowHidden = ShowHidden;
        Settings.LeftTabs = LeftSide.Tabs.Select(LocalPath).Where(s => s.Length > 0).ToList();
        Settings.RightTabs = RightSide.Tabs.Select(LocalPath).Where(s => s.Length > 0).ToList();
        Settings.LeftTab = Math.Max(0, LeftSide.Tabs.IndexOf(LeftSide.Current));
        Settings.RightTab = Math.Max(0, RightSide.Tabs.IndexOf(RightSide.Current));
        if (Settings.LeftTabs.Count > 0) Settings.LeftPath = Settings.LeftTabs[0];
        if (Settings.RightTabs.Count > 0) Settings.RightPath = Settings.RightTabs[0];
        if (w is not null)
        {
            Settings.Maximized = w.WindowState == WindowState.Maximized;
            if (w.WindowState == WindowState.Normal) { Settings.Width = w.Width; Settings.Height = w.Height; }
        }
        Settings.Save();
    }

    // ===================================================================== Drives
    public void RefreshDrives()
    {
        Task.Run(() =>
        {
            var list = new List<DriveItem>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    string glyph = d.DriveType switch
                    {
                        DriveType.Removable => "\uE88E",
                        DriveType.Network => "\uE8CE",
                        DriveType.CDRom => "\uE958",
                        _ => "\uEDA2"
                    };
                    string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.DriveType.ToString() : d.VolumeLabel;
                    list.Add(new DriveItem
                    {
                        Root = d.RootDirectory.FullName,
                        Letter = d.Name.TrimEnd('\\'),
                        Label = label,
                        Glyph = glyph,
                        Tooltip = $"{label} ({d.Name.TrimEnd('\\')})\n{Format.Size(d.AvailableFreeSpace)} free of {Format.Size(d.TotalSize)}"
                    });
                }
                catch { }
            }
            return list;
        }).ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            for (int i = Drives.Count - 1; i >= 0; i--)
                if (!Drives[i].Root.Contains("://")) Drives.RemoveAt(i);
            for (int i = 0; i < t.Result.Count; i++) Drives.Insert(i, t.Result[i]);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ===================================================================== Helpers
    private static string Describe(IReadOnlyList<FileItem> items) =>
        items.Count == 1 ? $"\"{items[0].Name}\"" : Format.Items(items.Count);

    private bool RequireLocal(PanelViewModel? p = null)
    {
        p ??= Active;
        if (p.IsLocal) return true;
        p.Notice = "⚠ This feature is available for local files only.";
        return false;
    }

    public async Task RunJobAsync(FileJob job, Task work)
    {
        Jobs.Add(job);
        _jobTimer.Start();
        await work;
        job.Tick();
        if (job.HasErrors) ShowErrors(job);
        else _ = RemoveLaterAsync(job);
    }

    private async Task RemoveLaterAsync(FileJob job)
    {
        await Task.Delay(3500);
        Jobs.Remove(job);
    }

    private void ShowErrors(FileJob job)
    {
        var errs = job.Errors.Take(25).ToList();
        string more = job.Errors.Count > 25 ? $"\n... and {job.Errors.Count - 25} more" : "";
        Dialogs.Info("Some items could not be processed", string.Join("\n", errs) + more);
    }

    public Task<ConflictChoice> ResolveConflictAsync(string src, string dst)
    {
        return _ui.InvokeAsync(() =>
        {
            static string Info(string p)
            {
                try { var f = new FileInfo(p); return f.Exists ? $"{Format.Size(f.Length)}, {Format.DateLong(f.LastWriteTime)}" : p; }
                catch { return p; }
            }
            string name = dst.Replace('\\', '/');
            name = name[(name.LastIndexOf('/') + 1)..];
            int r = Dialogs.Ask("File already exists",
                $"{name}\n\nNew:      {Info(src)}\nExisting: {Info(dst)}",
                0, 5,
                "Overwrite", "Overwrite all", "Overwrite older", "Skip", "Skip all", "Cancel");
            return r switch
            {
                0 => ConflictChoice.Overwrite,
                1 => ConflictChoice.OverwriteAll,
                2 => ConflictChoice.OverwriteOlderAll,
                3 => ConflictChoice.Skip,
                4 => ConflictChoice.SkipAll,
                _ => ConflictChoice.Cancel
            };
        }).Task;
    }

    private void RefreshBoth()
    {
        _ = Left.RefreshAsync();
        _ = Right.RefreshAsync();
    }

    // ===================================================================== Copy / move
    private async Task CopyOrMoveAsync(bool move)
    {
        var src = Active;
        var dstPanel = Inactive;
        var targets = src.GetTargets();
        if (targets.Count == 0) return;

        string verb = move ? "Move" : "Copy";
        var dest = Dialogs.Prompt(verb, $"{verb} {Describe(targets)} to:", dstPanel.CurrentPath, verb);
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = dest.Trim().Trim('"');

        IVfs? dstVfs = ResolveVfs(dest) ?? (dstPanel.Vfs is { } dv && dv.Owns(dest) ? dv : null);
        IVfs? srcVfs = src.Vfs;
        if (dstVfs is { CanWrite: false })
        {
            Dialogs.Info("Archive is read-only", "Writing into an open archive is not supported yet.\nUse Pack (Alt+F5) to create an archive.");
            return;
        }
        if (move && srcVfs is { CanWrite: false }) move = false;

        var job = new FileJob(move ? JobKind.Move : JobKind.Copy, $"{(move ? "Moving" : "Copying")} {Describe(targets)} -> {dest}");

        if (srcVfs is null && dstVfs is null)
        {
            try
            {
                dest = Path.GetFullPath(Path.Combine(src.CurrentPath, dest));
                Directory.CreateDirectory(dest);
            }
            catch (Exception ex) { Dialogs.Info("Error", ex.Message); return; }
            await RunJobAsync(job, _ops.CopyOrMoveAsync(job, targets.Select(t => t.FullPath).ToList(), dest, move, ResolveConflictAsync));
        }
        else
        {
            await RunJobAsync(job, _ops.TransferAsync(job, srcVfs ?? LocalVfs.Instance,
                targets.Select(t => (t.FullPath, t.IsDirectory)).ToList(), dstVfs ?? LocalVfs.Instance, dest, move, ResolveConflictAsync));
        }
        src.MarkAll(false);
        RefreshBoth();
    }

    public async Task DropAsync(IReadOnlyList<string> paths, string dest, bool move)
    {
        if (paths.Count == 0) return;
        var dstVfs = ResolveVfs(dest);
        string desc = paths.Count == 1 ? $"\"{Path.GetFileName(paths[0])}\"" : Format.Items(paths.Count);
        var job = new FileJob(move ? JobKind.Move : JobKind.Copy, $"{(move ? "Moving" : "Copying")} {desc} -> {dest}");
        if (dstVfs is null)
            await RunJobAsync(job, _ops.CopyOrMoveAsync(job, paths, dest, move, ResolveConflictAsync));
        else if (dstVfs.CanWrite)
            await RunJobAsync(job, _ops.TransferAsync(job, LocalVfs.Instance, paths.Select(p => (p, Directory.Exists(p))).ToList(),
                dstVfs, dest, move, ResolveConflictAsync));
        RefreshBoth();
    }

    // ===================================================================== Delete
    private async Task DeleteAsync(bool permanent)
    {
        var p = Active;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        if (p.Vfs is { CanWrite: false }) { p.Notice = "⚠ The archive is read-only."; return; }
        if (p.Vfs is not null) permanent = true;

        string msg = permanent
            ? $"Permanently delete {Describe(targets)}?\nThis cannot be undone."
            : $"Move {Describe(targets)} to the Recycle Bin?";
        if (Dialogs.Ask(permanent ? "Delete permanently" : "Delete", msg, 0, 1, permanent ? "Delete permanently" : "Move to Recycle Bin", "Cancel") != 0)
            return;

        int index = p.SelectedIndex;
        var job = new FileJob(JobKind.Delete, $"{(permanent ? "Deleting" : "To Recycle Bin:")} {Describe(targets)}");
        if (p.Vfs is { } vfs)
            await RunJobAsync(job, _ops.VfsDeleteAsync(job, vfs, targets.Select(t => (t.FullPath, t.IsDirectory)).ToList()));
        else
            await RunJobAsync(job, _ops.DeleteAsync(job, targets.Select(t => t.FullPath).ToList(), permanent));
        await p.RefreshAsync(index);
        _ = Inactive.RefreshAsync();
    }

    private async Task WipeAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        var r = Dialogs.PromptEx("Secure delete",
            $"{Describe(targets)} will be overwritten and deleted with no way to recover.\n\nNote: SSD controllers may relocate data - for full certainty use disk encryption.",
            null, new[] { "1 pass (zeros) - fast", "3 passes (random data + zeros)" }, 0, null, false, "Overwrite and delete");
        if (r is null) return;
        var job = new FileJob(JobKind.Delete, $"Securely deleting {Describe(targets)}");
        await RunJobAsync(job, _ops.WipeAsync(job, targets.Select(t => t.FullPath).ToList(), r.Value.Choice == 0 ? 1 : 3));
        await p.RefreshAsync();
    }

    // ===================================================================== Folders, rename
    private async Task MakeDirectoryAsync()
    {
        var p = Active;
        if (p.Vfs is { CanWrite: false }) { p.Notice = "⚠ The archive is read-only."; return; }
        var name = Dialogs.Prompt("New folder", "Name (you can also enter a path, e.g. a\\b\\c):", "", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            name = name.Trim();
            if (p.Vfs is { } vfs)
            {
                var path = p.CurrentPath;
                var parts = name.Split('\\', '/', StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    path = vfs.Combine(path, part);
                    await vfs.CreateDirectoryAsync(path, CancellationToken.None);
                }
                await p.NavigateAsync(p.CurrentPath, parts[0], false);
                return;
            }
            var full = Path.GetFullPath(Path.Combine(p.CurrentPath, name));
            Directory.CreateDirectory(full);
            var first = Path.GetRelativePath(p.CurrentPath, full).Split(Path.DirectorySeparatorChar)[0];
            await p.NavigateAsync(p.CurrentPath, first, false);
        }
        catch (Exception ex) { Dialogs.Info("The folder could not be created", ex.Message); }
    }

    private async Task RenameAsync()
    {
        var p = Active;
        if (p.SelectedItem is not { IsParent: false } item) return;
        if (p.Vfs is { CanWrite: false }) { p.Notice = "⚠ The archive is read-only."; return; }
        int sel = item.IsDirectory || item.Extension.Length == 0 ? -1 : item.BaseName.Length;
        var newName = Dialogs.Prompt("Rename", $"New name for \"{item.Name}\":", item.Name, "Rename", sel);
        if (string.IsNullOrWhiteSpace(newName) || newName == item.Name) return;
        newName = newName.Trim();
        try
        {
            if (p.Vfs is { } vfs)
            {
                var parent = vfs.GetParent(item.FullPath)!;
                await vfs.RenameAsync(item.FullPath, vfs.Combine(parent, newName), CancellationToken.None);
                if (!p.IsVirtualList) await p.NavigateAsync(p.CurrentPath, newName, false);
                return;
            }
            string dir = Path.GetDirectoryName(item.FullPath)!;
            string target = Path.Combine(dir, newName);
            if (p.IsSvn && item.Svn is SvnState.Normal or SvnState.Modified && SvnService.Available)
            {
                // versioned file -> svn move keeps history
                var r = await SvnService.RenameAsync(item.FullPath, target);
                if (!r.Ok) throw new IOException(r.Message);
                await p.NavigateAsync(p.CurrentPath, newName, false);
                return;
            }
            bool caseOnly = string.Equals(item.Name, newName, StringComparison.OrdinalIgnoreCase);
            if (item.IsDirectory)
            {
                if (caseOnly)
                {
                    string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N"));
                    Directory.Move(item.FullPath, tmp);
                    Directory.Move(tmp, target);
                }
                else Directory.Move(item.FullPath, target);
            }
            else File.Move(item.FullPath, target);
            if (p.IsVirtualList) await p.RefreshAsync();
            else await p.NavigateAsync(p.CurrentPath, Path.GetFileName(target), false);
        }
        catch (Exception ex) { Dialogs.Info("Rename failed", ex.Message); }
    }

    // ===================================================================== View, edit, VFS files
    public async Task<string?> DownloadToTempAsync(IVfs vfs, FileItem item)
    {
        var dir = Path.Combine(Path.GetTempPath(), "NovaCommander", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var job = new FileJob(JobKind.Copy, $"Downloading \"{item.Name}\"");
        await RunJobAsync(job, _ops.TransferAsync(job, vfs, new[] { (item.FullPath, false) }, LocalVfs.Instance, dir, false, ResolveConflictAsync));
        var local = Path.Combine(dir, item.Name);
        return File.Exists(local) ? local : null;
    }

    public async Task OpenVirtualFileAsync(PanelViewModel p, FileItem item)
    {
        if (p.Vfs is not { } vfs) return;
        var local = await DownloadToTempAsync(vfs, item);
        if (local is null) return;
        if (ArchiveVfs.IsSupported(local)) { await p.OpenArchiveAsync(local); return; }
        try { Process.Start(new ProcessStartInfo(local) { UseShellExecute = true }); }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
    }

    private async Task ViewAsync()
    {
        var p = Active;
        var i = p.SelectedItem;
        if (i is null || i.IsParent) return;
        if (i.IsDirectory) { p.CalculateSizes(new[] { i }); return; }
        if (p.Vfs is { } vfs)
        {
            var local = await DownloadToTempAsync(vfs, i);
            if (local is not null) Dialogs.QuickView(local);
            return;
        }
        Dialogs.QuickView(i.FullPath);
    }

    /// <summary>F4 on a server file: download, edit, offer upload after the editor closes</summary>
    private async Task EditAsync()
    {
        var p = Active;
        var i = p.SelectedItem;
        if (i is null || i.IsDirectory) return;
        string path = i.FullPath;
        IVfs? vfs = p.Vfs;
        if (vfs is not null)
        {
            var local = await DownloadToTempAsync(vfs, i);
            if (local is null) return;
            path = local;
        }
        try
        {
            var before = File.GetLastWriteTimeUtc(path);
            var proc = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
            if (vfs is null || proc is null) return;
            await proc.WaitForExitAsync();
            if (File.GetLastWriteTimeUtc(path) == before || !vfs.CanWrite) return;
            if (Dialogs.Ask("File changed", $"Upload the edited \"{i.Name}\" back to {vfs.DisplayName}?", 0, 1, "Upload", "No") != 0) return;
            var job = new FileJob(JobKind.Copy, $"Uploading \"{i.Name}\"");
            await RunJobAsync(job, _ops.TransferAsync(job, LocalVfs.Instance, new[] { (path, false) }, vfs, vfs.GetParent(i.FullPath)!, false,
                (_, _) => Task.FromResult(ConflictChoice.OverwriteAll)));
            await p.RefreshAsync();
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
    }

    // ===================================================================== Checksums
    private async Task CreateChecksumsAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        string baseDir = p.IsVirtualList ? Path.GetDirectoryName(targets[0].FullPath)! : p.CurrentPath;
        var files = await Task.Run(() =>
        {
            var list = new List<(string, string)>();
            foreach (var t in targets)
            {
                if (t.IsDirectory)
                {
                    foreach (var e in DirectoryReader.Walk(t.FullPath))
                        if (!e.IsDirectory) list.Add((e.FullPath, Path.GetRelativePath(baseDir, e.FullPath)));
                }
                else list.Add((t.FullPath, Path.GetRelativePath(baseDir, t.FullPath)));
            }
            return list;
        });
        if (files.Count == 0) { p.Notice = "No files to process."; return; }
        string suggested = targets.Count == 1 ? targets[0].Name : new DirectoryInfo(baseDir).Name;
        Dialogs.ShowChecksums(files, baseDir, suggested);
    }

    private void VerifyChecksums()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var i = p.SelectedItem;
        if (i is { IsDirectory: false } && Hashing.IsChecksumFile(i.FullPath)) Dialogs.ShowVerify(i.FullPath);
        else p.Notice = "Put the cursor on a .md5 / .sha1 / .sha256 / .sha512 / .sfv / .xxh64 file.";
    }

    // ===================================================================== Comparison
    private void CompareDirectories()
    {
        var l = Left; var r = Right;
        if (l.IsVirtualList || r.IsVirtualList) { Active.Notice = "⚠ Not available in search results."; return; }
        var ld = l.AllItems.Where(i => !i.IsParent).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var rd = r.AllItems.Where(i => !i.IsParent).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        int nl = 0, nr = 0;
        foreach (var i in l.AllItems) i.IsMarked = false;
        foreach (var i in r.AllItems) i.IsMarked = false;

        foreach (var (name, li) in ld)
        {
            if (!rd.TryGetValue(name, out var ri)) { li.IsMarked = true; nl++; continue; }
            if (li.IsDirectory || ri.IsDirectory) continue;
            double diff = (li.Modified - ri.Modified).TotalSeconds;
            if (diff > 2) { li.IsMarked = true; nl++; }
            else if (diff < -2) { ri.IsMarked = true; nr++; }
            else if (li.Size != ri.Size) { li.IsMarked = ri.IsMarked = true; nl++; nr++; }
        }
        foreach (var (name, ri) in rd)
            if (!ld.ContainsKey(name)) { ri.IsMarked = true; nr++; }

        l.UpdateStatus();
        r.UpdateStatus();
        string msg = nl + nr == 0 ? "Folders are identical ✓" : $"Selected newer / unique: left {nl}, right {nr}";
        l.Notice = msg;
        r.Notice = msg;
    }

    private void DiffFiles()
    {
        var a = Active; var b = Inactive;
        if (!a.IsLocal || !b.IsLocal) { a.Notice = "⚠ Comparison works for local files."; return; }
        var marked = a.AllItems.Where(i => i.IsMarked && !i.IsDirectory).ToList();
        if (marked.Count == 2) { Dialogs.ShowDiff(marked[0].FullPath, marked[1].FullPath); return; }
        if (a.SelectedItem is not { IsDirectory: false } left) { a.Notice = "Put the cursor on a file (or select 2 files)."; return; }
        var right = b.AllItems.FirstOrDefault(i => !i.IsDirectory && string.Equals(i.Name, left.Name, StringComparison.OrdinalIgnoreCase))
                    ?? (b.SelectedItem is { IsDirectory: false } bs ? bs : null);
        if (right is null) { a.Notice = "There is no file to compare in the other panel."; return; }
        if (IsLeftActive) Dialogs.ShowDiff(left.FullPath, right.FullPath);
        else Dialogs.ShowDiff(right.FullPath, left.FullPath);
    }

    private async Task BranchViewAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList) return;
        string root = p.CurrentPath;
        p.Notice = "Loading branch view...";
        var items = await Task.Run(() => DirectoryReader.Walk(root).Where(e => !e.IsDirectory).Select(e =>
        {
            DateTime mt;
            try { mt = File.GetLastWriteTime(e.FullPath); } catch { mt = DateTime.MinValue; }
            var rel = Path.GetRelativePath(root, e.FullPath);
            var it = new FileItem(Path.GetFileName(e.FullPath), e.FullPath, false, e.Length, mt, e.Attributes);
            int dot = rel.LastIndexOf('.');
            it.DisplayName = it.Extension.Length > 0 && dot > 0 ? rel[..dot] : rel;
            return it;
        }).ToList());
        p.Notice = "";
        p.LoadVirtual("Branch: " + root, items);
    }

    // ===================================================================== Selection
    private void SelectByMask(bool mark)
    {
        var mask = Dialogs.Prompt(mark ? "Select by mask" : "Deselect by mask",
            "Mask (separate several with \";\", exclusions after \"|\"), e.g. *.cs;*.xaml | *.g.cs", Settings.LastSelectMask, mark ? "Select" : "Deselect");
        if (string.IsNullOrWhiteSpace(mask)) return;
        Settings.LastSelectMask = mask;
        int n = Active.MarkByMask(mask, mark);
        Active.Notice = $"{(mark ? "Selected" : "Deselected")}: {n}";
    }

    private void SelectSameExtension()
    {
        var i = Active.SelectedItem;
        if (i is null || i.IsDirectory) return;
        Active.MarkByMask(i.Extension.Length == 0 ? "*." : "*." + i.Extension, true);
    }

    private void MultiRenameCmd()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        Dialogs.ShowMultiRename(targets, p);
    }

    // ===================================================================== Favorites and history
    private void ShowHotlist()
    {
        var p = Active;
        var entries = new List<MenuEntry>();
        foreach (var b in Settings.Bookmarks)
        {
            var path = b;
            entries.Add(new MenuEntry(path, "\uE734", () => _ = p.NavigateAsync(path)));
        }
        if (entries.Count > 0) entries.Add(MenuEntry.Separator);
        bool isBookmarked = Settings.Bookmarks.Contains(p.CurrentPath, StringComparer.OrdinalIgnoreCase);
        if (p.IsLocal && !p.IsVirtualList && !isBookmarked)
            entries.Add(new MenuEntry("Add current folder", "\uE710", () => { Settings.Bookmarks.Add(p.CurrentPath); Settings.Save(); }));
        if (isBookmarked)
            entries.Add(new MenuEntry("Remove current folder", "\uE738", () =>
            {
                Settings.Bookmarks.RemoveAll(x => string.Equals(x, p.CurrentPath, StringComparison.OrdinalIgnoreCase));
                Settings.Save();
            }));
        foreach (var s in Settings.Servers)
        {
            var srv = s;
            entries.Add(new MenuEntry("🌐 " + srv.Name, "\uE774", () => _ = ConnectAsync(srv)));
        }
        Dialogs.ShowMenu(entries);
    }

    private void ShowHistory()
    {
        var p = Active;
        var entries = p.History.Select(h => new MenuEntry(h, "\uE81C", () => _ = p.NavigateAsync(h))).ToList();
        if (entries.Count == 0) entries.Add(new MenuEntry("(history is empty)"));
        Dialogs.ShowMenu(entries);
    }

    private void ShowMainMenu()
    {
        var entries = new List<MenuEntry>();
        string? group = null;
        foreach (var c in Commands)
        {
            if (group is not null && c.Group != group) entries.Add(MenuEntry.Separator);
            group = c.Group;
            var cmd = c.Command;
            entries.Add(new MenuEntry(c.Name, c.Glyph, () => cmd.Execute(null), c.Gesture));
        }
        Dialogs.ShowMenu(entries);
    }

    // ===================================================================== Archives, splitting, links
    private async Task PackAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        string destDir = Inactive.IsLocal ? Inactive.CurrentPath : p.CurrentPath;
        string baseName = targets.Count == 1 ? Path.GetFileNameWithoutExtension(targets[0].Name) : new DirectoryInfo(p.CurrentPath).Name;
        if (string.IsNullOrEmpty(baseName)) baseName = "archive";
        var r = Dialogs.PromptEx("Pack", $"Pack {Describe(targets)} to:", Path.Combine(destDir, baseName + ".zip"),
            new[] { "ZIP", "TAR", "TAR.GZ" }, 0, "Maximum compression (slower)", false, "Pack");
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;

        var fmt = (ArchiveFormat)r.Value.Choice;
        string ext = fmt switch { ArchiveFormat.Zip => ".zip", ArchiveFormat.Tar => ".tar", _ => ".tar.gz" };
        string target = r.Value.Text.Trim().Trim('"');
        foreach (var e in new[] { ".tar.gz", ".zip", ".tar", ".tgz" })
            if (target.EndsWith(e, StringComparison.OrdinalIgnoreCase)) { target = target[..^e.Length]; break; }
        target = Path.GetFullPath(Path.Combine(p.CurrentPath, target + ext));
        if (File.Exists(target) && Dialogs.Ask("Archive already exists", $"{target}\nOverwrite?", 1, 1, "Overwrite", "Cancel") != 0) return;
        if (File.Exists(target)) File.Delete(target);

        var level = r.Value.Check ? CompressionLevel.SmallestSize : CompressionLevel.Optimal;
        var job = new FileJob(JobKind.Copy, $"Packing {Describe(targets)} -> {Path.GetFileName(target)}");
        await RunJobAsync(job, _ops.PackAsync(job, targets.Select(t => t.FullPath).ToList(), target, fmt, level));
        p.MarkAll(false);
        RefreshBoth();
    }

    private async Task UnpackAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var archives = p.GetTargets().Where(t => !t.IsDirectory && ArchiveVfs.IsSupported(t.FullPath)).ToList();
        if (archives.Count == 0) { p.Notice = "Select an archive (ZIP / TAR / TAR.GZ)."; return; }
        var r = Dialogs.PromptEx("Extract", $"Extract {Describe(archives)} to:", Inactive.IsLocal ? Inactive.CurrentPath : p.CurrentPath,
            null, 0, "Extract each archive into its own folder", archives.Count > 1, "Extract");
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;
        var dest = Path.GetFullPath(Path.Combine(p.CurrentPath, r.Value.Text.Trim().Trim('"')));
        Directory.CreateDirectory(dest);
        var job = new FileJob(JobKind.Copy, $"Extracting {Describe(archives)}");
        await RunJobAsync(job, _ops.ExtractAsync(job, archives.Select(a => a.FullPath).ToList(), dest, r.Value.Check, ResolveConflictAsync));
        RefreshBoth();
    }

    public static long? ParseSize(string s)
    {
        s = s.Trim().Replace(" ", "").ToUpperInvariant().Replace(',', '.');
        double mult = 1;
        if (s.EndsWith("B")) s = s[..^1];
        if (s.EndsWith("K")) { mult = 1024; s = s[..^1]; }
        else if (s.EndsWith("M")) { mult = 1024 * 1024; s = s[..^1]; }
        else if (s.EndsWith("G")) { mult = 1024d * 1024 * 1024; s = s[..^1]; }
        return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? (long)(v * mult) : null;
    }

    private async Task SplitAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.SelectedItem is not { IsDirectory: false } file) return;
        var presets = new[] { "Custom size (enter above)", "1.44 MB (floppy)", "100 MB", "650 MB (CD)", "700 MB (CD)", "4095 MB (FAT32)", "4.7 GB (DVD)" };
        var r = Dialogs.PromptEx("Split file", $"Split \"{file.Name}\" ({Format.Size(file.Size)}) into parts of size (e.g. 250M, 1.5G):",
            "100M", presets, 0, null, false, "Split");
        if (r is null) return;
        long? size = r.Value.Choice switch
        {
            1 => 1_457_664, 2 => 100L << 20, 3 => 650L << 20, 4 => 700L << 20, 5 => 4095L << 20, 6 => 4_700_000_000,
            _ => ParseSize(r.Value.Text)
        };
        if (size is null) { Dialogs.Info("Invalid size", r.Value.Text); return; }
        string dest = Inactive.IsLocal ? Inactive.CurrentPath : p.CurrentPath;
        var job = new FileJob(JobKind.Copy, $"Splitting \"{file.Name}\" -> {dest}");
        await RunJobAsync(job, _ops.SplitAsync(job, file.FullPath, dest, size.Value));
        RefreshBoth();
    }

    private async Task CombineAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.SelectedItem is not { IsDirectory: false } file) return;
        if (!file.Name.EndsWith(".001")) { p.Notice = "Put the cursor on the first part (.001)."; return; }
        string dest = Inactive.IsLocal ? Inactive.CurrentPath : p.CurrentPath;
        var job = new FileJob(JobKind.Copy, $"Combining \"{Path.GetFileNameWithoutExtension(file.Name)}\" -> {dest}");
        await RunJobAsync(job, _ops.CombineAsync(job, file.FullPath, dest));
        if (!job.HasErrors) Inactive.Notice = "Combined ✓";
        RefreshBoth();
    }

    private void CreateLink()
    {
        var p = Active;
        if (!RequireLocal(p) || p.SelectedItem is not { IsParent: false } item) return;
        string destDir = Inactive.IsLocal && !Inactive.IsVirtualList ? Inactive.CurrentPath : p.CurrentPath;
        var r = Dialogs.PromptEx("Create link", $"Link to \"{item.Name}\":", Path.Combine(destDir, item.Name),
            new[] { "Symbolic link (symlink)", "Hard link (files only, same drive)" }, 0, null, false, "Create");
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;
        try
        {
            var link = Path.GetFullPath(r.Value.Text.Trim());
            if (r.Value.Choice == 1)
            {
                if (item.IsDirectory) throw new InvalidOperationException("A hard link can only point to a file.");
                Native.Win32.CreateHardLink(link, item.FullPath);
            }
            else if (item.IsDirectory) Directory.CreateSymbolicLink(link, item.FullPath);
            else File.CreateSymbolicLink(link, item.FullPath);
            RefreshBoth();
        }
        catch (Exception ex)
        {
            Dialogs.Info("The link could not be created", ex.Message +
                "\n\nTip: symbolic links require Developer Mode (Settings -> For developers) or running as administrator.");
        }
    }

    // ===================================================================== Network
    public IVfs? ResolveVfs(string path) => _remotes.FirstOrDefault(v => v.Owns(path));

    public async Task ConnectAsync(ServerProfile profile)
    {
        var target = Active;
        var existing = _remotes.OfType<RemoteVfsBase>().FirstOrDefault(r => ReferenceEquals(r.Profile, profile));
        if (existing is not null) { await target.NavigateAsync(existing.Root + NormalizeRemote(profile.RemoteDir)); return; }

        target.Notice = $"Connecting to {profile.Host}...";
        IVfs vfs;
        try
        {
            if (profile.Protocol == ServerProtocol.Sftp)
            {
                var s = new SftpVfs(profile, fp => _ui.Invoke(() => Dialogs.Ask("Unknown server key",
                    $"Server {profile.Host} identifies itself with the key:\n\n{fp}\n\nYou can verify it with the server administrator. Trust it?",
                    1, 1, "Trust", "Cancel") == 0));
                try { await s.ConnectAsync(CancellationToken.None); }
                catch { s.Dispose(); throw; }
                vfs = s;
            }
            else
            {
                var f = new FtpVfs(profile, (cert, err) => _ui.Invoke(() =>
                {
                    bool ok = Dialogs.Ask("Server certificate is not trusted",
                        $"{profile.Host}\n\nProblem: {err}\nIssued by: {cert?.Issuer}\nIssued to: {cert?.Subject}\nThumbprint: {cert?.GetCertHashString()}\n\nContinue and remember this certificate?",
                        1, 1, "Trust", "Cancel") == 0;
                    if (ok && cert is not null) profile.TrustedFingerprint = cert.GetCertHashString();
                    return ok;
                }));
                try { await f.ConnectAsync(CancellationToken.None); }
                catch { f.Dispose(); throw; }
                vfs = f;
            }
        }
        catch (Exception ex)
        {
            target.Notice = "";
            Dialogs.Info("Connection failed", $"{profile.Host}:{profile.Port}\n\n{ex.Message}");
            return;
        }

        _remotes.Add(vfs);
        Drives.Add(new DriveItem { Root = vfs.Root, Letter = profile.Name, Glyph = "\uE774", Tooltip = vfs.Root });
        Settings.Save(); // persist a newly trusted fingerprint
        target.Notice = "";
        await target.NavigateAsync(vfs.Root + NormalizeRemote(profile.RemoteDir));
    }

    private static string NormalizeRemote(string dir)
    {
        dir = string.IsNullOrWhiteSpace(dir) ? "/" : dir.Trim().Replace('\\', '/');
        return dir.StartsWith('/') ? dir : "/" + dir;
    }

    private void Disconnect()
    {
        var vfs = Active.Vfs as RemoteVfsBase ?? Inactive.Vfs as RemoteVfsBase ?? _remotes.LastOrDefault() as RemoteVfsBase;
        if (vfs is null) { Active.Notice = "You are not connected to any server."; return; }
        foreach (var t in LeftSide.Tabs.Concat(RightSide.Tabs).Where(t => ReferenceEquals(t.Vfs, vfs)))
            t.LeaveVfs(Directory.Exists(Settings.LeftPath) ? Settings.LeftPath : "C:\\");
        _remotes.Remove(vfs);
        var drive = Drives.FirstOrDefault(d => d.Root == vfs.Root);
        if (drive is not null) Drives.Remove(drive);
        Task.Run(vfs.Dispose);
    }

    // ===================================================================== Command line
    public void FocusCommandLine(string? append = null)
    {
        if (append is not null)
        {
            var a = append.Contains(' ') ? $"\"{append}\"" : append;
            CommandText = (CommandText.Length > 0 && !CommandText.EndsWith(' ') ? CommandText + " " : CommandText) + a + " ";
        }
        CommandLineFocusRequested?.Invoke();
    }

    private void RunCommandLine(bool closeAfter)
    {
        var cmd = CommandText.Trim();
        if (cmd.Length == 0) return;
        Settings.CommandHistory.Remove(cmd);
        Settings.CommandHistory.Insert(0, cmd);
        if (Settings.CommandHistory.Count > 50) Settings.CommandHistory.RemoveAt(50);
        CommandText = "";
        var p = Active;
        string dir = p.IsLocal && !p.IsVirtualList ? p.CurrentPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (cmd.Equals("cd", StringComparison.OrdinalIgnoreCase) || cmd.StartsWith("cd ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = cmd.Length > 2 ? cmd[3..].Trim().Trim('"') : "";
            if (arg.Length == 0) arg = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _ = p.NavigateAsync(arg.Contains("://") ? arg : Path.Combine(dir, arg));
            FocusRequested?.Invoke();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", (closeAfter ? "/c " : "/k ") + cmd) { UseShellExecute = true, WorkingDirectory = dir });
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
        FocusRequested?.Invoke();
    }

    // ===================================================================== Other
    private void Swap()
    {
        string l = Left.CurrentPath, r = Right.CurrentPath;
        _ = Left.NavigateAsync(r);
        _ = Right.NavigateAsync(l);
    }

    private void CopyToClipboard(bool fullPaths)
    {
        var t = Active.GetTargets();
        var text = t.Count > 0
            ? string.Join(Environment.NewLine, t.Select(x => fullPaths ? x.FullPath : x.Name))
            : Active.CurrentPath;
        try { Clipboard.SetText(text); Active.Notice = fullPaths ? "Paths copied to clipboard" : "Names copied to clipboard"; } catch { }
    }

    private void OpenInExplorer()
    {
        if (!RequireLocal()) return;
        var i = Active.SelectedItem;
        var args = i is { IsParent: false } ? $"/select,\"{i.FullPath}\"" : $"\"{Active.CurrentPath}\"";
        try { Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true }); } catch { }
    }

    private void OpenTerminal()
    {
        var dir = Active.IsLocal && !Active.IsVirtualList ? Active.CurrentPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{dir}\"") { UseShellExecute = true }); }
        catch
        {
            try { Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true, WorkingDirectory = dir }); } catch { }
        }
    }

    // ===================================================================== SVN
    private bool RequireSvn(PanelViewModel p, bool needWc = true)
    {
        if (!SvnService.Available)
        {
            if (Dialogs.Ask("SVN client not found",
                    "Nova Commander uses the svn.exe command-line client.\n\nInstall TortoiseSVN (enable \"command line client tools\" during setup), SlikSVN or VisualSVN - or enter the path to svn.exe manually.",
                    0, 1, "Set path...", "Close") == 0) SvnSettings();
            return false;
        }
        if (needWc && !p.IsSvn) { p.Notice = "This folder is not in an SVN working copy."; return false; }
        return true;
    }

    private void SvnSettings()
    {
        var path = Dialogs.Prompt("Path to svn.exe", "Leave empty for automatic detection (PATH, TortoiseSVN, SlikSVN, VisualSVN):", Settings.SvnPath, "Save");
        if (path is null) return;
        Settings.SvnPath = path.Trim().Trim('"');
        Settings.Save();
        SvnService.Reset(Settings.SvnPath);
        Active.Notice = SvnService.Exe is { } exe ? "SVN: " + exe : "⚠ svn.exe was not found";
        RefreshBoth();
    }

    /// <summary>Runs an SVN operation, prompting for credentials or certificate trust and retrying</summary>
    public async Task<T> SvnAuthAsync<T>(string key, Func<SvnCredentials?, bool, Task<T>> op)
    {
        _svnCreds.TryGetValue(key, out var cred);
        bool trust = _svnTrust.Contains(key);
        for (int attempt = 0; ; attempt++)
        {
            try { return await op(cred, trust); }
            catch (SvnException ex) when (attempt < 4)
            {
                if (ex.Result.CertificateRejected && !trust)
                {
                    if (Dialogs.Ask("SVN server certificate", $"{key}\n\n{ex.Result.Message}\n\nTrust this server for the current session?", 1, 1, "Trust", "Cancel") != 0) throw;
                    trust = true;
                    _svnTrust.Add(key);
                    continue;
                }
                if (ex.Result.AuthRequired)
                {
                    var l = Dialogs.Login("Sign in to SVN", key, cred?.User ?? Environment.UserName);
                    if (l is null) throw;
                    cred = new SvnCredentials(l.Value.User, l.Value.Password, l.Value.Save);
                    _svnCreds[key] = cred;
                    continue;
                }
                throw;
            }
        }
    }

    public Task<SvnResult> SvnRunAsync(string key, Func<SvnCredentials?, bool, Task<SvnResult>> op) =>
        SvnAuthAsync(key, async (c, t) =>
        {
            var r = await op(c, t);
            if (!r.Ok && (r.AuthRequired || r.CertificateRejected)) throw new SvnException(r);
            return r;
        });

    private async Task<SvnResult?> SvnJobAsync(string title, string key, Func<SvnCredentials?, bool, CancellationToken, Task<SvnResult>> op)
    {
        var job = new FileJob(JobKind.Copy, title) { Phase = "Working..." };
        Jobs.Add(job);
        _jobTimer.Start();
        SvnResult? r = null;
        try
        {
            r = await SvnRunAsync(key, (c, t) => op(c, t, job.Cts.Token));
            if (!r.Ok) job.AddError(r.Message);
        }
        catch (OperationCanceledException) { job.Complete(cancelled: true); return null; }
        catch (Exception ex) { job.AddError(ex.Message); }
        job.Complete(cancelled: false);
        if (job.HasErrors) ShowErrors(job); else _ = RemoveLaterAsync(job);
        return r;
    }

    private static List<string> SvnTargets(PanelViewModel p)
    {
        var marked = p.AllItems.Where(i => i.IsMarked && !i.IsParent).Select(i => i.FullPath).ToList();
        return marked.Count > 0 ? marked : new List<string> { p.CurrentPath };
    }

    private async Task SvnUpdateAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var targets = SvnTargets(p);
        var r = await SvnJobAsync($"SVN update - {Path.GetFileName(Path.TrimEndingDirectorySeparator(targets[0]))}", p.WcRoot!,
            (c, t, ct) => SvnService.UpdateAsync(targets, c, t, ct));
        if (r is { Ok: true })
        {
            p.Notice = r.Revision is { } rev ? $"Updated to revision {rev}" : "Updated";
            if (r.Conflicts.Count > 0)
                Dialogs.Info("Conflicts after update", string.Join("\n", r.Conflicts.Take(30)) +
                    "\n\nResolve them (for example by comparing the contents) and then use \"Mark conflict as resolved\".");
        }
        RefreshBoth();
    }

    private void SvnCommit()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        Dialogs.ShowSvnCommit(SvnTargets(p), p.WcRoot!);
    }

    private void SvnLog()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var target = p.SelectedItem is { IsParent: false } i ? i.FullPath : p.CurrentPath;
        Dialogs.ShowSvnLog(target);
    }

    /// <summary>Diff of the working file against BASE</summary>
    public async Task SvnDiffFileAsync(string file, string wcRoot)
    {
        try
        {
            var basePath = await SvnAuthAsync(wcRoot, (c, t) => SvnService.CatToTempAsync(file, "BASE", c, t));
            Dialogs.ShowDiff(basePath, file);
        }
        catch (Exception ex) { Dialogs.Info("Comparison with BASE failed", ex.Message); }
    }

    private async Task SvnDiffAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        if (p.SelectedItem is not { IsDirectory: false, IsParent: false } f) { p.Notice = "Put the cursor on a file."; return; }
        if (f.Svn is SvnState.Unversioned or SvnState.Added) { p.Notice = "This file is not in the repository yet."; return; }
        await SvnDiffFileAsync(f.FullPath, p.WcRoot!);
    }

    private async Task SvnSimpleAsync(string title, Func<IReadOnlyList<string>, Task<SvnResult>> op)
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var targets = p.GetTargets().Select(t => t.FullPath).ToList();
        if (targets.Count == 0) return;
        var r = await op(targets);
        p.Notice = r.Ok ? title + " ✓" : "⚠ " + r.Message.Split('\n')[0];
        await p.RefreshAsync();
    }

    private async Task SvnRevertAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        if (Dialogs.Ask("Revert changes", $"Discard local changes in {Describe(targets)}?\nThis cannot be undone.", 1, 1, "Revert", "Cancel") != 0) return;
        await SvnSimpleAsync("Changes reverted", t => SvnService.RevertAsync(t));
    }

    private async Task SvnDeleteAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        if (Dialogs.Ask("Delete from SVN", $"Schedule {Describe(targets)} for deletion (takes effect on commit)?", 0, 1, "Delete", "Cancel") != 0) return;
        await SvnSimpleAsync("Scheduled for deletion", t => SvnService.DeleteAsync(t));
    }

    private async Task SvnIgnoreAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        var byDir = targets.GroupBy(t => Path.GetDirectoryName(t.FullPath)!);
        foreach (var g in byDir)
        {
            var r = await SvnService.IgnoreAsync(g.Key, g.Select(t => t.Name));
            if (!r.Ok) { p.Notice = "⚠ " + r.Message.Split('\n')[0]; return; }
        }
        p.Notice = "Added to svn:ignore (takes effect when the folder is committed)";
        await p.RefreshAsync();
    }

    private async Task SvnCleanupAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var root = p.WcRoot!;
        await SvnJobAsync("SVN cleanup - " + root, root, (_, _, ct) => SvnService.CleanupAsync(root, ct));
        await p.RefreshAsync();
    }

    private async Task SvnCheckoutAsync()
    {
        var p = Active;
        if (!RequireSvn(p, needWc: false) || !p.IsLocal) return;
        var url = Dialogs.Prompt("SVN checkout", "Repository URL (e.g. https://server/svn/project/trunk):", "", "Next");
        if (string.IsNullOrWhiteSpace(url)) return;
        url = url.Trim();
        var last = url.TrimEnd('/');
        last = last[(last.LastIndexOf('/') + 1)..];
        var dest = Dialogs.Prompt("SVN checkout", "Destination folder:", Path.Combine(p.CurrentPath, last), "Checkout");
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(p.CurrentPath, dest.Trim()));
        var r = await SvnJobAsync($"SVN checkout {url}", url, (c, t, ct) => SvnService.CheckoutAsync(url, dest, c, t, ct));
        if (r is { Ok: true }) await p.NavigateAsync(dest);
    }

    private async Task SvnChangesAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var root = p.WcRoot!;
        try
        {
            var status = await SvnService.StatusAsync(root, includeIgnored: false);
            var items = status
                .Where(e => e.State is not (SvnState.Normal or SvnState.None or SvnState.External or SvnState.Ignored) || e.PropState == SvnState.Modified || e.TreeConflict)
                .Where(e => !string.Equals(Path.TrimEndingDirectorySeparator(e.Path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
                .Select(e =>
                {
                    var name = Path.GetFileName(e.Path);
                    FileItem it;
                    try
                    {
                        if (e.IsDirectory) it = new FileItem(name, e.Path, true, -1, Directory.GetLastWriteTime(e.Path), FileAttributes.Directory);
                        else if (File.Exists(e.Path)) { var fi = new FileInfo(e.Path); it = new FileItem(name, e.Path, false, fi.Length, fi.LastWriteTime, fi.Attributes); }
                        else it = new FileItem(name, e.Path, false, 0, DateTime.MinValue, FileAttributes.Normal);
                    }
                    catch { it = new FileItem(name, e.Path, false, 0, DateTime.MinValue, FileAttributes.Normal); }
                    var rel = Path.GetRelativePath(root, e.Path);
                    int dot = rel.LastIndexOf('.');
                    it.DisplayName = !e.IsDirectory && it.Extension.Length > 0 && dot > 0 ? rel[..dot] : rel;
                    it.Svn = e.TreeConflict ? SvnState.Conflicted : e.State is SvnState.Normal ? e.PropState : e.State;
                    return it;
                }).ToList();
            p.LoadVirtual($"SVN changes ({items.Count}) - {root}", items, svnRoot: root);
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message.Split('\n')[0]; }
    }

    private async Task SvnCopyUrlAsync()
    {
        var p = Active;
        if (!RequireSvn(p)) return;
        var target = p.SelectedItem is { IsParent: false } i ? i.FullPath : p.CurrentPath;
        var info = await SvnService.InfoAsync(target);
        if (info is null) { p.Notice = "This item is not in the repository."; return; }
        try { Clipboard.SetText(info.Url); p.Notice = "URL copied: " + info.Url; } catch { }
    }

    private void SvnOpenTortoise()
    {
        var p = Active;
        var tp = SvnService.TortoiseProc;
        if (tp is null) { p.Notice = "TortoiseSVN is not installed."; return; }
        try { Process.Start(new ProcessStartInfo(tp, $"/command:repobrowser /path:\"{p.CurrentPath}\"") { UseShellExecute = false }); }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
    }

    // ===================================================================== Updates (Velopack)
    private async Task CheckUpdatesAsync(bool manual)
    {
        if (!Updates.IsConfigured)
        {
            if (!manual) return;
            var feed = Dialogs.Prompt("Update source",
                "GitHub repository address (https://github.com/name/NovaCommander) or a URL / folder containing releases.win.json:",
                Settings.UpdateFeed, "Save");
            if (string.IsNullOrWhiteSpace(feed)) return;
            Settings.UpdateFeed = feed.Trim();
            Settings.Save();
            Updates = new UpdateService(Settings.EffectiveUpdateFeed);
        }
        if (!Updates.IsInstalled)
        {
            if (manual) Dialogs.Info("Updates", $"Version {Updates.CurrentVersion}\n\nThis copy was not installed with Setup (e.g. it is running from Visual Studio). Updates work only in the installed version.");
            return;
        }
        try
        {
            var v = await Updates.CheckAsync();
            UpdateVersion = v;
            if (manual && v is null) Dialogs.Info("Updates", $"You have the latest version ({Updates.CurrentVersion}).");
            else if (manual) await UpdateNowAsync();
        }
        catch (Exception ex)
        {
            if (manual) Dialogs.Info("Update check failed", ex.Message);
        }
    }

    private async Task UpdateNowAsync()
    {
        if (UpdateVersion is null) return;
        if (Dialogs.Ask("New version available", $"Version {UpdateVersion} is available (you have {Updates.CurrentVersion}).\nDownload and install it?", 0, 1, "Update", "Later") != 0) return;
        var job = new FileJob(JobKind.Copy, $"Downloading Nova Commander {UpdateVersion}") { Phase = "Downloading..." };
        job.TotalBytes = 100;
        Jobs.Add(job);
        _jobTimer.Start();
        try
        {
            await Updates.DownloadAsync(pct => Interlocked.Exchange(ref job.BytesDone, pct), job.Cts.Token);
            job.Complete(cancelled: false);
        }
        catch (OperationCanceledException) { job.Complete(cancelled: true); return; }
        catch (Exception ex) { job.AddError(ex.Message); job.Complete(cancelled: false); ShowErrors(job); return; }

        if (Dialogs.Ask("Update ready", "Restart now to finish installing?", 0, 1, "Restart", "On next start") == 0)
        {
            PersistState(Application.Current.MainWindow);
            Updates.ApplyAndRestart();
        }
    }

    private void ShowAbout()
    {
        Dialogs.Info("Nova Commander",
            $"Version {Updates.CurrentVersion}\n\n" +
            $"Updates: {(Updates.IsInstalled ? "enabled" : "unavailable (not installed with Setup)")}" +
            (Updates.IsConfigured ? $"\nSource: {Updates.Feed}" : "") +
            $"\nSVN client: {SvnService.Exe ?? "not found"}" +
            $"\n.NET {Environment.Version}  •  {Environment.ProcessorCount} cores  •  parallel operations: {_ops.Parallelism}");
    }
}
