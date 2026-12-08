using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Native;
using NovaCommander.Services;
using NovaCommander.Services.Vfs;
using NovaCommander.ViewModels;
using NovaCommander.Views.Help;

namespace NovaCommander.Views;

public partial class MainWindow : Window, IDialogService
{
    private readonly MainViewModel _vm;
    private int _historyIndex = -1;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _vm.Dialogs = this;
        DataContext = vm;

        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += (_, _) => UpdateMaximizedState();
        Closing += (_, _) => _vm.SaveSettings(this);
        Loaded += async (_, _) =>
        {
            await _vm.InitializeAsync();
            ActiveView.FocusList();
        };
        SourceInitialized += OnSourceInitialized;
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ShowWhatsNew));
        ThemeManager.ThemeChanged += () => Win32.ApplyWindowStyle(new WindowInteropHelper(this).Handle, ThemeManager.IsDark);
        _vm.FocusRequested += () => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ActiveView.FocusList());
        _vm.QuickViewChanged += OnQuickViewChanged;
        _vm.SearchFocusRequested += () => ActiveView.FocusSearch();

        // progress on the taskbar button
        TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.TaskbarState)) TaskbarItemInfo.ProgressState = _vm.TaskbarState;
            else if (e.PropertyName == nameof(MainViewModel.TaskbarProgress)) TaskbarItemInfo.ProgressValue = _vm.TaskbarProgress;
        };
        // notification when a long operation finishes while the window is in the background
        _vm.NotifyRequested += (title, text, warning) =>
        {
            if (IsActive && WindowState != WindowState.Minimized) return;
            TrayNotifier.Show(new WindowInteropHelper(this).Handle, title, text, warning);
        };
        Closed += (_, _) => TrayNotifier.Remove();
        Closed += (_, _) => HelpWindow.CloseIfOpen();
        HelpWindow.RegisterF1();
        _vm.CommandLineFocusRequested += () =>
        {
            CommandBox.Focus();
            CommandBox.CaretIndex = CommandBox.Text.Length;
        };
    }

    /// <summary>Theme keys for the "What's new" window (same look as ModernDialog)</summary>
    private static readonly WhatsNewTheme WhatsNewLook = new(
        Background: "PanelSolid", Surface: "InputBackground", Border: "PanelBorder",
        Text: "TextPrimary", Muted: "TextSecondary", Link: "AccentBrush",
        PrimaryButtonStyle: "AccentButton", FontFamilyKey: "UiFont", AccentStrip: "AccentGradientH", CustomChrome: true);

    /// <summary>First start after an update: the automatically generated release notes of the new version</summary>
    private void ShowWhatsNew()
    {
        if (ReleaseNotes.TakeForStartup() is not { } info) return;
        Log.Info("Update", $"showing release notes {info.PreviousVersion ?? "?"} -> {info.Version}");
        WhatsNewWindow.ShowFor(this, "Nova Commander", info, WhatsNewLook, _vm.Updates.Feed);
    }

    /// <summary>Help -> What's new: the release notes of the running version, any time</summary>
    public void ShowReleaseNotes()
    {
        if (ReleaseNotes.ForCurrentVersion() is { } info)
        {
            WhatsNewWindow.ShowFor(this, "Nova Commander", info, WhatsNewLook, _vm.Updates.Feed);
            return;
        }
        string feed = _vm.Updates.Feed.TrimEnd('/');
        bool github = feed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase);
        if (Ask("What's new", $"Version {_vm.Updates.CurrentVersion}\n\nRelease notes are part of the installed version (Setup). " +
                "This copy has none - e.g. it runs from Visual Studio." + (github ? "\n\nOpen the releases on GitHub?" : ""),
                0, github ? 1 : 0, github ? new[] { "Open GitHub", "Close" } : new[] { "Close" }) == 0 && github)
            WhatsNewWindow.OpenUrl(feed + "/releases");
    }

    /// <summary>F1 / Help -> User guide: the help topic for what is on screen, or the given "topic#heading"</summary>
    public void ShowHelp(string? target = null) => HelpWindow.Open(this, target ?? CurrentHelpTopic());

    /// <summary>The help topic that fits the focused control and the active panel</summary>
    private string CurrentHelpTopic()
    {
        var p = _vm.Active;
        if (Keyboard.FocusedElement == CommandBox) return "command-line";
        if (Keyboard.FocusedElement is TextBox { Name: "SearchBox" } || p.IsSearchMode) return "search#search-in-the-panel";
        if (Keyboard.FocusedElement is TextBox { Name: "PathBox" }) return "panels#path-box-and-tab-completion";
        if (Keyboard.FocusedElement is TextBox { Name: "FilterBox" }) return "panels#quick-filter-and-jump-to-a-file";
        if (p.Vfs is ArchiveVfs) return "archives";
        if (p.Vfs is RemoteVfsBase) return "network";
        if (p.IsGit) return "git";
        if (p.IsSvn) return "svn";
        return "welcome";
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.ApplyWindowStyle(hwnd, ThemeManager.IsDark);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        UpdateMaximizedState();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_DEVICECHANGE && (wParam == 0x8000 || wParam == 0x8004)) _vm.RefreshDrives();
        if (ShellContextMenu.HandleMessage(msg, wParam, lParam, out var result)) { handled = true; return result; }
        if (TrayNotifier.IsClickMessage(msg, lParam))
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            TrayNotifier.Remove();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void UpdateMaximizedState()
    {
        RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private FilePanel ActiveView => _vm.IsLeftActive ? LeftPanel : RightPanel;

    // ===================================================================== Keyboard
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control;
        bool shift = mods == ModifierKeys.Shift;
        bool alt = mods == ModifierKeys.Alt;
        bool none = mods == ModifierKeys.None;
        bool ctrlShift = mods == (ModifierKeys.Control | ModifierKeys.Shift);
        bool ctrlAlt = mods == (ModifierKeys.Control | ModifierKeys.Alt);
        bool altShift = mods == (ModifierKeys.Alt | ModifierKeys.Shift);
        bool inText = Keyboard.FocusedElement is TextBox or PasswordBox;
        var p = _vm.Active;

        void Run(Action a) { a(); e.Handled = true; }
        void Cmd(ICommand c) { c.Execute(null); e.Handled = true; }

        // --- custom shortcuts and tools come first ---
        if (KeyGestureText.From(key, mods) is { } gesture && _vm.TryRunGesture(gesture, inText)) { e.Handled = true; return; }

        // --- works everywhere (including text fields) ---
        switch (key)
        {
            case Key.Tab when ctrl: Cmd(_vm.NextTabCommand); return;
            case Key.Tab when ctrlShift: Cmd(_vm.PrevTabCommand); return;
            case Key.Tab when (none || shift) && Keyboard.FocusedElement == CommandBox:
                Run(() => CompleteCommand(back: shift));
                return;
            case Key.Tab when (none || shift) && Keyboard.FocusedElement is TextBox { Name: "PathBox" }:
                Run(() => ActiveView.CompletePath(back: shift));
                return;
            case Key.Tab when none || shift:
                Run(() => { _vm.SetActive(_vm.Inactive); ActiveView.FocusList(); });
                return;
            case Key.F1 when none: Run(() => ShowHelp()); return;
            case Key.T when ctrl: Cmd(_vm.NewTabCommand); return;
            case Key.W when ctrl: Cmd(_vm.CloseTabCommand); return;
            case Key.F2 when none: Cmd(_vm.RenameCommand); return;
            case Key.F2 when shift: Cmd(_vm.CompareDirsCommand); return;
            case Key.F3 when none: Cmd(_vm.ViewCommand); return;
            case Key.F4 when none: Cmd(_vm.EditCommand); return;
            case Key.F5 when none: Cmd(_vm.CopyCommand); return;
            case Key.F5 when alt: Cmd(_vm.PackCommand); return;
            case Key.F5 when ctrlShift: Cmd(_vm.LinkCommand); return;
            case Key.F6 when none: Cmd(_vm.MoveCommand); return;
            case Key.F6 when shift: Cmd(_vm.RenameCommand); return;
            case Key.F7 when none: Cmd(_vm.MkDirCommand); return;
            case Key.F7 when alt: Cmd(_vm.SearchCommand); return;
            case Key.F8 when none: Cmd(_vm.DeleteCommand); return;
            case Key.F8 when shift: Cmd(_vm.DeletePermanentCommand); return;
            case Key.F9 when none: Cmd(_vm.MenuCommand); return;
            case Key.F9 when alt: Cmd(_vm.UnpackCommand); return;
            case Key.R when ctrl: Cmd(_vm.RefreshCommand); return;
            case Key.T when alt: Cmd(_vm.ToggleThemeCommand); return;
            case Key.H when ctrl: Cmd(_vm.ToggleHiddenCommand); return;
            case Key.U when ctrl: Cmd(_vm.SwapCommand); return;
            case Key.F when ctrl: Run(ActiveView.FocusFilter); return;
            case Key.L when ctrl: Run(ActiveView.FocusPath); return;
            case Key.D when alt: Run(ActiveView.FocusPath); return;
            case Key.Oem3 when ctrl: Cmd(_vm.TerminalCommand); return;
            case Key.Left when alt: Run(p.GoBack); return;
            case Key.Right when alt: Run(p.GoForward); return;
            case Key.Up when alt: Run(p.GoUp); return;
            case Key.Down when alt: Cmd(_vm.HistoryCommand); return;
            case Key.N when ctrl: Cmd(_vm.ConnectCommand); return;
            case Key.F when ctrlShift: Cmd(_vm.DisconnectCommand); return;
            case Key.P when ctrlShift: Cmd(_vm.PaletteCommand); return;
            case Key.S when ctrlShift: Cmd(_vm.SyncCommand); return;
            case Key.D when ctrlShift: Cmd(_vm.DiffCommand); return;
            case Key.H when ctrlShift: Cmd(_vm.ChecksumCreateCommand); return;
            case Key.V when ctrlShift: Cmd(_vm.ChecksumVerifyCommand); return;
            case Key.M when ctrl: Cmd(_vm.MultiRenameCommand); return;
            case Key.B when ctrl: Cmd(_vm.BranchViewCommand); return;
            case Key.D when ctrl: Cmd(_vm.HotlistCommand); return;
            case Key.A when alt: Cmd(_vm.AttributesCommand); return;
            case Key.OemPlus when ctrl: Cmd(_vm.EqualizePanelsCommand); return;
            case Key.U when ctrlShift: Cmd(_vm.SvnUpdateCommand); return;
            case Key.K when ctrlShift: Cmd(_vm.SvnCommitCommand); return;
            case Key.L when ctrlShift: Cmd(_vm.SvnLogCommand); return;
            case Key.G when ctrl: Cmd(_vm.GoToFolderCommand); return;
            case Key.Q when ctrl: Cmd(_vm.QuickViewPaneCommand); return;
            case Key.OemComma when ctrl: Cmd(_vm.SettingsCommand); return;
            case Key.X when alt: Cmd(_vm.CustomToolsCommand); return;
            case Key.T when ctrlShift: Cmd(_vm.ThumbnailViewCommand); return;
            case Key.E when ctrl: Cmd(_vm.PanelSearchCommand); return;
            case Key.E when ctrlShift: Cmd(_vm.InstantSearchCommand); return;
            case Key.P when ctrlAlt: Cmd(_vm.PauseAllCommand); return;
        }

        if (inText) return;

        switch (key)
        {
            case Key.Enter when alt: Cmd(_vm.PropertiesCommand); break;
            case Key.Enter when altShift: Cmd(_vm.CalcAllSizesCommand); break;
            case Key.F7 when shift: Cmd(_vm.MoveToNewFolderCommand); break;
            case Key.L when ctrlAlt: Cmd(_vm.LockersCommand); break;
            case Key.Z when ctrl: Cmd(_vm.UndoCommand); break;
            case >= Key.D1 and <= Key.D7 when ctrl: Run(() => _vm.SetLabelCommand.Execute(LabelStore.Colors[key - Key.D1])); break;
            case Key.D0 when ctrl: Run(() => _vm.SetLabelCommand.Execute(null)); break;
            case Key.D0 when ctrlShift: Cmd(_vm.LabeledFilesCommand); break;
            case Key.R when ctrlAlt: Cmd(_vm.ReplaceInFilesCommand); break;
            case Key.F10 when shift: Cmd(_vm.ShellMenuCommand); break;
            case Key.C when ctrl: Cmd(_vm.ClipboardCopyCommand); break;
            case Key.X when ctrl: Cmd(_vm.ClipboardCutCommand); break;
            case Key.V when ctrl: Cmd(_vm.PasteCommand); break;
            case Key.U when ctrlAlt: Cmd(_vm.DiskUsageCommand); break;
            case Key.R when ctrlShift: Cmd(_vm.RecentChangesCommand); break;
            case Key.W when alt: Cmd(_vm.WorkspacesCommand); break;
            case Key.B when ctrlShift: Cmd(_vm.LargestFilesCommand); break;
            case Key.Enter when ctrl: Run(() => { if (p.SelectedItem is { IsParent: false } i) _vm.FocusCommandLine(i.Name); }); break;
            case Key.Enter when ctrlShift: Run(() => { if (p.SelectedItem is { IsParent: false } i) _vm.FocusCommandLine(i.FullPath); }); break;
            case Key.Enter when none: Run(() => p.Open(p.SelectedItem)); break;
            case Key.Back when none:
            case Key.PageUp when ctrl:
                Run(p.GoUp); break;
            case Key.PageDown when ctrl:
                Run(() =>
                {
                    if (p.SelectedItem is { IsDirectory: false }) _vm.OpenAsArchiveCommand.Execute(null);
                    else p.Open(p.SelectedItem);
                });
                break;
            case Key.Insert when none:
                Run(() => { p.ToggleMark(p.SelectedItem); ActiveView.MoveCursor(1); }); break;
            case Key.Space when none:
                Run(() =>
                {
                    var it = p.SelectedItem;
                    if (it is null) return;
                    p.ToggleMark(it);
                    if (it.IsDirectory && it.IsMarked) p.CalculateSizes(new[] { it });
                    ActiveView.MoveCursor(1);
                });
                break;
            case Key.A when ctrl: Cmd(_vm.MarkAllCommand); break;
            case Key.A when ctrlShift: Cmd(_vm.UnmarkAllCommand); break;
            case Key.Add when none: Cmd(_vm.SelectMaskCommand); break;
            case Key.Add when alt: Cmd(_vm.SelectSameExtCommand); break;
            case Key.Subtract when none: Cmd(_vm.UnselectMaskCommand); break;
            case Key.Multiply when none: Cmd(_vm.InvertMarksCommand); break;
            case Key.Delete when none: Cmd(_vm.DeleteCommand); break;
            case Key.Delete when shift: Cmd(_vm.DeletePermanentCommand); break;
            case Key.Delete when alt: Cmd(_vm.WipeCommand); break;
            case Key.C when ctrlShift: Cmd(_vm.CopyPathCommand); break;
            case Key.C when ctrlAlt: Cmd(_vm.CopyNamesCommand); break;
            case Key.D when ctrlAlt: Cmd(_vm.SvnDiffCommand); break;
            case Key.S when alt: Cmd(_vm.AddToShelfCommand); break;
            case Key.S when altShift: Cmd(_vm.ShowShelfCommand); break;
            case Key.F when ctrlAlt: Cmd(_vm.SmartFoldersCommand); break;
            case Key.T when ctrlAlt: Cmd(_vm.TidyCommand); break;
            case Key.G when ctrlAlt: Cmd(_vm.GitChangesCommand); break;
            case Key.Escape when none:
                Run(() =>
                {
                    if (p.Filter.Length > 0) p.Filter = "";
                    else if (p.IsSearchMode) p.EndSearch();
                    else p.MarkAll(false);
                });
                break;
            case Key.Left when ctrl: Run(() => OpenInPanel(_vm.Left)); break;
            case Key.Right when ctrl: Run(() => OpenInPanel(_vm.Right)); break;
        }
    }

    private void OpenInPanel(PanelViewModel target)
    {
        var p = _vm.Active;
        var it = p.SelectedItem;
        string path = it is { IsDirectory: true, IsParent: false } ? it.FullPath : p.CurrentPath;
        _ = target.NavigateAsync(path);
    }

    // ===================================================================== Command line
    // ===================================================================== Tab completion in the command line
    private List<string>? _completions;
    private int _completionIndex;
    private string _completionHead = "";

    private void CompleteCommand(bool back)
    {
        if (_completions is null)
        {
            var (head, last) = PathCompletion.SplitLast(CommandBox.Text);
            _completionHead = head;
            _completions = PathCompletion.Complete(last, _vm.Active.IsVirtualList ? "" : _vm.Active.CurrentPath, foldersOnly: false);
            _completionIndex = back ? _completions.Count : -1;
        }
        if (_completions.Count == 0) return;
        _completionIndex = (_completionIndex + (back ? -1 : 1) + _completions.Count) % _completions.Count;
        _suppressCompletionReset = true;
        _vm.CommandText = _completionHead + PathCompletion.Quote(_completions[_completionIndex]);
        CommandBox.CaretIndex = CommandBox.Text.Length;
        _suppressCompletionReset = false;
    }

    private bool _suppressCompletionReset;

    private void OnCommandKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab && !_suppressCompletionReset) _completions = null;
        var hist = _vm.Settings.CommandHistory;
        switch (e.Key)
        {
            case Key.Enter:
                _vm.RunCommandLineCommand.Execute(Keyboard.Modifiers == ModifierKeys.Shift);
                _historyIndex = -1;
                e.Handled = true;
                break;
            case Key.Escape:
                _vm.CommandText = "";
                ActiveView.FocusList();
                e.Handled = true;
                break;
            case Key.Up when hist.Count > 0:
                _historyIndex = Math.Min(hist.Count - 1, _historyIndex + 1);
                _vm.CommandText = hist[_historyIndex];
                CommandBox.CaretIndex = CommandBox.Text.Length;
                e.Handled = true;
                break;
            case Key.Down when hist.Count > 0:
                _historyIndex = Math.Max(-1, _historyIndex - 1);
                _vm.CommandText = _historyIndex < 0 ? "" : hist[_historyIndex];
                CommandBox.CaretIndex = CommandBox.Text.Length;
                e.Handled = true;
                break;
        }
    }

    // ===================================================================== IDialogService
    public string? Prompt(string title, string message, string initial, string okText, int selectLength = -1)
    {
        var (idx, text) = ModernDialog.ShowCore(this, title, message, initial, 0, 1, new[] { okText, "Cancel" }, selectLength);
        RestoreFocus();
        return idx == 0 ? text : null;
    }

    public int Ask(string title, string message, int defaultIndex, int cancelIndex, params string[] buttons)
    {
        var (idx, _) = ModernDialog.ShowCore(this, title, message, null, defaultIndex, cancelIndex, buttons, -1);
        RestoreFocus();
        return idx;
    }

    public void Info(string title, string message)
    {
        ModernDialog.ShowCore(this, title, message, null, 0, 0, new[] { "OK" }, -1);
        RestoreFocus();
    }

    public (string Text, int Choice, bool Check)? PromptEx(string title, string message, string? initial, string[]? choices, int choice,
        string? checkText, bool check, string okText)
    {
        var r = ModernDialog.ShowFull(this, title, message, initial, choices, choice, checkText, check, 0, 1, new[] { okText, "Cancel" }, -1);
        RestoreFocus();
        return r.Index == 0 ? (r.Text ?? "", r.Choice, r.Check) : null;
    }

    public Task<bool>? EditFile(string path)
    {
        if (!EditorWindow.CanEdit(path)) return null;
        var tcs = new TaskCompletionSource<bool>();
        // not owned: the editor can go behind the main window like any app window
        var w = new EditorWindow(path) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        w.Closed += (_, _) => tcs.TrySetResult(w.Saved);
        w.Show();
        return tcs.Task;
    }

    public void QuickView(string path)
    {
        var w = new QuickViewWindow(path) { Owner = this };
        w.Closed += (_, _) => RestoreFocus();
        w.Show();
    }

    private void ShowTool(Window w, bool modal = false)
    {
        w.Owner = this;
        w.Closed += (_, _) => RestoreFocus();
        if (modal) w.ShowDialog(); else w.Show();
    }

    public void ShowChecksums(IReadOnlyList<(string Path, string Relative)> files, string baseDir, string suggestedName)
        => ShowTool(new ChecksumWindow(_vm.Settings, _vm.Operations.Parallelism, files, baseDir, suggestedName));

    public void ShowVerify(string checksumFile) => ShowTool(new ChecksumWindow(_vm.Settings, _vm.Operations.Parallelism, checksumFile));
    public void ShowSearch(string root) => ShowTool(new SearchWindow(_vm, root));
    public void ShowInstantSearch(string here) => ShowTool(new IndexSearchWindow(_vm, here));
    public void ShowDiskUsage(string path) => ShowTool(new DiskUsageWindow(_vm, path));
    public void ShowReplaceInFiles(IReadOnlyList<string> paths) => ShowTool(new ReplaceWindow(_vm, paths));

    public bool ShowSettings(string? section = null)
    {
        var w = new SettingsWindow(_vm, section) { Owner = this };
        w.ShowDialog();
        RestoreFocus();
        return w.Saved;
    }

    public void ShowShellMenu(IReadOnlyList<string> paths)
    {
        // at the mouse if it is over the window, otherwise in the middle of the active panel
        var view = ActiveView;
        Point pt = Mouse.GetPosition(this) is var m && m.X >= 0 && m.Y >= 0 && m.X < ActualWidth && m.Y < ActualHeight
            ? PointToScreen(m)
            : view.PointToScreen(new Point(view.ActualWidth / 3, view.ActualHeight / 3));
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!ShellContextMenu.Show(hwnd, paths, (int)pt.X, (int)pt.Y)) _vm.Active.Notice = "⚠ The Windows menu is not available for these items";
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _ = _vm.Active.RefreshAsync(); RestoreFocus(); });
    }

    private void OnQuickViewChanged()
    {
        bool on = _vm.QuickViewPane;
        bool left = on && !_vm.IsLeftActive, right = on && _vm.IsLeftActive;
        LeftPreviewHost.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        RightPreviewHost.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
        if (!left) LeftPreview.Clear();
        if (!right) RightPreview.Clear();
        var target = left ? LeftPreview : right ? RightPreview : null;
        var path = _vm.PreviewPath;
        if (target is not null && !string.Equals(target.CurrentPath, path, StringComparison.OrdinalIgnoreCase)) _ = target.ShowAsync(path);
    }
    public void ShowMultiRename(IReadOnlyList<FileItem> items, PanelViewModel panel) => ShowTool(new MultiRenameWindow(items, panel), modal: true);
    public void ShowSync(string left, string right) => ShowTool(new SyncWindow(_vm, left, right));
    public void ShowDiff(string left, string right) => ShowTool(new DiffWindow(left, right));
    public void ShowAttributes(IReadOnlyList<FileItem> items, PanelViewModel panel) => ShowTool(new AttributesWindow(items, panel), modal: true);

    public ServerProfile? ShowConnections()
    {
        var w = new ConnectionsWindow(_vm.Settings) { Owner = this };
        bool ok = w.ShowDialog() == true;
        RestoreFocus();
        return ok ? w.Result : null;
    }

    public void ShowMenu(IReadOnlyList<MenuEntry> entries)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = ActiveView,
            Placement = PlacementMode.Relative,
            HorizontalOffset = 24,
            VerticalOffset = 70,
            MaxHeight = Math.Max(300, ActualHeight - 120)
        };
        foreach (var en in entries)
        {
            if (en.IsSeparator) { menu.Items.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = en.Header, Tag = en.Glyph, InputGestureText = en.Gesture, IsEnabled = en.Action is not null };
            var action = en.Action;
            if (action is not null) mi.Click += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, action);
            menu.Items.Add(mi);
        }
        menu.Closed += (_, _) => RestoreFocus();
        menu.IsOpen = true;
    }

    public void ShowCommandPalette()
    {
        var w = new CommandPaletteWindow(_vm.Commands) { Owner = this };
        w.ShowDialog();
        if (w.Selected is { } c) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => c.Command.Execute(null));
        else RestoreFocus();
    }

    public CommandInfo? ShowPicker(Func<string, IReadOnlyList<CommandInfo>> query, string placeholder)
    {
        var w = new CommandPaletteWindow(query, placeholder) { Owner = this };
        w.ShowDialog();
        if (w.Selected is null) RestoreFocus();
        return w.Selected;
    }

    public (string User, string Password, bool Save)? Login(string title, string message, string user)
    {
        var r = ModernDialog.ShowLogin(this, title, message, user);
        RestoreFocus();
        return r;
    }

    public void ShowSvnCommit(IReadOnlyList<string> paths, string wcRoot) => ShowTool(new SvnCommitWindow(_vm, paths, wcRoot), modal: true);
    public void ShowSvnLog(string target) => ShowTool(new SvnLogWindow(_vm, target));

    private void RestoreFocus() => Dispatcher.BeginInvoke(() => ActiveView.FocusList(), DispatcherPriority.Input);
}
