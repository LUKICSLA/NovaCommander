using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NovaCommander.Services;

namespace NovaCommander.Views;

/// <summary>F3: quick view of images, text and hex, loaded off the UI thread</summary>
public partial class QuickViewWindow : Window
{
    private const int MaxTextBytes = 2 * 1024 * 1024;
    private const int MaxHexBytes = 64 * 1024;

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".jfif", ".heic" };

    private readonly string _path;

    public QuickViewWindow(string path)
    {
        InitializeComponent();
        _path = path;
        FileTitle.Text = Path.GetFileName(path);
        Title = Path.GetFileName(path);
        PreviewKeyDown += (_, e) => { if (e.Key is Key.Escape or Key.F3 or Key.Q) Close(); };
        Loaded += async (_, _) => await LoadAsync();
        SourceInitialized += (_, _) =>
            Native.Win32.ApplyWindowStyle(new System.Windows.Interop.WindowInteropHelper(this).Handle, ThemeManager.IsDark);
    }

    private async Task LoadAsync()
    {
        try
        {
            var fi = new FileInfo(_path);
            InfoText.Text = $"{Format.Size(fi.Length)}  •  {Format.Date(fi.LastWriteTime)}  •  {_path}";

            if (ImageExt.Contains(fi.Extension))
            {
                int decodeWidth = (int)Math.Min(2560, SystemParameters.PrimaryScreenWidth * 1.5);
                var img = await Task.Run(() =>
                {
                    var bmp = new BitmapImage();
                    using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = decodeWidth;   // decode at the needed resolution only -> less RAM
                    bmp.StreamSource = fs;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                });
                ImageView.Source = img;
                ImageView.Visibility = Visibility.Visible;
                InfoText.Text += $"  •  {img.PixelWidth}x{img.PixelHeight}";
            }
            else
            {
                var text = await Task.Run(() => ReadTextOrHex(_path));
                TextView.Text = text;
                TextView.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            TextView.Text = "The file could not be loaded:\n" + ex.Message;
            TextView.Visibility = Visibility.Visible;
        }
        finally
        {
            LoadingText.Visibility = Visibility.Collapsed;
        }
    }

    private static string ReadTextOrHex(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan);
        var probe = new byte[Math.Min(8192, fs.Length)];
        int n = fs.Read(probe, 0, probe.Length);
        bool hasBom = n >= 2 && ((probe[0] == 0xFF && probe[1] == 0xFE) || (probe[0] == 0xFE && probe[1] == 0xFF));
        bool binary = !hasBom && probe.AsSpan(0, n).IndexOf((byte)0) >= 0;
        fs.Position = 0;

        if (!binary)
        {
            var buf = new byte[Math.Min(MaxTextBytes, fs.Length)];
            int read = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            using var ms = new MemoryStream(buf, 0, read);
            using var sr = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var s = sr.ReadToEnd();
            if (fs.Length > MaxTextBytes) s += $"\n\n- showing the first {Format.Size(MaxTextBytes)} -";
            return s;
        }

        var data = new byte[Math.Min(MaxHexBytes, fs.Length)];
        int len = fs.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        var sb = new StringBuilder(len * 4 + 128);
        for (int off = 0; off < len; off += 16)
        {
            sb.Append(off.ToString("X8")).Append("  ");
            for (int i = 0; i < 16; i++)
            {
                if (off + i < len) sb.Append(data[off + i].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (int i = 0; i < 16 && off + i < len; i++)
            {
                byte b = data[off + i];
                sb.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            sb.Append('\n');
        }
        if (fs.Length > MaxHexBytes) sb.Append($"\n- binary file, showing the first {Format.Size(MaxHexBytes)} -");
        return sb.ToString();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
