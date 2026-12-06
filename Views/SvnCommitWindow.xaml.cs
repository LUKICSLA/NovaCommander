using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using NovaCommander.Mvvm;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

public sealed class CommitRow : ObservableObject
{
    private bool _checked;
    public required string Path { get; init; }
    public required string Relative { get; init; }
    public required SvnState State { get; init; }
    public bool IsDirectory { get; init; }
    public string StateText => SvnService.Describe(State);
    public bool Checked { get => _checked; set => Set(ref _checked, value); }
}

/// <summary>Commits selected changes; adds unversioned and deletes missing items</summary>
public partial class SvnCommitWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<string> _paths;
    private readonly string _wcRoot;
    private readonly List<CommitRow> _all = new();
    private readonly ObservableCollection<CommitRow> _view = new();

    public SvnCommitWindow(MainViewModel vm, IReadOnlyList<string> paths, string wcRoot)
    {
        InitializeComponent();
        _vm = vm;
        _paths = paths;
        _wcRoot = wcRoot;
        Files.ItemsSource = _view;
        TargetText.Text = paths.Count == 1 ? paths[0] : $"{paths.Count} items in {wcRoot}";
        foreach (var m in vm.Settings.SvnMessages) HistoryBox.Items.Add(m.Split('\n')[0]);
        HistoryBox.IsEnabled = vm.Settings.SvnMessages.Count > 0;
        Loaded += async (_, _) => { MessageInput.Focus(); await LoadAsync(); };
    }

    private async Task LoadAsync()
    {
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _paths)
            {
                foreach (var e in await SvnService.StatusAsync(p, includeIgnored: false))
                {
                    var state = e.TreeConflict ? SvnState.Conflicted : e.State is SvnState.Normal or SvnState.None ? e.PropState : e.State;
                    if (state is SvnState.Normal or SvnState.None or SvnState.External or SvnState.Ignored) continue;
                    if (!seen.Add(e.Path)) continue;
                    _all.Add(new CommitRow
                    {
                        Path = e.Path,
                        Relative = System.IO.Path.GetRelativePath(_wcRoot, e.Path),
                        State = state,
                        IsDirectory = e.IsDirectory,
                        Checked = state != SvnState.Unversioned
                    });
                }
            }
            _all.Sort((a, b) => string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase));
            ApplyFilter();
            LoadingText.Visibility = Visibility.Collapsed;
            if (_all.Count == 0) { LoadingText.Text = "Nothing to commit."; LoadingText.Visibility = Visibility.Visible; }
        }
        catch (Exception ex)
        {
            LoadingText.Text = "⚠ " + ex.Message;
        }
        UpdateButton();
    }

    private void ApplyFilter()
    {
        _view.Clear();
        foreach (var r in _all)
            if (r.State != SvnState.Unversioned || UnversionedCheck.IsChecked == true) _view.Add(r);
    }

    private void UpdateButton()
    {
        int n = _all.Count(r => r.Checked && (r.State != SvnState.Unversioned || UnversionedCheck.IsChecked == true));
        CommitButton.IsEnabled = n > 0 && MessageInput.Text.Trim().Length > 0;
        CommitButton.Content = n > 0 ? $"Commit ({n})" : "Commit";
    }

    private void OnFilter(object sender, RoutedEventArgs e) { ApplyFilter(); UpdateButton(); }
    private void OnCheck(object sender, RoutedEventArgs e) => UpdateButton();
    private void OnMessageChanged(object sender, TextChangedEventArgs e) => UpdateButton();
    private void OnAll(object sender, RoutedEventArgs e) { foreach (var r in _view) r.Checked = true; UpdateButton(); }
    private void OnNone(object sender, RoutedEventArgs e) { foreach (var r in _view) r.Checked = false; UpdateButton(); }

    private void OnHistory(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryBox.SelectedIndex >= 0 && HistoryBox.SelectedIndex < _vm.Settings.SvnMessages.Count)
            MessageInput.Text = _vm.Settings.SvnMessages[HistoryBox.SelectedIndex];
    }

    private async void OnDiff(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is not CommitRow { IsDirectory: false } r) return;
        if (r.State is SvnState.Modified or SvnState.Conflicted or SvnState.Replaced) await _vm.SvnDiffFileAsync(r.Path, _wcRoot);
        else if (File.Exists(r.Path)) _vm.Dialogs.QuickView(r.Path);
    }

    private async void OnCommit(object sender, RoutedEventArgs e)
    {
        var selected = _view.Where(r => r.Checked).ToList();
        var message = MessageInput.Text.Trim();
        if (selected.Count == 0 || message.Length == 0) return;
        CommitButton.IsEnabled = false;
        StatusText.Text = "Preparing...";
        try
        {
            var targets = await SvnService.PrepareCommitAsync(_wcRoot,
                selected.Select(r => new SvnService.CommitSelection(r.Path, r.IsDirectory, r.State)).ToList());

            StatusText.Text = $"Committing {targets.Count} items...";
            var result = await _vm.SvnRunAsync(_wcRoot, (c, t) => SvnService.CommitAsync(targets, message, c, t, CancellationToken.None));
            if (!result.Ok) throw new SvnException(result);

            var hist = _vm.Settings.SvnMessages;
            hist.Remove(message);
            hist.Insert(0, message);
            if (hist.Count > 20) hist.RemoveRange(20, hist.Count - 20);
            _vm.Settings.Save();

            _vm.Active.Notice = result.Revision is { } rev ? $"Committed revision {rev}" : "Commit finished";
            _vm.RefreshCommand.Execute(null);
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = "⚠ Commit failed";
            ModernDialog.Show(this, "Commit failed", ex.Message, null, 0, 0, "OK");
            CommitButton.IsEnabled = true;
            _vm.RefreshCommand.Execute(null);
        }
    }
}
