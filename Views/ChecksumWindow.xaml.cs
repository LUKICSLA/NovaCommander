using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using NovaCommander.Mvvm;
using NovaCommander.Services;

namespace NovaCommander.Views;

public sealed class HashRow : ObservableObject
{
    private string _state = "";
    private bool _isOk, _isBad;

    public required string Path { get; init; }
    public required string Relative { get; init; }
    public long Size { get; set; }
    public string SizeText => Format.Size(Size);
    public Dictionary<string, string> Hashes { get; } = new();
    public string State { get => _state; set => Set(ref _state, value); }
    public bool IsOk { get => _isOk; set => Set(ref _isOk, value); }
    public bool IsBad { get => _isBad; set => Set(ref _isBad, value); }
}

/// <summary>Creates and verifies checksums in parallel</summary>
public partial class ChecksumWindow : ToolWindow
{
    private readonly ObservableCollection<HashRow> _rows = new();
    private readonly Settings _settings;
    private readonly int _parallel;
    private readonly IReadOnlyList<(string Path, string Relative)>? _files;
    private readonly string _baseDir = "";
    private readonly string _suggestedName = "";
    private readonly string? _verifyFile;
    private readonly Dictionary<HashAlgo, CheckBox> _algoChecks = new();
    private CancellationTokenSource? _cts;
    private HashAlgo[] _usedAlgos = Array.Empty<HashAlgo>();
    private readonly List<HashResult> _results = new();

    private ChecksumWindow(Settings settings, int parallel)
    {
        InitializeComponent();
        _settings = settings;
        _parallel = parallel;
        Results.ItemsSource = _rows;
        Closed += (_, _) => _cts?.Cancel();
    }

    /// <summary>Create mode</summary>
    public ChecksumWindow(Settings settings, int parallel, IReadOnlyList<(string Path, string Relative)> files, string baseDir, string suggestedName)
        : this(settings, parallel)
    {
        _files = files;
        _baseDir = baseDir;
        _suggestedName = suggestedName;
        Title = $"Checksums - {Format.Items(files.Count)}";
        foreach (var a in Hashing.All)
        {
            var cb = new CheckBox { Content = a.ToString(), Margin = new Thickness(0, 0, 18, 6), IsChecked = settings.HashAlgos.Contains(a) };
            _algoChecks[a] = cb;
            AlgoPanel.Children.Add(cb);
        }
        StatusText.Text = $"{Format.Items(files.Count)} ready. Parallel: {parallel} files at once.";
        // no status column when creating
        ResultGrid.Columns.RemoveAt(2);
    }

    /// <summary>Verify mode (.md5, .sha256, .sfv, ...)</summary>
    public ChecksumWindow(Settings settings, int parallel, string checksumFile) : this(settings, parallel)
    {
        _verifyFile = checksumFile;
        Title = "Verify - " + System.IO.Path.GetFileName(checksumFile);
        Glyph = "";
        AlgoCard.Visibility = Visibility.Collapsed;
        ComparePanel.Visibility = Visibility.Collapsed;
        PerFileCheck.Visibility = Visibility.Collapsed;
        SaveButton.Visibility = Visibility.Collapsed;
        AddHashColumn("Expected", "Expected");
        Loaded += async (_, _) => await VerifyAsync();
    }

    private void AddHashColumn(string header, string key)
    {
        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new Binding($"Hashes[{key}]"));
        tb.SetValue(TextBlock.FontFamilyProperty, FindResource("MonoFont"));
        tb.SetValue(TextBlock.FontSizeProperty, 12.0);
        tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        ResultGrid.Columns.Add(new GridViewColumn
        {
            Header = header,
            Width = key is "SHA512" ? 420 : key is "SHA256" or "Expected" ? 300 : 180,
            CellTemplate = new DataTemplate { VisualTree = tb }
        });
    }

    // ===================================================================== create
    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        if (_files is null) return;
        _usedAlgos = _algoChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToArray();
        if (_usedAlgos.Length == 0) { StatusText.Text = "Select at least one algorithm."; return; }
        _settings.HashAlgos = _usedAlgos.ToList();

        while (ResultGrid.Columns.Count > 2) ResultGrid.Columns.RemoveAt(2);
        foreach (var a in _usedAlgos) AddHashColumn(a.ToString(), a.ToString());
        _rows.Clear();
        _results.Clear();
        CopyButton.IsEnabled = SaveButton.IsEnabled = false;
        foreach (var cb in _algoChecks.Values) cb.IsEnabled = false;

        _cts = new CancellationTokenSource();
        StartButton.Content = "Stop";
        long total = 0;
        foreach (var f in _files) { try { total += new FileInfo(f.Path).Length; } catch { } }

        long done = 0;
        var queue = new ConcurrentQueue<HashResult>();
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => Flush(queue, Interlocked.Read(ref done), total, sw.Elapsed);
        timer.Start();
        bool cancelled = false;
        try
        {
            await ChecksumService.ComputeAsync(_files, _usedAlgos, _parallel, queue.Enqueue, n => Interlocked.Add(ref done, n), _cts.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }
        timer.Stop();
        Flush(queue, done, total, sw.Elapsed);

        int errors = _results.Count(r => r.Error is not null);
        StatusText.Text = cancelled ? "Cancelled."
            : $"Done: {Format.Items(_results.Count)} in {sw.Elapsed.TotalSeconds:0.0} s" + (errors > 0 ? $", errors: {errors}" : "");
        SpeedText.Text = sw.Elapsed.TotalSeconds > 0.2 ? "average " + Format.Speed(total / sw.Elapsed.TotalSeconds) : "";
        Progress.Value = cancelled ? Progress.Value : 100;
        StartButton.Content = "Calculate again";
        foreach (var cb in _algoChecks.Values) cb.IsEnabled = true;
        CopyButton.IsEnabled = SaveButton.IsEnabled = _results.Count > 0;
        _cts = null;
        OnCompareChanged(this, null!);
    }

    private void Flush(ConcurrentQueue<HashResult> q, long done, long total, TimeSpan elapsed)
    {
        while (q.TryDequeue(out var r))
        {
            _results.Add(r);
            var row = new HashRow { Path = r.Path, Relative = r.Relative, Size = r.Size };
            foreach (var (a, h) in r.Hashes) row.Hashes[a.ToString()] = h;
            if (r.Error is not null) { row.Hashes[_usedAlgos[0].ToString()] = "⚠ " + r.Error; row.IsBad = true; }
            _rows.Add(row);
        }
        Progress.Value = total > 0 ? done * 100.0 / total : 0;
        StatusText.Text = $"{Format.Size(done)} / {Format.Size(total)}  •  {_results.Count} / {_files?.Count ?? 0} files";
        SpeedText.Text = elapsed.TotalSeconds > 0.3 ? Format.Speed(done / elapsed.TotalSeconds) : "";
    }

    private void OnCompareChanged(object sender, TextChangedEventArgs e)
    {
        var h = CompareBox.Text.Trim().ToLowerInvariant().Replace(" ", "");
        if (h.Length == 0) { CompareResult.Text = ""; return; }
        foreach (var r in _rows) { r.IsOk = false; }
        var match = _rows.FirstOrDefault(r => r.Hashes.Values.Any(v => v.Equals(h, StringComparison.OrdinalIgnoreCase)));
        if (match is not null)
        {
            match.IsOk = true;
            Results.SelectedItem = match;
            Results.ScrollIntoView(match);
            CompareResult.Text = "✓ Match: " + match.Relative;
            CompareResult.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        }
        else
        {
            CompareResult.Text = _rows.Count > 0 ? "✗ No match" : "";
            CompareResult.Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush");
        }
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        var text = _verifyFile is not null
            ? string.Join("\r\n", _rows.Select(r => $"{r.State,-14} {r.Relative}"))
            : string.Join("\r\n", _usedAlgos.Select(a => $"[{a}]\r\n" + ChecksumService.Format(_results, a)));
        try { Clipboard.SetText(text); StatusText.Text = "Copied to clipboard."; } catch { }
    }

    private void OnCopyRow(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not HashRow r) return;
        var text = r.Hashes.Count == 1 ? r.Hashes.Values.First() : string.Join("\r\n", r.Hashes.Select(kv => $"{kv.Key}: {kv.Value}"));
        try { Clipboard.SetText(text); } catch { }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var written = new List<string>();
        try
        {
            foreach (var a in _usedAlgos)
            {
                if (PerFileCheck.IsChecked == true)
                {
                    foreach (var r in _results.Where(r => r.Error is null))
                    {
                        var target = r.Path + Hashing.Extension(a);
                        var single = new HashResult { Path = r.Path, Relative = System.IO.Path.GetFileName(r.Path), Size = r.Size };
                        single.Hashes[a] = r.Hashes[a];
                        File.WriteAllText(target, ChecksumService.Format(new[] { single }, a));
                        written.Add(target);
                    }
                }
                else
                {
                    var target = System.IO.Path.Combine(_baseDir, _suggestedName + Hashing.Extension(a));
                    if (File.Exists(target) && ModernDialog.Show(this, "File exists", target + "\nOverwrite?", null, 1, 1, "Overwrite", "Skip").Index != 0)
                        continue;
                    File.WriteAllText(target, ChecksumService.Format(_results, a));
                    written.Add(target);
                }
            }
            StatusText.Text = written.Count == 1 ? "Saved: " + written[0] : $"Files saved: {written.Count}";
        }
        catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message; }
    }

    // ===================================================================== verify
    private async Task VerifyAsync()
    {
        List<VerifyItem> items;
        try { items = ChecksumService.Parse(_verifyFile!); }
        catch (Exception ex) { StatusText.Text = "⚠ " + ex.Message; return; }
        if (items.Count == 0) { StatusText.Text = "The file contains no recognized entries."; return; }

        foreach (var it in items)
        {
            var row = new HashRow { Path = it.FullPath, Relative = it.Relative, State = "waiting..." };
            row.Hashes["Expected"] = it.Expected;
            try { row.Size = new FileInfo(it.FullPath).Length; } catch { }
            _rows.Add(row);
        }

        _cts = new CancellationTokenSource();
        long total = _rows.Sum(r => r.Size), done = 0;
        int ok = 0, bad = 0, missing = 0;
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            long d = Interlocked.Read(ref done);
            Progress.Value = total > 0 ? d * 100.0 / total : 0;
            StatusText.Text = $"Verifying...  OK: {ok}   Failed: {bad}   Missing: {missing}";
            SpeedText.Text = sw.Elapsed.TotalSeconds > 0.3 ? Format.Speed(d / sw.Elapsed.TotalSeconds) : "";
        };
        timer.Start();
        var pairs = items.Zip(_rows).ToList();
        try
        {
            await Parallel.ForEachAsync(pairs, new ParallelOptions { MaxDegreeOfParallelism = _parallel, CancellationToken = _cts.Token }, async (p, t) =>
            {
                var (it, row) = p;
                if (!File.Exists(it.FullPath))
                {
                    Interlocked.Increment(ref missing);
                    _ = Dispatcher.BeginInvoke(() => { row.State = "MISSING"; row.IsBad = true; });
                    return;
                }
                var r = await ChecksumService.HashFileAsync(it.FullPath, it.Relative, new[] { it.Algo }, n => Interlocked.Add(ref done, n), t);
                bool good = r.Error is null && r.Hashes[it.Algo].Equals(it.Expected, StringComparison.OrdinalIgnoreCase);
                if (good) Interlocked.Increment(ref ok); else Interlocked.Increment(ref bad);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    row.State = good ? "OK" : r.Error is not null ? "READ ERROR" : "MISMATCH";
                    row.IsOk = good;
                    row.IsBad = !good;
                });
            });
        }
        catch (OperationCanceledException) { }
        timer.Stop();
        Progress.Value = 100;
        StatusText.Text = bad + missing == 0
            ? $"✓ All {ok} files are OK ({sw.Elapsed.TotalSeconds:0.0} s)"
            : $"OK: {ok}   Mismatch: {bad}   Missing: {missing}";
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource(bad + missing == 0 ? "SuccessBrush" : "ErrorBrush");
        CopyButton.IsEnabled = true;
        _cts = null;
    }
}
