using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public sealed class ReplaceRow
{
    public required string Path { get; init; }
    public string File => System.IO.Path.GetFileName(Path);
    public int Line { get; init; }
    public string Before { get; init; } = "";
    public string After { get; init; } = "";
}

/// <summary>Ctrl+Alt+R: find and replace text in the selected files and folders, with preview and undo</summary>
public partial class ReplaceWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<string> _paths;
    private List<TextReplace.FileResult>? _preview;
    private TextReplace.Options? _previewOptions;
    private CancellationTokenSource? _cts;

    public ReplaceWindow(MainViewModel vm, IReadOnlyList<string> paths)
    {
        InitializeComponent();
        _vm = vm;
        _paths = paths;
        ScopeText.Text = paths.Count == 1 ? "In: " + paths[0] : $"In {paths.Count} selected items: " + string.Join(", ", paths.Take(4).Select(Path.GetFileName)) + (paths.Count > 4 ? ", ..." : "");
        if (paths.All(File.Exists)) MaskBox.Text = "*";
        Loaded += (_, _) => FindBox.Focus();
        Closed += (_, _) => _cts?.Cancel();
        FindBox.TextChanged += (_, _) => ReplaceButton.IsEnabled = false;
        ReplaceBox.TextChanged += (_, _) => ReplaceButton.IsEnabled = false;
    }

    private TextReplace.Options Options() =>
        new(FindBox.Text, ReplaceBox.Text, RegexCheck.IsChecked == true, CaseCheck.IsChecked == true, WordCheck.IsChecked == true);

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        if (FindBox.Text.Length == 0) { StatusText.Text = "⚠ Enter the text to find"; return; }
        var o = Options();
        Regex rx;
        try { rx = TextReplace.BuildRegex(o); }
        catch (ArgumentException ex) { StatusText.Text = "⚠ Invalid regular expression: " + ex.Message; return; }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        PreviewButton.IsEnabled = ReplaceButton.IsEnabled = false;
        StatusText.Text = "Searching...";
        var sw = Stopwatch.StartNew();
        string masks = MaskBox.Text, repl = TextReplace.ReplacementFor(o);
        try
        {
            var results = await Task.Run(() =>
            {
                var files = TextReplace.CollectFiles(_paths, masks, cts.Token);
                return files.AsParallel().WithCancellation(cts.Token).Select(f => TextReplace.Preview(f, rx, repl))
                    .Where(r => r.Count > 0 || r.Error is not null).OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
            }, cts.Token);
            _preview = results;
            _previewOptions = o;
            Results.ItemsSource = results.SelectMany(r => r.Error is not null
                ? new[] { new ReplaceRow { Path = r.Path, Before = "⚠ " + r.Error } }
                : r.Lines.Select(l => new ReplaceRow { Path = r.Path, Line = l.Line, Before = l.Before, After = l.After })).ToList();
            int total = results.Sum(r => r.Count);
            StatusText.Text = total == 0 ? "No matches" : $"{Format.Number(total)} matches in {Format.Number(results.Count(r => r.Count > 0))} files ({sw.ElapsedMilliseconds} ms) - check the preview, then Replace all";
            ReplaceButton.IsEnabled = total > 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message; }
        finally { PreviewButton.IsEnabled = true; }
    }

    private async void OnReplace(object sender, RoutedEventArgs e)
    {
        if (_preview is null || _previewOptions is null) return;
        var files = _preview.Where(r => r.Count > 0).Select(r => r.Path).ToList();
        if (files.Count == 0) return;
        if (_vm.Dialogs.Ask("Replace in files", $"Replace {Format.Number(_preview.Sum(r => r.Count))} matches in {files.Count} files?", 0, 1, "Replace all", "Cancel") != 0) return;

        var o = _previewOptions;
        var rx = TextReplace.BuildRegex(o);
        string repl = TextReplace.ReplacementFor(o);
        string backup = Path.Combine(Path.GetTempPath(), "NovaCommander", "replace-" + Guid.NewGuid().ToString("N")[..8]);
        ReplaceButton.IsEnabled = PreviewButton.IsEnabled = false;
        StatusText.Text = "Replacing...";
        var errors = new List<string>();
        int done = 0, count = 0;
        await Task.Run(() =>
        {
            foreach (var f in files)
            {
                try { count += TextReplace.Apply(f, rx, repl, backup); done++; }
                catch (Exception ex) { errors.Add($"{f}: {LockInfo.Describe(ex, f)}"); }
            }
        });
        var changed = files.Where(f => File.Exists(TextReplace.BackupPath(backup, f))).ToList();
        _vm.AddUndo($"replace in {changed.Count} files", () =>
        {
            int n = TextReplace.Restore(changed, backup);
            return Task.FromResult<string?>(n == changed.Count ? null : $"{changed.Count - n} files could not be restored");
        });
        StatusText.Text = $"Replaced {Format.Number(count)} matches in {done} files" + (errors.Count > 0 ? $"  •  {errors.Count} failed" : "") + "  •  Ctrl+Z in the main window undoes it";
        if (errors.Count > 0) _vm.Dialogs.Info("Some files could not be changed", string.Join("\n", errors.Take(20)));
        _preview = null;
        PreviewButton.IsEnabled = true;
        _ = _vm.Active.RefreshAsync();
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not ReplaceRow r) return;
        try { Process.Start(new ProcessStartInfo(r.Path) { UseShellExecute = true }); } catch { }
    }
}
