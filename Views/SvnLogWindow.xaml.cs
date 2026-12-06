using System.Windows;
using System.Windows.Controls;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

/// <summary>SVN log; double-click a file = diff against the previous revision</summary>
public partial class SvnLogWindow : ToolWindow
{
    private const int PageSize = 100;
    private readonly MainViewModel _vm;
    private readonly string _target;
    private readonly List<SvnLogEntry> _entries = new();
    private string _key = "";
    private string _repoRoot = "";
    private bool _finished;

    public SvnLogWindow(MainViewModel vm, string target)
    {
        InitializeComponent();
        _vm = vm;
        _target = target;
        TargetText.Text = target;
        Title = "SVN Log - " + System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(target));
        Loaded += async (_, _) => await LoadAsync(null);
    }

    private async Task LoadAsync(long? from)
    {
        MoreButton.IsEnabled = false;
        LoadingText.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (_repoRoot.Length == 0)
            {
                var info = await SvnService.InfoAsync(_target);
                _repoRoot = info?.RepositoryRoot ?? "";
                _key = info?.WcRoot is { Length: > 0 } w ? w : _repoRoot;
            }
            var page = await _vm.SvnAuthAsync(_key, (c, t) => SvnService.LogAsync(_target, PageSize + (from is null ? 0 : 1), from, c, t));
            if (from is not null && page.Count > 0 && page[0].Revision == from) page.RemoveAt(0);
            _entries.AddRange(page);
            _finished = page.Count < PageSize;
            ApplyFilter();
            LoadingText.Visibility = Visibility.Collapsed;
            StatusText.Text = $"{_entries.Count} revisions" + (_finished ? " (full history)" : "");
            if (Revisions.SelectedIndex < 0 && Revisions.Items.Count > 0) Revisions.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            LoadingText.Text = "⚠ " + ex.Message;
            LoadingText.Visibility = Visibility.Visible;
        }
        MoreButton.IsEnabled = !_finished;
    }

    private void ApplyFilter()
    {
        var f = FilterBox.Text.Trim();
        Revisions.ItemsSource = f.Length == 0 ? _entries.ToList() : _entries.Where(e =>
            e.Message.Contains(f, StringComparison.OrdinalIgnoreCase) ||
            e.Author.Contains(f, StringComparison.OrdinalIgnoreCase) ||
            e.Revision.ToString() == f ||
            e.Paths.Any(p => p.Path.Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private void OnFilter(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void OnMore(object sender, RoutedEventArgs e)
    {
        if (_entries.Count > 0) await LoadAsync(_entries[^1].Revision);
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (Revisions.SelectedItem is not SvnLogEntry entry) return;
        MessageText.Text = $"r{entry.Revision}  •  {entry.Author}  •  {Format.DateLong(entry.Date)}\n\n{entry.Message}";
        Paths.ItemsSource = entry.Paths;
    }

    private async void OnPathDiff(object sender, RoutedEventArgs e)
    {
        if (Revisions.SelectedItem is not SvnLogEntry entry || Paths.SelectedItem is not SvnChangedPath p) return;
        if (p.Kind == "dir" || _repoRoot.Length == 0) return;
        var url = _repoRoot.TrimEnd('/') + p.Path;
        StatusText.Text = "Downloading revisions...";
        try
        {
            if (p.Action == "M" || p.Action == "R")
            {
                var older = await _vm.SvnAuthAsync(_key, (c, t) => SvnService.CatToTempAsync($"{url}@{entry.Revision}", (entry.Revision - 1).ToString(), c, t));
                var newer = await _vm.SvnAuthAsync(_key, (c, t) => SvnService.CatToTempAsync($"{url}@{entry.Revision}", entry.Revision.ToString(), c, t));
                _vm.Dialogs.ShowDiff(older, newer);
            }
            else if (p.Action == "A")
            {
                var file = await _vm.SvnAuthAsync(_key, (c, t) => SvnService.CatToTempAsync($"{url}@{entry.Revision}", entry.Revision.ToString(), c, t));
                _vm.Dialogs.QuickView(file);
            }
            else if (p.Action == "D")
            {
                var file = await _vm.SvnAuthAsync(_key, (c, t) => SvnService.CatToTempAsync($"{url}@{entry.Revision - 1}", (entry.Revision - 1).ToString(), c, t));
                _vm.Dialogs.QuickView(file);
            }
            StatusText.Text = $"{_entries.Count} revisions";
        }
        catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message.Split('\n')[0]; }
    }
}
