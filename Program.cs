using Velopack;

namespace NovaCommander;

public static class Program
{
    /// <summary>Custom entry point: Velopack runs first (it may exit during install/update), then WPF</summary>
    [STAThread]
    public static void Main(string[] args)
    {
        // elevated helper for fast NTFS indexing: reads the master file table and exits
        if (args.Length > 0 && args[0] == "--index-mft")
        {
            Environment.Exit(Native.NtfsMft.RunHelper(args.Skip(1)));
            return;
        }

        VelopackApp.Build()
            .OnRestarted(_ => Services.ReleaseNotes.MarkRestartedAfterUpdate()) // started right after an update was applied
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
