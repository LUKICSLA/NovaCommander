using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using NovaCommander.Models;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public sealed class SearchRow
{
    public required FileItem Item { get; init; }
    public int Group { get; init; }
    public string Folder => System.IO.Path.GetDirectoryName(Item.FullPath) ?? "";
}

/// <summary>Alt+F7: parallel search by name, content, size, date; duplicate finder</summary>
public partial class SearchWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private readonly ObservableCollection<SearchRow> _rows = new();
    private CancellationTokenSource? _cts;
    private List<List<FileItem>>? _dupGroups;

    public SearchWindow(MainViewModel vm, string root)
    {
        InitializeComponent();
        _vm = vm;
        RootBox.Text = root;
        Results.ItemsSource = _rows;
        Results.SelectionChanged += (_, _) => GoButton.IsEnabled = Results.SelectedItem is not null;
        Loaded += (_, _) => { MaskBox.Focus(); MaskBox.SelectAll(); };
        Closed += (_, _) => _cts?.Cancel();
    }

    private static DateTime? ParseDate(string s) =>
        DateTime.TryParse(s.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;

    private async void OnSearch(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }

        var roots = RootBox.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Directory.Exists).ToList();
        if (roots.Count == 0) { StatusText.Text = "⚠ Enter an existing folder."; return; }

        Regex? nameRx = null;
        string[] masks = Array.Empty<string>();
        try
        {
            if (NameRegexCheck.IsChecked == true && MaskBox.Text.Trim().Length > 0)
                nameRx = new Regex(MaskBox.Text.Trim(), RegexOptions.IgnoreCase | RegexOptions.Compiled);
            else
                masks = MaskBox.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(m => m != "*" && m != "*.*").ToArray();
            if (TextRegexCheck.IsChecked == true && ContentBox.Text.Length > 0) _ = new Regex(ContentBox.Text);
        }
        catch (ArgumentException ex) { StatusText.Text = "⚠ Invalid regular expression: " + ex.Message; return; }

        bool dupMode = DupCheck.IsChecked == true;
        _rows.Clear();
        _dupGroups = null;
        GroupColumn.Width = 0;
        FeedButton.IsEnabled = false;
        FeedDupButton.Visibility = Visibility.Collapsed;
        SearchButton.Content = "Stop";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var found = new ConcurrentQueue<FileItem>();
        var all = new List<FileItem>();
        string currentDir = "";
        long dirs = 0;
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            while (found.TryDequeue(out var f))
            {
                all.Add(f);
                if (!dupMode) { IconCache.Assign(f, ct); _rows.Add(new SearchRow { Item = f }); }
            }
            StatusText.Text = $"Found: {Format.Number(all.Count)}   •   folders searched: {Format.Number(Interlocked.Read(ref dirs))}   •   {currentDir}";
        };
        timer.Start();

        bool cancelled = false;
        try
        {
            foreach (var root in roots)
            {
                var opts = new SearchOptions
                {
                    Root = root,
                    Masks = masks,
                    NameRegex = nameRx,
                    Text = string.IsNullOrEmpty(ContentBox.Text) ? null : ContentBox.Text,
                    TextCaseSensitive = CaseCheck.IsChecked == true,
                    TextRegex = TextRegexCheck.IsChecked == true,
                    MinSize = MainViewModel.ParseSize(MinSizeBox.Text),
                    MaxSize = MainViewModel.ParseSize(MaxSizeBox.Text),
                    From = ParseDate(FromBox.Text),
                    To = ParseDate(ToBox.Text)?.AddDays(1),
                    IncludeHidden = HiddenCheck.IsChecked == true,
                    IncludeDirectories = DirsCheck.IsChecked == true && !dupMode
                };
                await SearchService.SearchAsync(opts, found.Enqueue, d => { currentDir = d; Interlocked.Increment(ref dirs); }, ct);
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        timer.Stop();
        while (found.TryDequeue(out var f))
        {
            all.Add(f);
            if (!dupMode) { IconCache.Assign(f, CancellationToken.None); _rows.Add(new SearchRow { Item = f }); }
        }

        if (dupMode && !cancelled)
        {
            StatusText.Text = $"Comparing the contents of {Format.Number(all.Count)} files...";
            try
            {
                _dupGroups = await SearchService.FindDuplicatesAsync(all, Math.Max(2, _vm.Operations.Parallelism),
                    msg => Dispatcher.BeginInvoke(() => StatusText.Text = msg), ct);
                int g = 0;
                foreach (var group in _dupGroups)
                {
                    g++;
                    foreach (var f in group) { IconCache.Assign(f, CancellationToken.None); _rows.Add(new SearchRow { Item = f, Group = g }); }
                }
                GroupColumn.Width = 44;
                long wasted = _dupGroups.Sum(gr => gr[0].Size * (gr.Count - 1));
                SummaryText.Text = $"{_dupGroups.Count} duplicate groups  •  wasted space: {Format.Size(wasted)}";
                FeedDupButton.Visibility = _dupGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (OperationCanceledException) { cancelled = true; }
        }
        else
        {
            SummaryText.Text = $"{Format.Number(_rows.Count)} results  •  {Format.Size(_rows.Sum(r => Math.Max(0, r.Item.Size)))}";
        }

        StatusText.Text = (cancelled ? "Stopped" : "Done") + $" in {sw.Elapsed.TotalSeconds:0.0} s  •  folders searched: {Format.Number(dirs)}";
        SearchButton.Content = "Search";
        FeedButton.IsEnabled = _rows.Count > 0;
        _cts = null;
    }

    private void OnGoTo(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not SearchRow r) return;
        var dir = System.IO.Path.GetDirectoryName(r.Item.FullPath);
        if (dir is null) return;
        _ = _vm.Active.NavigateAsync(dir, r.Item.Name);
        Owner?.Activate();
    }

    private void OnFeed(object sender, RoutedEventArgs e)
    {
        var items = _rows.Select(r => r.Item).Distinct().ToList();
        string root = RootBox.Text.Split(';')[0].Trim();
        foreach (var i in items) i.DisplayName = DisplayRelative(root, i);
        _vm.Active.LoadVirtual($"Search results ({items.Count})", items);
        Owner?.Activate();
    }

    private void OnFeedDuplicates(object sender, RoutedEventArgs e)
    {
        if (_dupGroups is null) return;
        var keep = new HashSet<FileItem>(_dupGroups.Select(g => g[0]));
        var items = _dupGroups.SelectMany(g => g).ToList();
        string root = RootBox.Text.Split(';')[0].Trim();
        foreach (var i in items) i.DisplayName = DisplayRelative(root, i);
        _vm.Active.LoadVirtual($"Duplicates ({_dupGroups.Count} groups)", items, f => !keep.Contains(f));
        Owner?.Activate();
    }

    private static string DisplayRelative(string root, FileItem i)
    {
        string rel;
        try { rel = System.IO.Path.GetRelativePath(root, i.FullPath); } catch { rel = i.FullPath; }
        int dot = rel.LastIndexOf('.');
        return i.Extension.Length > 0 && dot > 0 ? rel[..dot] : rel;
    }
}
