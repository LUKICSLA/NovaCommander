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
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            Log.Error("Crash", "Unhandled exception" + (a.IsTerminating ? " (the program is ending)" : ""), a.ExceptionObject as Exception);
            Log.Close();
        };
        TaskScheduler.UnobservedTaskException += (_, a) => Log.Error("Error", "Unobserved task exception", a.Exception);

        long tSettings = Log.SinceStart;
        var settings = Settings.Load();
        Log.Enabled = settings.Logging;
        Log.KeepDays = settings.LogKeepDays;
        Log.Cleanup();
        Log.Info("App", $"Started {typeof(App).Assembly.GetName().Version} | .NET {Environment.Version} | {Environment.OSVersion.VersionString} | " +
                        $"{Environment.ProcessorCount} cores | RAM buffer {(settings.RamBuffer ? settings.RamBufferMb + " MB" : "off")}" +
                        (Settings.IsPortable ? " | portable" : ""));
        ThemeManager.Apply(settings.DarkTheme);

        long tViewModel = Log.SinceStart;
        var vm = new MainViewModel(settings);
        long tWindow = Log.SinceStart;
        var window = new Views.MainWindow(vm)
        {
            Width = Math.Max(800, settings.Width),
            Height = Math.Max(500, settings.Height)
        };
        if (settings.Maximized) window.WindowState = WindowState.Maximized;
        MainWindow = window;
        window.Show();
        long shown = Log.SinceStart;
        Log.Info("Startup", $"window shown {shown} ms after process start | runtime + init {tSettings} ms, settings {tViewModel - tSettings} ms, " +
                            $"view model {tWindow - tViewModel} ms, window {shown - tWindow} ms");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("App", "Exit");
        Log.Close();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Log.Error("Error", "Unhandled UI exception", e.Exception);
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
