using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public sealed class KeyRow : INotifyPropertyChanged
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public required string Default { get; init; }
    private string _custom = "";
    public string Custom { get => _custom; set { _custom = value; Raise(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>Settings: general, file index, external programs, keyboard shortcuts, custom tools</summary>
public partial class SettingsWindow : ToolWindow, Help.IHelpContext
{
    private readonly MainViewModel _vm;
    private readonly Settings _s;
    private readonly List<KeyRow> _keys;
    private readonly ObservableCollection<CustomTool> _tools;
    private readonly List<CheckBox> _driveChecks = new();

    public bool Saved { get; private set; }

    public SettingsWindow(MainViewModel vm, string? section)
    {
        InitializeComponent();
        _vm = vm;
        _s = vm.Settings;

        // general
        ThemeBox.SelectedIndex = _s.DarkTheme ? 0 : 1;
        AccentBox.ItemsSource = ThemeManager.Accents.Keys.ToList();
        AccentBox.SelectedItem = ThemeManager.Accents.ContainsKey(_s.Accent) ? _s.Accent : "Violet";
        HiddenCheck.IsChecked = _s.ShowHidden;
        VerifyCheck.IsChecked = _s.VerifyCopy;
        UpdatesCheck.IsChecked = _s.AutoCheckUpdates;
        NotifyCheck.IsChecked = _s.NotifyWhenDone;
        ChannelBox.SelectedIndex = string.Equals(_s.UpdateChannel, UpdateService.Nightly, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        ParallelBox.Text = _s.Parallelism.ToString(CultureInfo.InvariantCulture);
        RamBufferCheck.IsChecked = _s.RamBuffer;
        RamBufferBox.Text = _s.RamBufferMb.ToString(CultureInfo.InvariantCulture);
        LogCheck.IsChecked = _s.Logging;
        LogDaysBox.Text = _s.LogKeepDays.ToString(CultureInfo.InvariantCulture);
        FeedBox.Text = Settings.DefaultUpdateFeed;
        PortableText.Text = Settings.IsPortable
            ? $"Portable mode: settings and the index are stored in {Settings.DataFolder}"
            : $"Settings are stored in {Settings.DataFolder}. For a portable copy, put an empty portable.txt file next to NovaCommander.exe.";

        // index
        IndexCheck.IsChecked = _s.IndexEnabled;
        FolderSizesCheck.IsChecked = _s.IndexFolderSizes;
        FastNtfsCheck.IsChecked = _s.IndexFastNtfs;
        foreach (var root in FileIndex.DefaultRoots())
        {
            var cb = new CheckBox
            {
                Content = root,
                Tag = root,
                Margin = new Thickness(0, 0, 0, 6),
                IsChecked = _s.IndexDrives.Contains(root, StringComparer.OrdinalIgnoreCase)
            };
            _driveChecks.Add(cb);
            DrivesList.Items.Add(cb);
        }
        CheckHoursBox.Text = _s.IndexCheckAfterHours.ToString(CultureInfo.InvariantCulture);
        IndexStatusText.Text = FileIndex.Instance.Status;

        // external programs
        GitCheck.IsChecked = _s.GitEnabled;
        GitFound.Text = GitService.Exe is { } git ? "Found: " + git : "git was not found";
        SvnBox.Text = _s.SvnPath;
        SvnFound.Text = SvnService.Exe is { } svn ? "Found: " + svn : "svn.exe was not found";
        SevenZipBox.Text = _s.SevenZipPath;
        EditorBox.Text = _s.EditorPath;
        SevenZipFound.Text = SevenZip.Exe is { } sz ? "Found: " + sz : "7-Zip was not found - get it free from 7-zip.org";
        ArmaCheck.IsChecked = _vm.ArmaEnabled;
        ArmaToolsBox.Text = _s.ArmaToolsPath;
        ArmaToolsFound.Text = NovaCommander.Services.Arma.ArmaTools.Root is { } a3 ? "Found: " + a3 : "Arma 3 Tools were not found - install them free from Steam (Library > Tools)";

        // keyboard
        _keys = vm.DefaultCommands.Select(c => new KeyRow
        {
            Id = MainViewModel.CommandId(c),
            Group = c.Group,
            Name = c.Name,
            Default = c.Gesture,
            Custom = _s.KeyBindings.GetValueOrDefault(MainViewModel.CommandId(c), "")
        }).ToList();
        KeyList.ItemsSource = _keys;

        // custom tools (edited as copies until Save)
        _tools = new ObservableCollection<CustomTool>(_s.CustomTools.Select(t => new CustomTool
        { Name = t.Name, Program = t.Program, Arguments = t.Arguments, Gesture = t.Gesture, ShowWindow = t.ShowWindow }));
        ToolList.ItemsSource = _tools;
        ToolHelp.Text = CustomTools.Help;

        Sections.SelectedIndex = section switch { "index" => 1, "programs" => 2, "keys" => 3, "tools" => 4, _ => 0 };
    }

    /// <summary>F1: the Settings help topic at the open section</summary>
    public string HelpTarget => Sections.SelectedItem is ListBoxItem { Content: string name }
        ? "settings#" + Help.HelpRenderer.Slug(name)
        : "settings";

    private void OnSection(object sender, SelectionChangedEventArgs e)
    {
        string tag = (Sections.SelectedItem as ListBoxItem)?.Tag as string ?? "general";
        GeneralPage.Visibility = tag == "general" ? Visibility.Visible : Visibility.Collapsed;
        IndexPage.Visibility = tag == "index" ? Visibility.Visible : Visibility.Collapsed;
        ProgramsPage.Visibility = tag == "programs" ? Visibility.Visible : Visibility.Collapsed;
        KeysPage.Visibility = tag == "keys" ? Visibility.Visible : Visibility.Collapsed;
        ToolsPage.Visibility = tag == "tools" ? Visibility.Visible : Visibility.Collapsed;
    }

    // ===================================================================== keyboard
    private void OnKeyFilter(object sender, TextChangedEventArgs e)
    {
        var words = KeyFilter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        KeyList.ItemsSource = words.Length == 0 ? _keys
            : _keys.Where(k => words.All(w => (k.Group + " " + k.Name + " " + k.Default + " " + k.Custom).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private void OnCaptureKey(object sender, KeyEventArgs e) => Capture(KeyCapture, e);
    private void OnToolKey(object sender, KeyEventArgs e) => Capture(ToolKey, e);

    private static void Capture(TextBox box, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return; // leave the box
        e.Handled = true;
        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None) { box.Text = ""; return; }
        var g = KeyGestureText.From(e);
        if (g is not null) box.Text = g;
    }

    private string? UsedBy(string gesture, string? exceptId)
    {
        if (gesture.Length == 0) return null;
        var n = KeyMap.Normalize(gesture);
        var k = _keys.FirstOrDefault(k => k.Id != exceptId && KeyMap.Normalize(k.Custom) == n);
        if (k is not null) return k.Name;
        var t = _tools.FirstOrDefault(t => t.Gesture.Length > 0 && KeyMap.Normalize(t.Gesture) == n && "tool:" + t.Name != exceptId);
        return t?.Name;
    }

    private void OnAssignKey(object sender, RoutedEventArgs e)
    {
        if (KeyList.SelectedItem is not KeyRow row) { KeyHint.Text = "Select a command first"; return; }
        if (KeyCapture.Text.Length == 0) { KeyHint.Text = "Click the box and press the shortcut first"; return; }
        if (UsedBy(KeyCapture.Text, row.Id) is { } other) { KeyHint.Text = $"⚠ {KeyCapture.Text} is already used by \"{other}\""; return; }
        row.Custom = KeyCapture.Text;
        KeyHint.Text = $"{row.Name}: {row.Custom}";
    }

    private void OnClearKey(object sender, RoutedEventArgs e)
    {
        if (KeyList.SelectedItem is KeyRow row) row.Custom = "";
    }

    // ===================================================================== custom tools
    private void OnToolSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ToolList.SelectedItem is not CustomTool t) return;
        ToolName.Text = t.Name;
        ToolProgram.Text = t.Program;
        ToolArgs.Text = t.Arguments;
        ToolKey.Text = t.Gesture;
    }

    private bool ReadTool(CustomTool t, string? exceptId)
    {
        if (ToolName.Text.Trim().Length == 0 || ToolProgram.Text.Trim().Length == 0) { ErrorText.Text = "⚠ A tool needs a name and a program"; return false; }
        if (UsedBy(ToolKey.Text, exceptId) is { } other) { ErrorText.Text = $"⚠ {ToolKey.Text} is already used by \"{other}\""; return false; }
        t.Name = ToolName.Text.Trim();
        t.Program = ToolProgram.Text.Trim();
        t.Arguments = ToolArgs.Text.Trim();
        t.Gesture = ToolKey.Text;
        ErrorText.Text = "";
        return true;
    }

    private void OnToolAdd(object sender, RoutedEventArgs e)
    {
        var t = new CustomTool();
        if (!ReadTool(t, null)) return;
        _tools.Add(t);
        ToolList.SelectedItem = t;
    }

    private void OnToolSave(object sender, RoutedEventArgs e)
    {
        if (ToolList.SelectedItem is not CustomTool t) { OnToolAdd(sender, e); return; }
        if (!ReadTool(t, "tool:" + t.Name)) return;
        ToolList.Items.Refresh();
    }

    private void OnToolRemove(object sender, RoutedEventArgs e)
    {
        if (ToolList.SelectedItem is CustomTool t) _tools.Remove(t);
    }

    // ===================================================================== save
    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ParallelBox.Text.Trim(), out int par) || par is < 1 or > 32) { ErrorText.Text = "⚠ Files processed at once: 1-32"; return; }
        if (!int.TryParse(RamBufferBox.Text.Trim(), out int ramMb) || ramMb is < 64 or > 16384) { ErrorText.Text = "⚠ RAM buffer: 64-16384 MB"; return; }
        if (!int.TryParse(LogDaysBox.Text.Trim(), out int logDays) || logDays is < 1 or > 3650) { ErrorText.Text = "⚠ Keep logs: 1-3650 days"; return; }
        if (!double.TryParse(CheckHoursBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double hours) || hours < 0)
        { ErrorText.Text = "⚠ Index check: enter hours (0 = always)"; return; }

        _s.DarkTheme = ThemeBox.SelectedIndex == 0;
        _s.Accent = AccentBox.SelectedItem as string ?? "Violet";
        _s.ShowHidden = HiddenCheck.IsChecked == true;
        _s.VerifyCopy = VerifyCheck.IsChecked == true;
        _s.AutoCheckUpdates = UpdatesCheck.IsChecked == true;
        _s.NotifyWhenDone = NotifyCheck.IsChecked == true;
        _s.UpdateChannel = (ChannelBox.SelectedItem as ComboBoxItem)?.Tag as string ?? UpdateService.Stable;
        _s.Parallelism = par;
        _s.RamBuffer = RamBufferCheck.IsChecked == true;
        _s.RamBufferMb = ramMb;
        _s.Logging = LogCheck.IsChecked == true;
        _s.LogKeepDays = logDays;

        _s.IndexEnabled = IndexCheck.IsChecked == true;
        _s.IndexFolderSizes = FolderSizesCheck.IsChecked == true;
        _s.IndexFastNtfs = FastNtfsCheck.IsChecked == true;
        _s.IndexDrives = _driveChecks.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        _s.IndexCheckAfterHours = hours;

        _s.SvnPath = SvnBox.Text.Trim();
        _s.GitEnabled = GitCheck.IsChecked == true;
        _s.SevenZipPath = SevenZipBox.Text.Trim();
        _s.EditorPath = EditorBox.Text.Trim();
        _s.ArmaToolsPath = ArmaToolsBox.Text.Trim();
        // untouched = keep following whether Arma 3 Tools are installed
        if ((ArmaCheck.IsChecked == true) != _vm.ArmaEnabled) _s.ArmaEnabled = ArmaCheck.IsChecked == true;

        _s.KeyBindings = _keys.Where(k => k.Custom.Length > 0).ToDictionary(k => k.Id, k => k.Custom);
        _s.CustomTools = _tools.ToList();

        Saved = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Log.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Log.Folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { ErrorText.Text = "⚠ " + ex.Message; }
    }
}
