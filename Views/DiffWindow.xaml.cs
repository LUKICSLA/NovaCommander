using System.Windows;
using System.Windows.Input;
using NovaCommander.Services;

namespace NovaCommander.Views;

/// <summary>File comparison: text diff (Myers) or binary</summary>
public partial class DiffWindow : ToolWindow
{
    private readonly string _left, _right;
    private DiffResult? _result;
    private readonly CancellationTokenSource _cts = new();

    public DiffWindow(string left, string right)
    {
        InitializeComponent();
        _left = left;
        _right = right;
        LeftRun.Text = left;
        RightRun.Text = right;
        Title = $"Compare - {System.IO.Path.GetFileName(left)}";
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F7 && Keyboard.Modifiers == ModifierKeys.Shift) { OnPrev(this, e); e.Handled = true; }
            else if (e.Key == Key.F7) { OnNext(this, e); e.Handled = true; }
        };
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private async Task LoadAsync()
    {
        try
        {
            _result = await DiffService.CompareFilesAsync(_left, _right, _cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            LoadingText.Text = "⚠ " + ex.Message;
            return;
        }
        LoadingText.Visibility = Visibility.Collapsed;

        if (_result.Binary)
        {
            Lines.Visibility = Visibility.Collapsed;
            BinaryText.Visibility = Visibility.Visible;
            BinaryText.Text = "Binary files\n\n" + _result.BinaryReport;
            StatusText.Text = "Binary comparison";
            return;
        }
        Render();
        int changes = _result.Added + _result.Removed;
        StatusText.Text = changes == 0
            ? "✓ The files are identical"
            : $"+{_result.Added}   -{_result.Removed}   •   {_result.Lines.Count} lines" + (_result.Truncated ? "   (too many changes - simplified view)" : "");
        if (changes > 0) OnNext(this, new RoutedEventArgs());
    }

    private void Render()
    {
        if (_result is null) return;
        if (OnlyDiffCheck.IsChecked != true) { Lines.ItemsSource = _result.Lines; return; }
        var keep = new bool[_result.Lines.Count];
        for (int i = 0; i < keep.Length; i++)
            if (_result.Lines[i].Kind != DiffKind.Equal)
                for (int k = Math.Max(0, i - 3); k <= Math.Min(keep.Length - 1, i + 3); k++) keep[k] = true;
        Lines.ItemsSource = _result.Lines.Where((_, i) => keep[i]).ToList();
    }

    private void OnOnlyDiff(object sender, RoutedEventArgs e) => Render();

    private void Jump(int dir)
    {
        if (Lines.ItemsSource is not IList<DiffLine> list || list.Count == 0) return;
        int i = Lines.SelectedIndex;
        // skip the current change block
        while (i >= 0 && i < list.Count && list[i].Kind != DiffKind.Equal) i += dir;
        if (i < 0) i = dir > 0 ? 0 : list.Count - 1;
        for (; i >= 0 && i < list.Count; i += dir)
        {
            if (list[i].Kind == DiffKind.Equal) continue;
            if (dir < 0) while (i > 0 && list[i - 1].Kind != DiffKind.Equal) i--; // block start
            Lines.SelectedIndex = i;
            Lines.ScrollIntoView(list[Math.Min(list.Count - 1, i + 8)]);
            Lines.ScrollIntoView(list[Math.Max(0, i - 3)]);
            return;
        }
    }

    private void OnNext(object sender, RoutedEventArgs e) => Jump(1);
    private void OnPrev(object sender, RoutedEventArgs e) => Jump(-1);
}
