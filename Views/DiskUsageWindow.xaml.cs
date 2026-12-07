using System.Windows;
using System.Windows.Input;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public sealed class UsageRow
{
    public required UsageEntry Entry { get; init; }
    public double Bar { get; init; }
    public double Percent { get; init; }
    public string Name => Entry.Name;
    public string Glyph => Entry.IsDirectory ? "" : "";
    public string SizeText => Entry.Size < 0 ? "..." : Format.Size(Entry.Size);
    public string PercentText => Percent >= 0.1 ? $"{Percent:0.0} %" : Percent > 0 ? "< 0.1 %" : "";
    public string FilesText => Entry.Files < 0 ? "" : Format.Number(Entry.Files);
}

/// <summary>Ctrl+Alt+U: what takes the space, folder by folder (instant with the file index)</summary>
public partial class DiskUsageWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private string _path;
    private CancellationTokenSource? _cts;

    public DiskUsageWindow(MainViewModel vm, string path)
    {
        InitializeComponent();
        _vm = vm;
        _path = path;
        Loaded += async (_, _) => { await LoadAsync(); Rows.Focus(); };
        Closed += (_, _) => _cts?.Cancel();
    }

    private async Task LoadAsync(string? select = null)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        PathText.Text = _path;
        UpButton.IsEnabled = Directory.GetParent(_path) is not null;
        StatusText.Text = "Calculating...";

        bool fromIndex = true;
        List<UsageEntry>? list = FileIndex.Instance.Usage(_path);
        if (list is null)
        {
            // drive not indexed: read the disk (slower)
            fromIndex = false;
            string path = _path;
            try
            {
                list = await Task.Run(() => DirectoryReader.Read(path, true, cts.Token)
                    .Select(i => new UsageEntry(i.Name, i.FullPath, i.IsDirectory,
                        i.IsDirectory ? DirectoryReader.DirectorySize(i.FullPath, cts.Token) : i.Size, i.IsDirectory ? -1 : 1))
                    .ToList(), cts.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message; return; }
        }
        if (cts != _cts) return;

        long total = list.Sum(e => Math.Max(0, e.Size));
        long max = Math.Max(1, list.Count == 0 ? 1 : list.Max(e => e.Size));
        var rows = list.OrderByDescending(e => e.Size).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => new UsageRow
            {
                Entry = e,
                Bar = e.Size * 100.0 / max,
                Percent = total > 0 ? e.Size * 100.0 / total : 0
            }).ToList();
        Rows.ItemsSource = rows;
        TotalText.Text = Format.Size(total);
        long files = list.Where(e => e.Files > 0).Sum(e => e.Files);
        StatusText.Text = $"{Format.Items(rows.Count)}{(fromIndex ? $"  •  {Format.Number(files)} files  •  from the file index" : "  •  read from disk")}";
        var sel = select is null ? rows.FirstOrDefault() : rows.FirstOrDefault(r => r.Entry.FullPath.Equals(select, StringComparison.OrdinalIgnoreCase));
        Rows.SelectedItem = sel ?? rows.FirstOrDefault();
        if (Rows.SelectedItem is not null) Rows.ScrollIntoView(Rows.SelectedItem);
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is not UsageRow { Entry.IsDirectory: true } r) return;
        _path = r.Entry.FullPath;
        _ = LoadAsync();
    }

    private void OnUp(object sender, RoutedEventArgs e)
    {
        var parent = Directory.GetParent(_path)?.FullName;
        if (parent is null) return;
        string from = _path;
        _path = parent;
        _ = LoadAsync(select: from);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { OnOpen(this, e); e.Handled = true; }
        else if (e.Key == Key.Back) { OnUp(this, e); e.Handled = true; }
    }

    private void OnShowInPanel(object sender, RoutedEventArgs e)
    {
        string? select = (Rows.SelectedItem as UsageRow)?.Entry.Name;
        _ = _vm.Active.NavigateAsync(_path, select);
        Close();
        Owner?.Activate();
    }

    private void OnLargest(object sender, RoutedEventArgs e)
    {
        _ = _vm.Active.NavigateAsync(_path).ContinueWith(_ => Dispatcher.Invoke(() => _vm.LargestFilesCommand.Execute(null)));
        Close();
        Owner?.Activate();
    }
}
