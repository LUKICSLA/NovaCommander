using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

/// <summary>Ctrl+E: results from the file index while typing</summary>
public partial class IndexSearchWindow : ToolWindow
{
    private const int Limit = 1000;
    private readonly MainViewModel _vm;
    private readonly string _here;
    private readonly ObservableCollection<SearchRow> _rows = new();
    private readonly DispatcherTimer _debounce;
    private CancellationTokenSource? _cts;

    public IndexSearchWindow(MainViewModel vm, string here)
    {
        InitializeComponent();
        _vm = vm;
        _here = here;
        HereCheck.ToolTip = here;
        HereCheck.IsEnabled = Directory.Exists(here);
        Results.ItemsSource = _rows;
        Results.SelectionChanged += (_, _) => GoButton.IsEnabled = OpenButton.IsEnabled = Results.SelectedItem is not null;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = RunAsync(); };
        Loaded += (_, _) => QueryBox.Focus();
        FileIndex.Instance.StatusChanged += OnIndexStatus;
        Closed += (_, _) => { FileIndex.Instance.StatusChanged -= OnIndexStatus; _cts?.Cancel(); };
        UpdateIndexText();
    }

    private void OnIndexStatus() => Dispatcher.BeginInvoke(UpdateIndexText);

    private void UpdateIndexText()
    {
        IndexText.Text = FileIndex.Instance.Status;
        if (StatusText.Text.Length == 0 && !FileIndex.Instance.IsReady)
            StatusText.Text = FileIndex.Instance.IsRunning ? "The index is being built - results appear as soon as the first drive is ready" : "⚠ The index is turned off";
    }

    private void OnQuery(object sender, TextChangedEventArgs e) { _debounce.Stop(); _debounce.Start(); }
    private void OnScopeChanged(object sender, RoutedEventArgs e) => _ = RunAsync();

    private async Task RunAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        string q = QueryBox.Text;
        string? under = HereCheck.IsChecked == true ? _here : null;
        if (q.Trim().Length == 0) { _rows.Clear(); StatusText.Text = ""; FeedButton.IsEnabled = false; return; }

        var sw = Stopwatch.StartNew();
        List<IndexHit> hits;
        try { hits = await Task.Run(() => FileIndex.Instance.Search(q, Limit, cts.Token, under), cts.Token); }
        catch (OperationCanceledException) { return; }
        if (cts != _cts) return;

        _rows.Clear();
        foreach (var h in hits)
        {
            var item = new FileItem(h.Name, h.FullPath, h.IsDirectory, h.Size, h.Modified, h.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal);
            IconCache.Assign(item, cts.Token);
            _rows.Add(new SearchRow { Item = item });
        }
        if (_rows.Count > 0) Results.SelectedIndex = 0;
        FeedButton.IsEnabled = _rows.Count > 0;
        StatusText.Text = $"{Format.Number(hits.Count)}{(hits.Count >= Limit ? "+" : "")} results in {sw.ElapsedMilliseconds} ms";
    }

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _rows.Count > 0:
                Results.SelectedIndex = Math.Min(_rows.Count - 1, Results.SelectedIndex + 1);
                Results.ScrollIntoView(Results.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when _rows.Count > 0:
                Results.SelectedIndex = Math.Max(0, Results.SelectedIndex - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                if (Keyboard.Modifiers == ModifierKeys.Control) OnOpen(this, e); else OnGoTo(this, e);
                e.Handled = true;
                break;
        }
    }

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (Keyboard.Modifiers == ModifierKeys.Control) OnOpen(this, e); else OnGoTo(this, e);
        e.Handled = true;
    }

    private void OnGoTo(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not SearchRow r) return;
        var dir = Path.GetDirectoryName(r.Item.FullPath);
        if (dir is null) return;
        _ = _vm.Active.NavigateAsync(dir, r.Item.Name);
        Close();
        Owner?.Activate();
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not SearchRow r) return;
        try { Process.Start(new ProcessStartInfo(r.Item.FullPath) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message; }
    }

    private void OnFeed(object sender, RoutedEventArgs e)
    {
        var items = _rows.Select(r => r.Item).ToList();
        foreach (var i in items)
            i.DisplayName = i.Extension.Length > 0 && !i.IsDirectory ? i.FullPath[..^(i.Extension.Length + 1)] : i.FullPath;
        _vm.Active.LoadVirtual($"Instant search: {QueryBox.Text.Trim()} ({items.Count})", items);
        Close();
        Owner?.Activate();
    }

    private void OnRebuild(object sender, RoutedEventArgs e)
    {
        FileIndex.Instance.Rebuild();
        UpdateIndexText();
    }
}
