using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Mvvm;
using NovaCommander.Services;
using NovaCommander.Services.Arma;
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
    /// <summary>Built-in editor; completes when it closes (true = saved). Null = not a text file the editor can open</summary>
    Task<bool>? EditFile(string path);
    void ShowChecksums(IReadOnlyList<(string Path, string Relative)> files, string baseDir, string suggestedName);
    void ShowVerify(string checksumFile);
    void ShowSearch(string root);
    void ShowInstantSearch(string here);
    void ShowDiskUsage(string path);
    void ShowShellMenu(IReadOnlyList<string> paths);
    void ShowReplaceInFiles(IReadOnlyList<string> paths);
    bool ShowSettings(string? section = null);
    void ShowMultiRename(IReadOnlyList<FileItem> items, PanelViewModel panel);
    void ShowSync(string left, string right);
    void ShowDiff(string left, string right);
    void ShowAttributes(IReadOnlyList<FileItem> items, PanelViewModel panel);
    ServerProfile? ShowConnections();
    void ShowMenu(IReadOnlyList<MenuEntry> entries);
    void ShowCommandPalette();
    CommandInfo? ShowPicker(Func<string, IReadOnlyList<CommandInfo>> query, string placeholder);
    (string User, string Password, bool Save)? Login(string title, string message, string user);
    void ShowSvnCommit(IReadOnlyList<string> paths, string wcRoot);
    void ShowSvnLog(string target);
    /// <summary>Release notes of the running version ("What's new")</summary>
    void ShowReleaseNotes();
    /// <summary>Built-in user guide at "topic" or "topic#heading"; null = the topic for what is on screen</summary>
    void ShowHelp(string? target = null);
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
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly LinkedList<UndoAction> _undo = new();

    private sealed record UndoAction(string Description, Func<Task<string?>> Run);

    public MainViewModel(Settings settings)
    {
        Settings = settings;
        _ui = Dispatcher.CurrentDispatcher;
        _isDark = settings.DarkTheme;
        _showHidden = settings.ShowHidden;
        _ops.Parallelism = Math.Clamp(settings.Parallelism, 1, 32);
        FileOperationService.RamBufferBytes = settings.RamBuffer ? RamBufferedCopy.EffectiveBytes(settings.RamBufferMb) : 0;
        SvnService.Reset(settings.SvnPath);
        SevenZip.Reset(settings.SevenZipPath);
        ArmaTools.Reset(settings.ArmaToolsPath);
        LabelStore.Load(Path.Combine(Settings.DataFolder, "labels.json"));
        Shelf = new ShelfStore(Path.Combine(Settings.DataFolder, "shelf.json"));
        if (!ReferenceEquals(settings.FolderVisits.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            var v = new Dictionary<string, FolderVisit>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in settings.FolderVisits) v.TryAdd(kv.Key, kv.Value);
            settings.FolderVisits = v;
        }
        Updates = new UpdateService(settings.EffectiveUpdateFeed, settings.UpdateChannel);
        if (settings.IndexEnabled) StartIndex();
        ThemeManager.ApplyAccent(settings.Accent);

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
            UpdateTaskbar();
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
        CalcAllSizesCommand = C(() => Active.CalculateSizes(Active.AllItems));
        GoToFolderCommand = C(GoToFolder);
        LockersCommand = C(ShowLockers);
        MoveToNewFolderCommand = A(MoveToNewFolderAsync);
        InstantSearchCommand = C(() => Dialogs.ShowInstantSearch(Active.IsLocal && !Active.IsVirtualList ? Active.CurrentPath : ""));
        LargestFilesCommand = C(LargestFiles);
        PreviousVersionsCommand = A(PreviousVersionsAsync);
        SnapshotSaveCommand = A(SnapshotSaveAsync);
        SnapshotCompareCommand = A(SnapshotCompareAsync);
        PanelSearchCommand = C(() =>
        {
            if (!Active.IsLocal && !Active.IsVirtualList) SetActive(Inactive.IsLocal ? Inactive : Active);
            Active.BeginSearch();
            SearchFocusRequested?.Invoke();
        });
        UndoCommand = A(UndoAsync);
        RebuildIndexCommand = C(() => { if (FileIndex.Instance.IsRunning) { FileIndex.Instance.Rebuild(); Active.Notice = "Rebuilding the file index in the background"; } else Active.Notice = "The file index is turned off"; });
        ToggleIndexCommand = C(ToggleIndex);
        SetLabelCommand = new RelayCommand(p => SetLabel(p as string));
        LabeledFilesCommand = C(ShowLabeledFiles);
        ReplaceInFilesCommand = C(() => { if (RequireLocal() && Active.GetTargets() is { Count: > 0 } t) Dialogs.ShowReplaceInFiles(t.Select(i => i.FullPath).ToList()); });
        QuickViewPaneCommand = C(() => QuickViewPane = !QuickViewPane);
        ThumbnailViewCommand = C(() => Active.ThumbnailView = !Active.ThumbnailView);
        ShellMenuCommand = C(() => { if (RequireLocal() && Active.GetTargets() is { Count: > 0 } t) Dialogs.ShowShellMenu(t.Select(i => i.FullPath).ToList()); });
        DiskUsageCommand = C(() => { if (RequireLocal() && !Active.IsVirtualList) Dialogs.ShowDiskUsage(Active.CurrentPath); });
        RecentChangesCommand = C(RecentChanges);
        EmptyFoldersCommand = C(EmptyFolders);
        AddToShelfCommand = C(AddToShelf);
        ShowShelfCommand = C(ShowShelf);
        CopyShelfHereCommand = A(() => ShelfHereAsync(move: false));
        MoveShelfHereCommand = A(() => ShelfHereAsync(move: true));
        RemoveFromShelfCommand = C(RemoveFromShelf);
        ClearShelfCommand = C(() => { Shelf.Clear(); Active.Notice = "The shelf is empty"; });
        SmartFoldersCommand = C(ShowSmartFolders);
        SaveSmartFolderCommand = C(SaveSmartFolder);
        TidyCommand = C(ShowTidyMenu);
        DuplicatesCommand = A(FindDuplicatesAsync);
        GitChangesCommand = A(GitChangesAsync);
        GitDiffCommand = A(GitDiffAsync);
        GitStageCommand = A(() => GitOnTargetsAsync("Staged", GitService.StageAsync));
        GitRestoreCommand = A(GitRestoreAsync);
        GitCommitCommand = A(GitCommitAsync);
        GitPullCommand = A(() => GitSimpleAsync("Pulled", GitService.PullAsync));
        GitFetchCommand = A(() => GitSimpleAsync("Fetched", GitService.FetchAsync));
        GitBranchCommand = A(GitSwitchBranchAsync);
        WorkspacesCommand = C(ShowWorkspaces);
        ClipboardCopyCommand = C(() => ClipboardSetFiles(cut: false));
        ClipboardCutCommand = C(() => ClipboardSetFiles(cut: true));
        PasteCommand = A(PasteAsync);
        PauseAllCommand = C(() => { bool any = Jobs.Any(j => !j.IsDone && !j.IsPaused); foreach (var j in Jobs.Where(j => !j.IsDone)) { if (any) j.Pause(); else j.Resume(); } });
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
        DebinarizeCommand = A(DebinarizeAsync);
        ArmaBinarizeCommand = A(ArmaBinarizeAsync);
        ArmaImageCommand = A(ArmaConvertImagesAsync);
        ArmaSignCommand = A(ArmaSignAsync);
        ArmaCreateKeyCommand = A(ArmaCreateKeyAsync);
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
        WhatsNewCommand = C(() => Dialogs.ShowReleaseNotes());
        HelpCommand = C(() => Dialogs.ShowHelp());
        OpenLogCommand = C(OpenLog);
        ShowLogFolderCommand = C(() => { Directory.CreateDirectory(Log.Folder); _ = Active.NavigateAsync(Log.Folder); });

        SettingsCommand = C(() => { if (Dialogs.ShowSettings()) ApplySettings(); });
        CustomToolsCommand = C(ShowCustomTools);
        RebuildCommands();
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
    private IReadOnlyList<CommandInfo> _commands = Array.Empty<CommandInfo>();
    /// <summary>All commands with their effective shortcuts (custom ones included)</summary>
    public IReadOnlyList<CommandInfo> Commands { get => _commands; private set => Set(ref _commands, value); }

    /// <summary>Built-in commands with their default shortcuts (for the settings window)</summary>
    public IReadOnlyList<CommandInfo> DefaultCommands { get; private set; } = Array.Empty<CommandInfo>();

    private Dictionary<string, ICommand> _gestureMap = new(StringComparer.OrdinalIgnoreCase);

    public static string CommandId(CommandInfo c) => c.Group + "/" + c.Name;

    /// <summary>Applies custom shortcuts and custom tools to the command list</summary>
    /// <summary>Arma 3 features shown (palette, PBO packing); opening PBOs and previews work always</summary>
    public bool ArmaEnabled => Settings.ArmaEnabled ?? ArmaTools.Available;

    public void RebuildCommands()
    {
        DefaultCommands = BuildCommandList().Where(c => ArmaEnabled || c.Group != "Arma").ToList();
        var list = new List<CommandInfo>();
        var map = new Dictionary<string, ICommand>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in DefaultCommands)
        {
            if (Settings.KeyBindings.TryGetValue(CommandId(c), out var g))
            {
                list.Add(c with { Gesture = g });
                if (g.Length > 0) map[KeyMap.Normalize(g)] = c.Command;
            }
            else list.Add(c);
        }
        foreach (var t in Settings.CustomTools.Where(t => t.Name.Length > 0))
        {
            var tool = t;
            var cmd = new RelayCommand(() => RunCustomTool(tool));
            list.Add(new CommandInfo("Custom", tool.Name, "\uE756", tool.Gesture, cmd));
            if (tool.Gesture.Length > 0) map[KeyMap.Normalize(tool.Gesture)] = cmd;
        }
        list.Add(new CommandInfo("Help", "Settings", "\uE713", Settings.KeyBindings.GetValueOrDefault("Help/Settings", "Ctrl+,"), SettingsCommand));
        Commands = list;
        _gestureMap = map;
    }

    /// <summary>Runs a custom shortcut; false if the key is not customized</summary>
    public bool TryRunGesture(string gesture, bool typing)
    {
        if (typing && !KeyMap.AllowedWhileTyping(gesture)) return false;
        if (!_gestureMap.TryGetValue(gesture, out var cmd)) return false;
        cmd.Execute(null);
        return true;
    }

    public ICommand SettingsCommand { get; }
    public ICommand CustomToolsCommand { get; }

    private ToolContext CurrentToolContext()
    {
        var p = Active;
        string? current = p.SelectedItem is { IsParent: false } i ? i.FullPath : null;
        var selected = p.GetTargets().Select(t => t.FullPath).ToList();
        return new ToolContext(p.IsVirtualList ? "" : p.CurrentPath, Inactive.CurrentPath, current, selected);
    }

    private void RunCustomTool(CustomTool tool)
    {
        try { CustomTools.Run(tool, CurrentToolContext()); }
        catch (Exception ex) { Dialogs.Info($"\"{tool.Name}\" could not be started", ex.Message); }
    }

    private void ShowCustomTools()
    {
        var entries = Settings.CustomTools.Where(t => t.Name.Length > 0)
            .Select(t => { var tool = t; return new MenuEntry(tool.Name, "\uE756", () => RunCustomTool(tool), tool.Gesture); })
            .ToList();
        if (entries.Count > 0) entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Add or edit custom tools...", "\uE713", () => { if (Dialogs.ShowSettings("tools")) ApplySettings(); }));
        Dialogs.ShowMenu(entries);
    }

    /// <summary>After the settings window: theme, accent, tools, index, shortcuts</summary>
    public void ApplySettings()
    {
        IsDark = Settings.DarkTheme;
        ThemeManager.ApplyAccent(Settings.Accent);
        ShowHidden = Settings.ShowHidden;
        _ops.Parallelism = Math.Clamp(Settings.Parallelism, 1, 32);
        FileOperationService.RamBufferBytes = Settings.RamBuffer ? RamBufferedCopy.EffectiveBytes(Settings.RamBufferMb) : 0;
        Log.Enabled = Settings.Logging;
        Log.KeepDays = Settings.LogKeepDays;
        SvnService.Reset(Settings.SvnPath);
        SevenZip.Reset(Settings.SevenZipPath);
        ArmaTools.Reset(Settings.ArmaToolsPath);
        bool channelChanged = !string.Equals(Settings.UpdateChannel, Updates.Channel, StringComparison.OrdinalIgnoreCase);
        if (Settings.EffectiveUpdateFeed != Updates.Feed || channelChanged)
        {
            Updates = new UpdateService(Settings.EffectiveUpdateFeed, Settings.UpdateChannel);
            UpdateVersion = null;
            if (channelChanged && Updates.IsInstalled) _ = CheckUpdatesAsync(manual: true); // offer the other channel's version right away
        }
        if (IndexConfig() != _indexConfig)
        {
            if (Settings.IndexEnabled) StartIndex();
            else { FileIndex.Instance.Stop(); _indexConfig = IndexConfig(); }
        }
        RebuildCommands();
        Settings.Save();
        Active.Notice = "Settings saved";
    }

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
    public ICommand CalcAllSizesCommand { get; }
    public ICommand GoToFolderCommand { get; }
    public ICommand LockersCommand { get; }
    public ICommand MoveToNewFolderCommand { get; }
    public ICommand PauseAllCommand { get; }
    public ICommand InstantSearchCommand { get; }
    public ICommand LargestFilesCommand { get; }
    public ICommand PreviousVersionsCommand { get; }
    public ICommand SnapshotSaveCommand { get; }
    public ICommand SnapshotCompareCommand { get; }
    public ICommand PanelSearchCommand { get; }

    /// <summary>MainWindow moves focus to the search box of the active panel</summary>
    public event Action? SearchFocusRequested;
    public ICommand UndoCommand { get; }
    public ICommand RebuildIndexCommand { get; }
    public ICommand ToggleIndexCommand { get; }
    public ICommand DiskUsageCommand { get; }
    public ICommand QuickViewPaneCommand { get; }
    public ICommand SetLabelCommand { get; }
    public ICommand LabeledFilesCommand { get; }
    public ICommand AddToShelfCommand { get; }
    public ICommand ShowShelfCommand { get; }
    public ICommand CopyShelfHereCommand { get; }
    public ICommand MoveShelfHereCommand { get; }
    public ICommand RemoveFromShelfCommand { get; }
    public ICommand ClearShelfCommand { get; }
    public ICommand SmartFoldersCommand { get; }
    public ICommand SaveSmartFolderCommand { get; }
    public ICommand TidyCommand { get; }
    public ICommand DuplicatesCommand { get; }
    public ICommand GitChangesCommand { get; }
    public ICommand GitDiffCommand { get; }
    public ICommand GitStageCommand { get; }
    public ICommand GitRestoreCommand { get; }
    public ICommand GitCommitCommand { get; }
    public ICommand GitPullCommand { get; }
    public ICommand GitFetchCommand { get; }
    public ICommand GitBranchCommand { get; }
    public ICommand ReplaceInFilesCommand { get; }
    public ICommand ThumbnailViewCommand { get; }
    public ICommand ShellMenuCommand { get; }
    public ICommand RecentChangesCommand { get; }
    public ICommand EmptyFoldersCommand { get; }
    public ICommand WorkspacesCommand { get; }
    public ICommand ClipboardCopyCommand { get; }
    public ICommand ClipboardCutCommand { get; }
    public ICommand PasteCommand { get; }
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
    public ICommand DebinarizeCommand { get; }
    public ICommand ArmaBinarizeCommand { get; }
    public ICommand ArmaImageCommand { get; }
    public ICommand ArmaSignCommand { get; }
    public ICommand ArmaCreateKeyCommand { get; }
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
    public ICommand WhatsNewCommand { get; }
    public ICommand HelpCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand ShowLogFolderCommand { get; }

    /// <summary>Opens today's log in the program associated with .log files (Notepad by default)</summary>
    private void OpenLog()
    {
        string? file = Log.CurrentFile;
        if (file is null || !File.Exists(file))
        {
            file = Directory.Exists(Log.Folder)
                ? new DirectoryInfo(Log.Folder).EnumerateFiles("nova-*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName
                : null;
        }
        if (file is null)
        {
            Dialogs.Info("No log yet", Settings.Logging ? "Nothing has been logged yet." : "Logging is turned off in Settings → General.");
            return;
        }
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch { try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = true }); } catch { } }
    }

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
        new("File", "Windows context menu (more options)", "\uE712", "Shift+F10", ShellMenuCommand),
        new("File", "Undo last operation", "\uE7A7", "Ctrl+Z", UndoCommand),
        new("File", "Quick view", "\uE890", "F3", ViewCommand),
        new("File", "Edit", "\uE70F", "F4", EditCommand),
        new("File", "Copy", "\uE8C8", "F5", CopyCommand),
        new("File", "Move", "\uE8DE", "F6", MoveCommand),
        new("File", "Rename", "\uE8AC", "F2", RenameCommand),
        new("File", "New folder", "\uE8F4", "F7", MkDirCommand),
        new("File", "Move selection into a new folder", "\uE8F4", "Shift+F7", MoveToNewFolderCommand),
        new("File", "Delete to Recycle Bin", "\uE74D", "F8", DeleteCommand),
        new("File", "Delete permanently", "\uE74D", "Shift+F8", DeletePermanentCommand),
        new("File", "Secure delete (overwrite)", "\uE7BA", "Alt+Del", WipeCommand),
        new("File", "Multi-rename", "\uE8AC", "Ctrl+M", MultiRenameCommand),
        new("File", "Attributes and date", "\uE7C3", "Alt+A", AttributesCommand),
        new("File", "Create link (symlink / hard link)", "\uE71B", "Ctrl+Shift+F5", LinkCommand),
        new("File", "Split file", "\uE8C6", "", SplitCommand),
        new("File", "Combine files (.001)", "\uE8C5", "", CombineCommand),
        new("File", "Properties", "\uE946", "Alt+Enter", PropertiesCommand),
        new("File", "Copy to clipboard (for File Explorer and other apps)", "\uE8C8", "Ctrl+C", ClipboardCopyCommand),
        new("File", "Cut to clipboard", "\uE8C6", "Ctrl+X", ClipboardCutCommand),
        new("File", "Paste files, image or text", "\uE77F", "Ctrl+V", PasteCommand),
        new("File", "Copy full paths", "\uE71B", "Ctrl+Shift+C", CopyPathCommand),
        new("File", "Copy names", "\uE8C8", "Ctrl+Alt+C", CopyNamesCommand),

        new("Select", "Label: red", "\uE91F", "Ctrl+1", LabelCmd("Red")),
        new("Select", "Label: orange", "\uE91F", "Ctrl+2", LabelCmd("Orange")),
        new("Select", "Label: yellow", "\uE91F", "Ctrl+3", LabelCmd("Yellow")),
        new("Select", "Label: green", "\uE91F", "Ctrl+4", LabelCmd("Green")),
        new("Select", "Label: blue", "\uE91F", "Ctrl+5", LabelCmd("Blue")),
        new("Select", "Label: purple", "\uE91F", "Ctrl+6", LabelCmd("Purple")),
        new("Select", "Label: gray", "\uE91F", "Ctrl+7", LabelCmd("Gray")),
        new("Select", "Remove label", "\uE894", "Ctrl+0", LabelCmd(null)),
        new("Select", "Show labeled files", "\uE8EC", "Ctrl+Shift+0", LabeledFilesCommand),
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

        new("Arma", "Debinarize config (config.bin -> config.cpp, .rvmat, .sqm)", "\uE943", "", DebinarizeCommand),
        new("Arma", "Binarize config with CfgConvert (config.cpp -> config.bin)", "\uE943", "", ArmaBinarizeCommand),
        new("Arma", "Convert textures with ImageToPAA (PNG / TGA <-> PAA)", "\uEB9F", "", ArmaImageCommand),
        new("Arma", "Sign PBOs (DSSignFile)", "\uEB95", "", ArmaSignCommand),
        new("Arma", "Create signing key pair (DSCreateKey)", "\uE8D7", "", ArmaCreateKeyCommand),

        new("Tools", "Search all drives in the panel (file index)", "\uE721", "Ctrl+E", PanelSearchCommand),
        new("Tools", "Instant search window", "\uE721", "Ctrl+Shift+E", InstantSearchCommand),
        new("Tools", "Largest files here", "\uE9D9", "Ctrl+Shift+B", LargestFilesCommand),
        new("Tools", "Disk usage", "\uEDA2", "Ctrl+Alt+U", DiskUsageCommand),
        new("Tools", "Recently changed files here", "\uE81C", "Ctrl+Shift+R", RecentChangesCommand),
        new("Tools", "Empty folders here", "\uE8B7", "", EmptyFoldersCommand),
        new("Tools", "Duplicate files here (uses the file index)", "\uE8C8", "", DuplicatesCommand),
        new("Tools", "Tidy up this folder (sort files into subfolders)", "\uE8CB", "Ctrl+Alt+T", TidyCommand),
        new("Tools", "Smart folders (saved searches)", "\uE8B7", "Ctrl+Alt+F", SmartFoldersCommand),
        new("Tools", "Previous versions of the file / this folder (shadow copies)", "\uE81C", "Alt+Shift+H", PreviousVersionsCommand),
        new("Tools", "Folder snapshot: save the state of this folder", "\uE722", "", SnapshotSaveCommand),
        new("Tools", "Folder snapshot: what changed since the snapshot", "\uE9D5", "", SnapshotCompareCommand),
        new("Tools", "Save current search as a smart folder", "\uE74E", "", SaveSmartFolderCommand),
        new("Shelf", "Add to shelf", "\uE7BF", "Alt+S", AddToShelfCommand),
        new("Shelf", "Show shelf", "\uE7BF", "Alt+Shift+S", ShowShelfCommand),
        new("Shelf", "Copy shelf here", "\uE8C8", "", CopyShelfHereCommand),
        new("Shelf", "Move shelf here", "\uE8DE", "", MoveShelfHereCommand),
        new("Shelf", "Remove from shelf", "\uE738", "", RemoveFromShelfCommand),
        new("Shelf", "Clear shelf", "\uE894", "", ClearShelfCommand),
        new("Tools", "Rebuild file index", "\uE72C", "", RebuildIndexCommand),
        new("Tools", "Turn file index on / off", "\uE7B3", "", ToggleIndexCommand),
        new("Tools", "Find files / duplicates", "\uE721", "Alt+F7", SearchCommand),
        new("Tools", "Synchronize folders", "\uE895", "Ctrl+Shift+S", SyncCommand),
        new("Tools", "Compare file contents", "\uE9D5", "Ctrl+Shift+D", DiffCommand),
        new("Tools", "Find and replace in files", "\uE8EE", "Ctrl+Alt+R", ReplaceInFilesCommand),
        new("Tools", "Branch view (all files)", "\uE8FD", "Ctrl+B", BranchViewCommand),
        new("Tools", "Calculate size", "\uE9D9", "Space", CalcSizeCommand),
        new("Tools", "Calculate all folder sizes", "\uE9D9", "Alt+Shift+Enter", CalcAllSizesCommand),
        new("Tools", "Which program is using the file", "\uE72E", "Ctrl+Alt+L", LockersCommand),
        new("Tools", "Pause / resume all operations", "\uE769", "Ctrl+Alt+P", PauseAllCommand),
        new("Tools", "Terminal here", "\uE756", "Ctrl+`", TerminalCommand),
        new("Tools", "Show in File Explorer", "\uEC50", "", ExplorerCommand),

        new("Network", "Connect (FTP / FTPS / SFTP)", "\uE774", "Ctrl+N", ConnectCommand),
        new("Network", "Disconnect", "\uE711", "Ctrl+Shift+F", DisconnectCommand),

        new("Git", "Changed files", "\uE8AD", "Ctrl+Alt+G", GitChangesCommand),
        new("Git", "Compare with last commit", "\uE9D5", "", GitDiffCommand),
        new("Git", "Stage (git add)", "\uE710", "", GitStageCommand),
        new("Git", "Discard changes", "\uE7A7", "", GitRestoreCommand),
        new("Git", "Commit...", "\uE898", "", GitCommitCommand),
        new("Git", "Pull", "\uE896", "", GitPullCommand),
        new("Git", "Fetch", "\uE895", "", GitFetchCommand),
        new("Git", "Switch branch...", "\uE8AB", "", GitBranchCommand),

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
        new("View", "Go to folder (most used)", "\uE8DA", "Ctrl+G", GoToFolderCommand),
        new("View", "Quick view in the other panel", "\uE890", "Ctrl+Q", QuickViewPaneCommand),
        new("View", "Thumbnails / details", "\uE91B", "Ctrl+Shift+T", ThumbnailViewCommand),
        new("View", "Favorite folders", "\uE734", "Ctrl+D", HotlistCommand),
        new("View", "Workspaces (saved tab layouts)", "\uE737", "Alt+W", WorkspacesCommand),
        new("View", "Folder history", "\uE81C", "Alt+Down", HistoryCommand),
        new("View", "Swap panels", "\uE8AB", "Ctrl+U", SwapCommand),
        new("View", "Same folder in other panel", "\uE8A0", "Ctrl+=", EqualizePanelsCommand),
        new("View", "Refresh", "\uE72C", "Ctrl+R", RefreshCommand),
        new("View", "Hidden files", "\uE7B3", "Ctrl+H", ToggleHiddenCommand),
        new("View", "Light / dark theme", "\uE706", "Alt+T", ToggleThemeCommand),
        new("View", "Command palette", "\uE721", "Ctrl+Shift+P", PaletteCommand),

        new("View", "Custom tools", "\uE756", "Alt+X", CustomToolsCommand),
        new("Help", "User guide", "\uE897", "F1", HelpCommand),
        new("Help", "Check for updates", "\uE895", "", CheckUpdatesCommand),
        new("Help", "What's new", "\uE70B", "", WhatsNewCommand),
        new("Help", "About", "\uE946", "", AboutCommand),
        new("Help", "Open log", "\uE9F9", "", OpenLogCommand),
        new("Help", "Show log folder in panel", "\uE8B7", "", ShowLogFolderCommand),
    };

    // ===================================================================== Panels and tabs
    private PanelViewModel CreatePanel()
    {
        var p = new PanelViewModel(this, Drives, () => ShowHidden);
        p.PropertyChanged += OnPanelPropertyChanged;
        return p;
    }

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
            if (_quickViewPane) QuickViewChanged?.Invoke();
        }
    }

    // ===================================================================== Quick view pane
    private bool _quickViewPane;
    private DispatcherTimer? _previewTimer;

    /// <summary>Ctrl+Q: the other panel shows a preview of the item under the cursor</summary>
    public bool QuickViewPane
    {
        get => _quickViewPane;
        set { if (Set(ref _quickViewPane, value)) QuickViewChanged?.Invoke(); }
    }

    /// <summary>MainWindow updates the preview pane (side, content)</summary>
    public event Action? QuickViewChanged;

    /// <summary>Path for the preview pane: the item under the cursor in the active panel</summary>
    public string? PreviewPath => Active is { IsLocal: true } p && p.SelectedItem is { IsParent: false } i ? i.FullPath : null;

    private void OnPanelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_quickViewPane || e.PropertyName != nameof(PanelViewModel.SelectedItem) || !ReferenceEquals(sender, Active)) return;
        // wait until the cursor rests, so holding an arrow key does not load every file
        _previewTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(140), DispatcherPriority.Background, (_, _) =>
        {
            _previewTimer!.Stop();
            QuickViewChanged?.Invoke();
        }, _ui);
        _previewTimer.Stop();
        _previewTimer.Start();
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
        Log.Info("Startup", $"panels ready {Log.SinceStart} ms after process start");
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
        LabelStore.Save();
        FileIndex.Instance.SaveAll();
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

    /// <summary>Runs a job now or after the previously queued jobs finish</summary>
    public async Task RunJobAsync(FileJob job, Func<Task> start, bool queued)
    {
        if (!queued) { await RunJobAsync(job, start()); return; }
        Jobs.Add(job);
        _jobTimer.Start();
        job.Phase = "Queued";
        try { await _queue.WaitAsync(job.Cts.Token); }
        catch (OperationCanceledException) { job.Complete(cancelled: true); _ = RemoveLaterAsync(job); return; }
        FileIndex.Instance.BeginBulk();
        try { await start(); }
        finally { _queue.Release(); FileIndex.Instance.EndBulk(); }
        job.Tick();
        UpdateTaskbar();
        NotifyDone(job);
        if (job.HasErrors) ShowErrors(job);
        else _ = RemoveLaterAsync(job);
    }

    // ===================================================================== taskbar progress + notification
    private System.Windows.Shell.TaskbarItemProgressState _taskbarState;
    private double _taskbarProgress;
    /// <summary>State of the progress bar on the taskbar button (green / yellow = paused / red = errors)</summary>
    public System.Windows.Shell.TaskbarItemProgressState TaskbarState { get => _taskbarState; private set => Set(ref _taskbarState, value); }
    public double TaskbarProgress { get => _taskbarProgress; private set => Set(ref _taskbarProgress, value); }

    /// <summary>Title, text, warning - MainWindow shows it when it is not the active window</summary>
    public event Action<string, string, bool>? NotifyRequested;

    private void UpdateTaskbar()
    {
        var running = Jobs.Where(j => !j.IsDone).ToList();
        if (running.Count == 0) { TaskbarState = System.Windows.Shell.TaskbarItemProgressState.None; TaskbarProgress = 0; return; }
        long done = 0, total = 0;
        foreach (var j in running)
        {
            done += Math.Min(Interlocked.Read(ref j.BytesDone), Interlocked.Read(ref j.TotalBytes));
            total += Interlocked.Read(ref j.TotalBytes);
        }
        TaskbarProgress = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;
        TaskbarState = running.Any(j => j.HasErrors) ? System.Windows.Shell.TaskbarItemProgressState.Error
            : running.All(j => j.IsPaused) ? System.Windows.Shell.TaskbarItemProgressState.Paused
            : total > 0 ? System.Windows.Shell.TaskbarItemProgressState.Normal
            : System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
    }

    private void NotifyDone(FileJob job)
    {
        if (!Settings.NotifyWhenDone || job.Elapsed < TimeSpan.FromSeconds(10)) return;
        string text = job.Status + (job.Detail.Length > 0 ? " • " + job.Detail : "");
        NotifyRequested?.Invoke(job.Title, text, job.HasErrors);
    }

    public async Task RunJobAsync(FileJob job, Task work)
    {
        Jobs.Add(job);
        _jobTimer.Start();
        FileIndex.Instance.BeginBulk(); // index applies the changes once the job is done
        try { await work; }
        finally { FileIndex.Instance.EndBulk(); }
        job.Tick();
        UpdateTaskbar();
        NotifyDone(job);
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
        bool local = src.Vfs is null && dstPanel.Vfs is null;
        var r = Dialogs.PromptEx(verb, $"{verb} {Describe(targets)} to:", dstPanel.CurrentPath,
            new[] { "Start now", "Add to queue (runs after other queued operations)" }, 0,
            local ? "Verify copied files (re-read from disk and compare)" : null, local && Settings.VerifyCopy, verb);
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;
        var dest = r.Value.Text.Trim().Trim('"');
        bool queued = r.Value.Choice == 1;
        bool verify = local && r.Value.Check;
        if (local) Settings.VerifyCopy = r.Value.Check;

        IVfs? dstVfs = ResolveVfs(dest) ?? (dstPanel.Vfs is { } dv && dv.Owns(dest) ? dv : null);
        IVfs? srcVfs = src.Vfs;
        if (dstVfs is { CanWrite: false })
        {
            Dialogs.Info("Archive is read-only", $"{dstVfs.DisplayName} can't be changed.\n\nZIP, PBO and 7Z (with 7-Zip installed) archives are writable; RAR, TAR and password-protected archives are read-only.\nUse Pack (Alt+F5) to create a new archive.");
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
            var paths = targets.Select(t => t.FullPath).ToList();
            var before = SnapshotTargets(paths, dest);
            await RunJobAsync(job, () => _ops.CopyOrMoveAsync(job, paths, dest, move, ResolveConflictAsync, verify), queued);
            RecordTransferUndo(before, dest, move);
        }
        else
        {
            var items = targets.Select(t => (t.FullPath, t.IsDirectory)).ToList();
            await RunJobAsync(job, () => _ops.TransferAsync(job, srcVfs ?? LocalVfs.Instance,
                items, dstVfs ?? LocalVfs.Instance, dest, move, ResolveConflictAsync), queued);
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
        {
            var before = SnapshotTargets(paths, dest);
            await RunJobAsync(job, _ops.CopyOrMoveAsync(job, paths, dest, move, ResolveConflictAsync));
            RecordTransferUndo(before, dest, move);
        }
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
                await vfs.CommitAsync(CancellationToken.None); // archives: save the change
                await p.NavigateAsync(p.CurrentPath, parts[0], false);
                return;
            }
            var full = Path.GetFullPath(Path.Combine(p.CurrentPath, name));
            var first = Path.GetRelativePath(p.CurrentPath, full).Split(Path.DirectorySeparatorChar)[0];
            string top = Path.Combine(p.CurrentPath, first);
            bool existed = Directory.Exists(top);
            Directory.CreateDirectory(full);
            if (!existed)
                PushUndo($"new folder \"{first}\"", () =>
                {
                    if (!Directory.Exists(top)) return Task.FromResult<string?>(null);
                    if (Directory.EnumerateFiles(top, "*", SearchOption.AllDirectories).Any())
                        return Task.FromResult<string?>($"\"{first}\" is no longer empty, so it was kept.");
                    Directory.Delete(top, recursive: true);
                    return Task.FromResult<string?>(null);
                });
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
                try
                {
                    await vfs.RenameAsync(item.FullPath, vfs.Combine(parent, newName), CancellationToken.None);
                    await vfs.CommitAsync(CancellationToken.None); // archives: save the change
                }
                catch { vfs.DiscardChanges(); throw; }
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
            string original = item.FullPath;
            bool isDir = item.IsDirectory;
            LabelStore.Move(original, target);
            Shelf.Move(original, target);
            PushUndo($"rename to \"{newName}\"", () =>
            {
                LabelStore.Move(target, original);
                Shelf.Move(target, original);
                if (!isDir) File.Move(target, original);
                else if (caseOnly)
                {
                    string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N"));
                    Directory.Move(target, tmp);
                    Directory.Move(tmp, original);
                }
                else Directory.Move(target, original);
                return Task.FromResult<string?>(null);
            });
            if (p.IsVirtualList) await p.RefreshAsync();
            else await p.NavigateAsync(p.CurrentPath, Path.GetFileName(target), false);
        }
        catch (Exception ex) { Dialogs.Info("Rename failed", LockInfo.Describe(ex, item.FullPath)); }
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
            string custom = Settings.EditorPath.Trim().Trim('"');
            var builtIn = custom.Length == 0 ? Dialogs.EditFile(path) : null;
            if (builtIn is not null) await builtIn; // waits until the editor window closes
            else
            {
                // a custom editor, or Notepad for files the built-in editor doesn't open (binary, very large)
                var psi = new ProcessStartInfo(custom.Length > 0 && File.Exists(custom) ? custom : "notepad.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(path);
                var proc = Process.Start(psi);
                if (vfs is null || proc is null) return;
                await proc.WaitForExitAsync();
            }
            if (vfs is null) return;
            if (File.GetLastWriteTimeUtc(path) == before || !vfs.CanWrite) return;
            bool archive = vfs is ArchiveVfs;
            if (Dialogs.Ask("File changed", archive ? $"Save the edited \"{i.Name}\" back into {vfs.DisplayName}?" : $"Upload the edited \"{i.Name}\" back to {vfs.DisplayName}?",
                    0, 1, archive ? "Save" : "Upload", "No") != 0) return;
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

    // ===================================================================== Go to folder, lockers, new folder from selection
    public void RecordVisit(string path) => FolderFrecency.Record(Settings.FolderVisits, path, DateTime.UtcNow);

    private void GoToFolder()
    {
        var now = DateTime.UtcNow;
        foreach (var gone in Settings.FolderVisits.Keys.Where(k => !k.StartsWith(@"\\") && !Directory.Exists(k)).ToList())
            Settings.FolderVisits.Remove(gone);

        CommandInfo Entry(string p, string tag) => new(Path.GetFileName(Path.TrimEndingDirectorySeparator(p)) is { Length: > 0 } n ? n : p, p,
            "\uE8B7", tag, new RelayCommand(() => _ = Active.NavigateAsync(p)));

        IReadOnlyList<CommandInfo> Query(string q)
        {
            var list = FolderFrecency.Query(Settings.FolderVisits, q, now).Take(200).Select(p => Entry(p, "")).ToList();
            // not visited yet: folders from the file index
            if (q.Trim().Length >= 2 && list.Count < 30 && FileIndex.Instance.IsReady)
            {
                var seen = new HashSet<string>(list.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var h in FileIndex.Instance.Search("folder: " + q, 60, CancellationToken.None))
                    if (seen.Add(h.FullPath)) list.Add(Entry(h.FullPath, "index"));
            }
            return list;
        }

        var pick = Dialogs.ShowPicker(Query, "Type parts of a folder path, e.g. \"proj nova\"");
        pick?.Command.Execute(null);
    }

    private void ShowLockers()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var files = p.GetTargets().Where(t => !t.IsDirectory).Select(t => t.FullPath).ToList();
        if (files.Count == 0) { p.Notice = "Put the cursor on a file (or select files)."; return; }

        var lockers = LockInfo.GetLockers(files);
        if (lockers.Count == 0)
        {
            Dialogs.Info("Not in use", files.Count == 1 ? "No program is using this file." : "No program is using these files.");
            return;
        }
        string list = string.Join("\n", lockers.Select(l => $"{l.Name}  (PID {l.Pid}){(l.ExePath is null ? "" : "\n    " + l.ExePath)}"));
        if (Dialogs.Ask("File in use", $"{list}\n\nEnding a program discards its unsaved work.", 1, 1, "End process", "Close") != 0) return;

        var failed = new List<string>();
        foreach (var l in lockers)
        {
            try { using var proc = Process.GetProcessById(l.Pid); proc.Kill(); proc.WaitForExit(3000); }
            catch (Exception ex) { failed.Add($"{l.Name}: {ex.Message}"); }
        }
        if (failed.Count > 0) Dialogs.Info("Some programs could not be ended", string.Join("\n", failed));
        else p.Notice = "Programs ended";
    }

    private async Task MoveToNewFolderAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        string suggestion = targets.Count == 1 ? Path.GetFileNameWithoutExtension(targets[0].Name) : "New folder";
        var name = Dialogs.Prompt("Move into a new folder", $"Move {Describe(targets)} into a new folder named:", suggestion, "Move");
        if (string.IsNullOrWhiteSpace(name)) return;
        string dest;
        try
        {
            dest = Path.GetFullPath(Path.Combine(p.CurrentPath, name.Trim()));
            if (targets.Any(t => string.Equals(t.FullPath, dest, StringComparison.OrdinalIgnoreCase)))
            {
                Dialogs.Info("Name already used", "The new folder cannot have the same name as a moved item.");
                return;
            }
            Directory.CreateDirectory(dest);
        }
        catch (Exception ex) { Dialogs.Info("The folder could not be created", ex.Message); return; }

        var job = new FileJob(JobKind.Move, $"Moving {Describe(targets)} -> {Path.GetFileName(dest)}");
        var moved = targets.Select(t => t.FullPath).ToList();
        var before = SnapshotTargets(moved, dest);
        await RunJobAsync(job, _ops.CopyOrMoveAsync(job, moved, dest, true, ResolveConflictAsync));
        RecordTransferUndo(before, dest, true, removeIfEmpty: dest);
        p.MarkAll(false);
        await p.NavigateAsync(p.CurrentPath, Path.GetRelativePath(p.CurrentPath, dest).Split(Path.DirectorySeparatorChar)[0], false);
        _ = Inactive.RefreshAsync();
    }

    // ===================================================================== File index
    private string _indexConfig = "";
    private string IndexConfig() => $"{Settings.IndexEnabled}|{string.Join(";", Settings.IndexDrives)}|{Settings.IndexCheckAfterHours}|{Settings.IndexFastNtfs}";

    private void StartIndex()
    {
        _indexConfig = IndexConfig();
        var roots = Settings.IndexDrives.Count > 0 ? Settings.IndexDrives : FileIndex.DefaultRoots();
        var cache = Settings.IsPortable
            ? Path.Combine(Settings.DataFolder, "Index")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaCommander", "Index");
        FileIndex.Instance.Start(roots, cache, TimeSpan.FromSeconds(20), Settings.IndexCheckAfterHours, Settings.IndexFastNtfs);
    }

    private void ToggleIndex()
    {
        Settings.IndexEnabled = !Settings.IndexEnabled;
        if (Settings.IndexEnabled) { StartIndex(); Active.Notice = "File index turned on - building in the background"; }
        else { FileIndex.Instance.Stop(); Active.Notice = "File index turned off"; }
        Settings.Save();
    }

    private void LargestFiles()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList) return;
        var hits = FileIndex.Instance.Largest(p.CurrentPath, 500);
        if (hits is null)
        {
            p.Notice = FileIndex.Instance.IsRunning ? "The file index for this drive is not ready yet" : "Turn on the file index first (command palette: Turn file index on / off)";
            return;
        }
        string root = p.CurrentPath;
        var items = hits.Select(h =>
        {
            var it = new FileItem(h.Name, h.FullPath, false, h.Size, h.Modified, FileAttributes.Normal);
            var rel = Path.GetRelativePath(root, h.FullPath);
            it.DisplayName = it.Extension.Length > 0 ? rel[..^(it.Extension.Length + 1)] : rel;
            return it;
        }).ToList();
        p.LoadVirtual($"Largest files: {root}", items);
        p.SortBy(SortColumn.Size, ascending: false);
    }

    // ===================================================================== Previous versions, folder snapshots
    /// <summary>Versions of the selected file (or of the current folder on "..") from Windows shadow copies</summary>
    private async Task PreviousVersionsAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var item = p.SelectedItem;
        string target = item is null || item.IsParent ? p.CurrentPath : item.FullPath;
        if (string.IsNullOrEmpty(target)) return;
        if (PreviousVersions.IsShadowPath(target)) { p.Notice = "This already is a previous version"; return; }
        p.Notice = "Looking for previous versions...";
        List<PreviousVersions.Version> versions;
        try { versions = await Task.Run(() => PreviousVersions.Find(target, CancellationToken.None)); }
        catch (Exception ex) { p.Notice = ""; Dialogs.Info("Previous versions", ex.Message); return; }
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (name.Length == 0) name = target;
        if (versions.Count == 0)
        {
            p.Notice = "";
            Dialogs.Info("Previous versions", $"No other versions of \"{name}\" were found.\n\n" +
                "Windows keeps them in shadow copies, made by System Restore points (System Protection must be on for the drive) and by some backup tools. " +
                "Only versions that differ from the current file are listed.\n\nTip: on \"..\" this command shows older versions of the whole folder - also of files deleted since.");
            return;
        }
        var items = versions.Select(v =>
        {
            var it = new FileItem(name, v.Path, v.IsDirectory, v.Size, v.Modified, v.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal);
            string stem = !v.IsDirectory && it.Extension.Length > 0 ? name[..^(it.Extension.Length + 1)] : name;
            it.DisplayName = $"{stem}  ·  shadow copy {v.Snapshot}";
            return it;
        }).ToList();
        p.LoadVirtual($"Previous versions ({items.Count}): {target}", items);
        p.SortBy(SortColumn.Date, ascending: false);
        p.Notice = versions[0].IsDirectory
            ? "Enter opens the folder as it was - copy what you need back with F5"
            : "F5 copies a version to the other panel, F3 views it, select it with the current file and compare (Ctrl+Shift+D)";
    }

    private async Task SnapshotSaveAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList || string.IsNullOrEmpty(p.CurrentPath)) return;
        string root = p.CurrentPath;
        if (FolderSnapshot.TakenAt(root) is { } when &&
            Dialogs.Ask("Folder snapshot", $"Replace the snapshot of this folder from {Format.Date(when)}?", 0, 1, "Replace", "Cancel") != 0) return;
        p.Notice = "Taking a snapshot...";
        try
        {
            var s = await Task.Run(() =>
            {
                var snap = FolderSnapshot.Take(root, CancellationToken.None);
                FolderSnapshot.Save(snap);
                return snap;
            });
            p.Notice = $"Snapshot saved: {Format.Number(s.Entries.Count(e => !e.Dir))} files, {Format.Number(s.Entries.Count(e => e.Dir))} folders - " +
                       "later use \"Folder snapshot: what changed\"";
        }
        catch (Exception ex) { p.Notice = ""; Dialogs.Info("Folder snapshot", ex.Message); }
    }

    private async Task SnapshotCompareAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList || string.IsNullOrEmpty(p.CurrentPath)) return;
        string root = p.CurrentPath;
        if (FolderSnapshot.TakenAt(root) is null) { p.Notice = "No snapshot of this folder yet - save one first (Folder snapshot: save)"; return; }
        p.Notice = "Comparing with the snapshot...";
        FolderSnapshot.Diff diff;
        DateTime taken;
        try
        {
            (diff, taken) = await Task.Run(() =>
            {
                var old = FolderSnapshot.Load(root) ?? throw new IOException("The snapshot could not be read");
                return (FolderSnapshot.Compare(old, FolderSnapshot.Take(root, CancellationToken.None)), old.Taken);
            });
        }
        catch (Exception ex) { p.Notice = ""; Dialogs.Info("Folder snapshot", ex.Message); return; }

        if (diff.Added.Count + diff.Changed.Count + diff.Removed.Count == 0) { p.Notice = $"Nothing changed since the snapshot ({Format.Date(taken)})"; return; }
        FileItem Make(FolderSnapshot.Entry e, string tag)
        {
            var full = Path.Combine(root, e.Path);
            DateTime mod = DateTime.MinValue;
            try { mod = e.Dir ? Directory.GetLastWriteTime(full) : new DateTime(e.Ticks, DateTimeKind.Utc).ToLocalTime(); } catch { }
            var it = new FileItem(Path.GetFileName(full), full, e.Dir, e.Dir ? -1 : e.Size, mod, e.Dir ? FileAttributes.Directory : FileAttributes.Normal);
            it.DisplayName = $"[{tag}] " + (!e.Dir && it.Extension.Length > 0 ? e.Path[..^(it.Extension.Length + 1)] : e.Path);
            return it;
        }
        var items = diff.Added.Select(e => Make(e, "new")).Concat(diff.Changed.Select(e => Make(e, "changed"))).ToList();
        p.LoadVirtual($"Changes since {Format.Date(taken)}: {root}", items);
        p.Notice = $"{diff.Added.Count} new, {diff.Changed.Count} changed, {diff.Removed.Count} removed since the snapshot ({Format.Date(taken)})";
        if (diff.Removed.Count > 0)
        {
            var list = string.Join("\n", diff.Removed.Take(25).Select(e => e.Path + (e.Dir ? "\\" : "")));
            if (diff.Removed.Count > 25) list += $"\n... and {diff.Removed.Count - 25} more";
            if (Dialogs.Ask("Removed since the snapshot", $"{diff.Removed.Count} item(s) no longer exist:\n\n{list}", 0, 0, "OK", "Copy the list") == 1)
                try { Clipboard.SetText(string.Join(Environment.NewLine, diff.Removed.Select(e => Path.Combine(root, e.Path)))); } catch { }
        }
    }

    private bool IndexReadyFor(PanelViewModel p, out string root)
    {
        root = p.CurrentPath;
        if (!RequireLocal(p) || p.IsVirtualList) return false;
        if (FileIndex.Instance.FolderSize(root) is not null) return true;
        p.Notice = FileIndex.Instance.IsRunning ? "The file index for this drive is not ready yet" : "Turn on the file index first (command palette: Turn file index on / off)";
        return false;
    }

    private List<FileItem> ToItems(IEnumerable<IndexHit> hits, string root) => hits.Select(h =>
    {
        var it = new FileItem(h.Name, h.FullPath, h.IsDirectory, h.Size, h.Modified, h.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal);
        var rel = Path.GetRelativePath(root, h.FullPath);
        it.DisplayName = !h.IsDirectory && it.Extension.Length > 0 ? rel[..^(it.Extension.Length + 1)] : rel;
        return it;
    }).ToList();

    private void RecentChanges()
    {
        var p = Active;
        if (!IndexReadyFor(p, out var root)) return;
        var hits = FileIndex.Instance.Newest(root, 500) ?? new();
        p.LoadVirtual($"Recently changed: {root}", ToItems(hits, root));
        p.SortBy(SortColumn.Date, ascending: false);
    }

    private void EmptyFolders()
    {
        var p = Active;
        if (!IndexReadyFor(p, out var root)) return;
        var hits = FileIndex.Instance.EmptyFolders(root) ?? new();
        if (hits.Count == 0) { p.Notice = "No empty folders here"; return; }
        p.LoadVirtual($"Empty folders ({hits.Count}): {root}", ToItems(hits, root));
        p.Notice = "Select all (Ctrl+A) and press F8 to move them to the Recycle Bin";
    }

    // ===================================================================== Color labels
    private ICommand LabelCmd(string? color) => new RelayCommand(() => SetLabel(color));

    /// <summary>Labels the selected items; the same color again removes it</summary>
    private void SetLabel(string? color)
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        bool remove = color is null || targets.All(t => string.Equals(t.Label, color, StringComparison.OrdinalIgnoreCase));
        foreach (var t in targets)
        {
            t.Label = remove ? null : color;
            LabelStore.Set(t.FullPath, t.Label);
        }
        p.Notice = remove ? "Label removed" : $"Label: {color!.ToLowerInvariant()}";
    }

    private void ShowLabeledFiles()
    {
        var entries = new List<MenuEntry> { new("All labeled files", "\uE8EC", () => LoadLabeled(null)) };
        foreach (var c in LabelStore.Colors) { var color = c; entries.Add(new MenuEntry(color, "\uE91F", () => LoadLabeled(color))); }
        Dialogs.ShowMenu(entries);
    }

    private void LoadLabeled(string? color)
    {
        var list = LabelStore.All(color);
        if (list.Count == 0) { Active.Notice = "No labeled files yet - label files with Ctrl+1 ... Ctrl+7"; return; }
        var items = list.Select(x =>
        {
            FileItem it;
            if (Directory.Exists(x.Path)) it = new FileItem(Path.GetFileName(x.Path), x.Path, true, -1, Directory.GetLastWriteTime(x.Path), FileAttributes.Directory);
            else { var fi = new FileInfo(x.Path); it = new FileItem(fi.Name, fi.FullName, false, fi.Length, fi.LastWriteTime, fi.Attributes); }
            it.Label = x.Color;
            it.DisplayName = !it.IsDirectory && it.Extension.Length > 0 ? x.Path[..^(it.Extension.Length + 1)] : x.Path;
            return it;
        }).ToList();
        Active.LoadVirtual($"Labeled files{(color is null ? "" : ": " + color.ToLowerInvariant())} ({items.Count})", items);
    }

    // ===================================================================== Shelf
    /// <summary>Files collected from different folders, to copy, move or pack them together</summary>
    public ShelfStore Shelf { get; }

    private void AddToShelf()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        int n = Shelf.Add(targets.Select(t => t.FullPath));
        p.Notice = (n == 0 ? "Already on the shelf" : $"Added {Format.Items(n)} to the shelf") + $" - {Format.Items(Shelf.Count)} in total (Alt+Shift+S shows it)";
        p.MarkAll(false);
    }

    private void ShowShelf()
    {
        int gone = Shelf.Prune();
        if (Shelf.Count == 0) { Active.Notice = "The shelf is empty - put files on it with Alt+S"; return; }
        var p = Active.IsLocal || Active.IsVirtualList ? Active : Inactive;
        if (!ReferenceEquals(p, Active)) SetActive(p);
        p.LoadVirtual($"Shelf ({Shelf.Count})", ItemsFor(Shelf.Items));
        p.Notice = (gone > 0 ? $"{Format.Items(gone)} no longer exist and were removed. " : "")
            + "Copy with F5, move with F6, pack with Alt+F5 - or use Copy / Move shelf here from the palette";
    }

    private static List<FileItem> ItemsFor(IEnumerable<string> paths)
    {
        var list = new List<FileItem>();
        foreach (var x in paths)
        {
            try
            {
                FileItem it;
                if (Directory.Exists(x)) it = new FileItem(Path.GetFileName(x), x, true, -1, Directory.GetLastWriteTime(x), FileAttributes.Directory);
                else if (File.Exists(x)) { var fi = new FileInfo(x); it = new FileItem(fi.Name, fi.FullName, false, fi.Length, fi.LastWriteTime, fi.Attributes); }
                else continue;
                it.Label = LabelStore.Get(x);
                it.DisplayName = !it.IsDirectory && it.Extension.Length > 0 ? x[..^(it.Extension.Length + 1)] : x;
                list.Add(it);
            }
            catch { }
        }
        return list;
    }

    /// <summary>Copies or moves everything on the shelf into the folder of the active panel</summary>
    private async Task ShelfHereAsync(bool move)
    {
        Shelf.Prune();
        if (Shelf.Count == 0) { Active.Notice = "The shelf is empty - put files on it with Alt+S"; return; }
        var p = Active.IsVirtualList ? Inactive : Active;
        if (!RequireLocal(p) || p.IsVirtualList) { Active.Notice = "Open the target folder in a panel first"; return; }
        var dest = p.CurrentPath;
        var paths = Shelf.Items.ToList();
        string verb = move ? "Move" : "Copy";
        if (Dialogs.Ask($"{verb} shelf here", $"{verb} {Format.Items(paths.Count)} from the shelf to\n{dest}?", 0, 1, verb, "Cancel") != 0) return;
        await DropAsync(paths, dest, move);
        if (move) Shelf.Clear();
        p.Notice = move ? "Moved - the shelf is empty now" : "Copied - the files stay on the shelf";
    }

    private void RemoveFromShelf()
    {
        var p = Active;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        int n = Shelf.Remove(targets.Select(t => t.FullPath));
        p.Notice = $"Removed {Format.Items(n)} from the shelf";
        if (p.IsVirtualList && p.PathInput.StartsWith("Shelf", StringComparison.Ordinal)) ShowShelf();
    }

    // ===================================================================== Smart folders
    private void ShowSmartFolders()
    {
        var entries = new List<MenuEntry>();
        foreach (var f in Settings.SmartFolders.Where(f => f.Query.Length > 0))
        {
            var sf = f;
            entries.Add(new MenuEntry(sf.Name, "\uE8B7", () => OpenSmartFolder(sf), sf.Folder.Length > 0 ? "in " + Path.GetFileName(Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(sf.Folder))) : ""));
        }
        if (entries.Count > 0) entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Save current search as a smart folder...", "\uE74E", SaveSmartFolder));
        if (Settings.SmartFolders.Count > 0) entries.Add(new MenuEntry("Delete a smart folder...", "\uE74D", DeleteSmartFolder));
        Dialogs.ShowMenu(entries);
    }

    private void OpenSmartFolder(SmartFolder sf)
    {
        if (!FileIndex.Instance.IsRunning) { Active.Notice = "Smart folders use the file index - turn it on first (command palette: Turn file index on / off)"; return; }
        if (!Active.IsLocal && !Active.IsVirtualList) SetActive(Inactive.IsLocal ? Inactive : Active);
        string? folder = sf.Folder.Length > 0 ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(sf.Folder)) : null;
        Active.OpenSearch(sf.Query, folder);
        SearchFocusRequested?.Invoke();
    }

    private void SaveSmartFolder()
    {
        var p = Active;
        if (!p.IsSearchMode || p.SearchText.Trim().Length == 0) { p.Notice = "Search first (Ctrl+E), then save the search as a smart folder"; return; }
        var name = Dialogs.Prompt("Save smart folder", $"Name for the search \"{p.SearchText.Trim()}\":", p.SearchText.Trim(), "Save");
        if (string.IsNullOrWhiteSpace(name)) return;
        Settings.SmartFolders.RemoveAll(f => f.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        Settings.SmartFolders.Add(new SmartFolder { Name = name.Trim(), Query = p.SearchText.Trim(), Folder = p.SearchHere ? p.SearchFolder : "" });
        Settings.Save();
        p.Notice = $"Saved - open it with Ctrl+Alt+F";
    }

    private void DeleteSmartFolder()
    {
        var entries = Settings.SmartFolders.Select(f =>
        {
            var sf = f;
            return new MenuEntry(sf.Name, "\uE74D", () => { Settings.SmartFolders.Remove(sf); Settings.Save(); Active.Notice = $"Smart folder \"{sf.Name}\" deleted"; });
        }).ToList();
        Dialogs.ShowMenu(entries);
    }

    // ===================================================================== Tidy up
    private void ShowTidyMenu()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList) return;
        Dialogs.ShowMenu(new List<MenuEntry>
        {
            new("By type (Images, Documents, Videos...)", "\uE8CB", () => Tidy(TidyMode.ByType)),
            new("By month (2026-12, 2026-11...)", "\uE787", () => Tidy(TidyMode.ByMonth)),
            new("By extension (PDF, JPG...)", "\uE8A5", () => Tidy(TidyMode.ByExtension)),
        });
    }

    private void Tidy(TidyMode mode)
    {
        var p = Active;
        var dir = p.CurrentPath;
        List<TidyMove> plan;
        try { plan = TidyService.Plan(dir, mode); }
        catch (Exception ex) { Dialogs.Info("Tidy up", ex.Message); return; }
        if (plan.Count == 0) { p.Notice = "Nothing to tidy up - there are no loose files here"; return; }
        var summary = string.Join("\n", plan.GroupBy(m => m.Folder).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Take(12).Select(g => $"  {g.Key}  -  {Format.Items(g.Count())}"));
        int folders = plan.Select(m => m.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (folders > 12) summary += $"\n  ... and {folders - 12} more folders";
        if (Dialogs.Ask("Tidy up", $"Move {Format.Items(plan.Count)} into subfolders of\n{dir}\n\n{summary}\n\nUndo (Ctrl+Z) puts everything back.", 0, 1, "Tidy up", "Cancel") != 0)
            return;
        var (done, error) = TidyService.Apply(plan);
        foreach (var m in done) { LabelStore.Move(m.Source, m.Target); Shelf.Move(m.Source, m.Target); }
        if (done.Count > 0)
            PushUndo($"tidy up of {Path.GetFileName(Path.TrimEndingDirectorySeparator(dir))}", () => Task.Run(() =>
            {
                foreach (var m in done) { LabelStore.Move(m.Target, m.Source); Shelf.Move(m.Target, m.Source); }
                return TidyService.Undo(done);
            }));
        p.Notice = error is null ? $"Tidied up: {Format.Items(done.Count)} moved into {folders} folders (Ctrl+Z to undo)" : "⚠ " + error;
        RefreshBoth();
    }

    // ===================================================================== Duplicates
    private CancellationTokenSource? _dupCts;

    private async Task FindDuplicatesAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || p.IsVirtualList) return;
        var root = p.CurrentPath;
        var r = Dialogs.PromptEx("Duplicate files", $"Find files with identical content below\n{root}\n\nSkip files smaller than:", "1 MB",
            null, 0, null, false, "Find");
        if (r is null) return;
        long minSize = Format.ParseSize(r.Value.Text.Replace(" ", "")) ?? 1;

        _dupCts?.Cancel();
        var cts = _dupCts = new CancellationTokenSource();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<(long Done, long Total)>(x =>
        {
            if (!cts.IsCancellationRequested && x.Total > 0) p.Notice = $"Comparing contents... {x.Done * 100 / x.Total}%";
        });
        p.Notice = "Looking for files of the same size...";
        List<DuplicateGroup> groups;
        bool fromIndex;
        try
        {
            (groups, fromIndex) = await Task.Run(() =>
            {
                var candidates = FileIndex.Instance.SameSizeFiles(root, minSize);
                bool idx = candidates is not null;
                var list = DuplicateFinder.Find(candidates ?? DuplicateFinder.Walk(root, cts.Token), minSize, progress, cts.Token);
                return (list, idx);
            }, cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; return; }
        if (cts.IsCancellationRequested) return;
        if (groups.Count == 0) { p.Notice = $"No duplicate files found ({sw.Elapsed.TotalSeconds:0.0} s)"; return; }

        // the oldest copy of each group stays unselected, the others are selected for deleting
        var keep = new HashSet<string>(groups.Select(g => g.Files[0].Path), StringComparer.OrdinalIgnoreCase);
        var items = new List<FileItem>();
        foreach (var g in groups)
            foreach (var f in g.Files)
            {
                var it = new FileItem(Path.GetFileName(f.Path), f.Path, false, f.Size, f.Modified, FileAttributes.Normal);
                var rel = Path.GetRelativePath(root, f.Path);
                it.DisplayName = it.Extension.Length > 0 ? rel[..^(it.Extension.Length + 1)] : rel;
                it.Label = LabelStore.Get(f.Path);
                items.Add(it);
            }
        long wasted = groups.Sum(g => g.Wasted);
        p.LoadVirtual($"Duplicates ({groups.Count} groups): {root}", items, it => !keep.Contains(it.FullPath));
        p.SortBy(SortColumn.Size, ascending: false);
        p.Notice = $"{Format.Size(wasted)} can be freed - the oldest copy of each file is not selected. F8 deletes the selected copies"
            + (fromIndex ? "" : " (tip: with the file index on this is much faster)");
    }

    // ===================================================================== Git
    private bool RequireGit(PanelViewModel p)
    {
        if (!GitService.Available) { p.Notice = "⚠ git was not found - install Git for Windows (git-scm.com)"; return false; }
        if (p.IsGit) return true;
        p.Notice = "This folder is not in a Git repository";
        return false;
    }

    private async Task GitChangesAsync()
    {
        var p = Active;
        if (!RequireGit(p)) return;
        var root = p.GitRoot!;
        try
        {
            var status = await GitService.StatusAsync(root);
            var entries = status.Entries.Where(e => e.State is not SvnState.Ignored).ToList();
            if (entries.Count == 0) { p.Notice = "No changes - the working tree is clean"; return; }
            var items = new List<FileItem>();
            int missing = 0;
            foreach (var e in entries)
            {
                var list = ItemsFor(new[] { e.Path });
                if (list.Count == 0) { missing++; continue; }
                var it = list[0];
                var rel = Path.GetRelativePath(root, e.Path);
                it.DisplayName = !it.IsDirectory && it.Extension.Length > 0 ? rel[..^(it.Extension.Length + 1)] : rel;
                it.Svn = e.State;
                items.Add(it);
            }
            p.LoadVirtual($"Git changes: {status.Branch}", items, gitRoot: root);
            p.Notice = missing > 0 ? $"{Format.Items(missing)} deleted (not shown)" : "";
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
    }

    private async Task GitDiffAsync()
    {
        var p = Active;
        if (!RequireGit(p)) return;
        if (p.SelectedItem is not { IsDirectory: false, IsParent: false } f) { p.Notice = "Put the cursor on a file"; return; }
        if (f.Svn is SvnState.Unversioned or SvnState.Added) { p.Notice = "This file is not committed yet"; return; }
        try { Dialogs.ShowDiff(await GitService.ShowHeadToTempAsync(p.GitRoot!, f.FullPath), f.FullPath); }
        catch (Exception ex) { Dialogs.Info("Comparison with the last commit failed", ex.Message); }
    }

    private async Task GitOnTargetsAsync(string title, Func<string, IEnumerable<string>, CancellationToken, Task<GitResult>> op)
    {
        var p = Active;
        if (!RequireGit(p)) return;
        var targets = p.GetTargets().Select(t => t.FullPath).ToList();
        if (targets.Count == 0) return;
        try
        {
            var r = await op(p.GitRoot!, targets, default);
            p.Notice = r.Ok ? title + " ✓" : "⚠ " + r.Message.Split('\n')[0];
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
        await p.RefreshAsync();
    }

    private async Task GitRestoreAsync()
    {
        var p = Active;
        if (!RequireGit(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        if (targets.Any(t => t.Svn == SvnState.Unversioned)) { p.Notice = "Untracked files have no committed version - delete them instead"; return; }
        if (Dialogs.Ask("Discard changes", $"Restore {Describe(targets)} to the last commit?\nYour local changes are lost.", 1, 1, "Discard", "Cancel") != 0) return;
        await GitOnTargetsAsync("Changes discarded", GitService.RestoreAsync);
    }

    private async Task GitSimpleAsync(string title, Func<string, CancellationToken, Task<GitResult>> op)
    {
        var p = Active;
        if (!RequireGit(p)) return;
        p.Notice = title.TrimEnd('d', 'e') + "ing...";
        try
        {
            var r = await op(p.GitRoot!, default);
            p.Notice = r.Ok ? title + " ✓" : "⚠ " + r.Message.Split('\n')[0];
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
        await p.RefreshAsync();
    }

    private async Task GitCommitAsync()
    {
        var p = Active;
        if (!RequireGit(p)) return;
        var r = Dialogs.PromptEx("Git commit", $"Commit message ({p.SvnText}):", "",
            new[] { "Commit all changes in tracked files", "Commit only staged changes (git add)" }, 0, null, false, "Commit");
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;
        try
        {
            var res = await GitService.CommitAsync(p.GitRoot!, r.Value.Text.Trim(), all: r.Value.Choice == 0);
            p.Notice = res.Ok ? "Committed ✓" : "⚠ " + res.Message.Split('\n')[0];
        }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
        await p.RefreshAsync();
    }

    private async Task GitSwitchBranchAsync()
    {
        var p = Active;
        if (!RequireGit(p)) return;
        List<string> branches;
        try { branches = await GitService.BranchesAsync(p.GitRoot!); }
        catch (Exception ex) { p.Notice = "⚠ " + ex.Message; return; }
        var root = p.GitRoot!;
        var entries = branches.Select((b, i) =>
        {
            var name = b;
            return new MenuEntry(name, i == 0 ? "\uE73E" : "\uE8AB", i == 0 ? null : () => _ = SwitchAsync(name), i == 0 ? "current" : "");
        }).ToList();
        Dialogs.ShowMenu(entries);

        async Task SwitchAsync(string name)
        {
            try
            {
                var r = await GitService.SwitchAsync(root, name);
                p.Notice = r.Ok ? $"Switched to {name} ✓" : "⚠ " + r.Message.Split('\n')[0];
            }
            catch (Exception ex) { p.Notice = "⚠ " + ex.Message; }
            RefreshBoth();
        }
    }

    // ===================================================================== Workspaces
    private void ShowWorkspaces()
    {
        var entries = new List<MenuEntry>();
        foreach (var w in Settings.Workspaces)
        {
            var ws = w;
            entries.Add(new MenuEntry(ws.Name, "\uE737", () => _ = LoadWorkspaceAsync(ws), $"{ws.Left.Count} + {ws.Right.Count} tabs"));
        }
        if (entries.Count > 0) entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Save current tabs as a workspace...", "\uE74E", SaveWorkspace));
        if (Settings.Workspaces.Count > 0) entries.Add(new MenuEntry("Delete a workspace...", "\uE74D", DeleteWorkspace));
        Dialogs.ShowMenu(entries);
    }

    private void SaveWorkspace()
    {
        static string LocalPath(PanelViewModel p) => p.IsLocal && !p.IsVirtualList ? p.CurrentPath : "";
        var name = Dialogs.Prompt("Save workspace", "Name (an existing workspace with the same name is replaced):",
            Path.GetFileName(Path.TrimEndingDirectorySeparator(Active.CurrentPath)), "Save");
        if (string.IsNullOrWhiteSpace(name)) return;
        var ws = new Workspace
        {
            Name = name.Trim(),
            Left = LeftSide.Tabs.Select(LocalPath).Where(s => s.Length > 0).ToList(),
            Right = RightSide.Tabs.Select(LocalPath).Where(s => s.Length > 0).ToList(),
            LeftTab = Math.Max(0, LeftSide.Tabs.IndexOf(LeftSide.Current)),
            RightTab = Math.Max(0, RightSide.Tabs.IndexOf(RightSide.Current)),
            LeftActive = IsLeftActive
        };
        Settings.Workspaces.RemoveAll(w => w.Name.Equals(ws.Name, StringComparison.OrdinalIgnoreCase));
        Settings.Workspaces.Add(ws);
        Settings.Workspaces.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        Settings.Save();
        Active.Notice = $"Workspace \"{ws.Name}\" saved";
    }

    private void DeleteWorkspace()
    {
        var names = Settings.Workspaces.Select(w => w.Name).ToArray();
        var r = Dialogs.PromptEx("Delete workspace", "Workspace to delete:", null, names, 0, null, false, "Delete");
        if (r is null || r.Value.Choice < 0 || r.Value.Choice >= names.Length) return;
        Settings.Workspaces.RemoveAll(w => w.Name == names[r.Value.Choice]);
        Settings.Save();
    }

    private async Task LoadWorkspaceAsync(Workspace ws)
    {
        foreach (var side in new[] { LeftSide, RightSide })
        {
            side.Current = side.Tabs[0];
            while (side.Tabs.Count > 1)
            {
                var t = side.Tabs[^1];
                side.Tabs.RemoveAt(side.Tabs.Count - 1);
                t.Dispose();
            }
        }
        await RestoreTabs(LeftSide, ws.Left, ws.LeftTab, Settings.LeftPath);
        await RestoreTabs(RightSide, ws.Right, ws.RightTab, Settings.RightPath);
        SetActive(ws.LeftActive ? Left : Right);
        Active.Notice = $"Workspace \"{ws.Name}\"";
        FocusRequested?.Invoke();
    }

    // ===================================================================== Clipboard (File Explorer compatible)
    private void ClipboardSetFiles(bool cut)
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        var files = new System.Collections.Specialized.StringCollection();
        files.AddRange(targets.Select(t => t.FullPath).ToArray());
        var data = new DataObject();
        data.SetFileDropList(files);
        // DROPEFFECT_MOVE = 2, DROPEFFECT_COPY | DROPEFFECT_LINK = 5 (what File Explorer uses)
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            p.Notice = $"{Describe(targets)} {(cut ? "cut" : "copied")} - paste with Ctrl+V here or in File Explorer";
        }
        catch (Exception ex) { p.Notice = "⚠ Clipboard: " + ex.Message; }
    }

    private static bool IsCutOnClipboard()
    {
        try
        {
            if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 4)
            {
                var b = new byte[4];
                ms.Position = 0;
                ms.ReadExactly(b);
                int effect = BitConverter.ToInt32(b, 0);
                return (effect & 2) != 0 && (effect & 1) == 0;
            }
        }
        catch { }
        return false;
    }

    private async Task PasteAsync()
    {
        var p = Active;
        if (p.IsVirtualList) { p.Notice = "⚠ Open a folder to paste into"; return; }
        string dest = p.CurrentPath;
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var paths = Clipboard.GetFileDropList().Cast<string>().Where(PathExists).ToList();
                if (paths.Count == 0) return;
                bool move = IsCutOnClipboard();
                if (p.IsLocal && !move && paths.All(x => string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(x)), Path.TrimEndingDirectorySeparator(dest), StringComparison.OrdinalIgnoreCase)))
                {
                    DuplicateHere(p, paths);
                    return;
                }
                await DropAsync(paths, dest, move);
                if (move) Clipboard.Clear();
                return;
            }
            if (!p.IsLocal) { p.Notice = "⚠ Images and text can be pasted into local folders only"; return; }
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss");
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img)
            {
                string file = UniquePath(Path.Combine(dest, $"Pasted image {stamp}.png"));
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                await using (var fs = File.Create(file)) enc.Save(fs);
                await p.NavigateAsync(dest, Path.GetFileName(file), false);
                return;
            }
            if (Clipboard.ContainsText())
            {
                string file = UniquePath(Path.Combine(dest, $"Pasted text {stamp}.txt"));
                await File.WriteAllTextAsync(file, Clipboard.GetText());
                await p.NavigateAsync(dest, Path.GetFileName(file), false);
                return;
            }
            p.Notice = "The clipboard holds nothing that can be pasted as a file";
        }
        catch (Exception ex) { Dialogs.Info("Paste failed", ex.Message); }
    }

    /// <summary>Copies into the same folder as "name (2).ext", like File Explorer</summary>
    private void DuplicateHere(PanelViewModel p, List<string> paths)
    {
        string? last = null;
        foreach (var src in paths)
        {
            try
            {
                if (Directory.Exists(src)) { p.Notice = "⚠ Folders can't be duplicated into the same folder - use F5 with a new name"; continue; }
                last = UniquePath(src);
                File.Copy(src, last);
            }
            catch (Exception ex) { Dialogs.Info("Copy failed", LockInfo.Describe(ex, src)); }
        }
        if (last is not null) _ = p.NavigateAsync(p.CurrentPath, Path.GetFileName(last), false);
    }

    /// <summary>"name.ext" -> "name (2).ext" until the name is free</summary>
    public static string UniquePath(string path)
    {
        if (!PathExists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!PathExists(candidate)) return candidate;
        }
    }

    // ===================================================================== Undo
    /// <summary>Lets tool windows register an undo step</summary>
    public void AddUndo(string description, Func<Task<string?>> run) => PushUndo(description, run);

    private void PushUndo(string description, Func<Task<string?>> run)
    {
        _undo.AddFirst(new UndoAction(description, run));
        while (_undo.Count > 50) _undo.RemoveLast();
    }

    private async Task UndoAsync()
    {
        if (_undo.First is not { } node) { Active.Notice = "Nothing to undo"; return; }
        _undo.RemoveFirst();
        string? err;
        try { err = await node.Value.Run(); }
        catch (Exception ex) { err = ex.Message; }
        RefreshBoth();
        if (err is null) Active.Notice = "Undone: " + node.Value.Description;
        else Dialogs.Info("Undo failed", err);
    }

    private static bool PathExists(string p) => File.Exists(p) || Directory.Exists(p);

    private static Dictionary<string, bool> SnapshotTargets(IEnumerable<string> sources, string dest) =>
        sources.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(s => s, s => PathExists(Path.Combine(dest, Path.GetFileName(s))), StringComparer.OrdinalIgnoreCase);

    /// <summary>Remembers how to revert a local copy (Recycle Bin) or move (move back)</summary>
    private void RecordTransferUndo(Dictionary<string, bool> existedBefore, string dest, bool move, string? removeIfEmpty = null)
    {
        var pairs = existedBefore.Where(kv => !kv.Value)
            .Select(kv => (Src: kv.Key, Dst: Path.Combine(dest, Path.GetFileName(kv.Key))))
            .Where(x => PathExists(x.Dst) && (!move || !PathExists(x.Src)))
            .ToList();
        if (pairs.Count == 0) return;
        if (move) foreach (var (s, d) in pairs) { LabelStore.Move(s, d); Shelf.Move(s, d); }
        string what = pairs.Count == 1 ? $"\"{Path.GetFileName(pairs[0].Dst)}\"" : Format.Items(pairs.Count);

        if (move)
            PushUndo($"move of {what}", async () =>
            {
                foreach (var g in pairs.GroupBy(x => Path.GetDirectoryName(x.Src)!, StringComparer.OrdinalIgnoreCase))
                {
                    var paths = g.Select(x => x.Dst).Where(PathExists).ToList();
                    if (paths.Count == 0) continue;
                    Directory.CreateDirectory(g.Key);
                    var job = new FileJob(JobKind.Move, $"Undo: moving {Format.Items(paths.Count)} back -> {g.Key}");
                    await RunJobAsync(job, _ops.CopyOrMoveAsync(job, paths, g.Key, true, ResolveConflictAsync));
                    foreach (var x in g) if (PathExists(x.Src)) LabelStore.Move(x.Dst, x.Src);
                }
                if (removeIfEmpty is not null && Directory.Exists(removeIfEmpty) && !Directory.EnumerateFileSystemEntries(removeIfEmpty).Any())
                    Directory.Delete(removeIfEmpty);
                return null;
            });
        else
            PushUndo($"copy of {what}", async () =>
            {
                var paths = pairs.Select(x => x.Dst).Where(PathExists).ToList();
                if (paths.Count == 0) return null;
                var job = new FileJob(JobKind.Delete, $"Undo: copies of {what} to Recycle Bin");
                await RunJobAsync(job, _ops.DeleteAsync(job, paths, permanent: false));
                return null;
            });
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
    private sealed record PackFormat(string Label, string Ext, ArchiveFormat Fmt, string? SevenZ, bool Pw);

    private async Task PackAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var targets = p.GetTargets();
        if (targets.Count == 0) return;
        string destDir = Inactive.IsLocal ? Inactive.CurrentPath : p.CurrentPath;
        string baseName = targets.Count == 1 ? Path.GetFileNameWithoutExtension(targets[0].Name) : new DirectoryInfo(p.CurrentPath).Name;
        if (string.IsNullOrEmpty(baseName)) baseName = "archive";
        string needs7z = SevenZip.Available ? "" : " - needs 7-Zip";
        var formats = new PackFormat[]
        {
            new("ZIP", ".zip", ArchiveFormat.Zip, null, false),
            new("7Z - best compression" + needs7z, ".7z", ArchiveFormat.Zip, "7z", false),
            new("7Z with password (names hidden too)" + needs7z, ".7z", ArchiveFormat.Zip, "7z", true),
            new("ZIP with password (AES-256)" + needs7z, ".zip", ArchiveFormat.Zip, "zip", true),
            new("TAR", ".tar", ArchiveFormat.Tar, null, false),
            new("TAR.GZ", ".tar.gz", ArchiveFormat.TarGz, null, false),
            new("TAR.BZ2", ".tar.bz2", ArchiveFormat.TarBz2, null, false),
            new("PBO (Arma 3 / DayZ) - prefix from $PBOPREFIX$", ".pbo", ArchiveFormat.Pbo, null, false)
        };
        if (!ArmaEnabled) formats = formats.Where(f => f.Fmt != ArchiveFormat.Pbo).ToArray(); // PBO is last: other indexes stay
        int last = Math.Clamp(Settings.LastPackFormat, 0, formats.Length - 1);
        var r = Dialogs.PromptEx("Pack", $"Pack {Describe(targets)} to:", Path.Combine(destDir, baseName + formats[last].Ext),
            formats.Select(f => f.Label).ToArray(), last, "Maximum compression (slower)", false, "Pack");
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;
        var f = formats[Math.Clamp(r.Value.Choice, 0, formats.Length - 1)];
        Settings.LastPackFormat = r.Value.Choice;
        if (f.SevenZ is not null && !SevenZip.Available)
        {
            Dialogs.Info("7-Zip is not installed", "This format needs the free 7-Zip (7-zip.org). After installing it, Nova Commander finds it automatically - or set its path in Settings.");
            return;
        }
        string? password = null;
        if (f.Pw)
        {
            password = Dialogs.Prompt("Password", "Password for the archive (keep it safe - it can't be recovered):", "", "Pack");
            if (string.IsNullOrEmpty(password)) return;
        }

        string target = r.Value.Text.Trim().Trim('"');
        foreach (var e in new[] { ".tar.gz", ".tar.bz2", ".zip", ".7z", ".tar", ".tgz", ".pbo" })
            if (target.EndsWith(e, StringComparison.OrdinalIgnoreCase)) { target = target[..^e.Length]; break; }
        target = Path.GetFullPath(Path.Combine(p.CurrentPath, target + f.Ext));
        if (File.Exists(target) && Dialogs.Ask("Archive already exists", $"{target}\nOverwrite?", 1, 1, "Overwrite", "Cancel") != 0) return;
        if (File.Exists(target)) File.Delete(target);

        var sources = targets.Select(t => t.FullPath).ToList();
        var job = new FileJob(JobKind.Copy, $"Packing {Describe(targets)} -> {Path.GetFileName(target)}");
        if (f.SevenZ is { } type)
            await RunJobAsync(job, _ops.RunExternalAsync(job, ct => SevenZip.PackAsync(job, sources, target, type, r.Value.Check, password, ct)));
        else
        {
            var level = r.Value.Check ? CompressionLevel.SmallestSize : CompressionLevel.Optimal;
            await RunJobAsync(job, _ops.PackAsync(job, sources, target, f.Fmt, level));
        }
        p.MarkAll(false);
        RefreshBoth();
    }

    private async Task UnpackAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var archives = p.GetTargets().Where(t => !t.IsDirectory && ArchiveVfs.IsSupported(t.FullPath)).ToList();
        if (archives.Count == 0) { p.Notice = $"Select an archive ({ArchiveVfs.SupportedText})"; return; }
        var r = Dialogs.PromptEx("Extract", $"Extract {Describe(archives)} to:", Inactive.IsLocal ? Inactive.CurrentPath : p.CurrentPath,
            null, 0, "Extract each archive into its own folder", archives.Count > 1, "Extract");
        if (r is null || string.IsNullOrWhiteSpace(r.Value.Text)) return;
        var dest = Path.GetFullPath(Path.Combine(p.CurrentPath, r.Value.Text.Trim().Trim('"')));
        Directory.CreateDirectory(dest);
        // ask for passwords up front, so the extraction runs without interruptions
        var passwords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in archives.Where(a => ArchiveVfs.IsSharpArchive(a.FullPath)))
        {
            if (!await Task.Run(() => ArchiveVfs.NeedsPassword(a.FullPath))) continue;
            var pw = Dialogs.Prompt("Password required", $"\"{a.Name}\" is encrypted. Password:", "", "Extract");
            if (pw is null) return;
            passwords[a.FullPath] = pw;
        }
        var job = new FileJob(JobKind.Copy, $"Extracting {Describe(archives)}");
        await RunJobAsync(job, _ops.ExtractAsync(job, archives.Select(a => a.FullPath).ToList(), dest, r.Value.Check, ResolveConflictAsync, passwords));
        RefreshBoth();
    }

    /// <summary>Binarized (raP) configs to text, next to the source: config.bin -> config.cpp, x.rvmat -> x_debin.rvmat</summary>
    private async Task DebinarizeAsync()
    {
        var p = Active;
        if (!RequireLocal(p)) return;
        var files = p.GetTargets().Where(t => !t.IsDirectory).ToList();
        if (files.Count == 0) return;
        var (ok, errors) = await Task.Run(() =>
        {
            int count = 0;
            var errs = new List<string>();
            foreach (var f in files)
            {
                try
                {
                    if (new FileInfo(f.FullPath).Length > RapConfig.MaxSize) { errs.Add($"{f.Name}: too large"); continue; }
                    var data = File.ReadAllBytes(f.FullPath);
                    if (!RapConfig.IsRapified(data)) { errs.Add($"{f.Name}: not a binarized config"); continue; }
                    var text = RapConfig.ToText(data);
                    string ext = Path.GetExtension(f.Name), stem = Path.GetFileNameWithoutExtension(f.Name);
                    string name = ext.Equals(".bin", StringComparison.OrdinalIgnoreCase) ? stem + ".cpp" : stem + "_debin" + ext;
                    string target = Path.Combine(Path.GetDirectoryName(f.FullPath)!, name);
                    if (File.Exists(target)) { errs.Add($"{name}: already exists - skipped"); continue; }
                    File.WriteAllText(target, text, new System.Text.UTF8Encoding(false));
                    count++;
                }
                catch (Exception ex) { errs.Add($"{f.Name}: {ex.Message}"); }
            }
            return (count, errs);
        });
        p.Notice = $"Debinarized {ok} of {files.Count} file(s)";
        if (errors.Count > 0) Dialogs.Info("Debinarize", string.Join("\n", errors.Take(20)) + (errors.Count > 20 ? $"\n... and {errors.Count - 20} more" : ""));
        RefreshBoth();
    }

    // ===================================================================== Arma 3 Tools
    private bool RequireArmaTools()
    {
        if (ArmaTools.Available) return true;
        Dialogs.Info("Arma 3 Tools not found", ArmaTools.NotFound);
        return false;
    }

    /// <summary>Runs an Arma tool for each (source, target) pair as a background job; asks once about existing targets</summary>
    private async Task ArmaBatchAsync(string title, List<(string Src, string Dst)> work, bool confirmOverwrite,
        Func<string, string, CancellationToken, Task> run)
    {
        if (work.Count == 0) return;
        int existing = work.Count(w => File.Exists(w.Dst));
        if (confirmOverwrite && existing > 0)
        {
            int c = Dialogs.Ask(title, $"{existing} of {work.Count} target file(s) already exist.", 0, 2, "Overwrite", "Skip existing", "Cancel");
            if (c is 2 or < 0) return;
            if (c == 1) work = work.Where(w => !File.Exists(w.Dst)).ToList();
            if (work.Count == 0) return;
        }
        var job = new FileJob(JobKind.Copy, title);
        job.TotalFiles = work.Count;
        await RunJobAsync(job, _ops.RunExternalAsync(job, async ct =>
        {
            foreach (var (src, dst) in work)
            {
                ct.ThrowIfCancellationRequested();
                job.Phase = $"{title}: {Path.GetFileName(src)}";
                try { await run(src, dst, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { job.AddError($"{Path.GetFileName(src)}: {ex.Message}"); }
                Interlocked.Increment(ref job.FilesDone);
            }
        }));
        RefreshBoth();
    }

    private List<FileItem> SelectedFilesWithExt(PanelViewModel p, params string[] exts) =>
        p.GetTargets().Where(t => !t.IsDirectory && exts.Contains(Path.GetExtension(t.Name), StringComparer.OrdinalIgnoreCase)).ToList();

    /// <summary>config.cpp -> config.bin; x.rvmat / x.sqm -> x_bin.rvmat / x_bin.sqm</summary>
    private async Task ArmaBinarizeAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || !RequireArmaTools()) return;
        var files = SelectedFilesWithExt(p, ".cpp", ".hpp", ".rvmat", ".sqm", ".bisurf");
        if (files.Count == 0) { p.Notice = "Select config.cpp / .rvmat / .sqm files"; return; }
        var work = files.Select(f =>
        {
            string ext = Path.GetExtension(f.Name), stem = Path.GetFileNameWithoutExtension(f.Name), dir = Path.GetDirectoryName(f.FullPath)!;
            bool cpp = ext.Equals(".cpp", StringComparison.OrdinalIgnoreCase) || ext.Equals(".hpp", StringComparison.OrdinalIgnoreCase);
            return (f.FullPath, Path.Combine(dir, cpp ? stem + ".bin" : stem + "_bin" + ext));
        }).ToList();
        await ArmaBatchAsync("Binarizing with CfgConvert", work, true, ArmaTools.BinarizeConfigAsync);
    }

    /// <summary>PAA -> PNG, PNG / TGA -> PAA, next to the source</summary>
    private async Task ArmaConvertImagesAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || !RequireArmaTools()) return;
        var files = SelectedFilesWithExt(p, ".paa", ".pac", ".png", ".tga");
        if (files.Count == 0) { p.Notice = "Select .paa, .png or .tga textures"; return; }
        var work = files.Select(f =>
        {
            bool fromPaa = f.Name.EndsWith(".paa", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".pac", StringComparison.OrdinalIgnoreCase);
            return (f.FullPath, Path.ChangeExtension(f.FullPath, fromPaa ? ".png" : ".paa"));
        }).ToList();
        await ArmaBatchAsync("Converting with ImageToPAA", work, true, ArmaTools.ConvertImageAsync);
    }

    private async Task ArmaSignAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || !RequireArmaTools()) return;
        var pbos = SelectedFilesWithExt(p, ".pbo");
        if (pbos.Count == 0) { p.Notice = "Select the PBOs to sign"; return; }
        var key = Dialogs.Prompt("Sign PBOs", $"Sign {Describe(pbos)} with the private key (.biprivatekey):", Settings.ArmaPrivateKey, "Sign");
        if (string.IsNullOrWhiteSpace(key)) return;
        key = Path.GetFullPath(Path.Combine(p.CurrentPath, key.Trim().Trim('"')));
        if (!key.EndsWith(".biprivatekey", StringComparison.OrdinalIgnoreCase) || !File.Exists(key))
        {
            Dialogs.Info("Sign PBOs", "Select an existing .biprivatekey file (create one with \"Create signing key pair\").");
            return;
        }
        Settings.ArmaPrivateKey = key;
        await ArmaBatchAsync("Signing PBOs", pbos.Select(f => (f.FullPath, f.FullPath)).ToList(), false,
            (pbo, _, ct) => ArmaTools.SignAsync(pbo, key, ct));
    }

    private async Task ArmaCreateKeyAsync()
    {
        var p = Active;
        if (!RequireLocal(p) || !RequireArmaTools()) return;
        var name = Dialogs.Prompt("Create signing key pair",
            "Authority name (e.g. your tag; letters, digits, _ and -).\nThe .biprivatekey stays private, the .bikey goes to the server's Keys folder:", "", "Create");
        if (name is null) return;
        name = name.Trim();
        if (!ArmaTools.IsValidAuthority(name)) { Dialogs.Info("Create signing key pair", "Use only letters, digits, _ and - (max 64)."); return; }
        string folder = p.CurrentPath;
        if (File.Exists(Path.Combine(folder, name + ".biprivatekey")) || File.Exists(Path.Combine(folder, name + ".bikey")))
        {
            Dialogs.Info("Create signing key pair", $"Keys named \"{name}\" already exist here - an existing key is never overwritten.");
            return;
        }
        try
        {
            await ArmaTools.CreateKeyAsync(name, folder, CancellationToken.None);
            Settings.ArmaPrivateKey = Path.Combine(folder, name + ".biprivatekey");
            p.Notice = $"Created {name}.biprivatekey and {name}.bikey - keep the private key safe, never upload it";
        }
        catch (Exception ex) { Dialogs.Info("Create signing key pair", ex.Message); }
        RefreshBoth();
    }

    public static long? ParseSize(string s) => Format.ParseSize(s);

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
        if (p.IsGit) { await GitSimpleAsync("Pulled", GitService.PullAsync); return; }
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
        if (p.IsGit) { _ = GitCommitAsync(); return; }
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
        if (p.IsGit) { await GitDiffAsync(); return; }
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
            if (manual) Dialogs.Info("Updates", "The update service could not be started. Updates are published at " + Settings.DefaultUpdateFeed + "/releases");
            return;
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
            if (manual && v is null) Dialogs.Info("Updates", $"You have the latest {Updates.Channel} version ({Updates.CurrentVersion}).");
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
        string question = Updates.PendingIsDowngrade
            ? $"The {Updates.Channel} channel has version {UpdateVersion}, which is older than yours ({Updates.CurrentVersion}).\nSwitch to it?"
            : $"Version {UpdateVersion} is available (you have {Updates.CurrentVersion}).\nDownload and install it?";
        if (Dialogs.Ask(Updates.PendingIsDowngrade ? "Switch update channel" : "New version available", question, 0, 1,
                Updates.PendingIsDowngrade ? "Switch" : "Update", "Later") != 0) return;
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
            (Updates.IsConfigured ? $"\nSource: {Updates.Feed}  •  channel: {Updates.Channel}" : "") +
            $"\nSVN client: {SvnService.Exe ?? "not found"}" +
            $"\n.NET {Environment.Version}  •  {Environment.ProcessorCount} cores  •  parallel operations: {_ops.Parallelism}");
    }
}
