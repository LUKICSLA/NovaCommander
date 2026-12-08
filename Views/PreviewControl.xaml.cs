using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NovaCommander.Native;
using NovaCommander.Services;
using NovaCommander.Services.Arma;
using NovaCommander.Services.Vfs;

namespace NovaCommander.Views;

/// <summary>Viewer for images, text, hex, audio/video, archives and folders; used by F3 and the quick view pane</summary>
public partial class PreviewControl : UserControl
{
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".jfif", ".heic", ".heif", ".avif", ".jxr", ".dds" };
    private static readonly HashSet<string> MediaExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".mp4", ".m4v", ".wmv", ".avi", ".mov", ".mkv", ".webm", ".3gp", ".mpg", ".mpeg" };
    /// <summary>Binary formats Windows usually has a thumbnail for</summary>
    private static readonly HashSet<string> ShellPreviewExt = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".docx", ".doc", ".xlsx", ".pptx", ".odt", ".psd", ".svg", ".ttf", ".otf", ".cr2", ".nef", ".arw", ".dng", ".exe", ".dll", ".msi", ".lnk" };

    private CancellationTokenSource? _cts;
    private string? _path;
    private bool _fit = true;
    private int _codePage;
    private readonly DispatcherTimer _mediaTimer;
    private bool _playing;
    private bool _suppressEncoding;

    public PreviewControl()
    {
        InitializeComponent();
        _suppressEncoding = true;
        EncodingBox.ItemsSource = TextPreview.Encodings;
        EncodingBox.SelectedIndex = 0;
        _suppressEncoding = false;
        _mediaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _mediaTimer.Tick += (_, _) => UpdateMediaTime();
        PreviewKeyDown += OnKey;
        Unloaded += (_, _) => StopMedia();
    }

    /// <summary>Path being shown (null = nothing)</summary>
    public string? CurrentPath => _path;

    // ===================================================================== loading
    public async Task ShowAsync(string? path)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _path = path;
        ResetView();
        if (path is null) { MessageText.Text = "Nothing to preview"; return; }

        TitleText.Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;
        MessageText.Text = "Loading...";
        try
        {
            if (Directory.Exists(path)) { await ShowFolderAsync(path, cts.Token); return; }
            var fi = new FileInfo(path);
            if (!fi.Exists) { MessageText.Text = "The file does not exist"; return; }
            InfoText.Text = $"{Format.Size(fi.Length)}  •  {Format.Date(fi.LastWriteTime)}  •  {path}";

            string ext = fi.Extension;
            if (ImageExt.Contains(ext) && await ShowImageAsync(path, cts.Token)) return;
            if (cts.IsCancellationRequested) return;
            if (MediaExt.Contains(ext)) { ShowMedia(path); return; }
            if (ArchiveVfs.IsSupported(path)) { await ShowArchiveAsync(path, cts.Token); return; }
            if ((ext.Equals(".paa", StringComparison.OrdinalIgnoreCase) || ext.Equals(".pac", StringComparison.OrdinalIgnoreCase))
                && await ShowPaaAsync(path, cts.Token)) return;
            if (ShellPreviewExt.Contains(ext) && await ShowShellThumbnailAsync(path, cts.Token)) return;
            await ShowTextAsync(path, TextPreview.DefaultTextLimit, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts == _cts) { ResetView(); MessageText.Text = "The file could not be loaded:\n" + ex.Message; }
        }
    }

    public void Clear()
    {
        _cts?.Cancel();
        _path = null;
        ResetView();
        TitleText.Text = "";
    }

    private void ResetView()
    {
        StopMedia();
        ImageScroll.Visibility = TextView.Visibility = Media.Visibility = Visibility.Collapsed;
        ImageTools.Visibility = TextTools.Visibility = MediaTools.Visibility = LoadAllButton.Visibility = Visibility.Collapsed;
        FindBar.Visibility = Visibility.Collapsed;
        ImageView.Source = null;
        TextView.Text = "";
        MessageText.Text = "";
        MessageText.ClearValue(FontFamilyProperty);
        InfoText.Text = "";
    }

    /// <summary>Arma texture: converted to PNG by ImageToPAA (cached in %TEMP%)</summary>
    private async Task<bool> ShowPaaAsync(string path, CancellationToken ct)
    {
        string? png;
        try { png = await ArmaTools.PaaPreviewAsync(path, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MessageText.Text = "The texture could not be converted:\n" + ex.Message;
            return true;
        }
        if (png is null)
        {
            MessageText.Text = "PAA textures are previewed with ImageToPAA from Arma 3 Tools (free on Steam: Library > Tools).";
            return true;
        }
        if (ct.IsCancellationRequested || !await ShowImageAsync(png, ct)) return false;
        InfoText.Text += "  •  PAA texture (via ImageToPAA)";
        return true;
    }

    private async Task<bool> ShowImageAsync(string path, CancellationToken ct)
    {
        int decodeWidth = (int)Math.Min(3840, SystemParameters.PrimaryScreenWidth * 2);
        BitmapSource? img;
        try
        {
            img = await Task.Run(() =>
            {
                var bmp = new BitmapImage();
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = decodeWidth; // decode at the needed resolution only -> less RAM
                bmp.StreamSource = fs;
                bmp.EndInit();
                bmp.Freeze();
                return (BitmapSource)bmp;
            }, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // no WPF codec (e.g. HEIC without the extension): ask the shell
            img = await Task.Run(() => ShellThumbnail.Get(path, 1024, thumbnailOnly: true), ct);
            if (img is null) return false;
        }
        if (ct.IsCancellationRequested) return true;
        ImageView.Source = img;
        SetFit(true);
        ImageScroll.Visibility = Visibility.Visible;
        ImageTools.Visibility = Visibility.Visible;
        MessageText.Text = "";
        InfoText.Text += $"  •  {img.PixelWidth}x{img.PixelHeight}";
        return true;
    }

    private async Task<bool> ShowShellThumbnailAsync(string path, CancellationToken ct)
    {
        var img = await Task.Run(() => ShellThumbnail.Get(path, 1024, thumbnailOnly: true), ct);
        if (img is null || ct.IsCancellationRequested) return false;
        ImageView.Source = img;
        SetFit(true);
        ImageScroll.Visibility = Visibility.Visible;
        MessageText.Text = "";
        InfoText.Text += "  •  Windows preview - Enter opens the file";
        return true;
    }

    private async Task ShowTextAsync(string path, long limit, CancellationToken ct)
    {
        int cp = _codePage;
        var r = await Task.Run(() => TextPreview.Load(path, cp, limit, ct), ct);
        if (ct.IsCancellationRequested) return;
        TextView.Text = r.Text + (r.Truncated ? $"\n\n- showing the first {Format.Size(r.IsHex ? TextPreview.HexLimit : limit)} -" : "");
        TextView.WordWrap = WrapCheck.IsChecked == true && !r.IsHex;
        TextView.ShowLineNumbers = !r.IsHex;
        TextView.SyntaxHighlighting = r.IsHex ? null : r.Note is not null ? Syntax.For("config.cpp") : Syntax.For(path);
        TextView.ScrollToHome();
        TextView.Visibility = Visibility.Visible;
        TextTools.Visibility = Visibility.Visible;
        LoadAllButton.Visibility = r.Truncated && !r.IsHex ? Visibility.Visible : Visibility.Collapsed;
        MessageText.Text = "";
        InfoText.Text += r.IsHex ? "  •  binary (hex)" : r.Note is { } note ? "  •  " + note : $"  •  {r.Encoding.WebName.ToUpperInvariant()}";
    }

    private async Task ShowArchiveAsync(string path, CancellationToken ct)
    {
        var text = await Task.Run(async () =>
        {
            try
            {
                using var a = ArchiveVfs.Open(path);
                var entries = await a.WalkAsync(a.Root, ct);
                var files = entries.Where(e => !e.IsDirectory).ToList();
                var sb = new StringBuilder();
                sb.Append($"{Format.Number(files.Count)} files, {Format.Number(entries.Count - files.Count)} folders, {Format.Size(files.Sum(e => e.Length))} unpacked\n\n");
                foreach (var e in entries.OrderBy(e => e.Relative, StringComparer.OrdinalIgnoreCase).Take(5000))
                    sb.Append(e.IsDirectory ? "      <folder>" : Format.Size(e.Length).PadLeft(14)).Append("   ").Append(e.Relative.Replace('\\', '/')).Append(e.IsDirectory ? "/" : "").Append('\n');
                if (entries.Count > 5000) sb.Append($"\n... and {Format.Number(entries.Count - 5000)} more");
                return sb.ToString();
            }
            catch (ArchivePasswordException) { return "The archive is password protected - press Enter to open it and type the password."; }
        }, ct);
        if (ct.IsCancellationRequested) return;
        TextView.Text = text;
        TextView.WordWrap = false;
        TextView.ShowLineNumbers = false;
        TextView.SyntaxHighlighting = null;
        TextView.Visibility = Visibility.Visible;
        MessageText.Text = "";
        InfoText.Text += "  •  archive contents (Enter opens it)";
    }

    private async Task ShowFolderAsync(string path, CancellationToken ct)
    {
        var text = await Task.Run(() =>
        {
            var sb = new StringBuilder();
            var usage = FileIndex.Instance.Usage(path);
            if (usage is not null)
            {
                long total = usage.Sum(u => u.Size);
                sb.Append($"{Format.Size(total)} in {Format.Number(usage.Sum(u => u.Files))} files  •  {usage.Count} items here\n\nLargest items:\n\n");
                foreach (var u in usage.OrderByDescending(u => u.Size).Take(25))
                    sb.Append(Format.Size(u.Size).PadLeft(12)).Append("  ")
                      .Append(total > 0 ? $"{u.Size * 100.0 / total,5:0.0} %  " : "         ")
                      .Append(u.Name).Append(u.IsDirectory ? "\\" : "").Append('\n');
                return sb.ToString();
            }
            var items = DirectoryReader.Read(path, true, ct);
            long size = DirectoryReader.DirectorySize(path, ct);
            sb.Append($"{Format.Size(size)}  •  {items.Count(i => i.IsDirectory)} folders, {items.Count(i => !i.IsDirectory)} files here\n\n");
            foreach (var i in items.OrderByDescending(i => i.IsDirectory).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(200))
                sb.Append(i.IsDirectory ? "      <folder>" : Format.Size(i.Size).PadLeft(14)).Append("   ").Append(i.Name).Append('\n');
            return sb.ToString();
        }, ct);
        if (ct.IsCancellationRequested) return;
        TextView.Text = text;
        TextView.WordWrap = false;
        TextView.ShowLineNumbers = false;
        TextView.SyntaxHighlighting = null;
        TextView.Visibility = Visibility.Visible;
        MessageText.Text = "";
        InfoText.Text = path;
    }

    // ===================================================================== image zoom
    private void SetFit(bool fit)
    {
        _fit = fit;
        ImageScale.ScaleX = ImageScale.ScaleY = 1;
        ImageView.Stretch = fit ? System.Windows.Media.Stretch.Uniform : System.Windows.Media.Stretch.None;
        ImageScroll.HorizontalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ImageScroll.VerticalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ZoomButton.Content = fit ? "100 %" : "Fit";
    }

    private void OnZoomToggle(object sender, RoutedEventArgs e) => SetFit(!_fit);

    private void OnImageWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || ImageView.Source is null) return;
        if (_fit) SetFit(false);
        double s = Math.Clamp(ImageScale.ScaleX * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.05, 20);
        ImageScale.ScaleX = ImageScale.ScaleY = s;
        ZoomButton.Content = $"{s * 100:0} %";
        e.Handled = true;
    }

    // ===================================================================== text tools
    private void OnWrap(object sender, RoutedEventArgs e) => TextView.WordWrap = WrapCheck.IsChecked == true;

    private void OnEncodingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEncoding || EncodingBox.SelectedItem is not TextPreview.EncodingChoice c) return;
        _codePage = c.CodePage;
        if (_path is not null && File.Exists(_path) && TextView.Visibility == Visibility.Visible) _ = ReloadTextAsync(TextPreview.DefaultTextLimit);
    }

    private void OnLoadAll(object sender, RoutedEventArgs e) => _ = ReloadTextAsync(200L * 1024 * 1024);

    private async Task ReloadTextAsync(long limit)
    {
        if (_path is null) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var fi = new FileInfo(_path);
        InfoText.Text = $"{Format.Size(fi.Length)}  •  {Format.Date(fi.LastWriteTime)}  •  {_path}";
        try { await ShowTextAsync(_path, limit, cts.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MessageText.Text = ex.Message; }
    }

    private void OnShowFind(object sender, RoutedEventArgs e) => ShowFind();

    private void ShowFind()
    {
        if (TextView.Visibility != Visibility.Visible) return;
        FindBar.Visibility = Visibility.Visible;
        if (TextView.SelectedText.Length is > 0 and < 100) FindBox.Text = TextView.SelectedText;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void OnHideFind(object sender, RoutedEventArgs e) { FindBar.Visibility = Visibility.Collapsed; TextView.Focus(); }
    private void OnFindNext(object sender, RoutedEventArgs e) => FindNext(true);
    private void OnFindPrev(object sender, RoutedEventArgs e) => FindNext(false);

    private void FindNext(bool forward)
    {
        string q = FindBox.Text;
        if (q.Length == 0) return;
        int from = forward ? TextView.SelectionStart + Math.Max(TextView.SelectionLength, 0) : TextView.SelectionStart;
        int i = TextPreview.Find(TextView.Text, q, from, forward);
        if (i < 0) { FindStatus.Text = "Not found"; return; }
        TextView.Focus();
        TextView.Select(i, q.Length);
        TextView.ScrollToLine(TextView.Document.GetLineByOffset(i).LineNumber);
        FindStatus.Text = $"{TextPreview.CountMatches(TextView.Text, q)} matches";
    }

    private void OnFindKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FindNext(Keyboard.Modifiers != ModifierKeys.Shift); e.Handled = true; }
        else if (e.Key == Key.Escape) { OnHideFind(this, e); e.Handled = true; }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox { Name: "FindBox" }) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { ShowFind(); e.Handled = true; }
        else if (e.Key == Key.F3 && FindBar.Visibility == Visibility.Visible) { FindNext(Keyboard.Modifiers != ModifierKeys.Shift); e.Handled = true; }
        else if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.None && TextView.Visibility == Visibility.Visible)
        { WrapCheck.IsChecked = WrapCheck.IsChecked != true; OnWrap(this, e); e.Handled = true; }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.None && ImageScroll.Visibility == Visibility.Visible) { SetFit(!_fit); e.Handled = true; }
        else if (e.Key == Key.Space && Media.Visibility == Visibility.Visible) { OnPlayPause(this, e); e.Handled = true; }
    }

    // ===================================================================== media
    private void ShowMedia(string path)
    {
        Media.Source = new Uri(path);
        Media.Visibility = Visibility.Visible;
        MediaTools.Visibility = Visibility.Visible;
        MessageText.Text = "";
        Media.Play();
        _playing = true;
        PlayButton.Content = "";
        _mediaTimer.Start();
    }

    private void StopMedia()
    {
        _mediaTimer.Stop();
        try { Media.Stop(); Media.Source = null; } catch { }
        _playing = false;
    }

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (Media.Source is null) return;
        if (_playing) Media.Pause(); else Media.Play();
        _playing = !_playing;
        PlayButton.Content = _playing ? "" : "";
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (Media.NaturalDuration.HasTimeSpan) SeekBar.Maximum = Media.NaturalDuration.TimeSpan.TotalSeconds;
        if (!Media.HasVideo) MessageText.Text = "";
        if (!Media.HasVideo) MessageText.FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont");
        if (Media.HasVideo) InfoText.Text += $"  •  {Media.NaturalVideoWidth}x{Media.NaturalVideoHeight}";
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        _playing = false;
        PlayButton.Content = "";
        Media.Position = TimeSpan.Zero;
        Media.Pause();
    }

    private void OnMediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        StopMedia();
        Media.Visibility = MediaTools.Visibility = Visibility.Collapsed;
        MessageText.Text = "This media format can't be played here:\n" + e.ErrorException.Message;
    }

    private void OnSeek(object sender, MouseButtonEventArgs e)
    {
        if (Media.Source is not null) Media.Position = TimeSpan.FromSeconds(SeekBar.Value);
    }

    private void UpdateMediaTime()
    {
        if (Media.Source is null) return;
        var pos = Media.Position;
        if (!SeekBar.IsMouseCaptureWithin) SeekBar.Value = pos.TotalSeconds;
        var total = Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        TimeText.Text = $"{pos:mm\\:ss} / {total:mm\\:ss}";
    }
}
