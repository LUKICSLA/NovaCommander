using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using NovaCommander.Native;
using NovaCommander.Services;

namespace NovaCommander.Views;

/// <summary>Tool window base: custom frame, Esc closes, dark DWM frame</summary>
public class ToolWindow : Window
{
    public ToolWindow()
    {
        SetResourceReference(StyleProperty, "ToolWindowStyle");
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
        ShowInTaskbar = false;
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/NovaCommander.ico")); } catch { }
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && CloseOnEscape)
            {
                e.Handled = true;
                Close();
            }
        };
        SourceInitialized += (_, _) => Win32.ApplyWindowStyle(new WindowInteropHelper(this).Handle, ThemeManager.IsDark);
    }

    protected bool CloseOnEscape { get; set; } = true;

    /// <summary>Title bar glyph (Segoe Fluent Icons)</summary>
    public string Glyph { get => Tag as string ?? ""; set => Tag = value; }
}
