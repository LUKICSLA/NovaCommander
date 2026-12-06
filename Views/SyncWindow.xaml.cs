using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NovaCommander.Services;
using NovaCommander.ViewModels;

namespace NovaCommander.Views;

/// <summary>Folder sync by date/size or content, direction per file</summary>
public partial class SyncWindow : ToolWindow
{
    private readonly MainViewModel _vm;
    private List<SyncItem> _items = new();
    private ICollectionView? _view;
    private CancellationTokenSource? _cts;

    public SyncWindow(MainViewModel vm, string left, string right)
    {
        InitializeComponent();
        _vm = vm;
        LeftBox.Text = left;
        RightBox.Text = right;
        foreach (var cb in new[] { ShowL2R, ShowR2L, ShowEq, ShowConflict }) cb.Click += (_, _) => _view?.Refresh();
        Closed += (_, _) => _cts?.Cancel();
    }

    private bool Visible(object o) => o is SyncItem s && s.Action switch
    {
        SyncAction.LeftToRight => ShowL2R.IsChecked == true,
        SyncAction.RightToLeft => ShowR2L.IsChecked == true,
        SyncAction.Equal => ShowEq.IsChecked == true,
        _ => ShowConflict.IsChecked == true || s.Original == SyncAction.Conflict
    };

    private async void OnCompare(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        string l = LeftBox.Text.Trim(), r = RightBox.Text.Trim();
        if (!Directory.Exists(l) || !Directory.Exists(r)) { StatusText.Text = "⚠ Both folders must exist."; return; }
        _cts = new CancellationTokenSource();
        CompareButton.Content = "Stop";
        StatusText.Text = "Comparing...";
        var sw = Stopwatch.StartNew();
        try
        {
            _items = await SyncService.CompareAsync(l, r, SubdirsCheck.IsChecked == true, ContentCheck.IsChecked == true,
                IgnoreDateCheck.IsChecked == true, _cts.Token);
            _view = CollectionViewSource.GetDefaultView(_items);
            _view.Filter = Visible;
            List.ItemsSource = _view;
            UpdateSummary($" ({sw.Elapsed.TotalSeconds:0.0} s)");
        }
        catch (OperationCanceledException) { StatusText.Text = "Cancelled."; }
        catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message; }
        CompareButton.Content = "Compare";
        _cts = null;
    }

    private void UpdateSummary(string suffix = "")
    {
        int l2r = _items.Count(i => i.Action == SyncAction.LeftToRight), r2l = _items.Count(i => i.Action == SyncAction.RightToLeft);
        int eq = _items.Count(i => i.Action == SyncAction.Equal), conf = _items.Count(i => i.Action == SyncAction.Conflict);
        StatusText.Text = $"-> {l2r}   <- {r2l}   = {eq}   != {conf}   •   {Format.Items(_items.Count)}{suffix}";
        SyncButton.IsEnabled = l2r + r2l > 0;
    }

    private void OnCycle(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SyncItem s })
        {
            s.Cycle();
            UpdateSummary();
        }
    }

    private async void OnSync(object sender, RoutedEventArgs e)
    {
        string l = LeftBox.Text.Trim(), r = RightBox.Text.Trim();
        var pairs = _items.Where(i => i.Action is SyncAction.LeftToRight or SyncAction.RightToLeft)
            .Select(i => i.Action == SyncAction.LeftToRight
                ? (Path.Combine(l, i.Relative), Path.Combine(r, i.Relative))
                : (Path.Combine(r, i.Relative), Path.Combine(l, i.Relative)))
            .ToList();
        if (pairs.Count == 0) return;
        if (ModernDialog.Show(this, "Synchronize", $"Copy {Format.Items(pairs.Count)}? Older versions in the destination will be overwritten.",
                null, 0, 1, "Synchronize", "Cancel").Index != 0) return;

        SyncButton.IsEnabled = false;
        var job = new FileJob(JobKind.Copy, $"Synchronizing {Format.Items(pairs.Count)}");
        await _vm.RunJobAsync(job, _vm.Operations.CopyPairsAsync(job, pairs, (_, _) => Task.FromResult(ConflictChoice.OverwriteAll)));
        StatusText.Text = job.HasErrors ? $"Finished with errors ({job.Errors.Count})" : "✓ Synchronized";
        _vm.RefreshCommand.Execute(null);
        OnCompare(this, new RoutedEventArgs());
    }
}
