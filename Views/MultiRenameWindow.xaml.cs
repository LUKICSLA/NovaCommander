using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Mvvm;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public sealed class RenameRow : ObservableObject
{
    private string _newName = "", _problem = "";
    public required FileItem Item { get; init; }
    public string OldName => Item.Name;
    public string NewName { get => _newName; set { if (Set(ref _newName, value)) OnPropertyChanged(nameof(Changed)); } }
    public string Problem { get => _problem; set => Set(ref _problem, value); }
    public bool Changed => !string.Equals(_newName, Item.Name, StringComparison.Ordinal);
}

/// <summary>Ctrl+M: multi-rename with live preview, collision check and undo</summary>
public partial class MultiRenameWindow : ToolWindow
{
    private readonly PanelViewModel _panel;
    private readonly ObservableCollection<RenameRow> _rows = new();
    private readonly DispatcherTimer _debounce;
    private List<(string From, string To)> _undo = new();

    public MultiRenameWindow(IReadOnlyList<FileItem> items, PanelViewModel panel)
    {
        InitializeComponent();
        _panel = panel;
        foreach (var i in items) _rows.Add(new RenameRow { Item = i, NewName = i.Name });
        Preview.ItemsSource = _rows;
        Title = $"Multi-Rename - {Format.Items(items.Count)}";

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); UpdatePreview(); };
        foreach (var tb in new[] { NameMask, ExtMask, SearchBox, ReplaceBox, StartBox, StepBox, DigitsBox })
            tb.TextChanged += (_, _) => Schedule();
        RegexCheck.Click += (_, _) => Schedule();
        CaseCheck.Click += (_, _) => Schedule();
        CaseCombo.SelectionChanged += (_, _) => Schedule();
        Loaded += (_, _) => { UpdatePreview(); NameMask.Focus(); NameMask.SelectAll(); };
    }

    private void Schedule() { _debounce.Stop(); _debounce.Start(); }

    private void OnInsert(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string token }) return;
        int pos = NameMask.CaretIndex;
        NameMask.Text = NameMask.Text.Insert(pos, token);
        NameMask.CaretIndex = pos + token.Length;
        NameMask.Focus();
    }

    private RenameOptions Options() => new()
    {
        NameMask = NameMask.Text,
        ExtMask = ExtMask.Text,
        Search = SearchBox.Text,
        Replace = ReplaceBox.Text,
        UseRegex = RegexCheck.IsChecked == true,
        CaseSensitive = CaseCheck.IsChecked == true,
        Case = (RenameCase)Math.Max(0, CaseCombo.SelectedIndex),
        CounterStart = int.TryParse(StartBox.Text, out var s) ? s : 1,
        CounterStep = int.TryParse(StepBox.Text, out var st) ? st : 1,
        CounterDigits = int.TryParse(DigitsBox.Text, out var d) ? d : 1,
    };

    private int UpdatePreview()
    {
        var o = Options();
        int problems = 0;
        try
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                var it = _rows[i].Item;
                var parentName = new DirectoryInfo(Path.GetDirectoryName(it.FullPath) ?? "").Name;
                _rows[i].NewName = MultiRename.Apply(o, new RenameSource(it.Name, it.BaseName, it.Extension, it.IsDirectory, it.Modified, parentName), i);
            }
        }
        catch (ArgumentException ex)
        {
            StatusText.Text = "⚠ Invalid regex: " + ex.Message;
            return -1;
        }

        // collision: duplicate new name or an existing unrelated file
        var groups = _rows.GroupBy(r => Path.Combine(Path.GetDirectoryName(r.Item.FullPath)!, r.NewName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var batchPaths = new HashSet<string>(_rows.Select(r => r.Item.FullPath), StringComparer.OrdinalIgnoreCase);
        foreach (var r in _rows)
        {
            var target = Path.Combine(Path.GetDirectoryName(r.Item.FullPath)!, r.NewName);
            string problem = MultiRename.Validate(r.NewName) ?? "";
            if (problem.Length == 0 && groups[target] > 1) problem = "duplicate name";
            if (problem.Length == 0 && r.Changed && !batchPaths.Contains(target) && (File.Exists(target) || Directory.Exists(target))
                && !string.Equals(target, r.Item.FullPath, StringComparison.OrdinalIgnoreCase))
                problem = "file already exists";
            r.Problem = problem;
            if (problem.Length > 0) problems++;
        }
        int changed = _rows.Count(r => r.Changed);
        StatusText.Text = problems > 0 ? $"⚠ Problems: {problems}" : $"{changed} of {_rows.Count} names will change";
        RunButton.IsEnabled = problems == 0 && changed > 0;
        return problems;
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (UpdatePreview() != 0) return;
        var work = _rows.Where(r => r.Changed).Select(r => (From: r.Item.FullPath, To: Path.Combine(Path.GetDirectoryName(r.Item.FullPath)!, r.NewName))).ToList();
        var done = Execute(work);
        _undo = done.Select(x => (x.To, x.From)).ToList();
        UndoButton.IsEnabled = _undo.Count > 0;
        StatusText.Text = done.Count == work.Count ? $"✓ Renamed: {done.Count}" : $"Renamed {done.Count} of {work.Count} (the rest failed)";
        await _panel.RefreshAsync();
        RunButton.IsEnabled = false;
    }

    /// <summary>Two-phase rename via temporary names, handles swaps like a <-> b</summary>
    private static List<(string From, string To)> Execute(List<(string From, string To)> work)
    {
        var temp = new List<(string Tmp, string From, string To)>();
        foreach (var (from, to) in work)
        {
            var tmp = Path.Combine(Path.GetDirectoryName(from)!, "~nc_" + Guid.NewGuid().ToString("N")[..10]);
            try { Move(from, tmp); temp.Add((tmp, from, to)); } catch { }
        }
        var done = new List<(string, string)>();
        foreach (var (tmp, from, to) in temp)
        {
            try { Move(tmp, to); done.Add((from, to)); }
            catch { try { Move(tmp, from); } catch { } }
        }
        return done;
    }

    private static void Move(string a, string b)
    {
        if (Directory.Exists(a)) Directory.Move(a, b); else File.Move(a, b);
    }

    private async void OnUndo(object sender, RoutedEventArgs e)
    {
        var done = Execute(_undo);
        StatusText.Text = $"Undone: {done.Count}";
        _undo.Clear();
        UndoButton.IsEnabled = false;
        await _panel.RefreshAsync();
        Close();
    }
}
