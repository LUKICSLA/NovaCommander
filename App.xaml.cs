using System.Windows;
using System.Windows.Threading;
using NovaCommander.Services;
using NovaCommander.ViewModels;
using NovaCommander.Views;

namespace NovaCommander;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        var settings = Settings.Load();
        ThemeManager.Apply(settings.DarkTheme);

        var vm = new MainViewModel(settings);
        var window = new Views.MainWindow(vm)
        {
            Width = Math.Max(800, settings.Width),
            Height = Math.Max(500, settings.Height)
        };
        if (settings.Maximized) window.WindowState = WindowState.Maximized;
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            ModernDialog.Show(MainWindow, "Unexpected error", e.Exception.Message, null, 0, 0, "OK");
        }
        catch
        {
            MessageBox.Show(e.Exception.ToString(), "Nova Commander");
        }
    }
}
