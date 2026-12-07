using System.Windows;
using System.Windows.Input;
using NovaCommander.Services;

namespace NovaCommander.Views;

/// <summary>F3: viewer window (images, text with find, hex, media, archives, folders)</summary>
public partial class QuickViewWindow : Window
{
    private readonly string _path;

    public QuickViewWindow(string path)
    {
        InitializeComponent();
        _path = path;
        FileTitle.Text = Path.GetFileName(path);
        Title = Path.GetFileName(path);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key is Key.Escape or Key.F3 || (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.None && e.OriginalSource is not System.Windows.Controls.TextBox { IsReadOnly: false }))
            {
                if (e.Key == Key.Escape && Preview.FindBar.Visibility == Visibility.Visible) return;
                Close();
            }
        };
        Loaded += async (_, _) => await Preview.ShowAsync(_path);
        Closed += (_, _) => Preview.Clear();
        SourceInitialized += (_, _) =>
            Native.Win32.ApplyWindowStyle(new System.Windows.Interop.WindowInteropHelper(this).Handle, ThemeManager.IsDark);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
